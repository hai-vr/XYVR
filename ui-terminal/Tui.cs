using System.Collections.Concurrent;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using XYVR.Core;
using XYVR.UI.Backend;

namespace XYVR.UI.Terminal;

internal enum View
{
    Contacts,
    Live,
    Connections,
    Help
}

internal sealed record MenuItem(string Label, Func<Task> Action);

internal sealed record Menu(string Title, List<MenuItem> Items, Action? Cancelled)
{
    public int Index;
}

internal sealed record Prompt(string Label, bool Secret, string Hint, TaskCompletionSource<string?> Result);

/// Something that can be selected in a list. Draws itself given the width and whether it's selected.
internal sealed record Entry(string Key, Func<int, bool, List<Line>> Render);

/// The state of the interface and its main loop. See also Tui.Input.cs, Tui.Actions.cs and Tui.Draw.cs.
internal sealed partial class Tui
{
    private readonly AppLifecycle _app;
    private readonly Screen _screen;
    private readonly AddressBook _book = new();
    private readonly JsonSerializer _json = JsonSerializer.Create(BFFUtils.NewSerializer());

    // Everything below is only touched by the thread running Run(). Other threads queue their work here.
    private readonly ConcurrentQueue<Action> _queue = new();
    private bool _dirty = true;
    private bool _quit;
    private volatile bool _resumed;

    private View _view = View.Live;
    private readonly LineEditor _input = new();
    private string _query = "";
    private bool _contactsOnly;
    private readonly Dictionary<View, string> _selected = new();
    private int _scroll;
    private int _pageSize = 10;

    // The detail screen of an individual or a session
    private (bool isSession, string guid)? _detail;
    private int _detailScroll;

    private Menu? _menu;
    private Prompt? _prompt;
    private int _paletteIndex;
    private string? _mergeSource;

    private string _message = "";
    private DateTime _messageUntil;
    private Progress? _progress;
    private bool _refreshing;
    private DateTime _exitArmedUntil;

    // What is on screen, to know what was clicked
    private List<Line> _shown = [];
    private int _listWidth; // Zero when there is no side panel
    private int _inputRow = -1;
    private int _inputColumn;
    private int _inputFirst;
    private bool _wheeled;
    private int _sideScroll;
    private (bool isSession, string guid)? _sideTarget;

    private List<Entry> _entries = [];
    private List<Connection> _connections = [];
    private Dictionary<string, NetworkUse> _networkUse = [];
    private DateTime _networkUseNext = DateTime.MinValue;
    private bool _entriesStale = true;

    public bool BackendReady { get; private set; }

    public Tui(AppLifecycle app, Screen screen)
    {
        _app = app;
        _screen = screen;
    }

    public void RequestQuit() => Post(() => _quit = true);

    public void Resume() => _resumed = true;

    private void Post(Action action) => _queue.Enqueue(action);

    public void Run()
    {
        // Continuations of awaits come back to this thread.
        SynchronizationContext.SetSynchronizationContext(new QueueContext(this));

        var size = (width: 0, height: 0);
        var lastDraw = DateTime.MinValue;
        Start(LoadBackend);
        var input = new MouseDecoder(OnKey, OnMouse);

        while (!_quit)
        {
            while (!_quit && _queue.TryDequeue(out var action))
            {
                action();
                _dirty = true;
            }

            while (!_quit && Console.KeyAvailable)
            {
                input.Feed(Console.ReadKey(true));
                _dirty = true;
            }

            if (!_quit && input.FlushIfStale()) _dirty = true;

            var newSize = (width: Math.Max(1, Console.WindowWidth), height: Math.Max(1, Console.WindowHeight));
            if (newSize != size || _resumed)
            {
                if (_resumed) _screen.Enter();
                _resumed = false;
                size = newSize;
                _screen.Invalidate();
                _dirty = true;
            }

            if (_message != "" && DateTime.UtcNow > _messageUntil)
            {
                _message = "";
                _dirty = true;
            }

            if (BackendReady && _view == View.Connections && DateTime.UtcNow >= _networkUseNext)
            {
                _networkUseNext = DateTime.UtcNow.AddSeconds(2);
                Start(ReloadNetworkUse);
            }

            // Live events arrive in bursts. Don't redraw for every one of them.
            if (_dirty && DateTime.UtcNow - lastDraw > TimeSpan.FromMilliseconds(30))
            {
                _dirty = false;
                lastDraw = DateTime.UtcNow;
                Draw(size.width, size.height);
            }

            Thread.Sleep(20);
        }
    }

