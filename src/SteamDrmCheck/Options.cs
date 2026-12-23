namespace SteamDrmCheck;

public sealed class Options
{
    public string? SteamPath, SteamId, ApiKey, OutFile, EpicManifests, Login;
    public List<string> AmazonLibraries = new();
    public List<string> GogLibraries = new();
    public HashSet<Store> Stores = new() { Store.Steam, Store.Epic, Store.Gog, Store.Amazon };
    public bool InstalledOnly, Offline, NoUpdate, NoPause, Help, Forget;

    public const string Usage = """
        SteamDrmCheck - which of your Steam, Epic, GOG and Amazon games need their launcher to run?

        Usage: SteamDrmCheck.exe              full-screen app (controller, touch, mouse)
               SteamDrmCheck.exe [options]    text mode in a console window

          --login qr|key           How to connect to Steam for games you haven't installed
                                   (asked if not given; the choice can be remembered)
          --api-key <key>          Steam Web API key (or set STEAM_API_KEY); not saved
          --forget                 Remove the saved Steam login (key or QR sign-in) and exit
          --steam-id <id>          SteamID64 to check (default: the last account logged in)
          --steam-path <folder>    Steam folder, if it isn't found automatically
          --epic-manifests <dir>   Epic launcher's Manifests folder, if not the default
          --gog-library <dir>      A folder of GOG games (repeatable)
          --amazon-library <dir>   An Amazon Games library folder (repeatable)
          --stores steam,epic,amazon   Only check these stores
          --installed-only         Skip Steam games that aren't installed
          --offline                No internet: file checks on installed games only
          --out <file.csv>         Where to save the list (default: Desktop\drm_check.csv)
          --no-update              Don't check GitHub for a newer version
          --no-pause               Don't wait for Enter at the end
          --help                   Show this

        Options can also be written -SteamPath, --steam-path or --steam-path=value.
        """;

    /// <summary>"--steam-path", "-SteamPath", "/steampath" → "steampath".</summary>
    public static string Normalize(string arg)
    {
        var eq = arg.IndexOf('=');
        if (eq > 0) arg = arg[..eq];
        return arg.TrimStart('-', '/').Replace("-", "").ToLowerInvariant();
    }

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            var raw = args[i];
            string? inline = null;
            var eq = raw.IndexOf('=');
            if (eq > 0) { inline = raw[(eq + 1)..]; raw = raw[..eq]; }
            var name = Normalize(raw);
            string Value()
            {
                if (inline != null) return inline;
                if (i + 1 >= args.Length) throw new ArgumentException($"{args[i]} needs a value");
                return args[++i];
            }
            switch (name)
            {
                case "apikey": o.ApiKey = Value(); break;
                case "login":
                    o.Login = Value().ToLowerInvariant() switch
                    {
                        "qr" => "qr",
                        "key" or "apikey" => "key",
                        var x => throw new ArgumentException($"unknown login '{x}' (use qr or key)"),
                    };
                    break;
                case "forget": o.Forget = true; break;
                case "steamid": o.SteamId = Value(); break;
                case "steampath": o.SteamPath = Value(); break;
                case "epicmanifests": o.EpicManifests = Value(); break;
                case "amazonlibrary": o.AmazonLibraries.Add(Value()); break;
                case "goglibrary": o.GogLibraries.Add(Value()); break;
                case "out": case "outfile": o.OutFile = Value(); break;
                case "stores":
                    o.Stores.Clear();
                    foreach (var s in Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        o.Stores.Add(s.ToLowerInvariant() switch
                        {
                            "steam" => Store.Steam,
                            "epic" => Store.Epic,
                            "gog" => Store.Gog,
                            "amazon" => Store.Amazon,
                            _ => throw new ArgumentException($"unknown store '{s}' (use steam, epic, gog, amazon)"),
                        });
                    break;
                case "installedonly": o.InstalledOnly = true; break;
                case "offline": o.Offline = true; break;
                case "noupdate": o.NoUpdate = true; break;
                case "nopause": o.NoPause = true; break;
                case "help": case "h": case "?": o.Help = true; break;
                case "gui": break; // handled in Main
                default: throw new ArgumentException($"unknown option {args[i]}");
            }
        }
        return o;
    }
}
