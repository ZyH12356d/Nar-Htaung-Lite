namespace MusicPlayer.Models;

public sealed record LocalAudioTrack(string Source, string FolderKey, string FolderName,
    string FolderPath, string Title, string Author, long AddedAtUtcTicks);

public sealed record LocalMusicSyncResult(int Tracks, int Folders);
