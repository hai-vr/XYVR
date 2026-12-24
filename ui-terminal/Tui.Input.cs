namespace XYVR.UI.Terminal;

internal sealed partial class Tui
{
    private sealed record Command(string Name, string Description, Action Run);

    private List<Command> Commands() =>
    [
        new("/live", "Show live sessions", () => SwitchTo(View.Live)),
        new("/contacts", "Show the address book", () => SwitchTo(View.Contacts)),
        new("/settings", "Show the settings", () => SwitchTo(View.Settings)),
        new("/connections", "Add accounts, log in and out", () => SwitchTo(View.Settings)),
        new("/refresh", "Download contacts and notes from the connected accounts", Refresh),
        new("/actions", "What can be done with the selection", OpenActions),
        new("/open", "Open the selection in the web browser", () => OpenSelection(false)),
        new("/copy", "Copy the link of the selection", () => OpenSelection(true)),
        new("/join", "Join the session of the selection", JoinSelection),
        new("/merge", "Merge the selected person with another one", StartMerge),
        new("/split", "Separate the accounts of the selected person", Split),
        new("/tags", "Tags of the selected person", OpenTagsOfSelection),
        new("/deprioritized", "Worlds which come last in the live sessions", OpenDeprioritized),
        new("/noncontacts", _contactsOnly ? "Include non-contacts with notes (now hidden)" : "Hide non-contacts with notes (now shown)", () =>
        {
            _contactsOnly = !_contactsOnly;
            Changed();
        }),
        new("/mouse", _screen.Mouse ? "Turn the mouse off, to select text" : "Turn the mouse on, to click on things", () =>
        {
            _screen.Mouse = !_screen.Mouse;
            Notify(_screen.Mouse ? "Mouse on." : OperatingSystem.IsWindows() ? "The mouse is not supported on Windows." : "Mouse off. /mouse turns it back on.");
        }),
        new("/censor", Censor == CensorMode.Everything ? "Show people and worlds again" : "Hide people and worlds, to share the screen", () => ToggleCensor(CensorMode.Everything)),
        new("/censor-people", Censor == CensorMode.People ? "Show people again" : "Hide people, but keep world names", () => ToggleCensor(CensorMode.People)),
        new("/help", "Keys and search syntax", () => SwitchTo(View.Help)),
        new("/quit", "Save and exit", RequestExit)
    ];

