using System.Security.Cryptography;

namespace MusicPlayer.Services;

// UI-only state. No authentication, network calls, credentials, or persistence.
public sealed class SharingPrototypeService : SharingService
{
    private const string CodePrefix = "NHL-";
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const string SampleCode = CodePrefix + "SAMPLE";

    private readonly List<(string OwnerId, SharedCollection Share)> _collections = new();
    private readonly Dictionary<string, SharingUser> _users = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _issuedCodes = new(StringComparer.OrdinalIgnoreCase) { SampleCode };
    private readonly HashSet<string> _downloadedCodes = new(StringComparer.OrdinalIgnoreCase);
    private SharingUser? _user;
    public override SharingUser? User => _user;
    public override bool IsPreview => true;
    public override Task<IReadOnlyList<SharedCollection>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<SharedCollection>>(
            _collections.Where(c => c.OwnerId == User?.Id).Select(c => c.Share).ToArray());

    public override Task SignInAsync(string email, string password, string? displayName)
    {
        email = email.Trim();
        if (!_users.TryGetValue(email, out var user))
        {
            user = new(Guid.NewGuid().ToString("N"),
                string.IsNullOrWhiteSpace(displayName) ? email.Split('@')[0] : displayName.Trim());
            _users.Add(email, user);
        }
        _user = user;
        NotifyChanged();
        return Task.CompletedTask;
    }

    public override Task SignOutAsync()
    {
        _user = null;
        NotifyChanged();
        return Task.CompletedTask;
    }

    public override Task<SharedCollection> SaveAsync(string? code, string collectionId, string name,
        IReadOnlyList<SharedTrack> tracks, string requestId, bool isListed = false)
    {
        var user = User ?? throw new SharingException("Sign in to share a collection.");
        name = name.Trim();
        if (name.Length is < 1 or > 60) throw new ArgumentException("Use a name between 1 and 60 characters.");
        if (tracks.Count == 0) throw new ArgumentException("This collection has no downloaded songs with video IDs.");
        var previous = _collections.FirstOrDefault(c => c.Share.Code == code && c.OwnerId == user.Id).Share;
        var shared = new SharedCollection(code ?? NewCode(), user.Name, collectionId, name, tracks,
            previous?.DownloadCount ?? 0, isListed);
        if (code is not null) _collections.RemoveAll(c => c.Share.Code == code && c.OwnerId == user.Id);
        _collections.Insert(0, (user.Id, shared));
        return Task.FromResult(shared);
    }

    private string NewCode()
    {
        string code;
        do { code = CodePrefix + RandomNumberGenerator.GetString(CodeAlphabet, 6); }
        while (!_issuedCodes.Add(code));
        return code;
    }

    public override Task DeleteAsync(string code)
    {
        _collections.RemoveAll(c => c.Share.Code == code && c.OwnerId == User?.Id);
        return Task.CompletedTask;
    }

    public override Task<SharedCollection?> FindAsync(string code, CancellationToken cancellationToken)
    {
        code = code.Trim();
        return Task.FromResult(_collections.Select(c => c.Share).Concat(Samples)
            .FirstOrDefault(c => c.Code.Equals(code, StringComparison.OrdinalIgnoreCase)));
    }

    public override Task<IReadOnlyList<PopularSharedCollection>> GetPopularAsync(CancellationToken cancellationToken,
        bool forceRefresh = false) =>
        Task.FromResult<IReadOnlyList<PopularSharedCollection>>(_collections.Select(c => c.Share).Concat(Samples)
            .Where(share => share.IsListed && share.DownloadCount > 0).OrderByDescending(share => share.DownloadCount)
            .Take(5).Select(share => new PopularSharedCollection(share.Code, share.Name, share.OwnerName, share.DownloadCount, null))
            .ToArray());

    public override Task RecordDownloadAsync(string code, string videoId)
    {
        var index = _collections.FindIndex(c => c.Share.Code == code && c.Share.Tracks.Any(track => track.VideoId == videoId));
        if (index >= 0 && _downloadedCodes.Add(code))
        {
            var (ownerId, share) = _collections[index];
            share = share with { DownloadCount = share.DownloadCount + 1 };
            _collections[index] = (ownerId, share);
            NotifyDownloadCountChanged(code, share.DownloadCount);
        }
        return Task.CompletedTask;
    }

    private static SharedCollection Example { get; } = new(SampleCode, "NHL listener",
        "", "A little after midnight", new SharedTrack[]
        {
            new("sample-video-1", "Midnight on the way home", "The Quiet Hours"),
            new("sample-video-2", "Rain over Yangon", "Sunday Collective"),
            new("sample-video-3", "Still, the morning comes", "The Quiet Hours")
        }, DownloadCount: 28, IsListed: true);

    private static IReadOnlyList<SharedCollection> Samples { get; } =
    [
        Example,
        Example with { Code = "NHL-SAMPLE-SUNDAY", Name = "Sunday mornings", DownloadCount = 19 },
        Example with { Code = "NHL-SAMPLE-YANGON", Name = "Rain over Yangon", DownloadCount = 14 },
        Example with { Code = "NHL-SAMPLE-TRAVEL", Name = "On the move", DownloadCount = 9 },
        Example with { Code = "NHL-SAMPLE-WINDDOWN", Name = "Quiet hours", DownloadCount = 5 }
    ];
}
