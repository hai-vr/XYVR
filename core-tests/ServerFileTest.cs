using XYVR.Core;

namespace core_tests;

[TestFixture]
public class ServerFileTest
{
    private static string File(string servers, string app = """ "name": "Test", "trigram": "TST", "color": "#3aF" """) =>
        $$"""{"version": 1, "apps": [{ {{app}}, "servers": [{{servers}}] }]}""";

    [Test]
    public void It_should_read_a_server()
    {
        var servers = ServerFile.ParseOrNull(File("""{"id": "a", "name": "N", "population": 5, "capacity": 10, "expires": 100.7}"""), []);

        Assert.That(servers, Is.EqualTo(new[] { new ServerFile.Server("Test", "TST", "#3aF", "a", "N", 5, 10, null, 100) }));
    }

    [TestCase("""[]""")]
    [TestCase("""{"apps": []}""")]
    [TestCase("""{"version": 2, "apps": []}""")]
    [TestCase("""{"version": 1}""")]
    [TestCase("""{"version": 1, "apps": [""")]
    public void It_should_refuse_a_whole_file(string json)
    {
        Assert.That(ServerFile.ParseOrNull(json, []), Is.Null);
    }

    [Test]
    public void It_should_read_the_optional_display_address()
    {
        var servers = ServerFile.ParseOrNull(File("""{"id": "a", "name": "N", "population": 1, "expires": 1, "displayAddress": "example.com:4296"}, {"id": "b", "name": "N", "population": 1, "expires": 1}"""), []);

        Assert.That(servers!.Select(it => it.displayAddress), Is.EqualTo(new[] { "example.com:4296", null }));
    }

    [Test]
    public void It_should_keep_addresses_and_files_on_separate_connections()
    {
        var connector = new Connector
        {
            guid = "a", displayName = "", type = ConnectorType.GenericServerViewer, refreshMode = RefreshMode.ContinuousFullUpdates,
            liveMode = LiveMode.OnlyInGameStatus, servers = ["example.com:4296"], serverFile = "/tmp/servers.json", thumbnailHosts = []
        };

        var management = new ConnectorManagement([connector]);

        Assert.That(management.Connectors.Select(it => (it.servers?.Length, it.serverFile, it.thumbnailHosts?.Length)),
            Is.EqualTo(new[] { ((int?)1, (string?)null, (int?)null), (null, "/tmp/servers.json", 0) }));
        Assert.That(management.AddServer(management.Connectors[1].guid, "example.com"), Is.False);
        Assert.That(management.SetServerFile("a", "/tmp/other.json"), Is.False);
        Assert.That(management.CreateServerFileConnector().serverFile, Is.EqualTo(""));
        Assert.That(management.WatchedServerFiles(), Has.Count.EqualTo(1));
    }

    [TestCase("mygame://join/1", true)]
    [TestCase("steam://connect/example.com:27015", true)]
    [TestCase("https://example.com/join", true)]
    [TestCase("file:///etc/passwd", false)]
    [TestCase("FILE://host/share", false)]
    [TestCase("/usr/bin/something", false)]
    [TestCase("C:\\Windows\\a.exe", false)]
    [TestCase("\\\\host\\share\\a.exe", false)]
    [TestCase("a.exe", false)]
    [TestCase("mygame://a b", false)]
    public void It_should_accept_any_join_protocol_but_file(string url, bool accepted)
    {
        Assert.That(ServerFile.JoinUrlOrNull(url), accepted ? Is.EqualTo(url) : Is.Null);
    }

    [TestCase("https://example.com/s", true)]
    [TestCase("http://example.com/s", true)]
    [TestCase("mygame://join/1", false)]
    [TestCase("file:///etc/passwd", false)]
    [TestCase("javascript:alert(1)", false)]
    public void It_should_accept_only_web_protocols_for_the_web_page(string url, bool accepted)
    {
        Assert.That(ServerFile.WebUrlOrNull(url), accepted ? Is.Not.Null : Is.Null);
    }

    [TestCase(""" "name": "Test" """)]
    [TestCase(""" "name": "Test", "trigram": "LONG" """)]
    public void It_should_skip_an_app_without_a_trigram(string app)
    {
        var problems = new List<string>();

        Assert.That(ServerFile.ParseOrNull(File("""{"id": "a", "name": "N", "population": 1, "expires": 1}""", app), problems), Is.Empty);
        Assert.That(problems, Has.Count.EqualTo(1));
    }

    [Test]
    public void It_should_skip_only_the_unusable_parts()
    {
        var problems = new List<string>();
        var servers = ServerFile.ParseOrNull(File(
            """{"id": "a", "name": "N", "population": 1}, {"id": "d", "population": 1, "expires": 1}, {"name": "N", "population": 1, "expires": 1}, {"id": "b", "name": "N", "population": -1, "expires": 1}, {"id": "c", "name": "N", "population": 1, "expires": 1}, {"id": "c", "name": "N", "population": 2, "expires": 1}, 7""",
            """ "name": "Test", "trigram": "TST", "color": "red" """), problems);

        Assert.That(servers!.Select(it => (it.id, it.appTrigram, it.appColor)), Is.EqualTo(new[] { ("c", "TST", (string?)null) }));
        Assert.That(problems, Has.Count.EqualTo(7));
    }

    private const string Png = "data:image/png;base64,iVBORw0KGgo=";