    private List<Command> Palette()
    {
        if (_prompt != null || _menu != null || !_input.Value.StartsWith('/')) return [];

        var typed = _input.Value.Trim();
        return Commands().Where(c => c.Name.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private void OnKey(ConsoleKeyInfo key)
    {
        var control = (key.Modifiers & ConsoleModifiers.Control) != 0;

        if (control && key.Key == ConsoleKey.C)
        {
            OnInterrupt();
            return;
        }

        if (control && key.Key == ConsoleKey.D && _input.IsEmpty)
        {
            RequestExit();
            return;
        }

        if (control && key.Key == ConsoleKey.L)
        {
            _screen.Invalidate();
            return;
        }

        if (_menu != null)
        {
            OnMenuKey(key, _menu);
            return;
        }

        if (_prompt != null)
        {
            if (key.Key == ConsoleKey.Escape) EndPrompt(null);
            else if (key.Key == ConsoleKey.Enter) EndPrompt(_input.Value);
            else _input.Handle(key);
            return;
        }

        var palette = Palette();
        if (palette.Count > 0)
        {
            _paletteIndex = Math.Clamp(_paletteIndex, 0, palette.Count - 1);
            switch (key.Key)
            {
                case ConsoleKey.UpArrow:
                    _paletteIndex = (_paletteIndex + palette.Count - 1) % palette.Count;
                    return;
                case ConsoleKey.DownArrow:
                    _paletteIndex = (_paletteIndex + 1) % palette.Count;
                    return;
                case ConsoleKey.Tab:
                    _input.Set(palette[_paletteIndex].Name);
                    _paletteIndex = 0;
                    return;
                case ConsoleKey.Enter:
                    RunCommand(palette[_paletteIndex]);
                    return;
            }
        }

        switch (key.Key)
        {
            case ConsoleKey.Escape:
                OnEscape();
                return;
            case ConsoleKey.Enter:
                OnEnter();
                return;
            case ConsoleKey.Tab:
                NextView();
                return;
            case ConsoleKey.UpArrow:
                Move(-1);
                return;
            case ConsoleKey.DownArrow:
                Move(1);
                return;
            case ConsoleKey.PageUp:
                Move(-_pageSize);
                return;
            case ConsoleKey.PageDown:
                Move(_pageSize);
                return;
            case ConsoleKey.Home when _input.IsEmpty:
                Move(-1_000_000);
                return;
            case ConsoleKey.End when _input.IsEmpty:
                Move(1_000_000);
                return;
        }

        var before = _input.Value;

        // A slash after a search starts a command, which then applies to what the search found.
        // After an operator such as links: it is part of the search.
        if (key.KeyChar == '/' && before == _query && before != "" && !before.Split(' ')[^1].Contains(':'))
        {
            _input.Set("/");
            _paletteIndex = 0;
            return;
        }

        if (!_input.Handle(key) || _input.Value == before) return;

        _paletteIndex = 0;
        if (_input.Value.StartsWith('/')) return;

        // Erasing the command brings the search back.
        if (before.StartsWith('/') && _input.IsEmpty)
        {
            _input.Set(_query);
            return;
        }

        // Anything else is a search, filtering as you type.
        if (_input.Value == _query) return;

        _query = _input.Value;
        if (_view is View.Settings or View.Help) _view = View.Contacts;
        _detail = null;
        _scroll = 0;
        _selected.Remove(_view);
        Changed();
    }

    private void OnMenuKey(ConsoleKeyInfo key, Menu menu)
    {
        switch (key.Key)
        {
            case ConsoleKey.Escape:
                CloseMenu();
                break;
            case ConsoleKey.UpArrow:
                menu.Index = (menu.Index + menu.Items.Count - 1) % menu.Items.Count;
                break;
            case ConsoleKey.DownArrow:
            case ConsoleKey.Tab:
                menu.Index = (menu.Index + 1) % menu.Items.Count;
                break;
            case ConsoleKey.Enter:
                ChooseItem(menu, menu.Index);
                break;
        }
    }

    private void ChooseItem(Menu menu, int index)
    {
        _menu = null;
        Start(menu.Items[index].Action);
    }

    private void RunCommand(Command command)
    {
        _input.Set(_query); // The search stays, so the command acts on what was selected before typing it.
        _paletteIndex = 0;
        command.Run();
    }

    private void OpenPalette()
    {
        _input.Set("/");
        _paletteIndex = 0;
    }

    private void NextView() => SwitchTo(_view switch
    {
        View.Live => View.Contacts,
        View.Contacts => View.Settings,
        _ => View.Live
    });

    // --- Mouse

    private void OnMouse(Mouse mouse)
    {
        if (!mouse.Pressed || mouse.Y < 0 || mouse.Y >= _shown.Count) return;

        _dirty = true;
        var button = mouse.Button & ~0b11100; // Ignore Shift, Alt and Ctrl
        if (button is 64 or 65)
        {
            OnWheel(button == 64 ? -1 : 1, mouse.X);
            return;
        }

        var line = _shown[mouse.Y];
        if (button == 2)
        {
            // Right click: the actions of that entry.
            if (line.EntryKey != null && (_listWidth == 0 || mouse.X < _listWidth))
            {
                _selected[_view] = line.EntryKey;
                OpenActions();
            }
        }
        else if (button == 0)
        {
            if (mouse.Y == _inputRow && _menu == null) MoveCursorTo(mouse.X);
            else if (line.ClickAt(mouse.X) is { } click) click();
            else if (_menu != null) CloseMenu();
        }
    }

    private void OnWheel(int direction, int column)
    {
        if (_menu != null)
        {
            _menu.Index = Math.Clamp(_menu.Index + direction, 0, _menu.Items.Count - 1);
        }
        else if (Palette() is { Count: > 0 } palette)
        {
            _paletteIndex = Math.Clamp(_paletteIndex + direction, 0, palette.Count - 1);
        }
        else if (_prompt != null) return;
        else if (_detail != null) _detailScroll = Math.Max(0, _detailScroll + direction * 3);
        else if (_view == View.Help || _query.Contains(":help")) _scroll = Math.Max(0, _scroll + direction * 3);
        else if (_listWidth > 0 && column > _listWidth) _sideScroll = Math.Max(0, _sideScroll + direction * 3);
        else
        {
            // Scrolls the list itself. Drawing it brings the selection back into view.
            _scroll = Math.Max(0, _scroll + direction * 3);
            _wheeled = true;
        }
    }

    private void ClickEntry(string key)
    {
        Rebuild();
        if (_entries.Count == 0) return;

        var wasSelected = _entries[SelectedIndex()].Key == key;
        _selected[_view] = key;

        if (_view == View.Settings) OpenActions();
        else if (_mergeSource != null && _view == View.Contacts) FinishMerge();
        // With a side panel, the first click shows the entry there, and the second one opens it.
        else if (_listWidth == 0 || wasSelected) ShowDetail(EntryTarget(key));
    }

    private void ShowDetail((bool isSession, string guid) target)
    {
        _detail = target;
        _detailScroll = 0;
    }

    private void MoveCursorTo(int column)
    {
        var value = _input.Value;
        var index = _inputFirst;
        var left = _inputColumn;
        foreach (var rune in value.AsSpan(Math.Min(index, value.Length)).EnumerateRunes())
        {
            var width = MaskInput ? rune.Utf16SequenceLength : Text.Width(rune);
            if (column < left + width) break;

            left += width;
            index += rune.Utf16SequenceLength;
        }

        _input.MoveTo(index);
    }

    private void EndPrompt(string? value)
    {
        var prompt = _prompt!;
        _prompt = null;
        _input.Set(_query);
        prompt.Result.TrySetResult(value);
    }

    private void OnInterrupt()
    {
        if (_menu != null) CloseMenu();
        else if (_prompt != null) EndPrompt(null);
        else if (!_input.IsEmpty)
        {
            _input.Clear();
            _query = "";
            Changed();
        }
        else if (DateTime.UtcNow < _exitArmedUntil) RequestExit();
        else
        {
            _exitArmedUntil = DateTime.UtcNow.AddSeconds(3);
            Notify("Press Ctrl+C again to exit.", 3);
        }
    }

    private void RequestExit()
    {
        if (_refreshing)
        {
            Confirm("The address book is still being refreshed.", "Quit anyway", () =>
            {
                _quit = true;
                return Task.CompletedTask;
            });
        }
        else _quit = true;
    }

    private void OnEscape()
    {
        if (_input.Value.StartsWith('/') && _query != "") _input.Set(_query);
        else if (_detail != null) _detail = null;
        else if (!_input.IsEmpty)
        {
            _input.Clear();
            _query = "";
            _scroll = 0;
            Changed();
        }
        else if (_mergeSource != null)
        {
            _mergeSource = null;
            Notify("Merge cancelled.");
        }
        else if (_view != View.Live) SwitchTo(View.Live);
    }

    private void OnEnter()
    {
        if (_input.Value.StartsWith('/'))
        {
            Notify($"Unknown command: {_input.Value.Trim()}");
            return;
        }

        if (_view == View.Help) SwitchTo(View.Live);
        else if (_mergeSource != null && _view == View.Contacts && _detail == null) FinishMerge();
        else if (_view == View.Settings || _detail != null) OpenActions();
        else if (Selected() is { } entry)
        {
            _detail = EntryTarget(entry.Key);
            _detailScroll = 0;
        }
    }

    private void Move(int delta)
    {
        if (_detail != null)
        {
            _detailScroll = Math.Max(0, _detailScroll + delta);
            return;
        }

        if (_view == View.Help)
        {
            _scroll = Math.Max(0, _scroll + delta);
            return;
        }

        Rebuild();
        if (_entries.Count == 0) return;

        var index = Math.Clamp(SelectedIndex() + delta, 0, _entries.Count - 1);
        _selected[_view] = _entries[index].Key;
    }

    // The selection follows the same entry even when live updates reorder the list.
    private int SelectedIndex()
    {
        if (!_selected.TryGetValue(_view, out var key)) return 0;

        var index = _entries.FindIndex(e => e.Key == key);
        return Math.Max(0, index);
    }

    private Entry? Selected()
    {
        Rebuild();
        return _entries.Count > 0 ? _entries[SelectedIndex()] : null;
    }

    // Entry keys are the guid of a session, or "@guid" plus the account for a person listed in the live view.
    private (bool isSession, string guid) EntryTarget(string key)
    {
        var isSession = _view == View.Live && !key.StartsWith('@');
        return (isSession, key.TrimStart('@').Split('\n')[0]);
    }
}
