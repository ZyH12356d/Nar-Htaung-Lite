namespace NarHtaungLite.Models.Authentication;

public sealed record RegisterRequest(string? Email, string? DisplayName, string? Password);
public sealed record LoginRequest(string? Email, string? Password, bool RememberSession = false);
public sealed record SessionRequest(string? RefreshToken);
public sealed record UserProfile(string Id, string Email, string DisplayName);
public sealed record LoginResponse(string AccessToken, string TokenType, int ExpiresIn, UserProfile User,
    string? RefreshToken = null);
