using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;

namespace FinanceBuddy.Web;

/// <summary>Lässt nur Anfragen zu, die Cloudflare Access für diese Anwendung angemeldet hat.</summary>
public static class CloudflareAccess
{
    public const string TokenHeader = "Cf-Access-Jwt-Assertion";

    public static void AddCloudflareAccess(this WebApplicationBuilder builder)
    {
        var teamDomain = builder.Configuration["CloudflareAccess:TeamDomain"];
        var audience = builder.Configuration["CloudflareAccess:Audience"];
        if (string.IsNullOrEmpty(teamDomain) || string.IsNullOrEmpty(audience))
        {
            // Lieber gar nicht starten, als Kontodaten ohne Anmeldung zu zeigen.
            if (!builder.Environment.IsDevelopment())
                throw new SettingsException("CloudflareAccess:TeamDomain und CloudflareAccess:Audience fehlen. Ohne beide läuft Finance Buddy nur in der Entwicklung.");
            return;
        }

        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
        {
            // Aussteller und Schlüssel liefert Cloudflare unter /.well-known/openid-configuration.
            options.Authority = teamDomain;
            options.Audience = audience;
            options.MapInboundClaims = false;
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    context.Token = context.Request.Headers[TokenHeader];
                    if (string.IsNullOrEmpty(context.Token))
                        context.NoResult();
                    return Task.CompletedTask;
                },
            };
        });
        builder.Services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
    }
}
