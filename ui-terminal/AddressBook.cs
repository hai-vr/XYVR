using XYVR.Core;

namespace XYVR.UI.Terminal;

/// What the interface knows about people and sessions. Only touched from the interface thread.
internal sealed class AddressBook
{
    private List<Individual> _individuals = [];
    private readonly Dictionary<string, int> _byGuid = new();
    private readonly Dictionary<string, string> _guidByAccount = new();
    private readonly List<Session> _sessions = [];
    private readonly Dictionary<string, int> _sessionByGuid = new();

    public IReadOnlyList<Individual> Individuals => _individuals;

    public IReadOnlyList<ImmutableTag> Tags { get; private set; } = [];

    public void LoadTags(List<ImmutableTag> tags) => Tags = tags;

    public ImmutableTag? GetTag(string guid) => Tags.FirstOrDefault(tag => tag.guid == guid);

    public void Load(List<Individual> individuals)
    {
        _individuals = individuals;
        _byGuid.Clear();
        _guidByAccount.Clear();
        for (var i = 0; i < _individuals.Count; i++) Index(i);
    }

    public void LoadSessions(IEnumerable<Session> sessions)
    {
        foreach (var session in sessions) Apply(session);
    }

    private void Index(int position)
    {
        var individual = _individuals[position];
        _byGuid[individual.guid] = position;
        foreach (var account in individual.accounts) _guidByAccount.TryAdd(account.Key, individual.guid);
    }

    public void Apply(Individual individual)
    {
        if (_byGuid.TryGetValue(individual.guid, out var position))
        {
            _individuals[position] = individual;
            Index(position);
        }
        else if (individual.isExposed)
        {
            _individuals.Add(individual);
            Index(_individuals.Count - 1);
        }
    }

    public void Apply(Session session)
    {
        if (_sessionByGuid.TryGetValue(session.guid, out var position)) _sessions[position] = session;
        else
        {
            _sessionByGuid[session.guid] = _sessions.Count;
            _sessions.Add(session);
        }
    }

    public void Apply(LiveUpdate update)
    {
        if (Find(update.qualifiedAppName + "\0" + update.inAppIdentifier) is not var (individual, account)) return;

        var accounts = individual.accounts.ToList();
        accounts[accounts.IndexOf(account)] = account with
        {
            onlineStatus = update.onlineStatus ?? account.onlineStatus,
            customStatus = update.customStatus ?? account.customStatus,
            mainSession = update.mainSession ?? account.mainSession,
            multiSessions = update.multiSessions ?? account.multiSessions
        };

        _individuals[_byGuid[individual.guid]] = individual with
        {
            accounts = accounts,
            onlineStatus = accounts.Where(a => a.onlineStatus != null).OrderBy(a => Apps.StatusPriority(a.onlineStatus)).FirstOrDefault()?.onlineStatus
        };
    }

    public Individual? Get(string guid) => _byGuid.TryGetValue(guid, out var position) ? _individuals[position] : null;

    public Session? GetSession(string guid) => _sessionByGuid.TryGetValue(guid, out var position) ? _sessions[position] : null;

    public (Individual individual, Account account)? Find(string accountKey)
    {
        if (!_guidByAccount.TryGetValue(accountKey, out var guid)) return null;
        if (Get(guid) is not { } individual) return null;

        var account = individual.accounts.FirstOrDefault(a => a.Key == accountKey);
        return account != null ? (individual, account) : null;
    }

    public List<(Individual individual, Account account)> KnownParticipants(Session session) => session.participants
        .Where(p => p.isKnown && p.knownAccount != null)
        .Select(p => Find(session.qualifiedAppName + "\0" + p.knownAccount!.inAppIdentifier))
        .Where(found => found != null)
        .Select(found => found!.Value)
        .ToList();

    public List<Individual> Filter(Search search, bool contactsOnly)
    {
        var visible = _individuals.Where(i => (!contactsOnly || i.isAnyContact) && search.Matches(i));

        // The same ordering as the web interface. OrderBy is stable, so ties keep their original order.
        var ordered = search.IsEmpty
            ? visible.OrderBy(_ => 0)
            : visible
                .OrderByDescending(search.MatchesDisplayName)
                .ThenByDescending(i => !search.MatchesDisplayName(i) && search.MatchesIdentifier(i));

        return ordered
            .ThenByDescending(i => i.accounts.Any(a => a.InKnownSession))
            .ThenBy(i => Apps.StatusPriority(i.onlineStatus))
            .ToList();
    }

    /// Sessions that have at least one known participant among the given individuals.
    /// Those whose world name contains one of the deprioritized names come last.
    public List<Session> Sessions(IEnumerable<Individual> individuals, IReadOnlyCollection<string> deprioritized)
    {
        var keys = individuals.SelectMany(i => i.accounts).Select(a => a.Key).ToHashSet();
        return _sessions
            .Where(s => s.participants.Any(p => p.isKnown && keys.Contains(s.qualifiedAppName + "\0" + p.knownAccount?.inAppIdentifier)))
            .OrderBy(s => deprioritized.Any(name => (s.inAppVirtualSpaceName ?? "").Contains(name, StringComparison.OrdinalIgnoreCase)))
            .ThenByDescending(s => s.participants.Count(p => p.isKnown))
            .ThenByDescending(s => s.currentAttendance is > 0 ? s.currentAttendance.Value : s.participants.Count)
            .ThenBy(s => s.sessionCapacity is > 0 ? s.sessionCapacity.Value : s.virtualSpaceDefaultCapacity ?? 0)
            .ToList();
    }

    /// Watched servers with players on them, most players first. A search narrows them down by name or address.
    public List<Session> Servers(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return _sessions
            .Where(s => s.IsServer && s.currentAttendance is > 0)
            .Where(s => words.All(w => $"{s.inAppVirtualSpaceName} {s.inAppSessionName}".Contains(w, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(s => s.currentAttendance)
            .ThenBy(s => s.inAppVirtualSpaceName, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(s => s.inAppSessionIdentifier, StringComparer.Ordinal)
            .ToList();
    }

    /// People who are online somewhere that we can't see.
    public static List<(Individual individual, Account account)> OnlineElsewhere(IEnumerable<Individual> individuals) => individuals
        .SelectMany(i => i.accounts.Select(a => (individual: i, account: a)))
        .Where(it => it.account.onlineStatus != "Offline" && it.account.mainSession != null && !it.account.InKnownSession)
        .ToList();
}
