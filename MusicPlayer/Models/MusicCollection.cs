namespace MusicPlayer.Models;

public class MusicCollection
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string FolderKey { get; set; } = string.Empty;
    public string FolderPath { get; set; } = string.Empty;
    public bool IsDeviceFolder => !string.IsNullOrEmpty(FolderKey);
    public List<string> SongPaths { get; set; } = new();
}
