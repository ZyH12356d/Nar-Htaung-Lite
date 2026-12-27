namespace MusicPlayer.Models;

public sealed record LocalAudioTrack(string Source, string FolderKey, string FolderName,
    string FolderPath, string Title, string Author, long AddedAtUtcTicks, long DurationMs = 0);

public sealed record LocalMusicSyncResult(int Tracks, int Folders);
