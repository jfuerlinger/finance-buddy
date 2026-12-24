using System.Globalization;
using System.Text;

namespace FinanceBuddy.Banking.Categories;

/// <summary>
/// Überträgt selbst gewählte Kategorien auf ähnliche Umsätze. Jeder Umsatz bekommt die Kategorie der ähnlichsten Beispiele, ohne
/// ausreichend ähnliches Beispiel bleibt er offen. Alles läuft im eigenen Prozess, Kontodaten verlassen Finance Buddy nicht.
/// </summary>
public sealed class CategoryLearner
{
    // Darunter ist die Ähnlichkeit eher Zufall. Lieber keine Kategorie als eine falsche.
    private const double MinSimilarity = 0.5;

    // Beispiele, die fast so ähnlich sind wie das beste, stimmen mit ab.
    private const double VotingRange = 0.05;

    // Nur die letzten Entscheidungen zählen, damit eine geänderte Gewohnheit bald ankommt.
    private const int Voters = 5;

    private const double PartnerShare = 0.8;

    // Hinter diesen Namen stehen viele verschiedene Händler. Wer das Geld bekommen hat, sagt nur der restliche Text.
    private static readonly HashSet<string> Intermediaries = ["paypal", "klarna", "sumup", "zettle", "stripe", "adyen", "mollie"];

    private static readonly HashSet<string> Ignored =
        ["gmbh", "mbh", "ag", "kg", "og", "ohg", "ug", "eu", "co", "cie", "sarl", "sa", "se", "ltd", "inc", "und", "www", "com", "at", "de"];

    private readonly Dictionary<string, double> _partnerWeights;
    private readonly Dictionary<(string? Intermediary, string Word), double> _textWeights;
    private readonly IReadOnlyList<(CategoryDecision Decision, Features Features)> _examples;
    private readonly Dictionary<string, CategoryDecision?> _known = [];

    /// <param name="all">Alle Umsätze. Aus ihnen ergibt sich, welche Wörter überall vorkommen und deshalb wenig aussagen.</param>
    public CategoryLearner(IReadOnlyList<CategoryDecision> decisions, IEnumerable<StoredTransaction> all)
    {
        var features = all.Concat(decisions.Select(d => d.Transaction)).Select(Features.Of).DistinctBy(f => f.Key).ToList();
        _partnerWeights = Weights(features.Select(f => f.Partner).DistinctBy(p => string.Join(' ', p)));
        _textWeights = features.GroupBy(f => f.Intermediary)
            .SelectMany(group => Weights(group.Select(f => f.Text)).Select(w => ((group.Key, w.Key), w.Value)))
            .ToDictionary(w => w.Item1, w => w.Value);
        _examples = [.. decisions.Select(d => (d, Features.Of(d.Transaction)))];
    }

    /// <summary>Die Entscheidung, die am besten zu diesem Umsatz passt, oder nichts.</summary>
    public CategoryDecision? Suggest(StoredTransaction transaction)
    {
        if (_examples.Count == 0)
            return null;

        var features = Features.Of(transaction);
        if (!_known.TryGetValue(features.Key, out var result))
            _known[features.Key] = result = Vote(features);
        return result;
    }

    private CategoryDecision? Vote(Features features)
    {
        var similar = _examples
            .Where(e => e.Features.IsIncome == features.IsIncome)
            .Select(e => (e.Decision, Similarity: Similarity(e.Features, features)))
            .Where(e => e.Similarity >= MinSimilarity)
            .ToList();
        if (similar.Count == 0)
            return null;

        var best = similar.Max(e => e.Similarity);
        return similar
            .Where(e => e.Similarity >= best - VotingRange)
            .Select(e => e.Decision)
            .OrderByDescending(d => d.DecidedAt).ThenByDescending(d => d.TransactionId)
            .Take(Voters)
            .GroupBy(d => d.CategoryId)
            .MaxBy(votes => votes.Count())! // Bei Gleichstand gewinnt die Gruppe mit der neuesten Entscheidung.
            .First();
    }

