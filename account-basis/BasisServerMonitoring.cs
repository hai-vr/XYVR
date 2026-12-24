using XYVR.Core;

namespace XYVR.AccountAuthority.Basis;

/// Watches the servers of the server viewer connections, and reports each server with players in it as a live session.
/// Such sessions have no known participants: only the number of players is known.
public class BasisServerMonitoring : ILiveMonitoring
{
    public const string QualifiedAppName = "basis";

    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(5);

    // One lost answer must not make a server disappear.
    private const int FailuresBeforeEmpty = 2;

    private readonly LiveStatusMonitoring _monitoring;
    private readonly Func<IReadOnlyList<ServerAddress>> _servers;
    private readonly TimeSpan _interval;
    private readonly Func<ServerAddress, CancellationToken, Task<BasisServerInfo?>> _query;

    // Only touched by the polling loop. Holds the servers currently shown as having players.
    private readonly Dictionary<ServerAddress, Shown> _shown = new();
    private readonly SemaphoreSlim _wake = new(0, 1);
    private CancellationTokenSource? _cancellation;
    private Task _loop = Task.CompletedTask;

    private sealed class Shown
    {
        public int Failures;
    }

    public BasisServerMonitoring(LiveStatusMonitoring monitoring, Func<IReadOnlyList<ServerAddress>> servers,
        TimeSpan? interval = null, Func<ServerAddress, CancellationToken, Task<BasisServerInfo?>>? query = null, Action<ServerAddress, long>? transferred = null)
    {
        _monitoring = monitoring;
        _servers = servers;
        _interval = interval ?? TimeSpan.FromSeconds(60);
        _query = query ?? ((address, cancellationToken) => BasisServerQuery.QueryOrNull(address, QueryTimeout, cancellationToken, bytes => transferred?.Invoke(address, bytes)));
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

        _cancellation = null;
    }

    /// Queries now instead of waiting for the next turn, for when the list of servers changes.
    public void Refresh()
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
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Poll(token);
            }
            catch (Exception e) when (!token.IsCancellationRequested)
            {
                XYVRLogging.ErrorWriteLine(this, e);
            }

            await _wake.WaitAsync(_interval, token);
        }
    }

    /// One round: queries every server once.
    public async Task Poll(CancellationToken token)
    {
        var answers = await Task.WhenAll(_servers().Distinct().Select(async address => (address, info: await _query(address, token))));

        // The list may have changed while the answers were on their way.
        var wanted = _servers().ToHashSet();

        foreach (var address in _shown.Keys.Where(address => !wanted.Contains(address)).ToList())
        {
            await Empty(address);
        }

        foreach (var (address, info) in answers.Where(it => wanted.Contains(it.address)))
        {
            if (info == null)
            {
                if (_shown.TryGetValue(address, out var shown) && ++shown.Failures >= FailuresBeforeEmpty) await Empty(address);
            }
            else if (info.online > 0)
            {
                _shown[address] = new Shown();

                var name = BasisServerQuery.StripRichTextTags(info.name);
                if (name.Length > 200) name = name[..200];

                await Report(address, info.online, info.max, name != "" ? name : address.ToString());
            }
            else if (_shown.ContainsKey(address))
            {
                await Empty(address);
            }
        }
    }

    private async Task Empty(ServerAddress address)
    {
        _shown.Remove(address);
        await Report(address, 0, null, null);
    }

    private async Task Report(ServerAddress address, int online, int? max, string? name)
    {
        await _monitoring.MergeSession(new ImmutableNonIndexedLiveSession
        {
            namedApp = NamedApp.GenericServerViewer,
            qualifiedAppName = QualifiedAppName,
            inAppSessionIdentifier = address.ToString(),
            inAppSessionName = address.ToString(),
            inAppVirtualSpaceName = name,
            displayAddress = address.ToString(),
            currentAttendance = online,
            sessionCapacity = max > 0 ? max : null,
            callerInAppIdentifier = ""
        });
    }

    // Servers don't have a caller account, and can't be joined from here.
    public Task DefineCaller(string callerInAppIdentifier) => Task.CompletedTask;
    public Task MakeGameClientJoinOrSelfInvite(string sessionId, CancellationTokenSource cancellationTokenSource) => Task.CompletedTask;
}
