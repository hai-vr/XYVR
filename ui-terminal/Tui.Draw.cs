namespace XYVR.UI.Terminal;

internal sealed partial class Tui
{
    private const int SplitWidth = 100;
    private const int MinWidth = 30;
    private const int MinHeight = 8;

    private void Draw(int width, int height)
    {
        _listWidth = 0;
        _inputRow = -1;

        if (width < MinWidth || height < MinHeight)
        {
            var small = Enumerable.Range(0, height).Select(_ => new Line()).ToList();
            small[0] = new Line("Window too small");
            _shown = small;
            _screen.Draw(small, width, null);
            return;
        }

        Rebuild();

        var top = new List<Line> { Header(width), new(new string('─', width), Color.Gray) };
        var (input, cursor) = InputBox(width, height);
        var overlay = Overlay(width, height - top.Count - input.Count - 1);
        var bodyHeight = height - top.Count - overlay.Count - input.Count - 1;
        _pageSize = Math.Max(1, bodyHeight / 2);

        var rows = top;
        rows.AddRange(Pad(Body(width, bodyHeight), bodyHeight));
        var overlayRow = rows.Count;
        rows.AddRange(overlay);
        var inputRow = rows.Count;
        rows.AddRange(input);
        rows.Add(Footer(width));

        _shown = rows.Select(r => r.Fit(width)).ToList();
        _inputRow = inputRow + cursor.row;

        // While a menu or a question is open, nothing else can be clicked.
        if (_menu != null || _prompt != null)
        {
            var (from, count) = _menu != null ? (overlayRow, overlay.Count) : (inputRow, input.Count);
            for (var i = 0; i < _shown.Count; i++)
            {
                if (i < from || i >= from + count) _shown[i].RemoveClicks();
            }
        }

        _screen.Draw(_shown, width, _menu == null ? (inputRow + cursor.row, cursor.column) : null);
    }

    private static List<Line> Pad(List<Line> lines, int height)
    {
        if (lines.Count > height) lines = lines.GetRange(0, Math.Max(0, height));
        while (lines.Count < height) lines.Add(new Line());
        return lines;
    }

    private Line Header(int width)
    {
        var line = new Line(" XYVR ", Color.Magenta, true);
        foreach (var (view, name) in new[] { (View.Live, "Live"), (View.Contacts, "Contacts"), (View.Settings, "Settings") })
        {
            var active = _view == view;
            line.Add(" ").Add(active ? $"[{name}]" : $" {name} ", active ? Color.Default : Color.Gray, active, () => SwitchTo(view));
        }

        if (Censored) line.Add("  censored", Color.Yellow);

        // How many accounts are online on each app, if there is room for it.
        var counts = _book.Individuals
            .SelectMany(i => i.accounts)
            .Where(a => a.onlineStatus is not (null or "Offline" or "Indeterminate"))
            .GroupBy(a => a.namedApp)
            .OrderByDescending(g => g.Count())
            .Select(g => (app: g.Key, text: $"{Apps.Short(g.Key)} {g.Count()}"))
            .ToList();
        var needed = counts.Sum(c => c.text.Length + 2);
        if (counts.Count > 0 && line.Width + needed < width)
        {
            line.Add(new string(' ', width - line.Width - needed));
            foreach (var (app, text) in counts) line.Add(text, Apps.ColorOf(app)).Add("  ");
        }

        return line;
    }

    private (List<Line> lines, (int row, int column) cursor) InputBox(int width, int height)
    {
        var label = _prompt?.Label;
        var value = _input.Value;
        var shown = MaskInput ? new string('•', _input.Cursor) : Text.Clean(value[.._input.Cursor]);
        var after = MaskInput ? new string('•', value.Length - _input.Cursor) : Text.Clean(value[_input.Cursor..]);

        // Scroll the text sideways when it doesn't fit.
        var boxed = height >= 14;
        var room = width - (boxed ? 6 : 3);
        while (shown.Length > 0 && Text.Width(shown) >= room) shown = shown[(char.IsHighSurrogate(shown[0]) ? 2 : 1)..];
        _inputFirst = Math.Max(0, _input.Cursor - shown.Length);
        _inputColumn = boxed ? 4 : 2;

        var content = new Line("> ", Color.Magenta, true).Add(shown);
        var column = content.Width;
        content.Add(after);
        if (value.Length == 0)
        {
            content.Add(_prompt != null ? "Enter to confirm, Esc to cancel" : "Search people, or type / for commands", Color.Gray);
        }

        var lines = new List<Line>();
        if (label != null) lines.Add(new Line(" " + label, Color.Default, true).Add("  ").Add("[Cancel]", Color.Cyan, false, () => EndPrompt(null)));
        if (_prompt is { Hint: not "" }) lines.Add(new Line(" " + _prompt.Hint, Color.Gray));

        var cursorRow = lines.Count;
        if (!boxed)
        {
            lines.Add(content);
            return (lines, (cursorRow, column));
        }

        var color = _prompt != null ? Color.Magenta : Color.Gray;
        lines.Add(new Line("╭" + new string('─', width - 2) + "╮", color));
        var middle = new Line("│ ", color);
        middle.Spans.AddRange(content.Fit(width - 4).Spans);
        middle.Add(" │", color);
        lines.Add(middle);
        lines.Add(new Line("╰" + new string('─', width - 2) + "╯", color));

        return (lines, (cursorRow + 1, column + 2));
    }

