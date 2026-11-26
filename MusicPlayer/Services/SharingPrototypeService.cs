using System.Security.Cryptography;
using MusicPlayer.Models;

namespace MusicPlayer.Services;

// UI-only state. No authentication, network calls, credentials, or persistence.
public sealed class SharingPrototypeService
{
    private const string CodePrefix = "NHL-";
    private const string CodeAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const string SampleCode = CodePrefix + "SAMPLE";

    private readonly List<PrototypeSharedCollection> _collections = new();
    private readonly Dictionary<string, PrototypeSharingUser> _users = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _issuedCodes = new(StringComparer.OrdinalIgnoreCase) { SampleCode };
    public PrototypeSharingUser? User { get; private set; }
    public event Action? Changed;
    public IReadOnlyList<PrototypeSharedCollection> MyCollections =>
        _collections.Where(c => c.OwnerId == User?.Id).ToArray();

    public void SignIn(string email, string? displayName = null)
    {
        email = email.Trim();
        if (!_users.TryGetValue(email, out var user))
        {
            user = new(Guid.NewGuid().ToString("N"),
                string.IsNullOrWhiteSpace(displayName) ? email.Split('@')[0] : displayName.Trim());
            _users.Add(email, user);
        }
        User = user;
        Changed?.Invoke();
    }

    public void SignOut() { User = null; Changed?.Invoke(); }

    public static IReadOnlyList<PrototypeSharedTrack> ShareableTracks(IEnumerable<Song> songs) => songs
        .Where(s => !s.IsLocal && !string.IsNullOrWhiteSpace(s.VideoId))
        .DistinctBy(s => s.VideoId)
        .Select(s => new PrototypeSharedTrack(s.VideoId, s.Title, s.Author)).ToArray();

    public PrototypeSharedCollection Save(string? code, string collectionId, string name, IReadOnlyList<PrototypeSharedTrack> tracks)
    {
        var user = User ?? throw new InvalidOperationException("Sign in to share a collection.");
        name = name.Trim();
        if (name.Length is < 1 or > 60) throw new ArgumentException("Use a name between 1 and 60 characters.");
        if (tracks.Count == 0) throw new ArgumentException("This collection has no downloaded songs with video IDs.");
        var existing = code is null ? null : _collections.Single(c => c.Code == code && c.OwnerId == user.Id);
        var shared = new PrototypeSharedCollection(existing?.Code ?? NewCode(),
            user.Id, user.Name, collectionId, name, tracks);
        if (existing is not null) _collections.Remove(existing);
        _collections.Insert(0, shared);
        Changed?.Invoke();
        return shared;
    }

    private string NewCode()
    {
        string code;
        do { code = CodePrefix + RandomNumberGenerator.GetString(CodeAlphabet, 6); }
        while (!_issuedCodes.Add(code));
        return code;
    }

    public void Delete(string code)
    {
        _collections.RemoveAll(c => c.Code == code && c.OwnerId == User?.Id);
        Changed?.Invoke();
    }

    public static bool LooksLikeCode(string query)
    {
        var code = query.Trim();
        return code.StartsWith(CodePrefix, StringComparison.OrdinalIgnoreCase) && !code.Any(char.IsWhiteSpace);
    }

    public PrototypeSharedCollection? Find(string code)
    {
        code = code.Trim();
        return code.Equals(SampleCode, StringComparison.OrdinalIgnoreCase)
            ? Example
            : _collections.FirstOrDefault(c => c.Code.Equals(code, StringComparison.OrdinalIgnoreCase));
    }

    private static PrototypeSharedCollection Example { get; } = new(SampleCode, "sample-creator", "NHL listener",
        "", "A little after midnight", new PrototypeSharedTrack[]
        {
            new("sample-video-1", "Midnight on the way home", "The Quiet Hours"),
            new("sample-video-2", "Rain over Yangon", "Sunday Collective"),
            new("sample-video-3", "Still, the morning comes", "The Quiet Hours")
        });
}

public sealed record PrototypeSharingUser(string Id, string Name);
public sealed record PrototypeSharedTrack(string VideoId, string Title, string Author);
public sealed record PrototypeSharedCollection(string Code, string OwnerId, string OwnerName,
    string SourceCollectionId, string Name, IReadOnlyList<PrototypeSharedTrack> Tracks);
