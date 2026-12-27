using System.ComponentModel;
using System.Globalization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using MusicPlayer.Models;
using MusicPlayer.Services;

namespace MusicPlayer.Components.Shared;

public partial class LyricsPanel
{
    [Parameter, EditorRequired] public Song Song { get; set; } = default!;
    [Parameter] public bool Expanded { get; set; }
    [Parameter] public EventCallback<bool> ExpandedChanged { get; set; }
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _lookup, _search;
    private SavedLyrics? _saved;
    private IReadOnlyList<LyricLine> _lines = Array.Empty<LyricLine>();
    private IReadOnlyList<LyricsCandidate> _candidates = Array.Empty<LyricsCandidate>();
    private LyricsCandidate? _preview;
    private bool _expanded, _choosing, _loading, _searching, _saving, _searched, _timing, _disposed, _following = true, _scroll, _mount, _focusBack, _focusOpen, _resumeFollowing;
    private string? _songKey, _error, _searchError, _saveError;
    private string _query = "";
    private int _active = -1;
    private double _loadedDuration;
    private ElementReference _fullScreen, _viewport, _openButton, _backButton;
    private IJSObjectReference? _module;
    private DotNetObjectReference<LyricsPanel>? _reference;
    private IEnumerable<LyricLine> PreviewLines => _lines.Skip(Math.Max(0, _active)).Take(3);
    private IEnumerable<string> PlainLines => (_saved?.Record.PlainLyrics ?? "").Split('\n');
    private string DelayLabel => (_saved?.DelaySeconds ?? 0).ToString("+0.0;-0.0;0.0", CultureInfo.InvariantCulture) + "s";

    protected override void OnInitialized() => Player.PropertyChanged += PlayerChanged;
    protected override async Task OnParametersSetAsync()
    {
        if (Expanded && !_expanded) { _expanded = true; _mount = _focusBack = _scroll = true; }
        if (_songKey != LyricsCache.SongKey(Song) || (_loadedDuration <= 0 && Player.Duration > 0 && !_choosing && _saved is null))
        {
            _songKey = LyricsCache.SongKey(Song);
            await Load();
        }
    }

    private async Task Load(bool refresh = false)
    {
        _lookup?.Cancel(); _lookup?.Dispose();
        var request = _lookup = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var song = Song;
        _loadedDuration = Player.Duration;
        _loading = true; _error = null;
        try
        {
            var found = await Lyrics.FindAsync(song, _loadedDuration, request.Token, refresh);
            if (_disposed || request.IsCancellationRequested) return;
            _candidates = found.Candidates;
            Apply(found.Match);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is LyricsProviderException or IOException or UnauthorizedAccessException)
        { if (!_disposed && !request.IsCancellationRequested) _error = ex is LyricsProviderException ? ex.Message : "Lyrics could not be saved on this device. Please try again."; }
        finally { if (!_disposed && ReferenceEquals(request, _lookup)) _loading = false; }
    }

    private void Apply(SavedLyrics? lyrics)
    {
        _saved = lyrics;
        _lines = LrcParser.Parse(lyrics?.Record.SyncedLyrics);
        _active = LrcParser.ActiveIndex(_lines, Player.CurrentPosition, lyrics?.DelaySeconds ?? 0);
        _following = true; _scroll = _resumeFollowing = true;
    }