    /// The command palette or the current menu, shown just above the text field.
    private List<Line> Overlay(int width, int maxHeight)
    {
        var lines = new List<Line>();
        var palette = Palette();
        if (_menu is { } menu)
        {
            // Clicks on the title do nothing. Without this they would close the menu.
            lines.Add(new Line(new string('─', width), Color.Magenta) { Click = () => { } });
            lines.Add(new Line(" " + menu.Title, Color.Default, true) { Click = () => { } });
            var visible = Math.Max(1, Math.Min(menu.Items.Count, maxHeight - 3));
            var first = Math.Clamp(menu.Index - visible / 2, 0, Math.Max(0, menu.Items.Count - visible));
            for (var i = first; i < first + visible && i < menu.Items.Count; i++)
            {
                var index = i;
                var selected = i == menu.Index;
                var line = new Line(selected ? " ❯ " : "   ", Color.Magenta, true).Add(menu.Items[i].Label, selected ? Color.Magenta : Color.Default, selected);
                line.Click = () => ChooseItem(menu, index);
                lines.Add(line);
            }
        }
        else if (palette.Count > 0)
        {
            var index = Math.Clamp(_paletteIndex, 0, palette.Count - 1);
            var visible = Math.Max(1, Math.Min(palette.Count, maxHeight - 1));
            var first = Math.Clamp(index - visible / 2, 0, palette.Count - visible);
            for (var i = first; i < first + visible; i++)
            {
                var command = palette[i];
                var selected = i == index;
                var line = new Line(selected ? " ❯ " : "   ", Color.Magenta, true)
                    .Add(command.Name.PadRight(15), selected ? Color.Magenta : Color.Default, selected)
                    .Add(command.Description, selected ? Color.Magenta : Color.Gray);
                line.Click = () => RunCommand(command);
                lines.Add(line);
            }
        }

        return lines.Count > maxHeight ? lines.GetRange(0, Math.Max(0, maxHeight)) : lines;
    }

    private Line Footer(int width)
    {
        if (_progress != null)
        {
            var barWidth = Math.Clamp(width / 4, 5, 30);
            var filled = _progress.total > 0 ? Math.Clamp(_progress.accomplished * barWidth / _progress.total, 0, barWidth) : 0;
            return new Line(" " + new string('█', filled) + new string('░', barWidth - filled), Color.Magenta)
                .Add($" {_progress.accomplished}/{_progress.total} {Name(_progress.name)}", Color.Gray);
        }

        if (_message != "") return new Line(" " + _message, Color.Yellow);

        if (_mergeSource != null && _book.Get(_mergeSource) is { } source)
        {
            return new Line($" Merging {Name(source.displayName)}: select the other person · ", Color.Yellow)
                .Add("Esc cancels", Color.Yellow, true, OnEscape);
        }

        // The hints can be clicked too.
        (string text, Action? click)[] hints = _menu != null ? [("↑↓ choose", null), ("Enter confirm", null), ("Esc cancel", null)]
            : _detail != null ? [("↑↓ scroll", null), ("Enter actions", OpenActions), ("Esc back", OnEscape), ("/ commands", OpenPalette)]
            : _view == View.Help ? [("↑↓ scroll", null), ("Esc back", OnEscape)]
            : _view == View.Settings ? [("↑↓ select", null), ("Enter actions", OnEnter), ("Tab next view", NextView), ("/ commands", OpenPalette)]
            : [("↑↓ select", null), ("Enter details", OnEnter), ("Tab next view", NextView), ("/ commands", OpenPalette), ("Ctrl+C twice to exit", null)];

        var line = new Line(" ");
        foreach (var (text, click) in hints)
        {
            if (line.Spans.Count > 1) line.Add(" · ", Color.Gray);
            line.Add(text, Color.Gray, false, click);
        }

        return line;
    }

