using FinanceBuddy.Banking;
using FinanceBuddy.Banking.Depots;
using System.Text.Json;
using FinanceBuddy.Web.Components;
using Microsoft.AspNetCore.Http.HttpResults;
using Npgsql;

namespace FinanceBuddy.Web;

/// <summary>Übersetzt erwartbare Fehler in eine verständliche Antwort.</summary>
public static class ErrorResponses
{
    public static async Task Handle(HttpContext context, RequestDelegate next)
    {
        try
        {
            await next(context);
        }
        catch (Exception error) when (StatusOf(error) is { } status)
        {
            // Brach eine Seite mitten im Aufbau ab, sind ihre Header und Dienste verbraucht. Die Fehlerseite braucht beides neu.
            context.Response.Clear();
            var scope = context.RequestServices.CreateAsyncScope();
            context.Response.RegisterForDisposeAsync(scope);
            context.RequestServices = scope.ServiceProvider;
            context.Response.StatusCode = status;
            if (WantsPage(context.Request))
                await new RazorComponentResult<ErrorPage>(new { Message = Explain(error) }) { StatusCode = status }.ExecuteAsync(context);
            else
                await context.Response.WriteAsJsonAsync(new { error = Explain(error) });
        }
    }

    /// <summary>Browser bekommen eine Seite, Skripte und das Aspire-Dashboard weiterhin JSON.</summary>
    public static bool WantsPage(HttpRequest request) =>
        request.GetTypedHeaders().Accept.Any(type => type.MediaType == "text/html");

    public static int? StatusOf(Exception error) => error switch
    {
        InputException { NotFound: true } => StatusCodes.Status404NotFound,
        InputException or LinkException or BadHttpRequestException { StatusCode: 400 } => StatusCodes.Status400BadRequest,
        DailyLimitException or EnableBankingException { StatusCode: 429 } or DepotException { StatusCode: 429 } => StatusCodes.Status429TooManyRequests,
        EnableBankingException or DepotException or HttpRequestException or FormatException => StatusCodes.Status502BadGateway,
        SettingsException or NpgsqlException { IsTransient: true } => StatusCodes.Status503ServiceUnavailable,
        _ => null,
    };

    public static string Explain(Exception error) => error switch
    {
        EnableBankingException { ErrorCode: "EXPIRED_SESSION" } => "Die Freigabe ist abgelaufen. Bitte das Konto unter „Einstellungen“ neu verbinden.",
        EnableBankingException { StatusCode: 429 } => "Die Bank lässt gerade keine weiteren Abrufe zu. Bitte in etwa sechs Stunden erneut versuchen.",
        NpgsqlException => "Die Datenbank ist gerade nicht erreichbar. Bitte gleich noch einmal versuchen.",
        // Nennt die Stelle im JSON, damit sich die Eingabe gezielt berichtigen lässt.
        BadHttpRequestException { InnerException: JsonException json } => $"Die Eingabe passt nicht zum erwarteten Format: {json.Message}",
        _ => error.Message,
    };
}
