using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace FinanceBuddy.Banking.Tests;

public class TokenFactoryTests
{
    [Fact]
    public void Token_ist_gueltig_signiert_und_kurzlebig()
    {
        // Der Schlüssel entsteht bei jedem Testlauf neu, im Repository liegt keiner.
        using var rsa = RSA.Create(2048);
        var token = new TokenFactory("app-id", rsa.ExportPkcs8PrivateKeyPem(), new FakeClock(Sample.Now)).Create();

        var parts = token.Split('.');
        Assert.Equal(3, parts.Length);
        Assert.True(rsa.VerifyData(
            Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), Base64Url.DecodeFromChars(parts[2]),
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        var header = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[0])).RootElement;
        Assert.Equal("RS256", header.GetProperty("alg").GetString());
        Assert.Equal("JWT", header.GetProperty("typ").GetString());
        Assert.Equal("app-id", header.GetProperty("kid").GetString());

        var claims = JsonDocument.Parse(Base64Url.DecodeFromChars(parts[1])).RootElement;
        Assert.Equal("enablebanking.com", claims.GetProperty("iss").GetString());
        Assert.Equal("api.enablebanking.com", claims.GetProperty("aud").GetString());
        var issued = claims.GetProperty("iat").GetInt64();
        Assert.Equal(Sample.Now.ToUnixTimeSeconds(), issued);
        Assert.InRange(claims.GetProperty("exp").GetInt64() - issued, 60, 86400);
    }
}
