using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Identity;
using MySqlConnector;
using NarHtaungLite.Backend.Endpoints.Authentication;
using NarHtaungLite.Backend.Endpoints.Updates;
using NarHtaungLite.Database.Authentication;
using NarHtaungLite.Domain.Authentication;

var builder = WebApplication.CreateBuilder(args);
var connectionString = builder.Configuration.GetConnectionString("Auth")
    ?? throw new InvalidOperationException("Configure ConnectionStrings:Auth for MySQL.");
var keyPath = builder.Configuration["Auth:SigningKeyPath"]
    ?? throw new InvalidOperationException("Configure Auth:SigningKeyPath with the RSA private PEM path.");

builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 8192);
builder.Services.AddSingleton(_ => new MySqlDataSourceBuilder(connectionString).Build());
builder.Services.AddSingleton<AuthStore>();
builder.Services.AddSingleton<IPasswordHasher<Account>, PasswordHasher<Account>>();
builder.Services.Configure<PasswordHasherOptions>(options => options.IterationCount = 210_000);
builder.Services.AddSingleton(new AccessTokens(keyPath));
builder.Services.AddSingleton<AuthenticationService>();
builder.Services.AddSingleton<AppReleaseFeed>();
builder.Services.AddHttpClient(AppReleaseFeed.ClientName, http =>
{
    http.Timeout = TimeSpan.FromSeconds(4);
    http.MaxResponseContentBufferSize = 64 * 1024;
});
builder.Services.AddProblemDetails();
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("auth", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 15,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        }));
});

var app = builder.Build();
app.UseExceptionHandler();
app.UseRateLimiter();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapAuthenticationEndpoints();
app.MapAppUpdateEndpoint();
app.Run();
