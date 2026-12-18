using XYVR.Core;

namespace core_tests;

[TestFixture]
public class ReconnectionTest
{
    private const string Me = "me";
    private LiveStatusMonitoring _monitoring = null!;

    [SetUp]
    public void SetUp() => _monitoring = new LiveStatusMonitoring();

    [TearDown]
    public void TearDown() => _monitoring.Dispose();

    private async Task<string> Join(params string[] users)
    {
        var session = await _monitoring.MergeSession(new ImmutableNonIndexedLiveSession
        {
            namedApp = NamedApp.VRChat, qualifiedAppName = "vrchat", inAppSessionIdentifier = "s", callerInAppIdentifier = Me
        });
        foreach (var user in users)
        {
            await _monitoring.MergeUser(new ImmutableLiveUserUpdate
            {
                namedApp = NamedApp.VRChat, qualifiedAppName = "vrchat", inAppIdentifier = user, callerInAppIdentifier = Me,
                trigger = "test", onlineStatus = OnlineStatus.Online,
                mainSession = new ImmutableLiveUserSessionState { knowledge = LiveUserSessionKnowledge.Known, sessionGuid = session.guid }
            });
        }

        return session.guid;
    }

    private IEnumerable<string> Participants(string guid) =>
        _monitoring.GetSessionByGuid(guid)!.participants.Select(it => it.knownAccount!.inAppIdentifier);

    [Test]
    public async Task It_should_drop_those_not_confirmed_again_but_not_ourselves()
    {
        var guid = await Join(Me, "stayed", "gone");
        var updated = 0;
        _monitoring.AddSessionUpdatedListener(_ => { updated++; return Task.CompletedTask; });

        await _monitoring.MarkUnconfirmedAsOffline(NamedApp.VRChat, Me, new HashSet<string> { "stayed" });

        Assert.That(Participants(guid), Is.EquivalentTo(new[] { Me, "stayed" }));
        Assert.That(_monitoring.GetLiveSessionStateOrNull(NamedApp.VRChat, "gone")!.onlineStatus, Is.EqualTo(OnlineStatus.Offline));
        Assert.That(updated, Is.EqualTo(1));
    }

    [Test]
    public async Task It_should_leave_the_contacts_of_another_connection_alone()
    {
        var guid = await Join("theirs");

        await _monitoring.MarkUnconfirmedAsOffline(NamedApp.VRChat, "someone else", new HashSet<string>());

        Assert.That(Participants(guid), Is.EquivalentTo(new[] { "theirs" }));
    }

    [Test]
    public async Task The_round_call_should_report_who_was_heard_of()
    {
        var roundCall = new ConnectionRoundCall();
        IReadOnlySet<string>? reported = null;

        var round = roundCall.Start(heard => { reported = heard; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(50));
        roundCall.Heard("a");
        await round;

        Assert.That(reported, Is.EquivalentTo(new[] { "a" }));
    }

    [Test]
    public async Task The_round_call_should_say_nothing_when_unanswered_or_cancelled()
    {
        var roundCall = new ConnectionRoundCall();
        var reports = 0;
        Task Report(IReadOnlySet<string> _) { reports++; return Task.CompletedTask; }

        await roundCall.Start(Report, TimeSpan.FromMilliseconds(10));
        var cancelled = roundCall.Start(Report, TimeSpan.FromSeconds(10));
        roundCall.Heard("a");
        roundCall.Cancel();
        await cancelled;

        Assert.That(reports, Is.Zero);
    }
}
