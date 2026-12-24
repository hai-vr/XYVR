using XYVR.Scaffold;

namespace XYVR.UI.Terminal;

/// Worlds that the user wants at the bottom of the live sessions. The list is the same as in the graphical version.
internal sealed partial class Tui
{
    private string[] _deprioritized = [];

    private async Task LoadDeprioritized() => _deprioritized = Parse<ReactAppPreferences>(await Task.Run(() => _app.PreferencesBff.GetPreferences())).deprioritizedVirtualSpaceNames ?? [];

    private async Task SaveDeprioritized(string[] names, string message)
    {
        _deprioritized = names;
        // Written to disk with the other preferences, when the application closes.
        await _app.PreferencesBff.EditPrefs(preferences => preferences with { deprioritizedVirtualSpaceNames = names });
        Changed();
        Notify(message);
    }

    private Task AddDeprioritized(string name)
    {
        name = name.Trim();
        if (name == "") return Task.CompletedTask;
        if (_deprioritized.Contains(name, StringComparer.OrdinalIgnoreCase)) return Done(() => Notify("It is already in the list."));

        return SaveDeprioritized([.._deprioritized, name], $"Sessions whose world name contains “{World(name)}” now come last.");
    }

    private MenuItem StopDeprioritizing(string name) => new($"Stop deprioritizing “{World(name)}”",
        () => SaveDeprioritized(_deprioritized.Where(it => it != name).ToArray(), $"“{World(name)}” is no longer deprioritized."));

    private void OpenDeprioritized()
    {
        var items = new List<MenuItem>
        {
            new("Add a name…", async () =>
            {
                var name = await Ask("World name, or a part of it", hint: "Live sessions whose world name contains it come last.");
                if (name != null) await AddDeprioritized(name);
            })
        };
        items.AddRange(_deprioritized.Select(StopDeprioritizing));

        Choose(_deprioritized.Length == 0 ? "Deprioritized worlds: none yet" : "Deprioritized worlds", items);
    }

    /// What can be done about the world of this session.
    private IEnumerable<MenuItem> DeprioritizeItems(Session session)
    {
        // Watched servers are their own group, which this doesn't reorder.
        if (session.IsServer || string.IsNullOrWhiteSpace(session.inAppVirtualSpaceName)) return [];

        var matching = _deprioritized.Where(name => session.inAppVirtualSpaceName.Contains(name, StringComparison.OrdinalIgnoreCase)).ToList();
        return matching.Count > 0
            ? matching.Select(StopDeprioritizing)
            : [new MenuItem("Deprioritize this world", () => AddDeprioritized(session.inAppVirtualSpaceName))];
    }
}
