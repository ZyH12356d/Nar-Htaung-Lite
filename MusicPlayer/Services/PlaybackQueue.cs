using MusicPlayer.Models;
using System.Runtime.InteropServices;

namespace MusicPlayer.Services;

// Bound recorded listening by both real time and decoder progress. A stalled decoder
// cannot credit buffering time. Seek and resume establish a fresh pair of baselines.
internal sealed class ListeningTime(TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private long _timestamp;
    private double _startPosition, _priorSeconds, _segmentSeconds;

    public void Reset()
    {
        _priorSeconds = _segmentSeconds = 0;
        Anchor(0);
    }

    public void Anchor(double position)
    {
        _priorSeconds += _segmentSeconds;
        _segmentSeconds = 0;
        _startPosition = position;
        _timestamp = _clock.GetTimestamp();
    }

    public bool Sample(double position)
    {
        if (!double.IsFinite(position)) return false;
        // Native clocks can advance in coarse steps. Measure the entire uninterrupted
        // segment so several identical readings followed by one step still count.
        _segmentSeconds = Math.Max(_segmentSeconds, Math.Clamp(position - _startPosition, 0,
            _clock.GetElapsedTime(_timestamp).TotalSeconds));
        return _priorSeconds + _segmentSeconds >= 10;
    }
}

public enum RepeatMode { Off, All, One }

internal sealed record SavedEntry(Guid Id, string SongId, bool Manual, bool Positioned);
internal sealed record PlaybackSession(string? Source, LibraryOrder? Order, string? Filter, bool Shuffle, RepeatMode Repeat,
    bool SuppressRepeat, SavedEntry? Current, SavedEntry[] History, SavedEntry[] Remaining, SavedEntry[] NextPass);
[System.Text.Json.Serialization.JsonSerializable(typeof(PlaybackSession))]
internal partial class PlaybackSessionJson : System.Text.Json.Serialization.JsonSerializerContext { }

public sealed record PlaybackEntry(Guid Id, Song Song, bool Manual = false, bool Positioned = false)
{
    internal PlaybackEntry(Song song) : this(Guid.NewGuid(), song) { }
}

// One concrete order for both the queue sheet and every transport control.
internal sealed class PlaybackQueue
{
    private readonly List<PlaybackEntry> _history = new();
    private readonly List<PlaybackEntry> _remaining = new();
    private readonly List<PlaybackEntry> _nextPass = new();
    private bool _suppressRepeat;
    private IReadOnlyList<Song> _source = Array.Empty<Song>();
    public PlaybackEntry? Current { get; private set; }
    public IReadOnlyList<PlaybackEntry> Upcoming => _remaining.Count > 0 ? _remaining : _nextPass;
    public bool Shuffle { get; private set; }
    public RepeatMode Repeat { get; private set; }

    public void Start(IReadOnlyList<Song> source, Song? current, bool shuffle)
    {
        _source = source;
        Current = current is null ? null : new(current);
        Shuffle = shuffle;
        _suppressRepeat = false;
        _history.Clear();
        _remaining.Clear();
        var remaining = current is null ? source : shuffle
            ? source.Where(s => s.Id != current.Id)
            : source.SkipWhile(s => s.Id != current.Id).Skip(1);
        _remaining.AddRange(remaining.Select(s => new PlaybackEntry(s)));
        if (shuffle) Random.Shared.Shuffle(CollectionsMarshal.AsSpan(_remaining));
        PrepareNextPass();
    }

    public void ToggleShuffle()
    {
        Shuffle = !Shuffle;
        var automatic = _remaining.Where(e => !e.Positioned).ToArray();
        if (Shuffle) Random.Shared.Shuffle(automatic);
        else
        {
            var order = _source.Select((song, index) => (song.Id, index)).ToDictionary(x => x.Id, x => x.index);
            Array.Sort(automatic, (a, b) => order[a.Song.Id].CompareTo(order[b.Song.Id]));
        }
        var index = 0;
        for (var i = 0; i < _remaining.Count; i++)
            if (!_remaining[i].Positioned) _remaining[i] = automatic[index++];
        PrepareNextPass();
    }

    public void CycleRepeat()
    {
        _suppressRepeat = false;
        Repeat = Repeat switch { RepeatMode.Off => RepeatMode.All, RepeatMode.All => RepeatMode.One, _ => RepeatMode.Off };
        PrepareNextPass();
    }

    private void PrepareNextPass()
    {
        _nextPass.Clear();
        if (_suppressRepeat || Repeat != RepeatMode.All || _remaining.Count > 0 || _source.Count == 0) return;
        var order = _source.ToArray();
        if (Shuffle && order.Length > 1)
        {
            Random.Shared.Shuffle(order);
            if (order[0].Id == Current?.Song.Id)
            {
                var index = Random.Shared.Next(1, order.Length);
                (order[0], order[index]) = (order[index], order[0]);
            }
        }
        _nextPass.AddRange(order.Select(s => new PlaybackEntry(s)));
    }

