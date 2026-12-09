using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using NarHtaungLite.Models.Authentication;

namespace MusicPlayer.Services;

internal sealed class RemoteSharingService(HttpClient http, Uri authBase, Uri? workerBase) : SharingService
{
    private Session? _session;

    public override SharingUser? User =>
        _session is { } current && current.ExpiresAt > DateTimeOffset.UtcNow ? current.User : null;

    public override async Task SignInAsync(string email, string password, string? displayName)
    {
        if (displayName is not null)
        {
            using var registrationRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(authBase, "/api/auth/register"))
            {
                Content = JsonContent.Create(new RegisterRequest(email, displayName, password))
            };
            using var registered = await SendAsync(registrationRequest, "the local account API");
            if (registered.StatusCode == HttpStatusCode.Conflict)
                throw new SharingException("An account already uses this email address. Sign in with it to continue.");
            if (registered.StatusCode == HttpStatusCode.BadRequest)
                throw new SharingException("Check your email, display name and password. Passwords must be 15 to 128 characters.");
            EnsureSuccess(registered, "The account couldn’t be created.");
        }

        using var loginRequest = new HttpRequestMessage(HttpMethod.Post, new Uri(authBase, "/api/auth/login"))
        {
            Content = JsonContent.Create(new LoginRequest(email, password))
        };
        using var response = await SendAsync(loginRequest, "the local account API");
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new SharingException("Invalid email or password.");
        EnsureSuccess(response, "Sign-in couldn’t finish.");
        var login = await ReadAsync<LoginResponse>(response);
        _session = new(new(login.User.Id, login.User.DisplayName), login.AccessToken,
            DateTimeOffset.UtcNow.AddSeconds(login.ExpiresIn));
        NotifyChanged();
    }

    public override void SignOut()
    {
        _session = null;
        NotifyChanged();
    }

    public override async Task<IReadOnlyList<SharedCollection>> ListAsync(CancellationToken cancellationToken)
    {
        using var response = await CallWorkerAsync(HttpMethod.Get, null, null, true, cancellationToken);
        EnsureSuccess(response, "Your shared collections couldn’t load.");
        return (await ReadAsync<ShareResponse[]>(response, cancellationToken)).Select(FromResponse).ToArray();
    }

    public override async Task<SharedCollection> SaveAsync(string? code, string collectionId, string name,
        IReadOnlyList<SharedTrack> tracks, string requestId)
    {
        var ids = tracks.Select(track => track.VideoId).ToArray();
        using var response = await CallWorkerAsync(code is null ? HttpMethod.Post : HttpMethod.Patch, code,
            JsonContent.Create(new { name, sourceCollectionId = collectionId, videoIds = ids, requestId }), true);
        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new SharingException($"Use a name between 1 and 60 characters and share up to {MaxTracks} valid YouTube video IDs.");
        EnsureSuccess(response, "The collection couldn’t be saved.");
        return FromResponse(await ReadAsync<ShareResponse>(response));
    }

    public override async Task DeleteAsync(string code)
    {
        using var response = await CallWorkerAsync(HttpMethod.Delete, code, null, true);
        // A retry may arrive after the first deletion committed.
        if (response.StatusCode != HttpStatusCode.NotFound) EnsureSuccess(response, "The code couldn’t be deleted.");
    }

    public override async Task<SharedCollection?> FindAsync(string code, CancellationToken cancellationToken)
    {
        using var response = await CallWorkerAsync(HttpMethod.Get, code, null, false, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        EnsureSuccess(response, "The shared collection couldn’t load.");
        return FromResponse(await ReadAsync<ShareResponse>(response, cancellationToken));
    }

    private async Task<HttpResponseMessage> CallWorkerAsync(HttpMethod method, string? code, HttpContent? content,
        bool requiresSignIn, CancellationToken cancellationToken = default)
    {
        if (workerBase is null)
        {
            content?.Dispose();
            throw new SharingException("Collection sharing hasn’t been configured for this build.");
        }
        var session = _session;
        var path = code is null ? "/api/shares" : "/api/shares/" + Uri.EscapeDataString(code.Trim().ToUpperInvariant());
        using var request = new HttpRequestMessage(method, new Uri(workerBase, path)) { Content = content };
        if (requiresSignIn)
        {
            if (User is null || session is null) throw new SharingException("Sign in again to manage shared collections.");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.Token);
        }

        var response = await SendAsync(request, "the sharing service", cancellationToken);
        if (requiresSignIn && response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            if (ReferenceEquals(session, _session)) SignOut();
            throw new SharingException("Sign in again to manage shared collections.");
        }
        return response;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, string service,
        CancellationToken cancellationToken = default)
    {
        try { return await http.SendAsync(request, cancellationToken); }
        catch (HttpRequestException) { throw new SharingException($"Couldn’t reach {service}. Check the connection and try again."); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new SharingException($"The request to {service} timed out. Try again."); }
    }

    private static void EnsureSuccess(HttpResponseMessage response, string message)
    {
        if (response.StatusCode == HttpStatusCode.TooManyRequests)
            throw new SharingException("Too many attempts. Wait a moment and try again.");
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new SharingException("This collection code isn’t available.");
        if (!response.IsSuccessStatusCode) throw new SharingException(message);
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken = default)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken)
                ?? throw new SharingException("The server returned an empty response.");
        }
        catch (JsonException) { throw new SharingException("The server returned an unexpected response."); }
    }

    private static SharedCollection FromResponse(ShareResponse response) =>
        new(response.Code, response.OwnerName, response.SourceCollectionId ?? "", response.Name,
            response.VideoIds.Select(id => new SharedTrack(id)).ToArray());

    private sealed record Session(SharingUser User, string Token, DateTimeOffset ExpiresAt);
    private sealed record ShareResponse(string Code, string OwnerName, string? SourceCollectionId, string Name,
        string[] VideoIds);
}
