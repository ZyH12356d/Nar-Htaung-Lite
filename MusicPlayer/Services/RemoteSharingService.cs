using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NarHtaungLite.Models.Authentication;

namespace MusicPlayer.Services;

internal sealed class RemoteSharingService(HttpClient http, Uri authBase, Uri? workerBase) : SharingService
{
    private readonly string _storageKey = "sharing-session-" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(authBase.GetLeftPart(UriPartial.Authority))));
    private readonly SemaphoreSlim _sessionLock = new(1, 1);
    private readonly SemaphoreSlim _popularLock = new(1, 1);
    private readonly SemaphoreSlim _receiptFlushLock = new(1, 1);
    private readonly object _receiptStorageLock = new();
    private readonly string _receiptQueueKey = "sharing-downloads-" + Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(workerBase?.AbsoluteUri ?? "")));
    private PopularCache? _popular;
    private SavedSession? _saved;
    private AccessSession? _access;
    private bool _restored;

    public override SharingUser? User => _saved?.User;

    public override async Task RestoreAsync()
    {
        await _sessionLock.WaitAsync();
        try
        {
            if (_restored) return;
            try
            {
                var json = await SecureStorage.Default.GetAsync(_storageKey);
                if (json is not null) _saved = JsonSerializer.Deserialize<SavedSession>(json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Could not restore the sharing session ({ex.GetType().Name}).");
            }
            _restored = true;
        }
        finally { _sessionLock.Release(); }
    }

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
            Content = JsonContent.Create(new LoginRequest(email, password, RememberSession: true))
        };
        using var response = await SendAsync(loginRequest, "the local account API");
        if (response.StatusCode == HttpStatusCode.Unauthorized)
            throw new SharingException("Invalid email or password.");
        EnsureSuccess(response, "Sign-in couldn’t finish.");
        var login = await ReadAsync<LoginResponse>(response);
        if (string.IsNullOrEmpty(login.RefreshToken))
            throw new SharingException("The account server needs an update before this app can sign in.");

        await _sessionLock.WaitAsync();
        try
        {
            var saved = new SavedSession(new(login.User.Id, login.User.DisplayName), login.RefreshToken);
            try { await SecureStorage.Default.SetAsync(_storageKey, JsonSerializer.Serialize(saved)); }
            catch (Exception) { throw new SharingException("Couldn’t save your sign-in securely on this device."); }
            _saved = saved;
            _access = CreateAccessSession(login);
            _restored = true;
        }
        finally { _sessionLock.Release(); }
        NotifyChanged();
    }

    public override async Task SignOutAsync()
    {
        await _sessionLock.WaitAsync();
        try
        {
            if (_saved is not { } saved) return;
            using var request = CreateSessionRequest("/api/auth/logout", saved);
            using var response = await SendAsync(request, "the account server");
            EnsureSuccess(response, "Couldn’t sign out. Try again.");
            ClearSession();
        }
        finally { _sessionLock.Release(); }
        NotifyChanged();
    }

    public override void CommitPasswordAutofill()
    {
#if ANDROID
        if (OperatingSystem.IsAndroidVersionAtLeast(26))
        {
            using var serviceClass = Java.Lang.Class.FromType(typeof(global::Android.Views.Autofill.AutofillManager));
            var manager = Platform.CurrentActivity?.GetSystemService(serviceClass)
                as global::Android.Views.Autofill.AutofillManager;
            manager?.Commit();
        }
#endif
    }

    private async Task<string> GetAccessTokenAsync(CancellationToken cancellationToken)
    {
        await RestoreAsync();
        await _sessionLock.WaitAsync(cancellationToken);
        try
        {
            if (_saved is not { } saved)
                throw new SharingException("Sign in to manage shared collections.");
            if (_access is { } access && access.ExpiresAt > DateTimeOffset.UtcNow.AddSeconds(30))
                return access.Token;

            using var request = CreateSessionRequest("/api/auth/refresh", saved);
            using var response = await SendAsync(request, "the account server", cancellationToken);
            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                ClearSession();
                NotifyChanged();
                throw new SharingException("Your session has ended. Sign in again to manage shared collections.");
            }

            EnsureSuccess(response, "Couldn’t renew your sign-in. Try again.");
            _access = CreateAccessSession(await ReadAsync<LoginResponse>(response, cancellationToken));
            return _access.Token;
        }
        finally { _sessionLock.Release(); }
    }

    private HttpRequestMessage CreateSessionRequest(string path, SavedSession saved) =>
        new(HttpMethod.Post, new Uri(authBase, path))
        {
            Content = JsonContent.Create(new SessionRequest(saved.RefreshToken))
        };

    private void ClearSession()
    {
        try { SecureStorage.Default.Remove(_storageKey); }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Could not remove the revoked sharing session ({ex.GetType().Name}).");
        }
        _saved = null;
        _access = null;
    }

    private static AccessSession CreateAccessSession(LoginResponse login) =>
        new(login.AccessToken, DateTimeOffset.UtcNow.AddSeconds(login.ExpiresIn));

    public override async Task<IReadOnlyList<SharedCollection>> ListAsync(CancellationToken cancellationToken)
    {
        using var response = await CallWorkerAsync(HttpMethod.Get, null, null, true, cancellationToken);
        EnsureSuccess(response, "Your shared collections couldn’t load.");
        return (await ReadAsync<ShareResponse[]>(response, cancellationToken)).Select(FromResponse).ToArray();
    }

    public override async Task<SharedCollection> SaveAsync(string? code, string collectionId, string name,
        IReadOnlyList<SharedTrack> tracks, string requestId, bool isListed = false)
    {
        var ids = tracks.Select(track => track.VideoId).ToArray();
        using var response = await CallWorkerAsync(code is null ? HttpMethod.Post : HttpMethod.Patch, code,
            JsonContent.Create(new { name, sourceCollectionId = collectionId, videoIds = ids, requestId, isListed }), true);
        if (response.StatusCode == HttpStatusCode.BadRequest)
            throw new SharingException($"Use a name between 1 and 60 characters and share up to {MaxTracks} valid YouTube video IDs.");
        EnsureSuccess(response, "The collection couldn’t be saved.");
        Volatile.Write(ref _popular, null);
        return FromResponse(await ReadAsync<ShareResponse>(response));
    }

    public override async Task DeleteAsync(string code)
    {
        using var response = await CallWorkerAsync(HttpMethod.Delete, code, null, true);
        // A retry may arrive after the first deletion committed.
        if (response.StatusCode != HttpStatusCode.NotFound) EnsureSuccess(response, "The code couldn’t be deleted.");
        Volatile.Write(ref _popular, null);
    }

    public override async Task<SharedCollection?> FindAsync(string code, CancellationToken cancellationToken)
    {
        using var response = await CallWorkerAsync(HttpMethod.Get, code, null, false, cancellationToken);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        EnsureSuccess(response, "The shared collection couldn’t load.");
        return FromResponse(await ReadAsync<ShareResponse>(response, cancellationToken));
    }

    public override async Task<IReadOnlyList<PopularSharedCollection>> GetPopularAsync(CancellationToken cancellationToken,
        bool forceRefresh = false)
    {
        await _popularLock.WaitAsync(cancellationToken);
        try
        {
            if (!forceRefresh && Volatile.Read(ref _popular) is { } cached && cached.ExpiresAt > DateTimeOffset.UtcNow)
                return cached.Collections;

            _ = FlushDownloadReceiptsAsync();
            using var response = await CallWorkerPathAsync(HttpMethod.Get, "/api/shares/popular", null, false, cancellationToken);
            EnsureSuccess(response, "Popular collections couldn’t load.");
            var collections = await ReadAsync<PopularSharedCollection[]>(response, cancellationToken);
            Volatile.Write(ref _popular, new(collections, DateTimeOffset.UtcNow.AddMinutes(5)));
            return collections;
        }
        finally { _popularLock.Release(); }
    }

    public override Task RecordDownloadAsync(string code, string videoId)
    {
        lock (_receiptStorageLock)
        {
            var pending = ReadDownloadReceipts();
            pending[code.Trim().ToUpperInvariant()] = videoId;
            Preferences.Set(_receiptQueueKey, JsonSerializer.Serialize(pending));
        }
        return FlushDownloadReceiptsAsync();
    }

    private async Task FlushDownloadReceiptsAsync()
    {
        await _receiptFlushLock.WaitAsync();
        try
        {
            KeyValuePair<string, string>[] pending;
            lock (_receiptStorageLock) pending = ReadDownloadReceipts().ToArray();
            if (pending.Length == 0 || workerBase is null) return;
            const string seedKey = "sharing-download-installation";
            var seed = Preferences.Get(seedKey, "");
            if (seed.Length == 0)
            {
                seed = Guid.NewGuid().ToString("N");
                Preferences.Set(seedKey, seed);
            }
            foreach (var (code, videoId) in pending)
            {
                var receipt = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{seed}/{workerBase}/{code}")));
                using var response = await CallWorkerPathAsync(HttpMethod.Post, SharePath(code) + "/downloads",
                    JsonContent.Create(new { receipt, videoId }), false);
                if (response.StatusCode is not (HttpStatusCode.BadRequest or HttpStatusCode.NotFound))
                {
                    EnsureSuccess(response, "The download count couldn’t be updated.");
                    var count = await ReadAsync<DownloadReceiptResponse>(response);
                    Volatile.Write(ref _popular, null);
                    NotifyDownloadCountChanged(code, count.DownloadCount);
                }

                lock (_receiptStorageLock)
                {
                    var outstanding = ReadDownloadReceipts();
                    if (outstanding.GetValueOrDefault(code) == videoId)
                    {
                        outstanding.Remove(code);
                        Preferences.Set(_receiptQueueKey, JsonSerializer.Serialize(outstanding));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Collection download reporting will retry ({ex.GetType().Name}).");
        }
        finally { _receiptFlushLock.Release(); }
    }

    private Dictionary<string, string> ReadDownloadReceipts()
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(Preferences.Get(_receiptQueueKey, "{}")) ?? new(); }
        catch (JsonException) { return new(); }
    }

    private static string SharePath(string? code) => code is null ? "/api/shares"
        : "/api/shares/" + Uri.EscapeDataString(code.Trim().ToUpperInvariant());

    private Task<HttpResponseMessage> CallWorkerAsync(HttpMethod method, string? code, HttpContent? content,
        bool requiresSignIn, CancellationToken cancellationToken = default) =>
        CallWorkerPathAsync(method, SharePath(code), content, requiresSignIn, cancellationToken);

    private async Task<HttpResponseMessage> CallWorkerPathAsync(HttpMethod method, string path, HttpContent? content,
        bool requiresSignIn, CancellationToken cancellationToken = default)
    {
        if (workerBase is null)
        {
            content?.Dispose();
            throw new SharingException("Collection sharing hasn’t been configured for this build.");
        }
        using var request = new HttpRequestMessage(method, new Uri(workerBase, path)) { Content = content };
        if (requiresSignIn)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetAccessTokenAsync(cancellationToken));

        var response = await SendAsync(request, "the sharing service", cancellationToken);
        if (requiresSignIn && response.StatusCode == HttpStatusCode.Unauthorized)
        {
            response.Dispose();
            throw new SharingException("The sharing service couldn’t verify your sign-in. Try again.");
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
            response.VideoIds.Select(id => new SharedTrack(id)).ToArray(), response.DownloadCount, response.IsListed);

    private sealed record SavedSession(SharingUser User, string RefreshToken);
    private sealed record AccessSession(string Token, DateTimeOffset ExpiresAt);
    private sealed record ShareResponse(string Code, string OwnerName, string? SourceCollectionId, string Name,
        string[] VideoIds, long DownloadCount, bool IsListed);
    private sealed record DownloadReceiptResponse(long DownloadCount);
    private sealed record PopularCache(PopularSharedCollection[] Collections, DateTimeOffset ExpiresAt);
}
