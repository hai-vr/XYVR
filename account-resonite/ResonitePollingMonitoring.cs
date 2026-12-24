using System.Security.Cryptography;
using System.Text;
using XYVR.Core;

namespace XYVR.AccountAuthority.Resonite;

/// Timings of the polling monitor.
internal record ResonitePollingTimings
{
    /// Time from the start of one check to the start of the next one.
    public TimeSpan Interval { get; init; } = TimeSpan.FromSeconds(60);
    /// A check stays connected at least this long, then until the statuses stop arriving.
    public TimeSpan MinimumVisit { get; init; } = TimeSpan.FromSeconds(2);
    public TimeSpan StatusQuiet { get; init; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaximumStatusWait { get; init; } = TimeSpan.FromSeconds(8);
    /// How long a check may stay connected while waiting for a session which is not public.
    public TimeSpan MaximumSessionWait { get; init; } = TimeSpan.FromSeconds(25);
    /// A session which did not arrive is not waited for again before this much time.
    public TimeSpan GiveUpFor { get; init; } = TimeSpan.FromMinutes(10);
    /// A session which is not public is waited for again when its details are this old.
    public TimeSpan PrivateDetailsStaleAfter { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan PublicListCooldown { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan ForgetSessionsAfter { get; init; } = TimeSpan.FromMinutes(30);
}

/// Monitors Resonite without staying connected to the hub, which sends about 80 KB of session updates per second to
/// everyone connected. Every minute, it connects for a few seconds to learn the status of contacts. Public sessions
/// are fetched from the web API when needed; other sessions can only come from the hub.
public class ResonitePollingMonitoring : ILiveMonitoring, IDisposable
{
    private const int MaximumSessionFetchesPerCheck = 10;
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(250);

    private readonly IResoniteFeed _feed;
    private readonly LiveStatusMonitoring _monitoring;
    private readonly ResonitePollingTimings _timings;
    private readonly Func<DateTime> _now;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    private readonly SemaphoreSlim _operationLock = new(1, 1);
    private CancellationTokenSource? _cancellation;
    private Task? _loop;
    private string? _callerInAppIdentifier;

    private sealed class Known
    {
        public required SessionUpdateJsonObject data;
        public DateTime seen;
        public string? sessionGuid;
        public string? mergedSignature;
    }

    // The fields below are guarded by _gate, as the hub calls us from its own threads.
    private readonly object _gate = new();
    private readonly Dictionary<string, Known> _sessions = new();
    private readonly Dictionary<string, UserStatusUpdate> _statuses = new();
    private int _messages;
    private long _lastStatusStamp;

    private readonly Dictionary<(string userId, string accessLevel), DateTime> _givenUp = new();
    private HashSet<string>? _heardPreviously;
    private DateTime _publicListFetched = DateTime.MinValue;

    public ResonitePollingMonitoring(ICredentialsStorage credentialsStorage, LiveStatusMonitoring monitoring, string uid__sensitive)
        : this(new ResoniteFeed(credentialsStorage, uid__sensitive), monitoring, new ResonitePollingTimings()) { }

    internal ResonitePollingMonitoring(IResoniteFeed feed, LiveStatusMonitoring monitoring, ResonitePollingTimings timings,
        Func<DateTime>? now = null, Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _feed = feed;
        _monitoring = monitoring;
        _timings = timings;
        _now = now ?? (() => DateTime.UtcNow);
        _delay = delay ?? Task.Delay;
    }

    public Task DefineCaller(string callerInAppIdentifier)
    {
        _callerInAppIdentifier = callerInAppIdentifier;
        return Task.CompletedTask;
    }

    public async Task StartMonitoring()
    {
        if (_callerInAppIdentifier == null) throw new InvalidOperationException("Caller must be defined to start monitoring");

        await _operationLock.WaitAsync();
        try
        {
            if (_loop != null) return;

            _cancellation = new CancellationTokenSource();
            var token = _cancellation.Token;
            _loop = Task.Run(() => Loop(token));
        }
        finally
        {
            _operationLock.Release();
        }
    }

    public async Task StopMonitoring()
    {
        await _operationLock.WaitAsync();
        try
        {
            if (_loop == null) return;

            await _cancellation!.CancelAsync();
            // A check may be stuck on the network; don't hold up the application for it.
            await Task.WhenAny(_loop, Task.Delay(TimeSpan.FromSeconds(5)));

            _loop = null;
            _cancellation = null;
            _heardPreviously = null;
        }
        finally
        {
            _operationLock.Release();
        }
    }

    private async Task Loop(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            var started = _now();
            try
            {
                await Check(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (Exception e)
            {
                XYVRLogging.ErrorWriteLine(this, e);
            }

            var remaining = _timings.Interval - (_now() - started);
            try
            {
                await _delay(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    internal async Task Check(CancellationToken token = default)
    {
        var started = _now();
        lock (_gate)
        {
            _statuses.Clear();
            _messages = 0;
            _lastStatusStamp = 0;
        }

        List<UserStatusUpdate> statuses;
        await using (var visit = await _feed.Visit(OnStatus, OnSession))
        {
            var requested = _now();
            await visit.RequestStatus();
            await WaitForStatuses(requested, token);

            lock (_gate) statuses = _statuses.Values.ToList();

            var resolved = Resolve(statuses);
            if (_publicListFetched == DateTime.MinValue || Unresolved(statuses, resolved).Any(it => IsPublic(it.session.accessLevel)))
            {
                await FetchPublicList();
                resolved = Resolve(statuses);
            }

            await WaitForOtherSessions(visit, statuses, resolved, started, token);
        }

        var final = Resolve(statuses);
        var watched = final.Values.Distinct().ToList();
        await RefreshPublicSessions(watched, started);
        await MergeSessions(watched);

        foreach (var status in statuses)
        {
            await _monitoring.MergeUser(ToUserUpdate(status, final));
        }

        await MarkThoseNotHeardFrom(statuses);
        Forget();

        int messages;
        lock (_gate) messages = _messages;
        XYVRLogging.WriteLine(this, $"Resonite check: {statuses.Count} statuses, {messages} session updates, {watched.Count} sessions of contacts, took {(_now() - started).TotalSeconds:F1}s");
    }

    private Task OnStatus(UserStatusUpdate status)
    {
        lock (_gate)
        {
            _statuses[status.userId] = status;
            _lastStatusStamp = _now().Ticks;
        }
        return Task.CompletedTask;
    }

    private Task OnSession(SessionUpdateJsonObject session)
    {
        lock (_gate)
        {
            _messages++;
            Remember(session);
        }
        return Task.CompletedTask;
    }

    private void Remember(SessionUpdateJsonObject session)
    {
        if (_sessions.TryGetValue(session.sessionId, out var known))
        {
            known.data = session;
            known.seen = _now();
        }
        else
        {
            _sessions[session.sessionId] = new Known { data = session, seen = _now() };
        }
    }

    private async Task WaitForStatuses(DateTime requested, CancellationToken token)
    {
        while (true)
        {
            var now = _now();
            long last;
            lock (_gate) last = _lastStatusStamp;

            var elapsed = now - requested;
            if (elapsed >= _timings.MaximumStatusWait) return;
            if (elapsed >= _timings.MinimumVisit && (last == 0 || now.Ticks - last >= _timings.StatusQuiet.Ticks)) return;

            await _delay(Step, token);
        }
    }

    /// Stays connected for the sessions which the web API cannot give: those which are not public.
    private async Task WaitForOtherSessions(IResoniteVisit visit, List<UserStatusUpdate> statuses,
        Dictionary<string, string> resolved, DateTime started, CancellationToken token)
    {
        var now = _now();
        var missing = Unresolved(statuses, resolved)
            .Where(it => !IsPublic(it.session.accessLevel))
            .Where(it => !_givenUp.TryGetValue((it.status.userId, it.session.accessLevel), out var until) || now >= until)
            .ToList();

        Dictionary<string, DateTime> stale;
        lock (_gate)
        {
            stale = resolved.Values.Distinct()
                .Where(id => !IsPublic(_sessions[id].data.accessLevel) && now - _sessions[id].seen >= _timings.PrivateDetailsStaleAfter)
                .ToDictionary(id => id, id => _sessions[id].seen);
        }

        if (missing.Count == 0 && stale.Count == 0) return;

        foreach (var key in missing.Select(it => it.session.broadcastKey)
                     .Concat(BroadcastKeys(stale.Keys))
                     .Where(key => !string.IsNullOrEmpty(key)).Distinct())
        {
            await visit.ListenOnKey(key!);
        }

        while (_now() - started < _timings.MaximumSessionWait)
        {
            resolved = Resolve(statuses);
            var stillMissing = missing.Any(it => !resolved.ContainsKey(it.session.sessionHash));
            bool stillStale;
            lock (_gate) stillStale = stale.Any(it => _sessions[it.Key].seen == it.Value);
            if (!stillMissing && !stillStale) return;

            await _delay(Step, token);
        }

        resolved = Resolve(statuses);
        foreach (var (status, session) in missing.Where(it => !resolved.ContainsKey(it.session.sessionHash)))
        {
            _givenUp[(status.userId, session.accessLevel)] = _now() + _timings.GiveUpFor;
        }

        // A session which has ended will never be updated again, so don't wait for it on every check.
        lock (_gate)
        {
            foreach (var (id, seen) in stale)
            {
                if (_sessions[id].seen == seen) _sessions[id].seen = _now();
            }
        }
    }

    private IEnumerable<string?> BroadcastKeys(IEnumerable<string> sessionIds)
    {
        lock (_gate) return sessionIds.Select(id => (string?)_sessions[id].data.broadcastKey).ToList();
    }

    private async Task FetchPublicList()
    {
        if (_now() - _publicListFetched < _timings.PublicListCooldown) return;

        try
        {
            var sessions = await _feed.PublicSessions();
            lock (_gate)
            {
                foreach (var session in sessions) Remember(session);
            }
            _publicListFetched = _now();
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
        }
    }

    /// Updates the number of players of the public sessions our contacts are in, if this check has not done so already.
    private async Task RefreshPublicSessions(List<string> watched, DateTime started)
    {
        List<string> outdated;
        lock (_gate)
        {
            outdated = watched
                .Where(id => IsPublic(_sessions[id].data.accessLevel) && _sessions[id].seen < started)
                .OrderBy(id => _sessions[id].seen)
                .Take(MaximumSessionFetchesPerCheck)
                .ToList();
        }

        foreach (var id in outdated)
        {
            try
            {
                var session = await _feed.PublicSessionOrNull(id);
                lock (_gate)
                {
                    if (session != null) Remember(session);
                }
            }
            catch (Exception e)
            {
                XYVRLogging.ErrorWriteLine(this, e);
            }
        }
    }

    private async Task MergeSessions(List<string> watched)
    {
        foreach (var id in watched)
        {
            Known known;
            SessionUpdateJsonObject data;
            lock (_gate)
            {
                known = _sessions[id];
                data = known.data;
            }

            var signature = Signature(data);
            if (signature == known.mergedSignature) continue;

            var merged = await _monitoring.MergeSession(ResoniteLiveMonitoring.ToLiveSession(data, _callerInAppIdentifier!));
            known.sessionGuid = merged.guid;
            known.mergedSignature = signature;
        }
    }

    private static string Signature(SessionUpdateJsonObject it) => string.Join('\n',
        new[] { it.name, it.accessLevel, it.hostUserId, it.hostUsername, it.thumbnailUrl, $"{it.joinedUsers}/{it.maxUsers}", $"{it.headlessHost}" }
            .Concat(it.sessionUsers?.Select(user => user.userID) ?? []));

    /// Returns the session ID behind each session hash which we are able to tell.
    private Dictionary<string, string> Resolve(List<UserStatusUpdate> statuses)
    {
        string[] ids;
        lock (_gate) ids = _sessions.Keys.ToArray();

        var resolved = new Dictionary<string, string>();
        foreach (var status in statuses)
        {
            if (status.hashSalt == null) continue;

            var wanted = status.sessions.Select(it => it.sessionHash).ToHashSet();
            foreach (var id in ids)
            {
                var hash = Hash(id, status.hashSalt);
                if (wanted.Contains(hash)) resolved[hash] = id;
            }
        }

        return resolved;
    }

    internal static string Hash(string sessionId, string salt) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sessionId + salt)));

    private static IEnumerable<(UserStatusUpdate status, Session session)> Unresolved(List<UserStatusUpdate> statuses, Dictionary<string, string> resolved) =>
        from status in statuses
        where status.onlineStatus != "Offline" && status.hashSalt != null
        from session in status.sessions
        where !session.sessionHidden && session.accessLevel != "Private" && !resolved.ContainsKey(session.sessionHash)
        select (status, session);

    private static bool IsPublic(string accessLevel) => accessLevel is "Anyone" or "RegisteredUsers";

    private ImmutableLiveUserUpdate ToUserUpdate(UserStatusUpdate status, Dictionary<string, string> resolved)
    {
        var onlineStatus = ResoniteLiveCommunicator.ParseOnlineStatus(status.onlineStatus);
        var index = status.currentSessionIndex;
        var current = index >= 0 && index < status.sessions.Count ? status.sessions[index] : null;

        var guids = new List<string>();
        lock (_gate)
        {
            foreach (var session in status.sessions)
            {
                if (resolved.TryGetValue(session.sessionHash, out var id) && _sessions[id].sessionGuid is { } guid) guids.Add(guid);
            }
        }

        var state = new ImmutableLiveUserSessionState { knowledge = LiveUserSessionKnowledge.Indeterminate };
        if (onlineStatus != OnlineStatus.Offline && current != null)
        {
            if (current.accessLevel == "Private")
            {
                state = new ImmutableLiveUserSessionState { knowledge = LiveUserSessionKnowledge.PrivateSession };
            }
            else if (!current.sessionHidden && resolved.TryGetValue(current.sessionHash, out var id))
            {
                string? guid;
                lock (_gate) guid = _sessions[id].sessionGuid;
                if (guid != null) state = new ImmutableLiveUserSessionState { knowledge = LiveUserSessionKnowledge.Known, sessionGuid = guid };
            }
        }

        return new ImmutableLiveUserUpdate
        {
            trigger = "Polling",
            namedApp = NamedApp.Resonite,
            qualifiedAppName = ResoniteCommunicator.ResoniteQualifiedAppName,
            inAppIdentifier = status.userId,
            onlineStatus = onlineStatus,
            mainSession = state,
            sessionSpecifics = new ImmutableResoniteLiveSessionSpecifics
            {
                sessionHash = current?.sessionHash,
                userHashSalt = status.hashSalt,
                sessionHashes = [..status.sessions.Select(it => it.sessionHash)]
            },
            multiSessionGuids = [..guids],
            callerInAppIdentifier = _callerInAppIdentifier!
        };
    }

    /// Someone who went offline may simply no longer be mentioned. They are marked offline after being absent from
    /// two checks in a row, so that one slow answer does not make them flicker.
    private async Task MarkThoseNotHeardFrom(List<UserStatusUpdate> statuses)
    {
        int messages;
        lock (_gate) messages = _messages;
        // Hearing nothing at all says nothing about the contacts.
        if (statuses.Count == 0 && messages == 0) return;

        var heard = statuses.Select(it => it.userId).ToHashSet();
        if (_heardPreviously != null)
        {
            await _monitoring.MarkUnconfirmedAsOffline(NamedApp.Resonite, _callerInAppIdentifier!, heard.Union(_heardPreviously).ToHashSet());
        }
        _heardPreviously = heard;
    }

    private void Forget()
    {
        var limit = _now() - _timings.ForgetSessionsAfter;
        lock (_gate)
        {
            foreach (var id in _sessions.Where(it => it.Value.seen < limit).Select(it => it.Key).ToList())
            {
                _sessions.Remove(id);
            }
        }
    }

    public Task MakeGameClientJoinOrSelfInvite(string sessionId, CancellationTokenSource cancellationTokenSource)
    {
        ResoniteLiveMonitoring.DANGER_OpenResoniteSession(sessionId);
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _cancellation?.Cancel();
        _operationLock.Dispose();
    }
}
