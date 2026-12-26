using System.Security.Cryptography;
using System.Text;

namespace HostPilot.Core;

/// <summary>
/// The owner's other computers: who may open the whole panel from another PC, for a HostPilot that runs on a spare PC.
/// Nobody, until the owner makes a link on the machine itself. A link works once and for an hour; after that the
/// computer keeps a key of its own. Only hashes are saved. Helpers and phones are something else: see People.
/// </summary>
public sealed class Owners
{
    public static readonly TimeSpan LinkLife = TimeSpan.FromHours(1);

    public sealed class Device
    {
        public string Id { get; set; } = "";
        public string Hash { get; set; } = "";
        public string Name { get; set; } = "";
        public DateTime LastSeen { get; set; }
        public string From { get; set; } = "";
    }

    sealed class Saved
    {
        /// <summary>May the panel open on the home network, or only through a VPN?</summary>
        public bool Home { get; set; }
        public List<Device> Devices { get; set; } = [];
    }

    /// <summary>In a file of its own, so "hostpilot link" can make one while HostPilot runs in the background.</summary>
    sealed class Link
    {
        public string Hash { get; set; } = "";
        public DateTime Until { get; set; }
        /// <summary>Made with "--home": the panel may open on the home network from now on.</summary>
        public bool Home { get; set; }
    }

    readonly string _file, _linkFile;
    readonly object _gate = new();
    readonly Saved _saved;
    /// <summary>Raised after a change that decides whether, or where, HostPilot listens.</summary>
    public event Action? Changed;

    public Owners(string? folder = null)
    {
        _file = Path.Combine(folder ?? Paths.Root, "owner-devices.json");
        _linkFile = LinkFile(folder);
        _saved = Json.ReadOrSetAside<Saved>(_file) ?? new();
    }

    static string LinkFile(string? folder) => Path.Combine(folder ?? Paths.Root, "owner-link.json");

    /// <summary>A new one-time code. An older unused one stops working.</summary>
    public static string NewLink(bool home = false, string? folder = null)
    {
        var code = Key();
        Json.Write(LinkFile(folder), new Link { Hash = Hash(code), Until = DateTime.UtcNow + LinkLife, Home = home });
        return code;
    }

    Link? Waiting()
    {
        if (!File.Exists(_linkFile)) return null;
        try { return Json.Read<Link>(_linkFile) is { Hash.Length: > 0 } l && l.Until > DateTime.UtcNow && l.Until < DateTime.UtcNow + LinkLife * 2 ? l : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>Is there a computer to let in, or a link waiting for one?</summary>
    public bool Any { get { lock (_gate) return _saved.Devices.Count > 0 || Waiting() != null; } }
    /// <summary>A link made with "--home" says yes to the home network, and that stays once it's been used.</summary>
    public bool Home { get { lock (_gate) return _saved.Home || Waiting() is { Home: true }; } }

    /// <summary>What the panel shows. Never a hash.</summary>
    public object View(string? key)
    {
        lock (_gate)
            return new
            {
                _saved.Home, LinkUntil = Waiting()?.Until,
                Devices = _saved.Devices.Select(d => new { d.Id, d.Name, d.LastSeen, d.From, This = key != null && Same(d.Hash, key) }).ToArray(),
            };
    }

    /// <summary>Swaps a one-time code for a computer's own key. Null when the code is wrong, used or too old.</summary>
    public string? SignIn(string? code, string device, string from)
    {
        string key;
        lock (_gate)
        {
            if (code is not { Length: > 9 and < 200 } || Waiting() is not { } link || !Same(link.Hash, code)) return null;
            File.Delete(_linkFile); // used. If it can't be deleted it isn't used up, so nobody gets in on it.
            key = Key();
            _saved.Home |= link.Home;
            _saved.Devices.Add(new() { Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant(), Hash = Hash(key), Name = device, From = from, LastSeen = DateTime.UtcNow });
            while (_saved.Devices.Count > 10) _saved.Devices.Remove(_saved.Devices.MinBy(d => d.LastSeen)!);
            Save();
        }
        Changed?.Invoke();
        return key;
    }

    /// <summary>Is this one of the owner's computers, right now? One that was signed out isn't, from its next request on.</summary>
    public bool Knows(string? key, string from)
    {
        if (key is not { Length: > 9 and < 200 }) return false;
        lock (_gate)
        {
            if (_saved.Devices.FirstOrDefault(d => Same(d.Hash, key)) is not { } d) return false;
            if (d.From != from || DateTime.UtcNow - d.LastSeen > TimeSpan.FromMinutes(5)) // saved now and then, not on every look
            {
                (d.LastSeen, d.From) = (DateTime.UtcNow, from);
                try { Save(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* "last seen" isn't worth turning them away for */ }
            }
            return true;
        }
    }

    public void SignOut(string id)
    {
        lock (_gate)
        {
            if (_saved.Devices.RemoveAll(d => d.Id == id) == 0) throw new KeyNotFoundException("That computer is signed out already.");
            Save();
        }
        Changed?.Invoke();
    }

    public void AllowHome(bool on)
    {
        lock (_gate)
        {
            // A waiting link that says yes to the home network would keep it open after a no.
            if (!on && Waiting() is { Home: true }) File.Delete(_linkFile);
            _saved.Home = on;
            Save();
        }
        Changed?.Invoke();
    }

    static string Key() => Convert.ToHexString(RandomNumberGenerator.GetBytes(20)).ToLowerInvariant();
    // 160 random bits, so a plain hash is enough: there's nothing to guess from it.
    static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    static bool Same(string hash, string secret) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(Hash(secret)));

    void Save() => Json.Write(_file, _saved);
}
