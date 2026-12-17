using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace XYVR.Core;

/// A file of the server viewer: servers reported by an external program.
public static partial class ServerFile
{
    public const int Version = 1;
    public const long MaximumBytes = 4 * 1024 * 1024;
    private const int MaximumTextLength = 200;
    private const int MaximumUrlLength = 2000;
    public const int MaximumIconBytes = 64 * 1024;

    public sealed record Server(string appName, string appTrigram, string? appColor,
        string id, string name, int population, int? capacity, string? thumbnail, long expires, string? displayAddress = null, string? joinUrl = null, string? webUrl = null, string? appIcon = null);

    /// Entries that are not usable are left out, and described in problems.
    /// Returns null if the file as a whole can't be read: not JSON, or not this version of the format.
    public static IReadOnlyList<Server>? ParseOrNull(string json, List<string> problems, List<string>? appNames = null)
    {
        JObject root;
        try
        {
            using var reader = new JsonTextReader(new StringReader(json)) { DateParseHandling = DateParseHandling.None };
            root = JObject.Load(reader);
            if (reader.Read()) throw new JsonReaderException("There is something after the end of the object.");
        }
        catch (JsonException e)
        {
            problems.Add($"Not a JSON object: {e.Message}");
            return null;
        }

        if (Integer(root["version"]) != Version)
        {
            problems.Add($"\"version\" must be {Version}.");
            return null;
        }

        if (root["apps"] is not JArray apps)
        {
            problems.Add("\"apps\" must be an array.");
            return null;
        }

        var servers = new List<Server>();
        var seen = new HashSet<(string, string)>();
        // Only the first icon given for an app name counts, whether or not it turns out to be usable.
        var icons = new Dictionary<string, string?>();
        foreach (var app in apps)
        {
            if (app is not JObject || Text(app["name"]) is not { } appName || app["servers"] is not JArray entries)
            {
                problems.Add("Skipped an app which lacks \"name\" or \"servers\".");
                continue;
            }

            var trigram = String(app["trigram"]);
            if (trigram == null || !Trigram().IsMatch(trigram))
            {
                problems.Add($"Skipped {appName}: \"trigram\" is required, and must be 3 letters or digits.");
                continue;
            }

            if (appNames != null && !appNames.Contains(appName)) appNames.Add(appName);

            var color = String(app["color"]);
            if (color != null && !HexColor().IsMatch(color))
            {
                problems.Add($"{appName}: \"color\" must be #RGB or #RRGGBB.");
                color = null;
            }

            if (!icons.ContainsKey(appName) && String(app["icon"]) is { Length: > 0 } icon)
            {
                icons[appName] = IconOrNull(icon);
                if (icons[appName] == null) problems.Add($"{appName}: \"icon\" must be a data: URI of a PNG, JPEG, WebP or GIF of at most {MaximumIconBytes / 1024} KiB.");
            }

            foreach (var entry in entries)
            {
                if (entry is not JObject
                    || Text(entry["id"]) is not { } id
                    || Text(entry["name"]) is not { } name
                    || Integer(entry["population"]) is not (>= 0 and <= int.MaxValue and var population)
                    || Integer(entry["expires"]) is not { } expires)
                {
                    problems.Add($"{appName}: skipped a server which lacks \"id\", \"name\", \"population\" or \"expires\".");
                    continue;
                }

                if (!seen.Add((appName, id)))
                {
                    problems.Add($"{appName}: skipped a second server with the id \"{id}\".");
                    continue;
                }

                var capacity = Integer(entry["capacity"]) is > 0 and <= int.MaxValue and var max ? (int?)max : null;
                servers.Add(new Server(appName, trigram, color, id, name,
                    (int)population, capacity, String(entry["thumbnailUrl"]), expires, Text(entry["displayAddress"]),
                    JoinUrlOrNull(String(entry["joinUrl"])), WebUrlOrNull(String(entry["webUrl"]))));
            }
        }

        return servers.Select(server => server with { appIcon = icons.GetValueOrDefault(server.appName) }).ToList();
    }

    /// An address which the Join button may hand to the operating system: any protocol but file.
    public static string? JoinUrlOrNull(string? url)
    {
        if (url == null || url.Length > MaximumUrlLength || url.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme == Uri.UriSchemeFile) return null;

        // Paths are also read as addresses. Only what spells out its protocol is accepted.
        return uri.Scheme.Length > 1 && url.StartsWith(uri.Scheme + ":", StringComparison.OrdinalIgnoreCase) ? url : null;
    }

    /// The address of a web page about a server: http or https.
    public static string? WebUrlOrNull(string? url)
    {
        if (url == null || url.Length > MaximumUrlLength) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;

        return uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp ? uri.AbsoluteUri : null;
    }

