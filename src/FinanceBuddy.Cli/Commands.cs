using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FinanceBuddy.Cli;

/// <summary>Übersetzt die Kommandozeile in eine Funktion der API.</summary>
public static class Commands
{
    /// <returns>0 bei Erfolg, 1 bei einem Fehler, 2 bei falscher Bedienung.</returns>
    public static async Task<int> RunAsync(string[] args, Func<ApiClient> connect, TextReader input, TextWriter output, TextWriter errors, CancellationToken ct = default)
    {
        if (args is [] or ["help" or "--help" or "-h", ..])
        {
            await output.WriteLineAsync(Overview());
            return 0;
        }

        if (Operations.All.FirstOrDefault(o => o.Name == args[0]) is not { } operation)
        {
            await errors.WriteLineAsync($"Unbekannter Befehl: {args[0]}\n\n{Overview()}");
            return 2;
        }

        if (args.Skip(1).Any(a => a is "--help" or "-h"))
        {
            await output.WriteLineAsync(Help(operation));
            return 0;
        }

        JsonObject arguments;
        try
        {
            arguments = await ParseAsync(operation, args[1..], input, ct);
        }
        catch (CliException error)
        {
            await errors.WriteLineAsync($"{error.Message}\n\n{Help(operation)}");
            return 2;
        }

        try
        {
            await output.WriteLineAsync(await connect().RunAsync(operation, arguments, ct));
            return 0;
        }
        catch (CliException error)
        {
            await errors.WriteLineAsync(error.Message);
            return 1;
        }
    }

    private static async Task<JsonObject> ParseAsync(Operation operation, string[] args, TextReader input, CancellationToken ct)
    {
        var given = new JsonObject();
        JsonObject? file = null;
        for (var i = 0; i < args.Length; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 == args.Length)
                throw new CliException($"Erwartet wird --name wert, gefunden wurde {args[i]}.");
            var name = args[i][2..];
            if (name == "file" && TakesJsonFile(operation))
                file = await ReadFileAsync(args[i + 1], input, ct);
            else if (operation.Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is not { } parameter)
                throw new CliException($"{operation.Name} kennt die Angabe --{name} nicht.");
            else
                given[parameter.Name] = IsList(parameter) ? ParseJson(args[i + 1], "--" + name) : args[i + 1];
        }

        // Einzelne Angaben gelten vor denen aus der Datei.
        var result = file ?? [];
        foreach (var (name, value) in given)
            result[name] = value?.DeepClone();
        if (operation.Parameters.FirstOrDefault(p => p.Required && result[p.Name] is null) is { } missing)
            throw new CliException($"Es fehlt --{missing.Name}.");
        return result;
    }

    private static async Task<JsonObject> ReadFileAsync(string path, TextReader input, CancellationToken ct)
    {
        try
        {
            var text = path == "-" ? await input.ReadToEndAsync(ct) : await File.ReadAllTextAsync(path, ct);
            return ParseJson(text, path) as JsonObject ?? throw new CliException($"{path} enthält kein JSON-Objekt.");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new CliException($"{path} lässt sich nicht lesen: {error.Message}");
        }
    }

    private static JsonNode? ParseJson(string text, string source)
    {
        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException error)
        {
            throw new CliException($"{source} enthält kein gültiges JSON: {error.Message}");
        }
    }

    /// <summary>Alle Angaben können aus einer JSON-Datei kommen, außer der Befehl liest mit --file schon etwas anderes.</summary>
    private static bool TakesJsonFile(Operation operation) => operation.HasBody && operation.Parameters.All(p => p.Name != "file");

    private static bool IsList(Parameter parameter) => JsonNode.Parse(parameter.Schema)!["type"]!.ToString() == "array";

    private static string Overview()
    {
        var text = new StringBuilder("Finance Buddy auf der Kommandozeile\n\nfinance-buddy <befehl> [--name wert ...]\n\n");
        foreach (var operation in Operations.All)
            text.AppendLine($"  {operation.Name,-23}{operation.Description}");
        text.AppendLine($"  {"mcp",-23}MCP-Server für Agenten starten, mit denselben Funktionen.");
        text.Append("\nAngaben zu einem Befehl zeigt: finance-buddy <befehl> --help\nAdresse und Anmeldung stehen in Umgebungsvariablen, siehe docs/cli-und-mcp.md.");
        return text.ToString();
    }

    private static string Help(Operation operation)
    {
        var text = new StringBuilder($"finance-buddy {operation.Name}\n{operation.Description}\n");
        foreach (var parameter in operation.Parameters)
            text.Append($"\n  --{parameter.Name}{(parameter.Required ? " (nötig)" : "")}: {JsonNode.Parse(parameter.Schema)!["description"]?.ToString() ?? "Liste als JSON"}");
        if (TakesJsonFile(operation))
            text.Append($"\n  --file: JSON-Datei mit diesen Angaben, - liest von der Standardeingabe\n\nAufbau der Datei als JSON-Schema:\n{operation.InputSchema.ToJsonString(new() { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })}");
        return text.ToString();
    }
}