    private void PlayerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_disposed) return;
        if (e.PropertyName == nameof(Player.CurrentPosition))
        {
            _ = InvokeAsync(() =>
            {
                if (_disposed) return;
                var active = LrcParser.ActiveIndex(_lines, Player.CurrentPosition, _saved?.DelaySeconds ?? 0);
                if (active == _active) return;
                _active = active; _scroll = true;
                // A native dialog obscures the lyrics. Don't rebuild search results
                // as lines advance behind it; synchronize again when the dialog closes.
                if (!_choosing) StateHasChanged();
            });
        }
        else if (e.PropertyName == nameof(Player.IsPlaying)) _ = InvokeAsync(StateHasChanged);
    }

    private async Task Open() { _expanded = true; _mount = _focusBack = _scroll = true; _following = true; await ExpandedChanged.InvokeAsync(true); }
    private bool _closing;
    private async Task Collapse()
    {
        if (_closing || _disposed) return;
        _closing = true;
        try { await JS.InvokeVoidAsync("nhlUI.leave", _fullScreen); }
        finally { _closing = false; }
        if (_disposed) return;
        if (_module is not null) await _module.InvokeVoidAsync("disconnect", _viewport);
        _expanded = false;
        _focusOpen = true;
        await ExpandedChanged.InvokeAsync(false);
    }
    private Task HandleKey(KeyboardEventArgs e) => e.Key == "Escape" && !_choosing ? Collapse() : Task.CompletedTask;
    private void Follow() { _following = true; _scroll = _resumeFollowing = true; }
    [JSInvokable] public Task PauseFollowing()
    {
        if (_disposed || !_following) return Task.CompletedTask;
        _following = false;
        return InvokeAsync(StateHasChanged);
    }
    private void SeekLine(int index)
    {
        Player.Seek(_lines[index].Seconds + (_saved?.DelaySeconds ?? 0));
        Follow();
    }
    private async Task Retry() => await Load(refresh: true);
    private void Choose()
    {
        _lookup?.Cancel(); _loading = false;
        _choosing = true; _preview = null; _searchError = null; _searched = _candidates.Count > 0;
        var identity = LyricsMatching.Identify(Song.Title, Song.Author).FirstOrDefault();
        _query = identity is null ? Song.Title : identity.Title;
    }
    private void CloseChooser() { _search?.Cancel(); _choosing = false; _searching = false; }
    private async Task Search()
    {
        if (_saving || string.IsNullOrWhiteSpace(_query)) return;
        _search?.Cancel(); _search?.Dispose();
        var request = _search = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _searching = true; _searched = true; _preview = null; _searchError = null; _candidates = Array.Empty<LyricsCandidate>();
        try
        {
            var results = await Lyrics.SearchAsync(Song, Player.Duration, _query, request.Token);
            if (!_disposed && !request.IsCancellationRequested) _candidates = results;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is LyricsProviderException or IOException)
        { if (!_disposed && !request.IsCancellationRequested) _searchError = ex.Message; }
        finally { if (!_disposed && ReferenceEquals(request, _search)) _searching = false; }
    }
    private async Task SaveSelection()
    {
        if (_preview is null || _saving) return;
        _lookup?.Cancel();
        _saving = true; _searchError = null;
        var saved = new SavedLyrics { Record = _preview.Record, UserSelected = true };
        try
        {
            await Lyrics.SaveAsync(Song, saved, _lifetime.Token);
            if (_disposed) return;
            Apply(saved); _saveError = null; _error = null; _choosing = false;
            if (!_expanded) await Open();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _searchError = "Couldn’t save your lyrics choice. Please try again."; }
        finally { _saving = false; }
    }
    private async Task Adjust(double change)
    {
        if (_saved is null || _saving) return;
        var updated = new SavedLyrics { Record = _saved.Record, UserSelected = _saved.UserSelected, DelaySeconds = Math.Clamp(_saved.DelaySeconds + change, -300, 300) };
        _saving = true; _saveError = null;
        try
        {
            await Lyrics.SaveAsync(Song, updated, _lifetime.Token);
            if (!_disposed) Apply(updated);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _saveError = "Couldn’t save the timing adjustment. Please try again."; }
        finally { _saving = false; }
    }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusOpen && !_disposed) { _focusOpen = false; await _openButton.FocusAsync(preventScroll: true); }
        if (!_expanded || _disposed) return;
        try
        {
            if (_focusBack) { _focusBack = false; await _backButton.FocusAsync(preventScroll: true); }
            if (_mount)
            {
                _mount = false;
                _module ??= await JS.InvokeAsync<IJSObjectReference>("import", $"./lyrics.js?v={typeof(LyricsPanel).Assembly.ManifestModule.ModuleVersionId:N}");
                if (_disposed) { await _module.DisposeAsync(); _module = null; return; }
                if (!_expanded) return;
                _reference ??= DotNetObjectReference.Create(this);
                await _module.InvokeVoidAsync("connect", _viewport, _reference);
            }
            if (_scroll && _module is not null)
            {
                _scroll = false;
                await _module.InvokeVoidAsync(_resumeFollowing ? "resume" : "update", _viewport, _active);
                _resumeFollowing = false;
            }
        }
        catch (JSDisconnectedException) { }
    }

    private static IEnumerable<string> CandidatePreview(LyricsRecord record) => record.Instrumental ? new[] { "Instrumental recording" }
        : !string.IsNullOrWhiteSpace(record.PlainLyrics) ? record.PlainLyrics.Split('\n').Take(6) : LrcParser.Parse(record.SyncedLyrics).Take(6).Select(l => l.Text);
    private static string Time(double seconds) => !double.IsFinite(seconds) || seconds <= 0 ? "Unknown length" : $"{(int)(seconds / 60)}:{(int)(seconds % 60):D2}";
    private string Difference(double seconds) => !double.IsFinite(seconds) || seconds <= 0 ? "" : Math.Abs(seconds - Player.Duration) <= 2 ? "Length matches" : $"{Math.Abs(seconds - Player.Duration):0}s {(seconds > Player.Duration ? "longer" : "shorter")}";
    public async ValueTask DisposeAsync()
    {
        _disposed = true; Player.PropertyChanged -= PlayerChanged;
        _lifetime.Cancel(); _lookup?.Cancel(); _search?.Cancel();
        if (_module is not null)
        {
            try { await _module.InvokeVoidAsync("disconnect", _viewport); await _module.DisposeAsync(); }
            catch (JSDisconnectedException) { }
        }
        _reference?.Dispose(); _lookup?.Dispose(); _search?.Dispose(); _lifetime.Dispose();
    }
}
