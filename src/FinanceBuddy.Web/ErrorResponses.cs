using FinanceBuddy.Banking;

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
            context.Response.StatusCode = status;
            await context.Response.WriteAsJsonAsync(new { error = Explain(error) });
        }
    }

    public static int? StatusOf(Exception error) => error switch
    {
        LinkException => StatusCodes.Status400BadRequest,
        DailyLimitException or EnableBankingException { StatusCode: 429 } => StatusCodes.Status429TooManyRequests,
        EnableBankingException or HttpRequestException or FormatException => StatusCodes.Status502BadGateway,
        SettingsException => StatusCodes.Status503ServiceUnavailable,
        _ => null,
    };

    public static string Explain(Exception error) => error switch
    {
        EnableBankingException { ErrorCode: "EXPIRED_SESSION" } => "Die Freigabe ist abgelaufen. Bitte das Konto über /connect neu freigeben.",
        EnableBankingException { StatusCode: 429 } => "Die Bank lässt gerade keine weiteren Abrufe zu. Bitte in etwa sechs Stunden erneut versuchen.",
        _ => error.Message,
    };
}
