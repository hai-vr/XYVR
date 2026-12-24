using XYVR.AccountAuthority.Resonite;
using XYVR.Core;

namespace core_tests;

[TestFixture]
public class ResonitePollingTest
{
    private const string Me = "U-me";
    private const string Salt = "salt";

    /// Resonite on a simulated clock.
    private class FakeFeed : IResoniteFeed, IResoniteVisit
    {
        public DateTime now = new(2000, 1, 1);
        public readonly List<UserStatusUpdate> statuses = new();
        public readonly List<SessionUpdateJsonObject> publicSessions = new();
        /// Sessions sent by the hub this long after the status request.
        public readonly List<(TimeSpan after, SessionUpdateJsonObject session)> hubSessions = new();
        public readonly List<string> listenedKeys = new();
        public int publicListFetches;
        public TimeSpan visitLength;

        private Func<UserStatusUpdate, Task> _onStatus = null!;
        private Func<SessionUpdateJsonObject, Task> _onSession = null!;
        private readonly List<(DateTime at, SessionUpdateJsonObject session)> _pending = new();
        private DateTime _visitStarted;

        public Task<IResoniteVisit> Visit(Func<UserStatusUpdate, Task> onStatus, Func<SessionUpdateJsonObject, Task> onSession)
        {
            (_onStatus, _onSession, _visitStarted) = (onStatus, onSession, now);
            return Task.FromResult<IResoniteVisit>(this);
        }

        public async Task RequestStatus()
        {
            _pending.Clear();
            _pending.AddRange(hubSessions.Select(it => (now + it.after, it.session)));
            foreach (var status in statuses) await _onStatus(status);
        }

        public async Task Delay(TimeSpan time, CancellationToken token)
        {
            now += time;
            foreach (var due in _pending.Where(it => it.at <= now).ToList())
            {
                _pending.Remove(due);
                await _onSession(due.session);
            }
        }

        public Task ListenOnKey(string broadcastKey) { listenedKeys.Add(broadcastKey); return Task.CompletedTask; }
        public ValueTask DisposeAsync() { visitLength = now - _visitStarted; return ValueTask.CompletedTask; }
        public Task<SessionUpdateJsonObject[]> PublicSessions() { publicListFetches++; return Task.FromResult(publicSessions.ToArray()); }
        public Task<SessionUpdateJsonObject?> PublicSessionOrNull(string sessionId) => Task.FromResult(publicSessions.FirstOrDefault(it => it.sessionId == sessionId));
    }

    private FakeFeed _feed = null!;
    private LiveStatusMonitoring _monitoring = null!;
    private ResonitePollingMonitoring _polling = null!;

    [SetUp]
    public async Task SetUp()
    {
        _feed = new FakeFeed();
        _monitoring = new LiveStatusMonitoring();
        _polling = new ResonitePollingMonitoring(_feed, _monitoring, new ResonitePollingTimings(), () => _feed.now, _feed.Delay);
        await _polling.DefineCaller(Me);
    }

    [TearDown]
    public async Task TearDown()
    {
        await _feed.DisposeAsync();
        _polling.Dispose();
        _monitoring.Dispose();
    }

    private static SessionUpdateJsonObject World(string id, string access, int joined = 1) => new()
    {
        sessionId = id, name = id, accessLevel = access, joinedUsers = joined, maxUsers = 16,
        broadcastKey = "key-" + id, hostUserId = "U-host", hostUsername = "host", sessionUsers = new()
    };

    private static UserStatusUpdate Status(string userId, string access, string sessionId, string onlineStatus = "Online") => new()
    {
        userId = userId, onlineStatus = onlineStatus, hashSalt = Salt, currentSessionIndex = 0,
        sessions = [new Session { sessionHash = ResonitePollingMonitoring.Hash(sessionId, Salt), accessLevel = access }]
    };

    private ImmutableLiveUserUpdate State(string userId) => _monitoring.GetLiveSessionStateOrNull(NamedApp.Resonite, userId)!;

    private IEnumerable<string> Participants(string sessionId) => _monitoring.GetAllSessions(NamedApp.Resonite)
        .Single(it => it.inAppSessionIdentifier == sessionId).participants.Select(it => it.knownAccount!.inAppIdentifier);

    [Test]
    public async Task It_should_find_a_public_session_in_the_list_and_leave_quickly()
    {
        _feed.publicSessions.Add(World("S-public", "Anyone"));
        _feed.publicSessions.Add(World("S-nobody-we-know", "Anyone"));
        _feed.statuses.Add(Status("U-friend", "Anyone", "S-public"));

        await _polling.Check();

        Assert.That(Participants("S-public"), Is.EqualTo(new[] { "U-friend" }));
        Assert.That(_monitoring.GetAllSessions(NamedApp.Resonite), Has.Count.EqualTo(1));
        Assert.That(_feed.visitLength, Is.LessThanOrEqualTo(TimeSpan.FromSeconds(3)));

        // Known sessions are not looked for again, but their number of players is.
        _feed.now += TimeSpan.FromMinutes(1);
        _feed.publicSessions[0] = World("S-public", "Anyone", joined: 5);
        await _polling.Check();

        Assert.That(_feed.publicListFetches, Is.EqualTo(1));
        Assert.That(_monitoring.GetAllSessions(NamedApp.Resonite).Single().currentAttendance, Is.EqualTo(5));
    }

    [Test]
    public async Task It_should_report_a_private_session_as_private()
    {
        _feed.statuses.Add(Status("U-friend", "Private", "S-hidden"));

        await _polling.Check();

        Assert.That(State("U-friend").mainSession!.knowledge, Is.EqualTo(LiveUserSessionKnowledge.PrivateSession));
        Assert.That(_feed.visitLength, Is.LessThanOrEqualTo(TimeSpan.FromSeconds(3)));
    }

    [Test]
    public async Task It_should_stay_connected_until_a_contacts_only_session_arrives()
    {
        _feed.statuses.Add(Status("U-friend", "ContactsPlus", "S-contacts"));
        _feed.hubSessions.Add((TimeSpan.FromSeconds(12), World("S-contacts", "ContactsPlus")));

        await _polling.Check();

        Assert.That(Participants("S-contacts"), Is.EqualTo(new[] { "U-friend" }));
        Assert.That(_feed.visitLength, Is.InRange(TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(13)));
    }

    [Test]
    public async Task It_should_give_up_on_a_session_which_does_not_arrive()
    {
        _feed.statuses.Add(Status("U-friend", "Contacts", "S-never"));

        await _polling.Check();
        Assert.That(_feed.visitLength, Is.InRange(TimeSpan.FromSeconds(25), TimeSpan.FromSeconds(26)));

        _feed.now += TimeSpan.FromMinutes(1);
        await _polling.Check();
        Assert.That(_feed.visitLength, Is.LessThanOrEqualTo(TimeSpan.FromSeconds(3)));
    }

    [Test]
    public async Task It_should_mark_offline_those_absent_from_two_checks()
    {
        _feed.publicSessions.Add(World("S-public", "Anyone"));
        _feed.hubSessions.Add((TimeSpan.FromSeconds(1), World("S-other", "Anyone")));
        _feed.statuses.Add(Status("U-friend", "Anyone", "S-public"));
        await _polling.Check();

        _feed.statuses.Clear();
        await _polling.Check();
        Assert.That(State("U-friend").onlineStatus, Is.EqualTo(OnlineStatus.Online));

        await _polling.Check();
        Assert.That(State("U-friend").onlineStatus, Is.EqualTo(OnlineStatus.Offline));
        Assert.That(Participants("S-public"), Is.Empty);
    }
}
