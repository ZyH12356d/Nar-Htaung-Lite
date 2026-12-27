using MusicPlayer.Models;

namespace MusicPlayer.Services;

public sealed partial class LibraryDatabase
{
    public Task SyncLocalAudioAsync(IReadOnlyList<LocalAudioTrack> tracks, CancellationToken cancellationToken) => Task.Run(() =>
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        Execute(db, transaction, "CREATE TEMP TABLE LocalScanPaths(Path TEXT PRIMARY KEY)");
        // Rebuild only automatic folder membership. Songs manually added to these groups,
        // including app downloads, stay where the user put them.
        Execute(db, transaction, "DELETE FROM CollectionSongs WHERE IsAutomatic=1");
        var folders = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var track in tracks.DistinctBy(t => t.Source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(track.Source) || string.IsNullOrWhiteSpace(track.FolderKey) ||
                string.IsNullOrWhiteSpace(track.FolderName)) throw new InvalidDataException("A device audio entry has no source or folder.");
            if (!folders.TryGetValue(track.FolderKey, out var collectionId))
            {
                collectionId = Scalar(db, transaction, "SELECT Id FROM Collections WHERE FolderKey=$folder", ("$folder", track.FolderKey)) as string
                    ?? Guid.NewGuid().ToString("N");
                Execute(db, transaction, """
                    INSERT INTO Collections(Id,Name,NameKey,CreatedAtUtcTicks,FolderKey,FolderPath)
                    VALUES($id,$name,$key,$date,$folder,$path)
                    ON CONFLICT(Id) DO UPDATE SET Name=excluded.Name,FolderPath=excluded.FolderPath
                    """, ("$id", collectionId), ("$name", track.FolderName), ("$key", "local-folder:" + track.FolderKey),
                    ("$date", DateTime.UtcNow.Ticks), ("$folder", track.FolderKey), ("$path", track.FolderPath));
                folders.Add(track.FolderKey, collectionId);
            }
            // Preserve stable identities, artwork and manual memberships on repeated scans.
            Execute(db, transaction, """
                INSERT INTO Songs(Id,Title,Author,FilePath,VideoId,AddedAtUtcTicks,ThumbnailUrl,ThumbnailPath,ThumbnailRevision,IsLocal,LocalFolderKey,DurationMs)
                VALUES($id,$title,$author,$source,'',$date,'','',0,1,$folder,$ms)
                ON CONFLICT(FilePath) DO UPDATE SET Title=excluded.Title,Author=excluded.Author,LocalFolderKey=excluded.LocalFolderKey,
                    DurationMs=CASE WHEN excluded.DurationMs>0 THEN excluded.DurationMs ELSE Songs.DurationMs END
                WHERE Songs.IsLocal=1
                """, ("$id", Guid.NewGuid().ToString("N")), ("$title", track.Title), ("$author", track.Author),
                ("$source", track.Source), ("$ms", track.DurationMs), ("$date", track.AddedAtUtcTicks > 0 ? track.AddedAtUtcTicks : DateTime.UtcNow.Ticks), ("$folder", track.FolderKey));
            Execute(db, transaction, "INSERT INTO LocalScanPaths(Path) VALUES($source)", ("$source", track.Source));
            Execute(db, transaction, """
                INSERT OR IGNORE INTO CollectionSongs(CollectionId,SongId,IsAutomatic)
                SELECT $collection,Id,1 FROM Songs WHERE FilePath=$source AND IsLocal=1
                """, ("$collection", collectionId), ("$source", track.Source));
        }
        cancellationToken.ThrowIfCancellationRequested();
        // This removes catalog references only. No shared-storage file operations happen here.
        Execute(db, transaction, "DELETE FROM Songs WHERE IsLocal=1 AND FilePath NOT IN (SELECT Path FROM LocalScanPaths)");
        Execute(db, transaction, "DELETE FROM Collections WHERE FolderKey<>'' AND NOT EXISTS (SELECT 1 FROM CollectionSongs WHERE CollectionId=Collections.Id)");
        transaction.Commit();
    }, cancellationToken);
}