    // --- Lists

    private void Rebuild()
    {
        if (!_entriesStale) return;
        _entriesStale = false;

        var search = new Search(_query, _book.Tags);
        switch (_view)
        {
            case View.Contacts:
                _entries = _book.Filter(search, _contactsOnly).Select(i => new Entry(i.guid, (width, _) => IndividualRow(i, search, width))).ToList();
                break;
            case View.Live:
                var individuals = _book.Filter(search, _contactsOnly);
                // Watched servers are their own group, always above the sessions.
                var servers = _book.Servers(_query);
                _entries = servers.Select((s, index) => new Entry(s.guid, (width, _) => ServerRows(s, index == 0, width))).ToList();
                _entries.AddRange(_book.Sessions(individuals, _deprioritized).Select((s, index) => new Entry(s.guid, (width, _) =>
                    index == 0 && servers.Count > 0
                        ? SessionRows(s, width).Prepend(new Line(" Live sessions", Color.Gray, true)).ToList()
                        : SessionRows(s, width))));
                var elsewhere = AddressBook.OnlineElsewhere(individuals);
                _entries.AddRange(elsewhere.Select((it, index) => new Entry($"@{it.individual.guid}\n{it.account.Key}", (width, _) => ElsewhereRows(it.individual, it.account, index == 0, width))));
                // A search also looks for people who are offline: the whole list of contacts which match comes after.
                // Their keys start with @ like other entries which are about a person rather than a session.
                if (_query.Trim() != "")
                {
                    _entries.AddRange(individuals.Select((i, index) => new Entry($"@{i.guid}", (width, _) =>
                        index == 0
                            ? IndividualRow(i, search, width).Prepend(new Line(" Contacts", Color.Gray, true)).ToList()
                            : IndividualRow(i, search, width))));
                }
                break;
            case View.Settings:
                const string section = " Connections";
                _entries = _connections.Select((c, index) => new Entry(c.guid, (_, _) =>
                    ConnectionRows(c).Concat(NetworkRow(c)).Prepend(index == 0 ? new Line(section, Color.Gray, true) : null).OfType<Line>().ToList())).ToList();
                _entries.Add(new Entry("+add", (_, _) => new[] { _connections.Count == 0 ? new Line(section, Color.Gray, true) : null, new Line(" ").AddMark("+ Add a connection", Color.Green) }.OfType<Line>().ToList()));
                _entries.Add(new Entry("+refresh", (_, _) => [new Line(" ").AddMark("↻ Refresh the address book now", Color.Green)]));
                break;
            default:
                _entries = [];
                break;
        }
    }

    private List<Line> Body(int width, int height)
    {
        if (!BackendReady) return [new Line(), new Line("  Loading your address book…", Color.Gray)];

        if (_detail is { } detail)
        {
            var buttons = new Line(" ");
            Button(buttons, "‹ Back", OnEscape);
            Button(buttons, "≡ Actions", OpenActions);
            return Scrolled(Detail(detail, width - 2), height - 1, ref _detailScroll).Prepend(buttons).ToList();
        }

        if (_view == View.Help || _query.Contains(":help"))
        {
            var buttons = new Line(" ");
            Button(buttons, "‹ Back", () =>
            {
                _input.Clear();
                _query = "";
                SwitchTo(View.Contacts);
            });
            return Scrolled(Help(width - 2), height - 1, ref _scroll).Prepend(buttons).ToList();
        }

        if (_entries.Count == 0)
        {
            var text = _view == View.Live && _query.Trim() == ""
                ? "No live sessions with people you know right now."
                : _query != "" ? "No one matches this search. Type /help for the search syntax." : "Your address book is empty. Add a connection in /settings.";
            return Text.Wrap(text, width - 4).Select(t => new Line("  " + t, Color.Gray)).Prepend(new Line()).ToList();
        }

        // Wide windows show details of the selection next to the list.
        var split = width >= SplitWidth && _view is View.Contacts or View.Live;
        var listWidth = split ? width * 55 / 100 : width;
        var list = List(listWidth, height);
        if (!split) return list;

        _listWidth = listWidth;
        var target = EntryTarget(_entries[SelectedIndex()].Key);
        if (target != _sideTarget)
        {
            _sideTarget = target;
            _sideScroll = 0;
        }

        var sideButtons = new Line();
        Button(sideButtons, "⤢ Open", () => ShowDetail(target));
        Button(sideButtons, "≡ Actions", OpenActions);
        var details = Detail(target, width - listWidth - 3);
        _sideScroll = Math.Clamp(_sideScroll, 0, Math.Max(0, details.Count - (height - 1)));
        var side = details.Skip(_sideScroll).Prepend(sideButtons).ToList();

        list = Pad(list, height);
        for (var i = 0; i < list.Count; i++)
        {
            var row = list[i].Fit(listWidth);
            var combined = new Line { EntryKey = row.EntryKey };
            combined.Spans.AddRange(row.Spread());
            combined.Add(" │ ", Color.Gray);
            if (i < side.Count) combined.Spans.AddRange(side[i].Spread());
            list[i] = combined;
        }

        return list;
    }