    [Test]
    public void It_should_use_only_the_first_icon_given_for_an_app()
    {
        static string App(string name, string icon, string id) =>
            $$"""{"name": "{{name}}", "trigram": "TST", "icon": "{{icon}}", "servers": [{"id": "{{id}}", "name": "N", "population": 1, "expires": 1}]}""";
        var json = $$"""{"version": 1, "apps": [{{App("A", "", "1")}}, {{App("A", Png, "2")}}, {{App("A", "data:image/gif;base64,R0lGODlh", "3")}}, {{App("B", "/etc/passwd", "4")}}, {{App("B", Png, "5")}}]}""";

        var servers = ServerFile.ParseOrNull(json, []);

        Assert.That(servers!.Select(it => it.appIcon), Is.EqualTo(new[] { Png, Png, Png, null, null }));
    }

    [TestCase("/home/someone/icon.png")]
    [TestCase("file:///etc/passwd")]
    [TestCase("https://example.com/icon.png")]
    [TestCase("data:image/svg+xml;base64,PHN2Zz4=")]
    [TestCase("data:image/png;base64,R0lGODlh")]
    [TestCase("data:image/png;base64,not base64")]
    public void It_should_refuse_an_icon_which_is_not_an_embedded_image(string icon)
    {
        Assert.That(ServerFile.IconOrNull(icon), Is.Null);
    }

    [Test]
    public void It_should_refuse_a_big_icon()
    {
        var bytes = new byte[ServerFile.MaximumIconBytes + 1];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);

        Assert.That(ServerFile.IconOrNull("data:image/png;base64," + Convert.ToBase64String(bytes)), Is.Null);
        Assert.That(ServerFile.IconOrNull("data:image/png;base64," + Convert.ToBase64String(bytes[..^1])), Is.Not.Null);
    }

    [TestCase("http://example.com/a.png", true)]
    [TestCase("HTTPS://example.com/a.png", true)]
    [TestCase("file:///etc/passwd", false)]
    [TestCase("/etc/passwd", false)]
    [TestCase("\\\\host\\share\\a.png", false)]
    [TestCase("//host/share/a.png", false)]
    [TestCase("ftp://example.com/a.png", false)]
    [TestCase("data:image/png;base64,iVBORw0KGgo=", false)]
    [TestCase("javascript:alert(1)", false)]
    [TestCase("thumbcache://abc", false)]
    [TestCase("individualprofile://abc", false)]
    public void It_should_accept_only_http_and_https_thumbnails(string url, bool accepted)
    {
        Assert.That(ServerFile.ThumbnailOrNull(url, null), accepted ? Is.Not.Null : Is.Null);
    }

    [Test]
    public void It_should_filter_thumbnails()
    {
        Assert.That(ServerFile.ThumbnailOrNull("https://example.com/a(1).png", null), Is.EqualTo("https://example.com/a%281%29.png"));
        Assert.That(ServerFile.ThumbnailOrNull("file:///etc/passwd", null), Is.Null);
        Assert.That(ServerFile.ThumbnailOrNull("https://example.com/a.png", ServerFile.ParseHosts("EXAMPLE.com, other.org")), Is.Not.Null);
        Assert.That(ServerFile.ThumbnailOrNull("https://cdn.example.com/a.png", ["example.com"]), Is.Null);
        Assert.That(ServerFile.ThumbnailOrNull("https://example.com/a.png", []), Is.Null);
    }

    [Test]
    public void It_should_read_a_changed_file_after_a_quiet_second_or_five_seconds_at_most()
    {
        var start = DateTimeOffset.UnixEpoch;

        Assert.That(ServerFileMonitoring.Due(start, start), Is.EqualTo(start.AddSeconds(1)));
        Assert.That(ServerFileMonitoring.Due(start, start.AddSeconds(4.5)), Is.EqualTo(start.AddSeconds(5)));
    }

    [Test]
    public async Task It_should_show_expire_and_replace_servers()
    {
        var path = Path.GetTempFileName();
        try
        {
            var now = DateTimeOffset.FromUnixTimeSeconds(1000);
            var monitoring = new LiveStatusMonitoring();
            var viewer = new ServerFileMonitoring(monitoring, () => [new ServerFileSource(path, null)], () => now, watchChanges: false);
            ImmutableLiveSession Session() => monitoring.GetAllSessions().Single();

            System.IO.File.WriteAllText(path, File("""{"id": "a", "name": "N", "population": 5, "capacity": 10, "thumbnailUrl": "https://example.com/a.png", "expires": 1100}"""));
            await viewer.Update(true);
            Assert.That((Session().currentAttendance, Session().sessionCapacity, Session().customApp!.name), Is.EqualTo((5, 10, "Test")));
            var guid = Session().guid;

            System.IO.File.WriteAllText(path, File("""{"id": "a", "name": "N", "population": 6, "expires": 1100}"""));
            await viewer.Update(true);
            Assert.That((Session().guid, Session().currentAttendance, Session().sessionCapacity, Session().thumbnailUrl), Is.EqualTo((guid, 6, (int?)null, (string?)null)));

            System.IO.File.WriteAllText(path, "{");
            await viewer.Update(true);
            Assert.That(Session().currentAttendance, Is.EqualTo(6));

            now = DateTimeOffset.FromUnixTimeSeconds(1100);
            await viewer.Update(false);
            Assert.That(Session().currentAttendance, Is.EqualTo(0));
        }
        finally
        {
            System.IO.File.Delete(path);
        }
    }
}
