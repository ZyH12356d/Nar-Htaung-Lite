using NarHtaungLite.Domain.Authentication;
using NarHtaungLite.Models.Authentication;

namespace NarHtaungLite.Backend.Endpoints.Authentication;

internal static class AuthenticationEndpoint
{
    internal static void MapAuthenticationEndpoints(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth").RequireRateLimiting("auth");
        auth.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        auth.MapPost("/register", Register);
        auth.MapPost("/login", Login);
        auth.MapPost("/refresh", async (SessionRequest request, AuthenticationService service, CancellationToken cancellationToken) =>
        {
            var result = await service.RefreshAsync(request, cancellationToken);
            return result is null ? Results.Unauthorized() : Results.Ok(result);
        });
        auth.MapPost("/logout", async (SessionRequest request, AuthenticationService service, CancellationToken cancellationToken) =>
        {
            await service.SignOutAsync(request, cancellationToken);
            return Results.NoContent();
        });
    }

    private static async Task<IResult> Register(RegisterRequest request, AuthenticationService service,
        CancellationToken cancellationToken)
    {
        var result = await service.RegisterAsync(request, cancellationToken);
        if (result.Errors is not null) return Results.ValidationProblem(result.Errors);
        if (result.User is null) return Results.Conflict(new { message = "An account already uses that email address." });
        return Results.Json(result.User, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> Login(LoginRequest request, AuthenticationService service,
        CancellationToken cancellationToken)
    {
        var result = await service.LoginAsync(request, cancellationToken);
        return result is null
            ? Results.Problem(statusCode: StatusCodes.Status401Unauthorized, title: "Invalid email or password.")
            : Results.Ok(result);
    }
}
