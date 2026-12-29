using System.Windows.Threading;

namespace DeskFlow.Services;

internal sealed class DesktopWatcher : IDisposable
{
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly DispatcherTimer debounce = new();
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly Action<string> warn;
    private bool restart, disposed;
    private long firstSignal;
    private readonly Func<IEnumerable<string>> roots;

    internal DesktopWatcher(Func<Task> scan, Action<string> warning, Func<IEnumerable<string>>? directories = null)
    {
        warn = warning;
        roots = directories ?? DesktopScanner.Directories;
        debounce.Tick += async (_, _) =>
        {
            debounce.Stop();
            firstSignal = 0;
            if (restart) Start();
            await scan();
        };
        Start();
    }

    private void Start()
    {
        Clear();
        restart = false;
        try
        {
            foreach (var dir in roots().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var watcher = new FileSystemWatcher(dir)
                {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                    InternalBufferSize = 32768
                };
                watchers.Add(watcher);
                watcher.Changed += Changed;
                watcher.Created += Changed;
                watcher.Deleted += Changed;
                watcher.Renamed += Changed;
                watcher.Error += (_, _) => Schedule(true);
                watcher.EnableRaisingEvents = true;
            }
        }
        catch (Exception e)
        {
            warn("桌面监听稍后重试：" + e.Message);
            Schedule(true, 30000);
        }
    }

    private void Changed(object sender, FileSystemEventArgs e) => Schedule(false);
    private void Schedule(bool repair, int ms = 550) => dispatcher.InvokeAsync(() =>
    {
        if (disposed) return;
        restart |= repair;
        debounce.Stop();
        var now = Environment.TickCount64;
        if (firstSignal == 0) firstSignal = now;
        // Don't postpone forever when a download keeps updating the folder.
        if (ms < 30000) ms = (int)Math.Clamp(2500 - (now - firstSignal), 1, ms);
        debounce.Interval = TimeSpan.FromMilliseconds(ms);
        debounce.Start();
    });

    private void Clear()
    {
        foreach (var watcher in watchers) watcher.Dispose();
        watchers.Clear();
    }

    public void Dispose()
    {
        disposed = true;
        debounce.Stop();
        Clear();
    }
}