    public Song? Advance(PlaybackEntry? selected = null)
    {
        if (Upcoming.Count == 0) return null;
        var entries = _remaining.Count > 0 ? _remaining : _nextPass;
        var index = selected is null ? 0 : entries.FindIndex(entry => entry.Id == selected.Id);
        if (index < 0) return null;
        if (_remaining.Count == 0) _remaining.AddRange(_nextPass);
        if (Current is not null) _history.Add(Current);
        Current = _remaining[index];
        _remaining.RemoveAt(index);
        PrepareNextPass();
        return Current.Song;
    }

    public Song? Previous()
    {
        if (_history.Count == 0) return Current?.Song ?? Advance();
        if (Current is not null) _remaining.Insert(0, Current);
        Current = _history[^1];
        _history.RemoveAt(_history.Count - 1);
        PrepareNextPass();
        return Current.Song;
    }

    private void MaterializeUpcoming()
    {
        if (_nextPass.Count == 0) return;
        _remaining.AddRange(_nextPass);
        _nextPass.Clear();
    }

    public void Enqueue(Song song, bool next)
    {
        var entry = new PlaybackEntry(Guid.NewGuid(), song, Manual: true, Positioned: true);
        if (Current is null)
        {
            Current = entry;
            _remaining.Clear();
            _nextPass.Clear();
            return;
        }
        MaterializeUpcoming();
        // Play next takes the first slot. Add to queue follows the manual entries at the front.
        var index = 0;
        if (!next)
            while (index < _remaining.Count && _remaining[index].Manual) index++;
        _remaining.Insert(index, entry);
    }

    public void Move(Guid id, Guid target)
    {
        MaterializeUpcoming();
        var from = _remaining.FindIndex(e => e.Id == id);
        var to = _remaining.FindIndex(e => e.Id == target);
        if (from < 0 || to < 0 || from == to) return;
        var entry = _remaining[from] with { Positioned = true };
        _remaining.RemoveAt(from);
        _remaining.Insert(to, entry);
    }

    public void Remove(Guid id)
    {
        MaterializeUpcoming();
        _remaining.RemoveAll(e => e.Id == id);
        if (_remaining.Count == 0) _suppressRepeat = true;
    }

    public void ClearUpcoming()
    {
        _suppressRepeat = true;
        _remaining.Clear();
        _nextPass.Clear();
    }

    public PlaybackSession Snapshot(string? source, LibraryOrder? order, string? filter)
    {
        static SavedEntry Save(PlaybackEntry e) => new(e.Id, e.Song.Id, e.Manual, e.Positioned);
        return new(source, order, filter, Shuffle, Repeat, _suppressRepeat, Current is null ? null : Save(Current),
            _history.Select(Save).ToArray(), _remaining.Select(Save).ToArray(), _nextPass.Select(Save).ToArray());
    }

    public void Restore(PlaybackSession session, IReadOnlyList<Song> source, IEnumerable<Song> library)
    {
        _source = source;
        var all = library.ToDictionary(s => s.Id);
        var members = source.Select(s => s.Id).ToHashSet();
        var seen = new HashSet<Guid>();
        PlaybackEntry? Read(SavedEntry? e) =>
            e is not null && e.Id != Guid.Empty && e.SongId is not null && all.TryGetValue(e.SongId, out var song)
            && (e.Manual || members.Contains(song.Id)) && seen.Add(e.Id)
                ? new(e.Id, song, e.Manual, e.Manual || e.Positioned) : null;
        Current = Read(session.Current);
        void Load(List<PlaybackEntry> list, SavedEntry[]? values)
        {
            list.Clear();
            if (values is not null) list.AddRange(values.Select(Read).OfType<PlaybackEntry>());
        }
        Load(_history, session.History);
        Load(_remaining, session.Remaining);
        Load(_nextPass, session.NextPass);
        Shuffle = session.Shuffle;
        Repeat = Enum.IsDefined(session.Repeat) ? session.Repeat : RepeatMode.Off;
        _suppressRepeat = session.SuppressRepeat;
        if (_nextPass.Count == 0) PrepareNextPass();
        if (Current is null && session.Current is not null) Advance();
    }

    public void Reconcile(IReadOnlyList<Song> source, IEnumerable<Song>? library = null)
    {
        var all = (library ?? source).ToDictionary(s => s.Id);
        var members = source.ToDictionary(s => s.Id);
        var oldIds = _source.Select(s => s.Id).ToHashSet();
        _source = source;
        Dictionary<string, Song> Catalog(PlaybackEntry entry) => entry.Manual ? all : members;
        // Keep occurrence IDs and the order the listener already saw.
        void Refresh(List<PlaybackEntry> entries)
        {
            entries.RemoveAll(entry => !Catalog(entry).ContainsKey(entry.Song.Id));
            for (var i = 0; i < entries.Count; i++)
                entries[i] = entries[i] with { Song = Catalog(entries[i])[entries[i].Song.Id] };
        }
        Refresh(_history);
        Refresh(_remaining);
        Refresh(_nextPass);
        if (Current is not null)
            Current = Catalog(Current).TryGetValue(Current.Song.Id, out var song) ? Current with { Song = song } : null;
        if (!_suppressRepeat) _remaining.AddRange(source.Where(s => !oldIds.Contains(s.Id)).Select(s => new PlaybackEntry(s)));
        if (_remaining.Count > 0 || _nextPass.Count == 0) PrepareNextPass();
    }
}
