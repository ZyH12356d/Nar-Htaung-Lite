using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using NarHtaungLite.Database.Authentication;
using NarHtaungLite.Models.Authentication;

namespace NarHtaungLite.Domain.Authentication;

public sealed class AuthenticationService(AuthStore store, IPasswordHasher<Account> hasher, AccessTokens tokens)
{
    public async Task<RegistrationResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken)
    {
        var email = NormalizeEmail(request.Email);
        var name = request.DisplayName?.Trim();
        var errors = new Dictionary<string, string[]>();
        if (email is null) errors["email"] = ["Enter a valid email address."];
        if (name is null || name.Length is < 1 or > 60)
            errors["displayName"] = ["Use a display name from 1 to 60 characters."];
        if (request.Password is null || request.Password.Length is < 15 or > 128)
            errors["password"] = ["Use a password from 15 to 128 characters."];
        if (errors.Count > 0) return new(null, errors);

        var account = new Account(Guid.NewGuid().ToString("N"), email!, name!, "");
        account = account with { PasswordHash = hasher.HashPassword(account, request.Password!) };
        if (!await store.InsertAsync(account, cancellationToken))
            return new(null, null);

        return new(Profile(account), null);
    }

    public async Task<LoginResponse?> LoginAsync(LoginRequest request, CancellationToken cancellationToken)
    {
        var email = NormalizeEmail(request.Email);
        if (email is null || request.Password is null || request.Password.Length is < 1 or > 128)
            return null;

        var account = await store.FindAsync(email, cancellationToken);
        // Do a password-hash operation for unknown accounts too.
        if (account is null)
        {
            hasher.HashPassword(new Account("", email, "", ""), request.Password);
            return null;
        }
        if (hasher.VerifyHashedPassword(account, account.PasswordHash, request.Password) == PasswordVerificationResult.Failed)
            return null;

        var login = tokens.Issue(Profile(account));
        if (!request.RememberSession) return login;

        var refreshToken = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await store.CreateSessionAsync(account.Id, HashToken(refreshToken), cancellationToken);
        return login with { RefreshToken = refreshToken };
    }

    public async Task<LoginResponse?> RefreshAsync(SessionRequest request, CancellationToken cancellationToken)
    {
        if (request.RefreshToken is not { Length: 64 } token) return null;
        var user = await store.FindSessionAsync(HashToken(token), cancellationToken);
        return user is { } profile ? tokens.Issue(new(profile.Id, profile.Email, profile.DisplayName)) : null;
    }

    public async Task SignOutAsync(SessionRequest request, CancellationToken cancellationToken)
    {
        if (request.RefreshToken is { Length: 64 } token)
            await store.DeleteSessionAsync(HashToken(token), cancellationToken);
    }

    private static byte[] HashToken(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

    private static UserProfile Profile(Account account) => new(account.Id, account.Email, account.DisplayName);

    private static string? NormalizeEmail(string? input)
    {
        var email = input?.Trim();
        return email is { Length: > 0 and <= 254 } && MailAddress.TryCreate(email, out var parsed)
            && parsed.Address == email ? email.ToLowerInvariant() : null;
    }
}

public sealed record RegistrationResult(UserProfile? User, Dictionary<string, string[]>? Errors);
