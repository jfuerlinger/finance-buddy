using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FinanceBuddy.Banking;

/// <summary>
/// Erzeugt das signierte Token (JWT, RS256) für die Enable-Banking-API.
/// https://enablebanking.com/docs/api/reference/#jwt-format-and-signature
/// </summary>
public sealed class TokenFactory(string applicationId, string privateKeyPem, TimeProvider time)
{
    // Erlaubt sind höchstens 24 Stunden. Jeder Aufruf erzeugt ein neues Token, daher reicht eine Stunde.
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    public string Create()
    {
        var now = time.GetUtcNow();
        var header = Encode(new { typ = "JWT", alg = "RS256", kid = applicationId });
        var claims = Encode(new
        {
            iss = "enablebanking.com",
            aud = "api.enablebanking.com",
            iat = now.ToUnixTimeSeconds(),
            exp = (now + Lifetime).ToUnixTimeSeconds(),
        });

        using var rsa = RSA.Create();
        rsa.ImportFromPem(privateKeyPem);
        var signature = rsa.SignData(
            Encoding.ASCII.GetBytes($"{header}.{claims}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        return $"{header}.{claims}.{Base64Url.EncodeToString(signature)}";
    }

    private static string Encode<T>(T value) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(value));
}
