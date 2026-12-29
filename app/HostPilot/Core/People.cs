using System.Security.Cryptography;
using System.Text;

namespace HostPilot.Core;

/// <summary>
/// Who may use this HostPilot from another device: the host's own phone, and helpers. Nobody, until the host adds
/// someone. Each person gets a role and the servers they may touch. They sign in with a link that works once; after
/// that their device keeps a key of its own. Only hashes of links and keys are saved, so people.json lets nobody in.
/// </summary>
public sealed class People
{
    public const string Friend = "friend", Watch = "watch", Helper = "helper", Manager = "manager";
    /// <summary>Weakest first: each role can do what the ones before it can. A friend only gets the player page (<see cref="FriendPage"/>).</summary>
    public static readonly string[] Roles = [Friend, Watch, Helper, Manager];
    static readonly TimeSpan LinkLife = TimeSpan.FromDays(2);

    public sealed class Device
    {
        public string Hash { get; set; } = "";
        public string Name { get; set; } = "";
        public DateTime LastSeen { get; set; }
        public string From { get; set; } = "";
    }

    public sealed class Person
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string Role { get; set; } = Watch;
        /// <summary>The servers they see, or null for all of them (new ones too).</summary>
        public List<string>? Servers { get; set; }
        /// <summary>What they're called in the game, when the host said so: for their own numbers on the player page.</summary>
        public string? Player { get; set; }
        public string? LinkHash { get; set; }
        public DateTime LinkUntil { get; set; }
        public List<Device> Devices { get; set; } = [];

