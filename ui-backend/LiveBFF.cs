using System.Runtime.InteropServices;
using Newtonsoft.Json;
using XYVR.Core;
using XYVR.Scaffold;

namespace XYVR.UI.Backend;

[ComVisible(true)]
public interface ILiveBFF
{
    string GetAllExistingLiveUserData();
    string GetAllExistingLiveSessionData();
    Task MakeGameClientJoinOrSelfInvite(string appName, string inAppIdentifier, string sessionId);
    Task JoinServer(string sessionGuid);
}

[ComVisible(true)]
[ClassInterface(ClassInterfaceType.None)]
public class LiveBFF : ILiveBFF
{
    private readonly AppLifecycle _appLifecycle;
    private readonly JsonSerializerSettings _serializer;
    private readonly VRChatThumbnailCache _thumbnailCache;

    private HashSet<string> _doWeCareAboutThisSessionGuid = new();

    public LiveBFF(AppLifecycle appLifecycle)
    {
        _appLifecycle = appLifecycle;
        _serializer = BFFUtils.NewSerializer();
        _thumbnailCache = Scaffolding.ThumbnailCache();
    }

    public string GetAllExistingLiveUserData() => BFFUtils.LogErrors(this, () =>
    {
            var liveData = _appLifecycle.LiveStatusMonitoring.GetAllUserData()
                .Select(update => FrontLiveUserUpdate.FromCore(update, _appLifecycle.LiveStatusMonitoring))
                .ToList();
            return JsonConvert.SerializeObject(liveData, _serializer);
    });

    public string GetAllExistingLiveSessionData() => BFFUtils.LogErrors(this, () =>
    {
        var liveData = _appLifecycle.LiveStatusMonitoring.GetAllSessions()
            .Select(FrontLiveSession.FromCore)
            .ToList();
        return JsonConvert.SerializeObject(liveData, _serializer);
    });

    public async Task<byte[]?> GetThumbnailBytesOrNull(string sha__mustNotContainPathTraversal)
    {
        return await _thumbnailCache.GetByShaOrNull(sha__mustNotContainPathTraversal);
    }
    
    public async Task StartMonitoring()
    {
        var monitoring = _appLifecycle.LiveStatusMonitoring;
        monitoring.AddUserUpdateMergedListener(WhenUserUpdateMerged);
        monitoring.AddSessionUpdatedListener(WhenSessionUpdated);

        await _appLifecycle.LiveMonitoringAgent.StartMonitoring();
    }

    public async Task StopMonitoring()
    {
        var monitoring = _appLifecycle.LiveStatusMonitoring;
        monitoring.RemoveUserUpdateMergedListener(WhenUserUpdateMerged);
        monitoring.RemoveSessionUpdatedListener(WhenSessionUpdated);
        
        await _appLifecycle.LiveMonitoringAgent.StopMonitoring();
    }
    
    private async Task WhenUserUpdateMerged(ImmutableLiveUserUpdate update)
    {
        var live = _appLifecycle.LiveStatusMonitoring;
        await _appLifecycle.SendEventToReact(FrontEvents.EventForLiveUpdateMerged, FrontLiveUserUpdate.FromCore(update, live));
    }

    private async Task WhenSessionUpdated(ImmutableLiveSession session)
    {
        // Servers of a server viewer have no known participants, only a number of players.
        var occupied = session.participants.Length > 0
                       || session.namedApp == NamedApp.GenericServerViewer && session.currentAttendance > 0;
        if (!occupied)
        {
            if (!_doWeCareAboutThisSessionGuid.Contains(session.guid))
            {
                return;
            }

            _doWeCareAboutThisSessionGuid.Remove(session.guid);
            XYVRLogging.WriteLine(this, $"Everyone has left {session.inAppVirtualSpaceName} in {session.namedApp}, so we will stop monitoring it (now monitoring {_doWeCareAboutThisSessionGuid.Count} sessions).");
        }
        else
        {
            var added = _doWeCareAboutThisSessionGuid.Add(session.guid);
            if (added)
            {
                XYVRLogging.WriteLine(this, $"We have just started monitoring {session.inAppVirtualSpaceName} in {session.namedApp} (now monitoring {_doWeCareAboutThisSessionGuid.Count} sessions).");
            }
        }
        
        await _appLifecycle.SendEventToReact(FrontEvents.EventForLiveSessionUpdated, FrontLiveSession.FromCore(session));

        var live = _appLifecycle.LiveStatusMonitoring;
        foreach (var userOfThatSession in live.GetAllUserData(session.namedApp)
                     .Where(update => update?.mainSession?.sessionGuid == session.guid))
        {
            await _appLifecycle.SendEventToReact(FrontEvents.EventForLiveUpdateMerged, FrontLiveUserUpdate.FromCore(userOfThatSession, live));
        }
    }

    public async Task OnClosed()
    {
        await Task.Run(async () =>
        {
            try
            {
                await StopMonitoring();
            }
            catch (Exception e)
            {
                XYVRLogging.ErrorWriteLine(this, e);
                throw;
            }
        });
    }

    // The interfaces name the session, not the address, so that they can't be used to open anything else.
    public async Task JoinServer(string sessionGuid) => await BFFUtils.LogErrors(this, () =>
    {
        if (_appLifecycle.LiveStatusMonitoring.GetSessionByGuid(sessionGuid)?.joinUrl is { } url) Scaffolding.DANGER_OpenJoinUrl(url);
        return Task.CompletedTask;
    });

    public async Task MakeGameClientJoinOrSelfInvite(string appName, string inAppIdentifier, string sessionId) => await BFFUtils.LogErrors(this, async () =>
    {
        if (Enum.TryParse<NamedApp>(appName, out var namedApp))
        {
            await _appLifecycle.LiveMonitoringAgent.MakeGameClientJoinOrSelfInvite(namedApp, inAppIdentifier, sessionId);
        }
    });
}