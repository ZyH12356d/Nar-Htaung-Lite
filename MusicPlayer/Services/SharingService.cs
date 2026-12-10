using MusicPlayer.Models;

namespace MusicPlayer.Services;

public abstract class SharingService
{
    public const int MaxTracks = 500;
    public abstract SharingUser? User { get; }
    public virtual bool IsPreview => false;
    public event Action? Changed;

    protected void NotifyChanged() => Changed?.Invoke();

    public abstract Task SignInAsync(string email, string password, string? displayName);
    public virtual Task RestoreAsync() => Task.CompletedTask;
    public abstract Task SignOutAsync();
    public virtual void CommitPasswordAutofill() { }
    public abstract Task<IReadOnlyList<SharedCollection>> ListAsync(CancellationToken cancellationToken);
    public abstract Task<SharedCollection> SaveAsync(string? code, string collectionId, string name,
        IReadOnlyList<SharedTrack> tracks, string requestId);
    public abstract Task DeleteAsync(string code);
    public abstract Task<SharedCollection?> FindAsync(string code, CancellationToken cancellationToken);

    public static bool LooksLikeCode(string query)
    {
        var code = query.Trim();
        return code.StartsWith("NHL-", StringComparison.OrdinalIgnoreCase) && !code.Any(char.IsWhiteSpace);
    }

    public static IReadOnlyList<SharedTrack> ShareableTracks(IEnumerable<Song> songs) => songs
        .Where(s => !s.IsLocal && !string.IsNullOrWhiteSpace(s.VideoId))
        .DistinctBy(s => s.VideoId)
        .Select(s => new SharedTrack(s.VideoId, s.Title, s.Author)).ToArray();
}

public sealed record SharingUser(string Id, string Name);
public sealed record SharedTrack(string VideoId, string? Title = null, string? Author = null);
public sealed record SharedCollection(string Code, string OwnerName, string SourceCollectionId, string Name,
    IReadOnlyList<SharedTrack> Tracks);
public sealed class SharingException(string message) : Exception(message);