        public bool Can(string role) => Array.IndexOf(Roles, Role) >= Array.IndexOf(Roles, role);
        public bool Sees(string server) => Servers == null || Servers.Contains(server);
        public bool HasLink => LinkHash != null && LinkUntil > DateTime.UtcNow;
    }

    public sealed record Act(DateTime At, string Who, string What, string Server);

    sealed class Saved
    {
        public bool HomeWifi { get; set; }
        public int Port { get; set; } = 5870;
        public List<Person> List { get; set; } = [];
        public List<Act> Acts { get; set; } = [];
    }

    readonly string _file;
    readonly object _gate = new();
    readonly Saved _saved;
    /// <summary>Raised after a change that decides whether, or where, HostPilot listens.</summary>
    public event Action? Changed;

    public People(string? file = null)
    {
        _file = file ?? Path.Combine(Paths.Root, "people.json");
        _saved = Json.ReadOrSetAside<Saved>(_file) ?? new();
        // A file edited by hand can't invent a role that beats every check.
        foreach (var p in _saved.List.Where(p => !Roles.Contains(p.Role))) p.Role = Watch;
    }

    public bool Any { get { lock (_gate) return _saved.List.Count > 0; } }
    public int Port { get { lock (_gate) return _saved.Port; } }
    public bool HomeWifi { get { lock (_gate) return _saved.HomeWifi; } }

    /// <summary>What the host's panel shows. Never a hash.</summary>
    public object View()
    {
        lock (_gate)
            return new
            {
                _saved.HomeWifi,
                People = _saved.List.Select(p => new
                {
                    p.Id, p.Name, p.Role, p.Player, Servers = p.Servers?.ToArray(), LinkUntil = p.HasLink ? p.LinkUntil : (DateTime?)null,
                    Devices = p.Devices.Select(d => new { d.Name, d.LastSeen, d.From }).ToArray(),
                }).ToArray(),
                Acts = _saved.Acts.AsEnumerable().Reverse().Take(30).ToArray(),
            };
    }

    /// <summary>Adds someone and returns their one-time code.</summary>
    public string Add(string? name, string? role, List<string>? servers, string? player = null)
    {
        var p = new Person { Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant() };
        Set(p, name, role, servers, player);
        string code;
        lock (_gate)
        {
            if (_saved.List.Count >= 50) throw new InvalidOperationException("That's 50 people. Remove someone first.");
            _saved.List.Add(p);
            code = NewLink(p);
            Save();
        }
        Changed?.Invoke();
        return code;
    }

    public void Update(string id, string? name, string? role, List<string>? servers, string? player = null)
    {
        lock (_gate) { Set(Find(id), name, role, servers, player); Save(); }
    }

    static void Set(Person p, string? name, string? role, List<string>? servers, string? player)
    {
        name = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name.Length is 0 or > 30) throw new InvalidOperationException("Give them a name of up to 30 characters.");
        if (role == null || !Roles.Contains(role)) throw new InvalidOperationException("Pick what they can do.");
        if (servers is { Count: 0 }) throw new InvalidOperationException("Pick at least one server.");
        player = player?.Trim() is { Length: > 0 } given ? given : null;
        if (player != null && !PlayerLines.IsName(player)) throw new InvalidOperationException("That isn't a Minecraft name. Leave it empty if you don't know it.");
        (p.Name, p.Role, p.Servers, p.Player) = (name, role, servers?.Distinct().ToList(), player);
    }

    /// <summary>Everyone who sees this server, for who's coming to a game night. Managers are left out: that is often the host's own phone.</summary>
    public List<(string Id, string Name)> Names(string server)
    {
        lock (_gate) return [.. _saved.List.Where(p => p.Role != Manager && p.Sees(server)).Select(p => (p.Id, p.Name))];
    }

    /// <summary>A new one-time code for someone, for another device. An older unused one stops working.</summary>
    public string Link(string id)
    {
        lock (_gate) { var code = NewLink(Find(id)); Save(); return code; }
    }

    static string NewLink(Person p)
    {
        var secret = Key();
        (p.LinkHash, p.LinkUntil) = (Hash(secret), DateTime.UtcNow + LinkLife);
        return $"{p.Id}.{secret}";
    }

    /// <summary>Signs every device of theirs out, at once. An unused link stops working too.</summary>
    public void SignOut(string id)
    {
        lock (_gate) { var p = Find(id); p.Devices.Clear(); p.LinkHash = null; Save(); }
    }

    public void Remove(string id)
    {
        lock (_gate) { _saved.List.Remove(Find(id)); Save(); }
        Changed?.Invoke();
    }

    public void AllowHomeWifi(bool on)
    {
        lock (_gate) { _saved.HomeWifi = on; Save(); }
        Changed?.Invoke();
    }

    /// <summary>Swaps a one-time code for a device's own key. Null when the code is wrong, used or too old.</summary>
    public string? SignIn(string? code, string device, string from)
    {
        lock (_gate)
        {
            if (Split(code) is not var (p, secret) || !p.HasLink || !Same(p.LinkHash, secret)) return null;
            p.LinkHash = null; // used
            var key = Key();
            p.Devices.Add(new() { Hash = Hash(key), Name = device, From = from, LastSeen = DateTime.UtcNow });
            // Ten devices each: the one that's been away longest goes first.
            while (p.Devices.Count > 10) p.Devices.Remove(p.Devices.MinBy(d => d.LastSeen)!);
            Save();
            return $"{p.Id}.{key}";
        }
    }

    /// <summary>Who a device's key belongs to, right now: a removed person or changed role counts from the next request.</summary>
    public Person? Who(string? key, string from)
    {
        lock (_gate)
        {
            if (Split(key) is not var (p, secret)) return null;
            if (p.Devices.FirstOrDefault(d => Same(d.Hash, secret)) is not { } d) return null;
            // Saved now and then, not on every look.
            if (d.From != from || DateTime.UtcNow - d.LastSeen > TimeSpan.FromMinutes(5))
            {
                (d.LastSeen, d.From) = (DateTime.UtcNow, from);
                try { Save(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* "last seen" isn't worth turning them away for */ }
            }
            return new() { Id = p.Id, Name = p.Name, Role = p.Role, Servers = p.Servers, Player = p.Player };
        }
    }

    public void SignOutDevice(string? key)
    {
        lock (_gate)
            if (Split(key) is var (p, secret) && p.Devices.RemoveAll(d => Same(d.Hash, secret)) > 0) Save();
    }

    /// <summary>Remembers what someone did, for the host to look back on.</summary>
    public void Note(Person who, string what, string server)
    {
        lock (_gate)
        {
            _saved.Acts.Add(new(DateTime.UtcNow, who.Name, what, server));
            if (_saved.Acts.Count > 200) _saved.Acts.RemoveRange(0, _saved.Acts.Count - 200);
            Save();
        }
    }

    Person Find(string id) => _saved.List.FirstOrDefault(p => p.Id == id) ?? throw new KeyNotFoundException("That person isn't on the list any more.");

    (Person, string)? Split(string? key)
    {
        if (key is not { Length: > 9 and < 200 } || key[8] != '.') return null;
        return _saved.List.FirstOrDefault(p => p.Id == key[..8]) is { } p ? (p, key[9..]) : null;
    }

    static string Key() => Convert.ToHexString(RandomNumberGenerator.GetBytes(20)).ToLowerInvariant();
    // The keys are 160 random bits, so a plain hash is enough: there's nothing to guess from it.
    static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));
    static bool Same(string? hash, string secret) =>
        hash != null && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(Hash(secret)));

    void Save() => Json.Write(_file, _saved);
}
