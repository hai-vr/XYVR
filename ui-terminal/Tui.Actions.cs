namespace XYVR.UI.Terminal;

internal sealed partial class Tui
{
    // What commands act on: the detail screen if one is open, otherwise the selected entry of the list.
    private (bool isSession, string guid)? Target()
    {
        if (_detail != null) return _detail;
        if (_view is not (View.Contacts or View.Live)) return null;

        return Selected() is { } entry ? EntryTarget(entry.Key) : null;
    }

    private Individual? SelectedIndividual() => Target() is { isSession: false } target ? _book.Get(target.guid) : null;

    private Session? SelectedSession() => Target() is { isSession: true } target ? _book.GetSession(target.guid) : null;

    private static Task Done(Action action)
    {
        action();
        return Task.CompletedTask;
    }

    private List<(string label, string url)> Links()
    {
        var links = new List<(string label, string url)>();
        if (SelectedSession() is { } session)
        {
            if (Apps.SessionLink(session) is { } link) links.Add((session.customApp is { } app ? $"{Text.Clean(app.name)} web page" : $"{session.namedApp} session page", link));
        }
        else if (SelectedIndividual() is { } individual)
        {
            foreach (var account in individual.accounts)
            {
                if (Apps.ProfileLink(account) is { } profile) links.Add(($"{account.namedApp} profile of {Name(account.inAppDisplayName)}", profile));
                links.AddRange(account.Urls.Where(url => !string.IsNullOrWhiteSpace(url)).Select(url => (Name(url), url)));
            }
        }

        return links;
    }