    private static void Button(Line line, string label, Action click) => line.Add(label, Color.Cyan, false, click).Add("   ");

    /// Columns on the left of the list, where the pointer of the selected entry goes.
    private const int GutterWidth = 2;

    /// Shows that an entry is selected: a pointer in front of its name, which is underlined, and the whole entry in bold.
    private static void ShowSelection(List<Line> entry)
    {
        var named = Math.Max(0, entry.FindIndex(line => line.Spans.Any(span => span.Mark)));
        for (var i = 0; i < entry.Count; i++)
        {
            var spans = entry[i].Spans;
            for (var j = 0; j < spans.Count; j++)
            {
                var span = spans[j];
                spans[j] = span with { Color = span.Mark && !span.KeepColor ? Color.Magenta : span.Color, Bold = !span.Dim, Underline = span.Mark };
            }

            if (i == named) spans[0] = spans[0] with { Text = "❯ ", Color = Color.Magenta };
        }
    }

    private List<Line> List(int width, int height)
    {
        var cache = new Dictionary<int, List<Line>>();
        var selected = SelectedIndex();

        List<Line> Rows(int i)
        {
            if (cache.TryGetValue(i, out var rows)) return rows;
            return cache[i] = _entries[i].Render(width - GutterWidth, i == selected);
        }

        if (_wheeled)
        {
            // The list was scrolled with the wheel: don't scroll past the end, and move the selection along.
            _wheeled = false;

            var lastStart = _entries.Count - 1;
            var filled = Rows(lastStart).Count;
            while (lastStart > 0 && filled + Rows(lastStart - 1).Count <= height) filled += Rows(--lastStart).Count;
            _scroll = Math.Clamp(_scroll, 0, lastStart);

            var last = _scroll;
            filled = Rows(last).Count;
            while (last < _entries.Count - 1 && filled + Rows(last + 1).Count <= height) filled += Rows(++last).Count;

            var moved = Math.Clamp(selected, _scroll, last);
            if (moved != selected)
            {
                selected = moved;
                _selected[_view] = _entries[selected].Key;
            }
        }

        // Scroll just enough to keep the whole selected entry on screen. Only the visible entries are rendered.
        _scroll = Math.Clamp(_scroll, 0, selected);
        var used = Rows(selected).Count;
        var first = selected;
        while (first > _scroll && used + Rows(first - 1).Count <= height)
        {
            first--;
            used += Rows(first).Count;
        }

        _scroll = first;

        var lines = new List<Line>();
        for (var i = first; i < _entries.Count && lines.Count < height; i++)
        {
            var key = _entries[i].Key;
            var entry = Rows(i).Select(line =>
            {
                var fitted = line.Fit(width - GutterWidth);
                fitted.Spans.Insert(0, new Span(new string(' ', GutterWidth)));
                fitted.EntryKey = key;
                fitted.Click = () => ClickEntry(key);
                return fitted;
            }).ToList();
            if (i == selected) ShowSelection(entry);
            lines.AddRange(entry);
        }

        return lines;
    }

    private static List<Line> Scrolled(List<Line> lines, int height, ref int scroll)
    {
        scroll = Math.Clamp(scroll, 0, Math.Max(0, lines.Count - height));
        return lines.Skip(scroll).Take(height)
            .Select(line =>
            {
                var indented = new Line(" ") { Click = line.Click };
                indented.Spans.AddRange(line.Spans);
                return indented;
            })
            .ToList();
    }

    private string WorldName(Session session)
    {
        var (main, instance) = WorldNameParts(session);
        return main + instance;
    }

