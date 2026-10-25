using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace MusicPlayer.Components.Shared;

// Lyrics is optional. An unexpected provider/interop error must not tear down playback.
public sealed class LyricsBoundary : ErrorBoundary
{
    [Parameter] public EventCallback OnFailure { get; set; }
    protected override async Task OnErrorAsync(Exception exception)
    {
        await base.OnErrorAsync(exception);
        await OnFailure.InvokeAsync();
    }
}
