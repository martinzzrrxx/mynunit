using Velopack;
using Velopack.Sources;

namespace MyNUnit.Desktop;

internal sealed class AppUpdates(UpdateManager manager)
{
    private readonly CancellationTokenSource lifetime = new();
    private UpdateInfo? offer;
    private VelopackAsset? pending;
    private bool busy;

    public event Action? Changed;
    public bool Available => offer != null;
    public bool Ready => pending != null;
    public string Label { get; private set; } = "Check for updates";
    public string Hint { get; private set; } = "";

    public static AppUpdates? ForInstallation()
    {
        if (!OperatingSystem.IsWindows())
            return null;
        var source = new GithubSource("https://github.com/martinzzrrxx/mynunit", null, false);
        var manager = new UpdateManager(source);
        return manager.IsInstalled && !manager.IsPortable ? new AppUpdates(manager) : null;
    }

    public bool CanAct(bool testing) => !busy && !lifetime.IsCancellationRequested && !(Ready && testing);
    public void Cancel() => lifetime.Cancel();

    private void Show(string label, string hint)
    {
        Label = label;
        Hint = hint;
        if (!lifetime.IsCancellationRequested)
            Changed?.Invoke();
    }

    public async Task CheckAsync(bool automatic)
    {
        if (busy || Ready || lifetime.IsCancellationRequested)
            return;
        busy = true;
        Show("Checking…", "Checking GitHub Releases");
        try
        {
            pending = manager.UpdatePendingRestart;
            if (!Ready)
                offer = await manager.CheckForUpdatesAsync().WaitAsync(lifetime.Token);
            busy = false;
            if (Ready)
                ShowReady();
            else if (offer != null)
                Show($"Update to v{offer.TargetFullRelease.Version}", "Download update");
            else
                Show(automatic ? "Check for updates" : "Up to date", $"v{manager.CurrentVersion} · Click to check for updates");
        }
        catch (Exception ex)
        {
            busy = false;
            Show(automatic ? "Check for updates" : "Retry check", ex.Message);
        }
    }

    public async Task DownloadAsync()
    {
        if (busy || Ready || offer == null || lifetime.IsCancellationRequested)
            return;
        busy = true;
        Show("Downloading 0%", "Downloading update");
        try
        {
            IProgress<int> progress = new Progress<int>(percent =>
            {
                if (busy)
                    Show($"Downloading {percent}%", "Downloading update");
            });
            await manager.DownloadUpdatesAsync(offer, progress.Report, lifetime.Token);
            pending = offer.TargetFullRelease;
            busy = false;
            ShowReady();
        }
        catch (Exception ex)
        {
            busy = false;
            Show("Retry download", ex.Message);
        }
    }

    private void ShowReady() => Show("Restart & update", $"Install v{pending!.Version} after tests finish");

    public bool ScheduleRestart(bool testing)
    {
        if (!CanAct(testing) || pending == null)
            return false;
        try
        {
            // Let normal window shutdown save layout and test selections before replacing files.
            manager.WaitExitThenApplyUpdates(pending, silent: false, restart: true);
            return true;
        }
        catch (Exception ex)
        {
            Show("Retry restart", ex.Message);
            return false;
        }
    }
}