    /// The name of the session, and what follows it: the arrow and the instance name, if it has one of its own.
    private (string main, string instance) WorldNameParts(Session session)
    {
        // The session name of a server is its address, which is shown on its own line.
        var name = session.IsServer ? "" : Text.Clean(session.inAppSessionName);
        var world = Text.Clean(session.inAppVirtualSpaceName);
        // Compared before censoring: a session named after its world has no name of its own.
        if (name != "" && world != "" && name != world) return (World(world), $" → {Instance(name)}");

        return (world != "" ? World(world) : name != "" ? Instance(name) : "Unknown world", "");
    }

    private static string Capacity(Session session)
    {
        var capacity = session.sessionCapacity ?? session.virtualSpaceDefaultCapacity;
        return $"{session.Attendance}{(session.currentAttendance is > 0 ? "" : "?")}/{(capacity?.ToString() ?? "?")}";
    }

    // One rectangle per five people, the last one may stand for fewer. Green where the people are ones you know.
    private static int CrowdSize(Session session) => (session.Attendance + 4) / 5;

    private static void AddCrowd(Line line, Session session)
    {
        if (CrowdSize(session) == 0) return;

        line.Add(" ");
        for (var i = 0; i < CrowdSize(session); i++)
        {
            line.Add("▮", i * 5 < session.participants.Count ? Color.Green : Color.Default);
        }
    }

    private static Account? MainAccount(Individual individual) => individual.accounts
        .OrderByDescending(a => a.InKnownSession)
        .ThenBy(a => Apps.StatusPriority(a.onlineStatus))
        .FirstOrDefault();

    private List<Line> IndividualRow(Individual individual, Search search, int width)
    {
        var main = MainAccount(individual);
        var (symbol, color) = Apps.StatusSymbol(individual.onlineStatus, main?.InKnownSession == true);
        var line = new Line(" ").Add(symbol, color).Add(" ");

        var nameWidth = Math.Clamp(width / 3, 14, 32);
        var name = Text.Truncate(Name(individual.displayName), nameWidth);
        line.AddNameMark(name, NameColor(individual, individual.isAnyContact ? Color.Default : Color.Gray), true).Add(new string(' ', nameWidth - Text.Width(name) + 1));

        foreach (var app in individual.accounts.Select(a => a.namedApp).Distinct().Take(width >= 60 ? 4 : 1))
        {
            line.Add(Apps.Short(app), Apps.ColorOf(app)).Add(" ");
        }

        if (main?.InKnownSession == true && main.mainSession?.liveSession is { } session)
        {
            line.Add(" " + WorldName(session), Color.Green);
        }
        else if (individual.onlineStatus is not (null or "Offline" or "Indeterminate"))
        {
            line.Add(" " + Apps.StatusText(individual.onlineStatus, false), color);
        }

        if (main?.customStatus is { Length: > 0 } custom) line.Add("  “" + Name(custom) + "”", Color.Gray);
        if (!string.IsNullOrWhiteSpace(individual.note)) line.Add("  ✎ " + Name(individual.note), Color.Yellow);

        var rows = new List<Line> { line };
        if (search.ShowAliases)
        {
            var aliases = individual.accounts.SelectMany(a => a.allDisplayNames).Distinct().Where(n => n != individual.displayName).ToList();
            if (aliases.Count > 0) rows.Add(new Line("     aka " + string.Join(", ", aliases.Select(Name)), Color.Gray));
        }

        if (search.ShowBios)
        {
            rows.AddRange(individual.accounts
                .Where(a => !string.IsNullOrWhiteSpace(a.Bio))
                .SelectMany(a => Text.Wrap(Prose(a.Bio), width - 6).Where(t => t.Length > 0).Take(3))
                .Select(t => new Line("     " + t, Color.Gray)));
        }

        return rows;
    }

