using HostPilot.Core;

namespace HostPilot.Tests;

/// <summary>The planned game night: what may be planned, who's coming, and what happens that evening.</summary>
public sealed class GameNightTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("hp-night-").FullName;
    readonly ServerManager _mgr = new(new Hub());
    readonly ServerInstance _s, _other;
    readonly GameNight _night;
    readonly People _people;
    static readonly DateTime Friday = new(2026, 12, 25, 20, 0, 0);

    public GameNightTests()
    {
        (_s, _other) = (Server("Survival"), Server("Creative"));
        _people = _mgr.People = new People(Path.Combine(_root, "people.json"));
        _night = Again();
    }

    public void Dispose()
    {
        if (Directory.Exists(Backups.Dir(_s))) Directory.Delete(Backups.Dir(_s), true);
        Directory.Delete(_root, true);
    }

    GameNight Again() => new(_mgr, Path.Combine(_root, "gamenight.json"));

    ServerInstance Server(string name)
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, name + Guid.NewGuid().ToString("n")[..6])).FullName;
        new ServerConfig { Name = name, McVersion = "1.21.4" }.Save(dir);
        return _mgr.Add(dir);
    }

    void Plan(bool weekly = false, ServerInstance? s = null) => _night.Make((s ?? _s).Id, "2026-12-25T20:00", weekly, Friday.AddDays(-3));

    [Fact]
    public void OnlyATimeThatCanStillComeIsPlanned()
    {
        foreach (var (server, at) in new[] { ("nope", "2026-12-25T20:00"), (_s.Id, "tomorrow"), (_s.Id, null), (_s.Id, "2026-12-22T19:00"), (_s.Id, "2027-06-01T20:00") })
            Assert.Throws<InvalidOperationException>(() => _night.Make(server, at, false, Friday.AddDays(-3)));
        Assert.Null(_night.Next);
        Plan();
        Assert.Equal(Friday, Again().Next!.At); // still planned after HostPilot was closed
        _night.Cancel();
        Assert.Null(Again().Next);
    }

    [Fact]
    public void FriendsSayWhetherTheyreComing()
    {
        string Add(string name, List<string>? servers = null) => _people.Add(name, People.Friend, servers).Split('.')[0];
        People.Person Who(string id, List<string>? servers = null) => new() { Id = id, Servers = servers };
        var (mia, rob, eve) = (Add("Mia"), Add("Rob"), Add("Eve", [_other.Id]));
        Plan();
        _night.Answer(Who(mia), true);
        _night.Answer(Who(rob), false);
        Assert.Throws<InvalidOperationException>(() => _night.Answer(Who(eve, [_other.Id]), true)); // not a server Eve sees
        var host = System.Text.Json.JsonSerializer.Serialize(_night.View());
        Assert.Contains("\"Coming\":[\"Mia\"],\"Away\":[\"Rob\"],\"Open\":[]", host);
        Assert.DoesNotContain("Eve", host);
        Assert.Contains("\"Coming\":[],\"Away\":[\"Rob\"]", System.Text.Json.JsonSerializer.Serialize(_night.View(Who(mia)))); // your own answer is "you" on your own page
        Assert.Null(_night.View(Who(eve, [_other.Id])));

        _night.Make(_s.Id, "2026-12-25T21:00", false, Friday.AddDays(-3)); // an hour later, the same evening
        Assert.Equal(2, _night.Next!.Answers.Count);
        _night.Make(_s.Id, "2026-12-26T21:00", false, Friday.AddDays(-3));
        Assert.Empty(_night.Next!.Answers);
    }

    [Fact]
    public async Task ItBacksUpFirstAndSaysWhenTheServerDoesntStart()
    {
        Plan();
        await _night.MinuteAsync(Friday.AddMinutes(-16));
        Assert.Equal(0, _night.Next!.Done);
        await _night.MinuteAsync(Friday.AddMinutes(-15));
        Assert.Equal(1, _night.Next!.Done);
        Assert.Contains("before-game-night", Assert.Single(Directory.GetFiles(Backups.Dir(_s), "*.hpb")));
        await _night.MinuteAsync(Friday.AddMinutes(-11));
        Assert.Equal(1, _night.Next!.Done);
        using var busy = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Any, 0); // its port is taken, so it can't start
        busy.Start();
        File.WriteAllText(Path.Combine(_s.Dir, "server.properties"), $"server-port={((System.Net.IPEndPoint)busy.LocalEndpoint).Port}\n");
        await _night.MinuteAsync(Friday.AddMinutes(-10));
        Assert.Equal(2, _night.Next!.Done);
        Assert.NotNull(_night.Next.Problem);
        await _night.MinuteAsync(Friday.AddMinutes(-9));
        Assert.Single(Directory.GetFiles(Backups.Dir(_s), "*.hpb")); // once is enough
        await _night.MinuteAsync(Friday.AddHours(1));
        Assert.Null(_night.Next);
    }

    [Fact]
    public async Task AFriendsTurnIsNeverStartedHere()
    {
        _s.SetTurn(new WorldTurn(new string('a', 32), false, "Rob", DateTime.UtcNow, 1));
        Plan();
        await _night.MinuteAsync(Friday.AddMinutes(-5));
        Assert.Equal(0, _night.Next!.Done);
        Assert.Equal(_s.Turn!.NotNow, _night.Next.Problem);
        Assert.Equal(ServerState.Stopped, _s.State);
    }

    [Fact]
    public async Task AWeeklyOneComesBackAndAMissedOneIsLetGo()
    {
        Plan(weekly: true);
        _night.Answer(new() { Id = "a" }, true);
        await _night.MinuteAsync(Friday.AddDays(8)); // HostPilot was closed for a week
        Assert.Equal((Friday.AddDays(14), 0, 0), (_night.Next!.At, _night.Next.Answers.Count, _night.Next.Done));
        Assert.Empty(Directory.Exists(Backups.Dir(_s)) ? Directory.GetFiles(Backups.Dir(_s), "*.hpb") : []);
    }

    [Fact]
    public void TheServerAndThePcStayUpAroundTheStart()
    {
        Plan();
        Assert.Equal((false, true, true, false), (_night.Holds(_s, Friday.AddMinutes(-20)), _night.Holds(_s, Friday.AddMinutes(-5)), _night.Holds(_s, Friday.AddMinutes(30)), _night.Holds(_s, Friday.AddHours(2))));
        Assert.False(_night.Holds(_other, Friday));
        Assert.Equal((false, true, false), (_night.KeepsAwake(Friday.AddHours(-2)), _night.KeepsAwake(Friday.AddMinutes(-50)), _night.KeepsAwake(Friday.AddHours(1))));
    }
}
