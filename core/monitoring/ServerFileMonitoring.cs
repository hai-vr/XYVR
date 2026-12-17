namespace XYVR.Core;

public sealed record ServerFileSource(string path, string[]? thumbnailHosts);

/// Watches the files of the server viewer connections, and reports each server with players in it as a live session.
public class ServerFileMonitoring : ILiveMonitoring
{
    public const string QualifiedAppName = "external";

    // A file is read once it has been left alone for a while, or at the latest so long after the first change.
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan Longest = TimeSpan.FromSeconds(5);

    // Change events can be missed (network drives, links, folders which don't exist yet), so files are also read regularly.
    private static readonly TimeSpan Reread = TimeSpan.FromSeconds(30);

    private readonly LiveStatusMonitoring _monitoring;
    private readonly Func<IReadOnlyList<ServerFileSource>> _sources;
    private readonly Func<DateTimeOffset> _now;
    private readonly bool _watchChanges;
    private readonly SemaphoreSlim _wake = new(0, 1);
    private CancellationTokenSource? _cancellation;
    private Task _loop = Task.CompletedTask;

    // Written by the watchers, read by the loop.
    private readonly Dictionary<string, (DateTimeOffset first, DateTimeOffset last)> _changed = new();

    // Only touched by the loop.
    private readonly Dictionary<string, IReadOnlyList<ServerFile.Server>> _contents = new();
    private readonly Dictionary<string, string> _complaints = new();
    private readonly Dictionary<string, ImmutableNonIndexedLiveSession> _shown = new();
    private readonly Dictionary<string, FileSystemWatcher> _watchers = new();

    public ServerFileMonitoring(LiveStatusMonitoring monitoring, Func<IReadOnlyList<ServerFileSource>> sources, Func<DateTimeOffset>? now = null,
        bool watchChanges = true)
    {
        _watchChanges = watchChanges;
        _monitoring = monitoring;
        _sources = sources;
        _now = now ?? (() => DateTimeOffset.UtcNow);
    }

    public Task StartMonitoring()
    {
        if (_cancellation != null) return Task.CompletedTask;

        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        _loop = Task.Run(() => Run(token), token);
        return Task.CompletedTask;
    }

    public async Task StopMonitoring()
    {
        if (_cancellation == null) return;

        await _cancellation.CancelAsync();
        try
        {
            await _loop;
        }
        catch (OperationCanceledException)
        {
        }

        foreach (var watcher in _watchers.Values) watcher.Dispose();
        _watchers.Clear();
        _cancellation = null;
    }

    /// Looks at the list of files again, for when it changes.
    public void Refresh() => Wake();