    private List<Line> SessionRows(Session session, int width)
    {
        var (main, instance) = WorldNameParts(session);
        var access = Apps.AccessLevel(session);
        // The player counts line up on their slash. In wide windows, long names may push them out of place rather than be cut.
        const int widestColumn = 48;
        var column = Math.Clamp(width - 35, 10, widestColumn);
        var room = Math.Max(10, width - 17 - CrowdSize(session) - Text.Width(access));
        if (column < widestColumn) room = Math.Min(room, column);
        main = Text.Truncate(main, room);
        instance = Text.Truncate(instance, room - Text.Width(main));
        var padding = Math.Max(0, Math.Min(column, room) - Text.Width(main) - Text.Width(instance));
        var count = Capacity(session).Split('/');
        var title = new Line(" ").Add(Apps.Short(session), Apps.ColorOf(session)).Add(" ")
            .AddMark(main, Color.Default, true)
            .AddDim(instance)
            .Add(new string(' ', padding))
            .Add($"  {count[0],3}/{count[1],-3}", Color.Cyan);
        AddCrowd(title, session);
        title.Add($"  {access}", Color.Gray);

        var rows = new List<Line> { title };
        var line = new Line("     ");
        foreach (var (individual, account) in _book.KnownParticipants(session))
        {
            var (symbol, color) = Apps.StatusSymbol(account.onlineStatus, true);
            var name = Text.Truncate(Name(account.inAppDisplayName), width - 8);
            if (line.Width > 5 && line.Width + Text.Width(name) + 4 > width)
            {
                rows.Add(line);
                line = new Line("     ");
            }

            line.Add(symbol, color).Add(" " + name + "  ", NameColor(individual, individual.isAnyContact ? Color.Default : Color.Gray));
        }

        if (line.Width > 5) rows.Add(line);
        return rows;
    }

    private List<Line> ServerRows(Session session, bool isFirst, int width)
    {
        var rows = SessionRows(session, width);
        if (isFirst) rows.Insert(0, new Line(" Servers", Color.Gray, true));

        return rows;
    }

    private List<Line> ElsewhereRows(Individual individual, Account account, bool isFirst, int width)
    {
        var (symbol, color) = Apps.StatusSymbol(account.onlineStatus, false);
        var line = new Line(" ").Add(symbol, color).Add(" ")
            .AddNameMark(Text.Truncate(Name(account.inAppDisplayName), Math.Max(10, width / 2)), NameColor(individual, individual.isAnyContact ? Color.Default : Color.Gray))
            .Add(" ").Add(Apps.Short(account.namedApp), Apps.ColorOf(account.namedApp))
            .Add("  " + Apps.StatusText(account.onlineStatus, false), color);
        if (account.customStatus is { Length: > 0 } custom) line.Add("  “" + Name(custom) + "”", Color.Gray);

        return isFirst ? [new Line(" Online, somewhere private", Color.Gray, true), line] : [line];
    }

    private IEnumerable<Line> NetworkRow(Connection connection) => _networkUse.TryGetValue(connection.guid, out var use)
        ? [new Line($"     ⇅ 1 min {Text.Bytes(use.lastMinute)} · 5 min {Text.Bytes(use.last5Minutes)} · 1 h {Text.Bytes(use.lastHour)} · 24 h {Text.Bytes(use.lastDay)}", Color.Gray)]
        : [];

    private List<Line> ConnectionRows(Connection connection)
    {
        var app = ConnectionApp(connection);
        if (connection.IsServerFile)
        {
            var hasPath = connection.serverFile != "";
            var title = new Line(" ").Add("● ", !hasPath ? Color.Gray : connection.serverFileProblem == null ? Color.Green : Color.Yellow)
                .AddMark(app, Apps.ColorOf(app), true)
                .Add(!hasPath ? "  no file yet" : "  " + string.Join(", ", connection.serverFileApps.Select(Text.Clean)), Color.Gray);
            var lines = new List<Line> { title };
            if (!hasPath) return lines;

            var hosts = connection.thumbnailHosts is { } allowed
                ? allowed.Count == 0 ? "  (no thumbnails)" : $"  (thumbnails from {allowed.Count} hosts)"
                : "";
            lines.Add(new Line("     " + World(connection.serverFile) + hosts, Color.Gray));
            // The problem can quote the path or the file, so it is censored like them.
            if (connection.serverFileProblem != null) lines.Add(new Line("     " + World(connection.serverFileProblem), Color.Yellow));
            return lines;
        }

        if (connection.IsServerViewer)
        {
            var header = new Line(" ").Add("● ", connection.servers.Count > 0 ? Color.Green : Color.Gray)
                .AddMark(app, Apps.ColorOf(app), true)
                .Add(connection.servers.Count == 0 ? "  no servers yet" : $"  watching {connection.servers.Count}", Color.Gray);
            return connection.servers.Select(address => new Line("     " + World(address), Color.Gray)).Prepend(header).ToList();
        }

        var line = new Line(" ").Add(connection.isLoggedIn ? "● " : "○ ", connection.isLoggedIn ? Color.Green : Color.Gray)
            .AddMark(app, Apps.ColorOf(app), true)
            .Add(new string(' ', Math.Max(0, 12 - app.Length)))
            .Add(Name(connection.account?.inAppDisplayName) is { Length: > 0 } name ? name : "(never logged in)")
            .Add(connection.isLoggedIn ? "  logged in" : "  not logged in", Color.Gray);
        return [line];
    }

