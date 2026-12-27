namespace MusicPlayer.Services;

public class NavigationService
{
    public string CurrentPage { get; set; } = "/";
    public bool IsPlayerExpanded { get; set; }
    public event Func<Task<bool>>? DismissLayerRequested;
    public event Action? CollapsePlayerRequested;
    public event Action? NavigateToHomeRequested;
    public event Action<Action>? MinimizePromptRequested;
    private bool _handlingBack;

    public async Task HandleBackAsync(Action minimize)
    {
        if (_handlingBack) return;
        _handlingBack = true;
        try
        {
            if (DismissLayerRequested is not null && await DismissLayerRequested()) return;
            if (IsPlayerExpanded) CollapsePlayerRequested?.Invoke();
            else if (CurrentPage.Split('?', '#')[0] is "" or "/" or "index.html")
                MinimizePromptRequested?.Invoke(minimize);
            else NavigateToHomeRequested?.Invoke();
        }
        finally { _handlingBack = false; }
    }
}