    // Links come from other people's profiles: only web links are ever opened.
    private void Open(string url)
    {
        // The browser would show what is hidden here.
        if (Censored) Notify("Links are not opened while censored.");
        else if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            _app.AppBff.OpenLink(url);
            Notify($"Opening {Name(url)}", 15);
        }
        else Notify($"Not a web link: {Name(url)}", 15);
    }

    private void Copy(string text)
    {
        _screen.CopyToClipboard(text);
        Notify($"Copied: {Name(text)}", 15);
    }

    private void OpenSelection(bool copy)
    {
        Action<string> use = copy ? Copy : Open;
        var links = Links();
        if (links.Count == 0) Notify("There is no link for this selection.");
        else if (links.Count == 1) use(links[0].url);
        else Choose(copy ? "Copy which link?" : "Open which link?", links.Select(l => new MenuItem(l.label, () => Done(() => use(l.url)))));
    }

    private List<Session> JoinableSessions()
    {
        if (SelectedSession() is { } session) return session.IsServer && !session.canJoin ? [] : [session]; // Most servers can't be joined from here

        return SelectedIndividual()?.accounts
            .Where(a => a.InKnownSession)
            .Select(a => a.mainSession!.liveSession)
            .OfType<Session>()
            .ToList() ?? [];
    }

    private MenuItem JoinItem(Session session) => new($"{(session.IsServer ? "Join" : Apps.JoinVerb(session.namedApp))}: {WorldName(session)}", async () =>
    {
        if (session.IsServer)
        {
            await Task.Run(() => _app.LiveBff.JoinServer(session.guid));
            Notify("Opening the join link.");
            return;
        }

        Notify("Sending the request…");
        await Task.Run(() => _app.LiveBff.MakeGameClientJoinOrSelfInvite(session.namedApp, session.callerInAppIdentifier, session.inAppSessionIdentifier));
        Notify(session.namedApp == "VRChat" ? "Invite requested." : "Join request sent to the game.");
    });

    private void JoinSelection()
    {
        var items = JoinableSessions().Select(JoinItem).ToList();
        if (items.Count == 0) Notify("There is no known session to join for this selection.");
        else Choose("Join", items.Prepend(new MenuItem("Cancel", () => Task.CompletedTask)));
    }

    private void StartMerge()
    {
        if (SelectedIndividual() is not { } individual)
        {
            Notify("Select a person first.");
            return;
        }

        _mergeSource = individual.guid;
        // Make room to search for the other person.
        _input.Clear();
        _query = "";
        SwitchTo(View.Contacts);
    }

    private void FinishMerge()
    {
        var source = _book.Get(_mergeSource!);
        var target = SelectedIndividual();
        if (source == null || target == null || source.guid == target.guid)
        {
            Notify("Select another person to merge with, or press Esc to cancel.");
            return;
        }

        Confirm($"Merge {Name(source.displayName)} into {Name(target.displayName)}?", "Yes, merge", async () =>
        {
            _mergeSource = null;
            await Task.Run(() => _app.AppBff.FusionIndividuals(target.guid, source.guid));
            await Reload();
            _selected[View.Contacts] = target.guid;
            Notify("Merged.");
        });
    }

    private void Split()
    {
        if (SelectedIndividual() is not { } individual || individual.accounts.Count < 2)
        {
            Notify("Select a person who has several accounts first.");
            return;
        }

        Confirm($"Separate the {individual.accounts.Count} accounts of {Name(individual.displayName)}?", "Yes, separate them", async () =>
        {
            await Task.Run(() => _app.AppBff.DesolidarizeIndividuals(individual.guid));
            _detail = null;
            await Reload();
            Notify("Separated.");
        });
    }

    private void OpenActions()
    {
        if (_view == View.Connections && _detail == null)
        {
            OpenConnectionActions();
            return;
        }

        var items = new List<MenuItem>();
        var individual = SelectedIndividual();
        var session = SelectedSession();
        var title = individual != null ? Name(individual.displayName) : session != null ? WorldName(session) : "";

        items.AddRange(JoinableSessions().Select(JoinItem));
        var links = Links();
        items.AddRange(links.Select(l => new MenuItem($"Open {l.label}", () => Done(() => Open(l.url)))));
        items.AddRange(links.Select(l => new MenuItem($"Copy link: {l.label}", () => Done(() => Copy(l.url)))));

        if (session != null)
        {
            items.AddRange(DeprioritizeItems(session));
            items.AddRange(_book.KnownParticipants(session).Select(p => new MenuItem($"Show {Name(p.individual.displayName)}", () => Done(() =>
            {
                _detail = (false, p.individual.guid);
                _detailScroll = 0;
            }))));
        }

        if (individual != null)
        {
            items.Add(new MenuItem("Tags…", () => Done(() => OpenTags(individual.guid))));
            items.Add(new MenuItem("Merge with another person…", () => Done(StartMerge)));
            if (individual.accounts.Count > 1) items.Add(new MenuItem("Separate accounts…", () => Done(Split)));
            items.AddRange(individual.accounts.Select(a => new MenuItem($"Copy {a.namedApp} identifier of {Name(a.inAppDisplayName)}", () => Done(() => Copy(a.inAppIdentifier)))));
        }

        Choose(title, items);
    }

    // --- Connections

    private static string ConnectionApp(Connection connection) => connection.IsServerFile ? "Server file"
        : connection.IsServerViewer ? "Basis servers"
        : connection.type.Replace("API", "");

    private void OpenConnectionActions()
    {
        var key = Selected()?.Key;
        if (key == "+add") AddConnection();
        else if (key == "+refresh") Refresh();
        else if (_connections.FirstOrDefault(c => c.guid == key) is { } connection)
        {
            var app = ConnectionApp(connection);
            var items = new List<MenuItem>();
            if (connection is { isLoggedIn: true, IsServerViewer: false })
            {
                items.Add(new MenuItem("Refresh this account only", () => Done(() => Refresh(connection))));
            }
            if (connection.IsServerFile)
            {
                items.Add(new MenuItem(connection.serverFile == "" ? "Choose the file…" : "Change the file…", () => SetServerFile(connection)));
                items.Add(new MenuItem("Allowed thumbnails…", () => SetThumbnailHosts(connection)));
            }
            else if (connection.IsServerViewer)
            {
                items.Add(new MenuItem("Add a server…", () => AddServer(connection)));
                items.AddRange(connection.servers.Select(address => new MenuItem($"Stop watching {World(address)}", async () =>
                {
                    await Task.Run(() => _app.DataCollectionBff.RemoveServer(connection.guid, address));
                    await ReloadConnections();
                    Notify("Removed.");
                })));
            }
            else if (connection.type != "Offline")
            {
                items.Add(connection.isLoggedIn
                    ? new MenuItem("Log out", () => LogOut(connection))
                    : new MenuItem("Log in", () => LogIn(connection)));
            }

            items.Add(new MenuItem("Remove this connection…", () => Done(() => Confirm($"Remove the {app} connection?", "Yes, remove it", async () =>
            {
                await Task.Run(() => _app.DataCollectionBff.DeleteConnector(connection.guid));
                await ReloadConnections();
                Notify("Removed.");
            }))));
            Choose($"{app} {Name(connection.account?.inAppDisplayName)}", items);
        }
    }

    private void AddConnection() => Choose("Add a connection to which app?", new[] { "VRChat", "Resonite", "ChilloutVR", "Cluster" }
        .Select(app => new MenuItem(app, async () =>
        {
            await LogIn(await CreateConnection(app + "API"));
        }))
        .Append(new MenuItem("Basis servers", async () =>
        {
            await AddServer(await CreateConnection("GenericServerViewer"));
        }))
        .Append(new MenuItem("Server file (other platforms)", async () =>
        {
            await Task.Run(() => _app.DataCollectionBff.CreateServerFileConnector());
            await SetServerFile(await SelectNewConnection());
        })));

    private async Task<Connection> CreateConnection(string type)
    {
        await Task.Run(() => _app.DataCollectionBff.CreateConnector(type));
        return await SelectNewConnection();
    }

    private async Task<Connection> SelectNewConnection()
    {
        await ReloadConnections();
        var created = _connections[^1];
        _selected[View.Connections] = created.guid;
        return created;
    }

    private async Task AddServer(Connection connection)
    {
        var address = await Ask("Basis server (host or host:port)", hint: "It shows under Live while at least one player is on it.");
        if (string.IsNullOrWhiteSpace(address)) return;

        var error = await Task.Run(() => _app.DataCollectionBff.AddServer(connection.guid, address));
        await ReloadConnections();
        Notify(error == "" ? "Watching it." : error, 10);
    }

    private async Task SetServerFile(Connection connection)
    {
        var path = await Ask("Path of the server file", hint: "A JSON file which another program writes.");
        if (string.IsNullOrWhiteSpace(path)) return;

        var error = await Task.Run(() => _app.DataCollectionBff.SetServerFile(connection.guid, path));
        await ReloadConnections();
        Notify(error == "" ? "Watching the file." : error, 10);
    }

    private Task SetThumbnailHosts(Connection connection)
    {
        Choose("Which thumbnails may the file show?",
        [
            new MenuItem("From any address", async () =>
            {
                await Task.Run(() => _app.DataCollectionBff.SetThumbnailHosts(connection.guid, true, ""));
                await ReloadConnections();
                Notify("Any thumbnail is accepted.");
            }),
            new MenuItem("Only from these hosts…", async () =>
            {
                var hosts = await Ask("Host names, separated by spaces", hint: "Exact names. Leave empty to show no thumbnails.");
                if (hosts == null) return;
                await Task.Run(() => _app.DataCollectionBff.SetThumbnailHosts(connection.guid, false, hosts));
                await ReloadConnections();
                Notify("Saved.");
            })
        ]);
        return Task.CompletedTask;
    }

    // Passwords and codes are handed to the backend, and are neither kept nor logged here.
    private async Task LogIn(Connection connection)
    {
        var app = ConnectionApp(connection);
        var login = "";
        if (app != "Cluster")
        {
            var label = app switch
            {
                "VRChat" => "VRChat username or email",
                "ChilloutVR" => "ChilloutVR email (or username, with an access key)",
                _ => "Resonite username (not your email or user ID)"
            };
            var typed = await Ask(label, hint: $"Requests go directly from your machine to {app}. XYVR has no server.");
            if (string.IsNullOrWhiteSpace(typed)) return;
            login = typed;
        }

        var password = await Ask(app == "Cluster" ? "Cluster bearer token" : $"{app} password", true, "Only a session token is stored, if you choose to stay logged in.");
        if (string.IsNullOrEmpty(password)) return;

        var code = "";
        if (app == "Resonite")
        {
            var typed = await Ask("Resonite 2FA code (leave empty if you don't use it)");
            if (typed == null) return;
            code = typed.Trim();
        }

        if (await AskStayLoggedIn() is not { } stay) return;

        Notify($"Logging in to {app}…", 60);
        var result = Parse<LoginResult>(await Task.Run(() => _app.DataCollectionBff.TryLogin(connection.guid, login, password, code, stay)));
        while (result.type == "NeedsTwoFactorCode")
        {
            var isEmail = result.isTwoFactorEmail;
            var twoFactor = await Ask($"2FA code from your {(isEmail ? "email" : "authenticator")}");
            if (string.IsNullOrWhiteSpace(twoFactor)) return;

            result = Parse<LoginResult>(await Task.Run(() => _app.DataCollectionBff.TryTwoFactor(connection.guid, isEmail, twoFactor.Trim(), stay)));
        }

        await ReloadConnections();
        Notify(result.type == "Success" ? "Logged in. Use /refresh to download your contacts." : "Login failed.", 15);
    }

    private Task<bool?> AskStayLoggedIn()
    {
        var result = new TaskCompletionSource<bool?>();
        Choose("Stay logged in?",
        [
            new MenuItem("Yes", () => Done(() => result.TrySetResult(true))),
            new MenuItem("No, only until I quit", () => Done(() => result.TrySetResult(false)))
        ], () => result.TrySetResult(null));
        return result.Task;
    }

    private async Task LogOut(Connection connection)
    {
        await Task.Run(() => _app.DataCollectionBff.TryLogout(connection.guid));
        await ReloadConnections();
        Notify("Logged out.");
    }

    private void Refresh() => Refresh(null);

    /// Of every connection, or of one only.
    private void Refresh(Connection? only)
    {
        if (!BackendReady) return;
        if (_refreshing)
        {
            Notify("A refresh is already running.");
            return;
        }

        _refreshing = true;
        Start(async () =>
        {
            try
            {
                Notify(only == null ? "Refreshing the address book…" : $"Refreshing from {ConnectionApp(only)}…");
                await Task.Run(() => only == null ? _app.DataCollectionBff.StartDataCollection() : _app.DataCollectionBff.StartDataCollectionFor(only.guid));
                await Reload();
                Notify("Refresh finished.", 15);
            }
            finally
            {
                _refreshing = false;
                _progress = null;
            }
        });
    }
}