    /// The icon as it may be given to the user interface, or null if it is not an image embedded as a data: URI.
    /// Paths and addresses are not accepted, so that a server file can't make XYVR open anything.
    public static string? IconOrNull(string icon)
    {
        var match = DataImage().Match(icon);
        if (!match.Success) return null;

        var base64 = match.Groups[2].Value;
        if (base64.Length > (MaximumIconBytes + 2) / 3 * 4) return null;

        var bytes = new byte[base64.Length];
        if (!Convert.TryFromBase64String(base64, bytes, out var length) || length > MaximumIconBytes) return null;

        ReadOnlySpan<byte> image = bytes.AsSpan(0, length);
        var isOfItsType = match.Groups[1].Value switch
        {
            "png" => image.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }),
            "jpeg" => image.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }),
            "gif" => image.StartsWith("GIF87a"u8) || image.StartsWith("GIF89a"u8),
            "webp" => image.Length >= 12 && image.StartsWith("RIFF"u8) && image[8..].StartsWith("WEBP"u8),
            _ => false
        };
        return isOfItsType ? icon : null;
    }

    /// Like ParseOrNull, for a file on disk.
    public static IReadOnlyList<Server>? ReadOrNull(string path, List<string> problems, List<string>? appNames = null)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) problems.Add("There is no such file.");
            else if (file.LinkTarget == null && file.Length > MaximumBytes) problems.Add("The file is too big.");
            else return ParseOrNull(File.ReadAllText(path), problems, appNames);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problems.Add(e.Message);
        }

        return null;
    }

    /// What a file holds right now, to be shown with its connection: the apps in it, and what is wrong with it, if anything.
    public static (string[] appNames, string? problem) Describe(string path)
    {
        var problems = new List<string>();
        var appNames = new List<string>();
        ReadOrNull(path, problems, appNames);
        return (appNames.ToArray(), problems.Count > 0 ? string.Join(" ", problems.Take(3)) : null);
    }

    /// The address of a thumbnail as it may be given to the user interface, or null if it must not be loaded.
    /// With a list of allowed hosts, only those exact host names are accepted; with no list, any host is.
    public static string? ThumbnailOrNull(string? url, IReadOnlyCollection<string>? allowedHosts)
    {
        if (url == null || url.Length > MaximumUrlLength) return null;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) return null;
        if (allowedHosts != null && !allowedHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase)) return null;

        // The address ends up inside url(...) in a style sheet.
        return uri.AbsoluteUri.Replace("(", "%28").Replace(")", "%29").Replace("'", "%27").Replace("\"", "%22");
    }

    /// Reads a list of host names as typed by a person, separated by spaces or commas.
    public static string[] ParseHosts(string hosts) => hosts
        .Split([' ', ',', ';', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Select(host => Uri.TryCreate(host.Contains("://") ? host : $"https://{host}", UriKind.Absolute, out var uri) ? uri.IdnHost.ToLower(CultureInfo.InvariantCulture) : "")
        .Where(host => host != "")
        .Distinct()
        .ToArray();

    /// The full path of a file as typed by a person, or null if it is not a full path.
    public static string? PathOrNull(string path)
    {
        var result = path.Trim().Trim('"', '\'');
        if (result.StartsWith("~/") || result.StartsWith("~\\"))
        {
            result = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), result[2..]);
        }

        return Path.IsPathFullyQualified(result) && Path.GetFileName(result) != "" ? Path.GetFullPath(result) : null;
    }

    private static string? String(JToken? token) => token?.Type == JTokenType.String ? token.Value<string>() : null;

    private static string? Text(JToken? token)
    {
        if (String(token)?.Trim() is not { Length: > 0 } text) return null;
        return text.Length > MaximumTextLength ? text[..MaximumTextLength] : text;
    }

    private static long? Integer(JToken? token)
    {
        // Programs often write timestamps with a fraction.
        if (token?.Type is not (JTokenType.Integer or JTokenType.Float)) return null;
        var value = token.ToObject<double>();
        return double.IsFinite(value) && Math.Abs(value) < 1e15 ? (long)Math.Floor(value) : null;
    }

    [GeneratedRegex(@"\A[\p{L}\p{Nd}]{3}\z")]
    private static partial Regex Trigram();

    [GeneratedRegex(@"\Adata:image/(png|jpeg|gif|webp);base64,([A-Za-z0-9+/]+={0,2})\z")]
    private static partial Regex DataImage();

    [GeneratedRegex(@"\A#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})\z")]
    private static partial Regex HexColor();
}