    // --- Detail and help screens

    private List<Line> Detail((bool isSession, string guid) target, int width)
    {
        if (target.isSession)
        {
            return _book.GetSession(target.guid) is { } session ? SessionDetail(session, width) : [new Line("This session is gone.", Color.Gray)];
        }

        return _book.Get(target.guid) is { } individual ? IndividualDetail(individual, width) : [new Line("This person is gone.", Color.Gray)];
    }

    private static void AddWrapped(List<Line> lines, string? text, int width, Color color = Color.Default, bool bold = false, string indent = "", Action? click = null)
    {
        lines.AddRange(Text.Wrap(text, width - indent.Length).Select(t => new Line(indent).Add(t, color, bold, click)));
    }

    private List<Line> IndividualDetail(Individual individual, int width)
    {
        var lines = new List<Line>();
        AddWrapped(lines, Name(individual.displayName), width, NameColor(individual, Color.Default), bold: true);
        var tagNames = TagsOf(individual.guid);
        if (tagNames.Count > 0) AddWrapped(lines, "Tags: " + string.Join(", ", tagNames.Select(tag => Name(tag.name))), width, Color.Gray);
        if (!string.IsNullOrWhiteSpace(individual.customName)) AddWrapped(lines, Name(individual.customName), width, Color.Gray);
        if (!individual.isAnyContact) lines.Add(new Line("Not a contact", Color.Gray));
        if (!string.IsNullOrWhiteSpace(individual.note)) AddWrapped(lines, "✎ " + Prose(individual.note), width, Color.Yellow);

        foreach (var account in individual.accounts)
        {
            lines.Add(new Line());
            var header = new Line(Apps.Short(account.namedApp), Apps.ColorOf(account.namedApp), true)
                .Add(" " + Name(account.inAppDisplayName), NameColor(individual, Color.Default), true)
                .Add(account.isTechnical ? "  (bot)" : "", Color.Gray);
            if (Apps.ProfileLink(account) is { } profile) header.Add("  ↗ profile", Color.Blue, false, () => Open(profile));
            lines.Add(header);

            var (symbol, color) = Apps.StatusSymbol(account.onlineStatus, account.InKnownSession);
            var status = new Line("  ").Add(symbol + " " + Apps.StatusText(account.onlineStatus, account.InKnownSession), color);
            if (!string.IsNullOrWhiteSpace(account.Pronouns)) status.Add("  " + Name(account.Pronouns), Color.Gray);
            lines.Add(status);
            if (!string.IsNullOrWhiteSpace(account.customStatus)) AddWrapped(lines, "“" + Prose(account.customStatus) + "”", width, indent: "  ");

            var sessions = account.multiSessions.Count > 0 ? account.multiSessions
                : account.InKnownSession && account.mainSession!.liveSession is { } main ? [main] : [];
            foreach (var session in sessions)
            {
                Action? show = _book.GetSession(session.guid) != null ? () => ShowDetail((true, session.guid)) : null;
                AddWrapped(lines, $"In {WorldName(session)}  {Capacity(session)}  {Apps.AccessLevel(session)}", width, Color.Green, indent: "  ", click: show);
            }

            var aliases = account.allDisplayNames.Where(n => n != account.inAppDisplayName).ToList();
            if (aliases.Count > 0) AddWrapped(lines, "Also known as: " + string.Join(", ", aliases.Select(Name)), width, Color.Gray, indent: "  ");

            if (!string.IsNullOrWhiteSpace(account.Bio))
            {
                lines.Add(new Line());
                AddWrapped(lines, Prose(account.Bio), width, indent: "  ");
            }

            foreach (var url in account.Urls.Where(u => !string.IsNullOrWhiteSpace(u))) AddWrapped(lines, Name(url), width, Color.Blue, indent: "  ", click: () => Open(url));

            // The individual's note is often the same as one of these, don't repeat it.
            foreach (var note in account.callers.Select(c => c.note).Where(n => !string.IsNullOrWhiteSpace(n) && n != individual.note).Distinct())
            {
                AddWrapped(lines, "✎ " + Prose(note), width, Color.Yellow, indent: "  ");
            }
        }

        return lines;
    }