    private void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already about to.
        }
    }

    private async Task Run(CancellationToken token)
    {
        var nextReread = _now() + Reread;
        while (!token.IsCancellationRequested)
        {
            var wait = Reread;
            try
            {
                var rereadAll = _now() >= nextReread;
                if (rereadAll) nextReread = _now() + Reread;

                await Update(rereadAll);
                wait = TimeUntilNext(nextReread);
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                XYVRLogging.ErrorWriteLine(this, e);
            }

            await _wake.WaitAsync(wait, token);
        }
    }

    /// Reads the files which are due, then reports what changed.
    public async Task Update(bool rereadAll)
    {
        var sources = _sources().DistinctBy(source => source.path).ToList();
        var paths = sources.Select(source => source.path).ToHashSet();

        foreach (var path in _watchers.Keys.Where(path => !paths.Contains(path)).ToList())
        {
            _watchers.Remove(path, out var watcher);
            watcher!.Dispose();
        }

        foreach (var path in _contents.Keys.Where(path => !paths.Contains(path)).ToList()) _contents.Remove(path);

        foreach (var path in paths)
        {
            Watch(path);

            bool due;
            bool pending;
            lock (_changed)
            {
                pending = _changed.TryGetValue(path, out var change);
                due = pending && _now() >= Due(change.first, change.last);
                if (due) _changed.Remove(path);
            }

            // A file which is still being written is left for its own time.
            if (due || !pending && (rereadAll || !_contents.ContainsKey(path))) Read(path);
        }

        await Report(sources);
    }

    public static DateTimeOffset Due(DateTimeOffset firstChange, DateTimeOffset lastChange)
    {
        var quiet = lastChange + Quiet;
        var longest = firstChange + Longest;
        return quiet < longest ? quiet : longest;
    }

    /// Records a change of a file, for it to be read once it is due.
    public void Changed(string path)
    {
        lock (_changed)
        {
            var now = _now();
            _changed[path] = (_changed.TryGetValue(path, out var change) ? change.first : now, now);
        }

        Wake();
    }

    private void Watch(string path)
    {
        if (!_watchChanges || _watchers.ContainsKey(path)) return;

        var folder = Path.GetDirectoryName(path);
        if (folder == null || !Directory.Exists(folder)) return;

        try
        {
            // The folder is watched, so that replacing the file by renaming another one over it is noticed.
            var watcher = new FileSystemWatcher(folder);
            var name = Path.GetFileName(path);

            void WhenChanged(object _, FileSystemEventArgs e)
            {
                if (Path.GetFileName(e.FullPath) == name) Changed(path);
            }

            watcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size;
            watcher.Changed += WhenChanged;
            watcher.Created += WhenChanged;
            watcher.Renamed += WhenChanged;
            watcher.EnableRaisingEvents = true;
            _watchers[path] = watcher;
        }
        catch (Exception e)
        {
            // Reading regularly still works.
            XYVRLogging.ErrorWriteLine(this, e);
        }
    }

    // A file which can't be read keeps what it last said, until that expires.
    private void Read(string path)
    {
        var problems = new List<string>();
        var servers = ServerFile.ReadOrNull(path, problems);

        _contents[path] = servers ?? _contents.GetValueOrDefault(path) ?? [];

        // The same complaint is only logged once, as files are read again and again.
        var complaint = string.Join(" ", problems.Take(5));
        if (complaint != _complaints.GetValueOrDefault(path, ""))
        {
            _complaints[path] = complaint;
            if (complaint != "") XYVRLogging.ErrorWriteLine(this, $"Server file {path}: {complaint}");
        }
    }

    private async Task Report(IReadOnlyList<ServerFileSource> sources)
    {
        var now = _now().ToUnixTimeSeconds();
        var wanted = new Dictionary<string, ImmutableNonIndexedLiveSession>();
        // Across files too, an app has one icon: the first one found.
        var icons = sources.SelectMany(source => _contents.GetValueOrDefault(source.path) ?? [])
            .Where(server => server.appIcon != null)
            .GroupBy(server => server.appName)
            .ToDictionary(app => app.Key, app => app.First().appIcon);
        foreach (var source in sources)
        {
            foreach (var server in _contents.GetValueOrDefault(source.path) ?? [])
            {
                if (server.population <= 0 || server.expires <= now) continue;

                var identifier = string.Join('\u001f', "file", source.path, server.appName, server.id);
                wanted[identifier] = new ImmutableNonIndexedLiveSession
                {
                    namedApp = NamedApp.GenericServerViewer,
                    qualifiedAppName = QualifiedAppName,
                    inAppSessionIdentifier = identifier,
                    inAppSessionName = server.id,
                    inAppVirtualSpaceName = server.name,
                    displayAddress = server.displayAddress,
                    joinUrl = server.joinUrl,
                    webUrl = server.webUrl,
                    currentAttendance = server.population,
                    sessionCapacity = server.capacity,
                    thumbnailUrl = ServerFile.ThumbnailOrNull(server.thumbnail, source.thumbnailHosts),
                    customApp = new ImmutableCustomApp(server.appName, server.appTrigram, server.appColor, icons.GetValueOrDefault(server.appName)),
                    isComplete = true,
                    callerInAppIdentifier = ""
                };
            }
        }

        foreach (var gone in _shown.Keys.Where(identifier => !wanted.ContainsKey(identifier)).ToList())
        {
            _shown.Remove(gone, out var last);
            await _monitoring.MergeSession(last! with { currentAttendance = 0 });
        }

        foreach (var (identifier, session) in wanted)
        {
            _shown[identifier] = session;
            await _monitoring.MergeSession(session);
        }
    }

    private TimeSpan TimeUntilNext(DateTimeOffset nextReread)
    {
        var next = nextReread;
        lock (_changed)
        {
            foreach (var (first, last) in _changed.Values)
            {
                var due = Due(first, last);
                if (due < next) next = due;
            }
        }

        foreach (var server in _contents.Values.SelectMany(servers => servers))
        {
            if (server.expires <= _now().ToUnixTimeSeconds() || server.expires > next.ToUnixTimeSeconds()) continue;
            next = DateTimeOffset.FromUnixTimeSeconds(server.expires);
        }

        var wait = next - _now();
        return wait > TimeSpan.FromMilliseconds(50) ? wait : TimeSpan.FromMilliseconds(50);
    }

    // Servers don't have a caller account, and can't be joined from here.
    public Task DefineCaller(string callerInAppIdentifier) => Task.CompletedTask;
    public Task MakeGameClientJoinOrSelfInvite(string sessionId, CancellationTokenSource cancellationTokenSource) => Task.CompletedTask;
}