    private double Similarity(Features a, Features b)
    {
        if (a.Intermediary != b.Intermediary)
            return 0;

        var text = Overlap(a.Text, b.Text, (word, _) => _textWeights.GetValueOrDefault((a.Intermediary, word), 1));
        if (a.Intermediary is not null)
            return text;

        var partner = a.PartnerName != "" && a.PartnerName == b.PartnerName ? 1
            : a.Account is not null && b.Account is not null ? (a.Account == b.Account ? 1 : 0) // Ähnliche Namen sind hier verschiedene Personen.
            // Der Name des Händlers steht meist vorne, danach folgen Filiale oder Ort.
            : Overlap(a.Partner, b.Partner, (word, position) => _partnerWeights.GetValueOrDefault(word, 1) / Math.Pow(position + 1, 2));
        return PartnerShare * partner + (1 - PartnerShare) * text;
    }

    /// <summary>Anteil der gemeinsamen Wörter an allen Wörtern, nach Aussagekraft gewichtet, von 0 bis 1.</summary>
    private static double Overlap(IReadOnlyList<string> a, IReadOnlyList<string> b, Func<string, int, double> weight)
    {
        var (total, shared) = (0.0, 0.0);
        for (var i = 0; i < a.Count; i++)
        {
            var w = weight(a[i], i);
            total += w;
            if (b.Contains(a[i]))
                shared += w;
        }

        for (var i = 0; i < b.Count; i++)
        {
            var w = weight(b[i], i);
            total += w;
            if (a.Contains(b[i]))
                shared += w;
        }

        return total > 0 ? shared / total : 0;
    }

    /// <summary>Ein Wort, das nur einmal vorkommt, zählt 1. Ein Wort, das überall vorkommt, zählt 0.</summary>
    private static Dictionary<string, double> Weights(IEnumerable<IReadOnlyList<string>> texts)
    {
        var list = texts.ToList();
        return list.SelectMany(words => words).GroupBy(word => word).ToDictionary(
            word => word.Key,
            word => list.Count == 1 ? 1 : Math.Log((double)list.Count / word.Count()) / Math.Log(list.Count));
    }

    /// <summary>Was einen Umsatz ausmacht. Zahlen fehlen, weil Filial-, Karten- und Rechnungsnummern jedes Mal anders sind.</summary>
    private sealed record Features(
        bool IsIncome, string? Account, string PartnerName, IReadOnlyList<string> Partner, IReadOnlyList<string> Text, string? Intermediary)
    {
        /// <summary>Umsätze mit gleichem Schlüssel bekommen immer dieselbe Kategorie.</summary>
        public string Key { get; } = string.Join('\n', IsIncome, Account, PartnerName, string.Join(' ', Partner), string.Join(' ', Text));

        public static Features Of(StoredTransaction transaction)
        {
            var description = transaction.Description ?? "";
            var name = !string.IsNullOrWhiteSpace(transaction.Counterparty) ? transaction.Counterparty : description.Trim().Split('\n')[0];
            var partner = Words(name);
            var text = Words(description);
            var intermediary = partner.FirstOrDefault(Intermediaries.Contains);
            if (intermediary is not null)
                text = [.. partner.Concat(text).Where(word => word != intermediary).Distinct()];

            return new Features(
                transaction.AmountMinor > 0,
                transaction.CounterpartyAccount?.Replace(" ", "").ToUpperInvariant() is { Length: > 0 } account ? account : null,
                // Ohne brauchbares Wort bleibt nur der ganze Name.
                partner.Count > 0 ? string.Join(' ', partner) : name.Trim().ToLowerInvariant(),
                partner, text, intermediary);
        }

        private static IReadOnlyList<string> Words(string text)
        {
            var plain = new StringBuilder(text.Length);
            foreach (var c in text.ToLowerInvariant().Replace("ß", "ss").Normalize(NormalizationForm.FormD))
                if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                    plain.Append(char.IsLetterOrDigit(c) ? c : ' ');

            return [.. plain.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => word.IndexOfAny(Digits) is >= 0 and var digit ? digit >= 3 ? word[..digit] : "" : word)
                .Where(word => word.Length >= 2 && !Ignored.Contains(word))
                .Distinct()];
        }

        private static readonly char[] Digits = [.. "0123456789"];
    }
}