    private List<Line> SessionDetail(Session session, int width)
    {
        var lines = new List<Line>();
        AddWrapped(lines, WorldName(session), width, bold: true);
        var count = new Line(session.customApp is { } custom ? Text.Clean(custom.name) : session.IsServer ? "Basis server" : session.namedApp, Apps.ColorOf(session)).Add($"  {Capacity(session)}", Color.Gray);
        AddCrowd(count, session);
        lines.Add(count.Add($"  {Apps.AccessLevel(session)}", Color.Gray));
        if (!string.IsNullOrWhiteSpace(session.displayAddress)) AddWrapped(lines, World(session.displayAddress), width, Color.Gray);
        if (!string.IsNullOrWhiteSpace(session.organizerName)) AddWrapped(lines, "Organized by " + Name(session.organizerName), width, Color.Gray);
        if (Apps.SessionLink(session) is { } link) AddWrapped(lines, Name(link), width, Color.Blue, click: () => Open(link));

        lines.Add(new Line());
        foreach (var (individual, account) in _book.KnownParticipants(session))
        {
            var (symbol, color) = Apps.StatusSymbol(account.onlineStatus, true);
            var line = new Line(symbol, color).Add(" " + Name(account.inAppDisplayName), NameColor(individual, Color.Default), true);
            if (session.participants.Any(p => p.isHost && p.knownAccount?.inAppIdentifier == account.inAppIdentifier)) line.Add("  host", Color.Magenta);
            if (!string.IsNullOrWhiteSpace(individual.note)) line.Add("  ✎ " + Name(individual.note), Color.Yellow);
            line.Click = () => ShowDetail((false, individual.guid));
            lines.Add(line);
        }

        var others = session.allParticipants
            .Where(p => p.unknownAccount != null)
            .Select(p => Name(p.unknownAccount!.inAppDisplayName ?? p.unknownAccount.inAppIdentifier))
            .Where(n => n != "")
            .ToList();
        if (others.Count > 0)
        {
            lines.Add(new Line());
            AddWrapped(lines, "Others: " + string.Join(", ", others), width, Color.Gray);
        }

        return lines;
    }

    private static List<Line> Help(int width)
    {
        var lines = new List<Line>();

        void Section(string title, params (string key, string text)[] rows)
        {
            lines.Add(new Line(title, Color.Magenta, true));
            foreach (var (key, text) in rows)
            {
                var first = true;
                foreach (var wrapped in Text.Wrap(text, Math.Max(12, width - 22)))
                {
                    lines.Add(new Line("  ").Add(first ? key.PadRight(18) + "  " : new string(' ', 20), Color.Cyan).Add(wrapped));
                    first = false;
                }
            }

            lines.Add(new Line());
        }

        Section("Keys",
            ("type", "Search as you type"),
            ("/", "Commands (Tab completes)"),
            ("↑ ↓ PgUp PgDn", "Select, or scroll"),
            ("Enter", "Show details, then actions"),
            ("Esc", "Go back, clear the search"),
            ("Tab", "Contacts, Live, Settings"),
            ("Ctrl+C twice", "Save and exit"));

        Section("Mouse",
            ("click", "Tabs, entries, buttons, links, names, menus and the hints at the bottom"),
            ("click again", "In wide windows, opens the entry shown on the side"),
            ("right click", "Actions of an entry"),
            ("wheel", "Scroll the list, the side panel or a menu"),
            ("Shift+drag", "Select text, in most terminals. /mouse turns the mouse off"));

        Section("Showing your screen",
            ("/censor", "Hide names, notes, profiles, links, worlds and what you type"),
            ("/censor-people", "The same, but world names stay readable"));

        Section("Search",
            ("hai", "Names and notes. Romaji also finds kana"),
            ("name:hai", "Current names only"),
            ("alias:aoi", "Current and former names"),
            ("bio:creator", "Profile text"),
            ("links:misskey", "Profile links"),
            ("session:mmc", "People in a world whose name matches"),
            ("tag:friends", "People with a tag of that name, or ID"),
            ("session:\"h p\"", "Quotes keep spaces"),
            ("on:  on:vrchat", "Online, anywhere or on one app"),
            ("app:resonite", "Has an account on that app"),
            ("accounts:>1", "More than that many accounts"),
            ("has:alt  has:bot", "Several accounts on one app, or bots"),
            (":confusables", "Also match lookalike letters"));

        return lines;
    }
}
