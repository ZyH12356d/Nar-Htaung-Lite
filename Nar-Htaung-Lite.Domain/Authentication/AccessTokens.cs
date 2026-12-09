using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using NarHtaungLite.Models.Authentication;

namespace NarHtaungLite.Domain.Authentication;

public sealed class AccessTokens
{
    private const int LifetimeSeconds = 900;
    private readonly JsonWebTokenHandler _handler = new();
    private readonly SigningCredentials _credentials;

    public AccessTokens(string keyPath)
    {
        using var rsa = RSA.Create();
        rsa.ImportFromPem(File.ReadAllText(keyPath));
        if (rsa.KeySize < 2048)
            throw new InvalidOperationException("An RSA key of at least 2048 bits is required.");
        var key = new RsaSecurityKey(rsa.ExportParameters(includePrivateParameters: true));
        _credentials = new SigningCredentials(key, SecurityAlgorithms.RsaSha256);
    }

    internal LoginResponse Issue(UserProfile user)
    {
        var now = DateTime.UtcNow;
        var token = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "nar-htaung-lite-auth",
            Audience = "nar-htaung-lite-api",
            Claims = new Dictionary<string, object> { ["sub"] = user.Id, ["name"] = user.DisplayName },
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddSeconds(LifetimeSeconds),
            SigningCredentials = _credentials
        });
        return new(token, "Bearer", LifetimeSeconds, user);
    }
}
