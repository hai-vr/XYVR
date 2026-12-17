namespace XYVR.UI.Terminal;

/// Per-app names, links and labels. Mirrors ui-frontend/src/src/supported-apps.tsx and the English locale.
internal static class Apps
{
    public static string Short(string namedApp) => namedApp switch
    {
        "Resonite" => "RES",
        "VRChat" => "VRC",
        "ChilloutVR" => "CVR",
        "Cluster" => "CLU",
        "GenericServerViewer" => "BAS",
        _ => "???"
    };

    public static Color ColorOf(string namedApp) => namedApp switch
    {
        "Resonite" => Color.Yellow,
        "VRChat" => Color.Cyan,
        "ChilloutVR" => Color.ChilloutVR,
        "Cluster" => Color.Green,
        "GenericServerViewer" or "Basis servers" => Color.Red,
        _ => Color.Gray
    };

    public static string Short(Session session) => session.customApp is { } app
        ? app.trigram
        : Short(session.namedApp);

    public static Color ColorOf(Session session) => session.customApp is { } app
        ? Hex(app.color) ?? Color.Gray
        : ColorOf(session.namedApp);

    // "#RGB" or "#RRGGBB"
    private static Color? Hex(string? color)
    {
        if (color is not { Length: 4 or 7 }) return null;
        var digits = color.Length == 4 ? string.Concat(color[1..].Select(c => $"{c}{c}")) : color[1..];
        return int.TryParse(digits, System.Globalization.NumberStyles.HexNumber, null, out var value) ? (Color)(Palette.Rgb | value) : null;
    }

    public static string? SessionLink(Session session)
    {
        var id = session.inAppSessionIdentifier;
        switch (session.namedApp)
        {
            case "Resonite":
                return $"https://api.resonite.com/open/session/{id}";
            case "VRChat":
                var separator = id.IndexOf(':');
                return separator == -1
                    ? $"https://vrchat.com/home/launch?worldId={id}"
                    : $"https://vrchat.com/home/launch?worldId={id[..separator]}&instanceId={id[(separator + 1)..]}";
            case "Cluster":
                return $"https://cluster.mu/w/s/{session.supplementalIdentifier}/entry";
            default:
                return session.webUrl;
        }
    }

    public static string? ProfileLink(Account account) => account.namedApp switch
    {
        "VRChat" => $"https://vrchat.com/home/user/{account.inAppIdentifier}",
        "ChilloutVR" => $"https://hub.chilloutvr.net/social/profile?guid={account.inAppIdentifier}",
        _ => null
    };

    // VRChat doesn't let applications make the game join, it only lets you invite yourself.
    public static string JoinVerb(string namedApp) => namedApp == "VRChat" ? "Invite myself" : "Join in the game";

    private static readonly (string marker, string label)[] AccessLevels =
    [
        ("VRCPublic", "Public"), ("VRCInvitePlus", "Invite+"), ("VRCInvite", "Invite"), ("VRCFriends", "Friends"),
        ("VRCFriendsPlus", "Friends+"), ("VRCGroup", "Group"), ("VRCGroupPublic", "Group Public"), ("VRCGroupPlus", "Group+"),
        ("ResoniteAnyone", "Anyone"), ("ResoniteRegisteredUsers", "Registered Users"), ("ResoniteContactsPlus", "Contacts+"),
        ("ResoniteContacts", "Contacts"), ("ResoniteLAN", "LAN"), ("ResonitePrivate", "Private"),
        ("CVRPublic", "Public"), ("CVRFriendsOfFriends", "Friends of Friends"), ("CVRFriends", "Friends Only"), ("CVRGroup", "Members Only"),
        ("CVREveryoneCanInvite", "Everyone Can Invite"), ("CVROwnerMustInvite", "Owner Must Invite"),
        ("CVRGroupPlus", "Friends of Members"), ("CVRGroupPublic", "Group Public"), ("ClusterEvent", "Event")
    ];

    public static string AccessLevel(Session session)
    {
        var label = AccessLevels.FirstOrDefault(it => session.markers.Contains(it.marker)).label ?? "";
        if (session.markers.Contains("ResoniteHeadless")) label = $"{label} (headless)".Trim();
        if (session.ageGated == true) label = $"{label} 18+".Trim();
        return label;
    }

    public static int StatusPriority(string? status) => status switch
    {
        "ResoniteSociable" or "VRChatJoinMe" => 1,
        "Online" => 2,
        "ResoniteAway" or "VRChatAskMe" => 3,
        "ResoniteBusy" or "VRChatDND" => 4,
        "Indeterminate" => 6,
        _ => 5
    };

    public static (string symbol, Color color) StatusSymbol(string? status, bool inKnownSession) => status switch
    {
        "Online" => ("●", inKnownSession ? Color.Green : Color.Yellow),
        "ResoniteSociable" or "VRChatJoinMe" => ("■", inKnownSession ? Color.Blue : Color.Cyan),
        "ResoniteBusy" or "VRChatDND" => ("⊘", Color.Red),
        "ResoniteAway" => ("◐", Color.Yellow),
        "VRChatAskMe" => ("◆", Color.Yellow),
        _ => ("○", Color.Gray)
    };

    public static string StatusText(string? status, bool inKnownSession) => status switch
    {
        "Online" => inKnownSession ? "Online" : "Online (Private)",
        "ResoniteSociable" => "Sociable",
        "VRChatJoinMe" => inKnownSession ? "Join Me" : "Join Me (Private)",
        "ResoniteBusy" => "Busy",
        "VRChatDND" => "Do Not Disturb",
        "ResoniteAway" => inKnownSession ? "Away" : "Away (Private)",
        "VRChatAskMe" => "Ask Me",
        null or "Offline" or "Indeterminate" => "Offline",
        _ => status
    };
}