    private async Task LoadBackend()
    {
        await Task.Run(() => _app.WhenWindowLoaded(OnBackendEvent));
        BackendReady = true;

        await Reload();
        var sessions = await Task.Run(() => Parse<List<Session>>(_app.LiveBff.GetAllExistingLiveSessionData()));
        _book.LoadSessions(sessions);
        Changed();

        if (_book.Individuals.Count == 0 && _connections.Count == 0)
        {
            _view = View.Connections;
            Notify("Your address book is empty. Add a connection, log in, then /refresh.", 30);
        }
    }

    private async Task Reload()
    {
        var individuals = await Task.Run(() => Parse<List<Individual>>(_app.AppBff.GetAllExposedIndividualsOrderedByContact()));
        _book.Load(individuals);
        _book.LoadTags(Parse<List<ImmutableTag>>(await Task.Run(() => _app.AppBff.GetTags())));
        await LoadDeprioritized();
        await ReloadConnections();
    }

    private async Task ReloadConnections()
    {
        _connections = Parse<List<Connection>>(await Task.Run(() => _app.DataCollectionBff.GetConnectors()));
        Changed();
    }

    private async Task ReloadNetworkUse()
    {
        _networkUse = Parse<Dictionary<string, NetworkUse>>(await Task.Run(() => _app.DataCollectionBff.GetNetworkUsage()));
        Changed();
    }

    private static T Parse<T>(string json) => JsonConvert.DeserializeObject<T>(json, BFFUtils.NewSerializer())!;

    // Called by the backend on its own threads.
    private Task OnBackendEvent(EventToSendToReact e)
    {
        var token = e.obj != null ? JToken.FromObject(e.obj, _json) : null;
        Post(() =>
        {
            switch (e.eventType__vulnerableToInjections)
            {
                case "individualUpdated" when token != null:
                    _book.Apply(token.ToObject<Individual>()!);
                    break;
                case "tagsUpdated" when token != null:
                    _book.LoadTags(token.ToObject<List<ImmutableTag>>()!);
                    break;
                case "liveUpdateMerged" when token != null:
                    _book.Apply(token.ToObject<LiveUpdate>()!);
                    break;
                case "liveSessionUpdated" when token != null:
                    _book.Apply(token.ToObject<Session>()!);
                    break;
                case "dataCollectionUpdated":
                    _progress = token?.ToObject<Progress>();
                    break;
            }

            Changed();
        });
        return Task.CompletedTask;
    }

    private void Changed()
    {
        _entriesStale = true;
        _dirty = true;
    }

    private void Notify(string message, int seconds = 6)
    {
        _message = message;
        _messageUntil = DateTime.UtcNow.AddSeconds(seconds);
        _dirty = true;
    }

    /// Runs something that takes time, and reports failures in the status line.
    private async void Start(Func<Task> work)
    {
        try
        {
            await work();
        }
        catch (Exception e)
        {
            XYVRLogging.ErrorWriteLine(this, e);
            Notify(Censored ? "Failed. The details are in the log." : $"Failed: {Text.Clean(e.Message)}", 15);
        }

        _dirty = true;
    }

    private Task<string?> Ask(string label, bool secret = false, string hint = "")
    {
        _prompt?.Result.TrySetResult(null);
        _input.Clear();
        var result = new TaskCompletionSource<string?>();
        _prompt = new Prompt(label, secret, hint, result);
        _dirty = true;
        return result.Task;
    }

    /// Shows a list of choices. The cancelled action runs if the list is dismissed without choosing.
    private void Choose(string title, IEnumerable<MenuItem> items, Action? cancelled = null)
    {
        var list = items.ToList();
        if (list.Count == 0) Notify("Nothing to do with this.");
        else
        {
            CloseMenu();
            _menu = new Menu(title, list, cancelled);
        }

        _dirty = true;
    }

    private void CloseMenu()
    {
        var menu = _menu;
        _menu = null;
        menu?.Cancelled?.Invoke();
    }

    private void Confirm(string title, string yes, Func<Task> action) => Choose(title,
    [
        new MenuItem("No, cancel", () => Task.CompletedTask),
        new MenuItem(yes, action)
    ]);

    private void SwitchTo(View view)
    {
        // The state of server files is only looked at when the connections are asked for.
        if (view == View.Connections) _ = ReloadConnections();
        _view = view;
        _detail = null;
        _scroll = 0;
        Changed();
    }

    private sealed class QueueContext(Tui tui) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => tui.Post(() => d(state));
    }
}
