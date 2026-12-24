using System.Globalization;
using FinanceBuddy.Banking;
using FinanceBuddy.Banking.Analysis;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.WebUtilities;

namespace FinanceBuddy.Web;

/// <summary>
/// Was alle Teile einer Seite gemeinsam brauchen: gewählte Person, Währung und die geladenen Daten. Alles steht in der Adresse,
/// damit sich jede Ansicht verlinken und mit „Zurück“ wieder öffnen lässt.
/// </summary>
public sealed class PageState(NavigationManager navigation, BankingStore store, TimeProvider time)
{
    public const string PersonKey = "person";
    public const string CurrencyKey = "waehrung";

    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vienna");

    private Household? _household;
    private IReadOnlyList<string>? _people;

    public static DateTimeOffset ToLocal(DateTimeOffset moment) => TimeZoneInfo.ConvertTime(moment, Zone);

    public DateTimeOffset Now => time.GetUtcNow();

    public DateOnly Today => DateOnly.FromDateTime(ToLocal(Now).DateTime);

    public string Path => new Uri(navigation.Uri).AbsolutePath;

    public IReadOnlyList<KeyValuePair<string, string>> Query =>
        [.. QueryHelpers.ParseQuery(new Uri(navigation.Uri).Query).Select(p => KeyValuePair.Create(p.Key, p.Value.ToString()))];

    public IReadOnlyList<string> People => _people ??= [.. store.GetPeople().Select(p => p.Name)];

    /// <summary>Gewählte Person, leer für den ganzen Haushalt.</summary>
    public string? Person => Value(PersonKey) is { } name ? People.FirstOrDefault(p => BankingStore.SameName(p, name)) : null;

    public Household Household => _household ??= Household.Load(store, Person);

    public string Currency =>
        Household.Currencies.FirstOrDefault(c => c == Value(CurrencyKey)) ?? Household.Currencies.FirstOrDefault() ?? "EUR";

    public string? Value(string key) => Query.FirstOrDefault(p => p.Key == key).Value is { Length: > 0 } value ? value : null;

    public DateOnly? DayValue(string key) =>
        DateOnly.TryParseExact(Value(key), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? day : null;

    /// <summary>Adresse einer Seite. Person und Währung bleiben erhalten.</summary>
    public string Link(string path, params (string Key, string? Value)[] parameters) =>
        QueryHelpers.AddQueryString(path, new[] { (PersonKey, Person), (CurrencyKey, Value(CurrencyKey)) }
            .Concat(parameters)
            .Where(p => !string.IsNullOrEmpty(p.Item2))
            .Select(p => KeyValuePair.Create(p.Item1, p.Item2)));

    /// <summary>Aktuelle Adresse mit geänderten Angaben, ein leerer Wert entfernt sie.</summary>
    public string With(params (string Key, string? Value)[] changes) =>
        QueryHelpers.AddQueryString(Path, Query
            .Where(p => changes.All(c => c.Key != p.Key))
            .Select(p => KeyValuePair.Create(p.Key, (string?)p.Value))
            .Concat(changes.Where(c => !string.IsNullOrEmpty(c.Value)).Select(c => KeyValuePair.Create(c.Key, c.Value))));

    /// <summary>Umsätze eines Monats.</summary>
    public string MonthLink(DateOnly month, params (string Key, string? Value)[] parameters) => Link("/umsaetze",
    [
        ("zeitraum", "eigen"), ("von", Iso(month)), ("bis", Iso(month.AddMonths(1).AddDays(-1))), .. parameters,
    ]);

    public static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
