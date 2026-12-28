using HostPilot.Core;
using static HostPilot.Core.StoryNotes;

using Xunit;

namespace HostPilot.Tests;

/// <summary>The book made from a server's notes, and what the AI may make of it.</summary>
[Collection("Ollama")] // one stand-in for the AI at a time
public class StoryTests
{
    static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("two", TimeSpan.FromHours(2), "two", "two");
    /// <summary>Local time on a day in March.</summary>
    static DateTime At(int day, int hour, int minute = 0) => new DateTime(2026, 3, day, 0, 0, 0, DateTimeKind.Utc).AddHours(hour - 2).AddMinutes(minute);
    static Note N(DateTime t, string k, string? who = null, string? text = null, string? by = null, bool pvp = false, bool big = false) => new(t, k, who, text, by, pvp, big);
    static string Short(Story.Chapter c) => string.Join(" | ", c.Beats.Select(b => $"{b.K} {string.Join("+", b.Who)}{(b.What == null ? "" : " " + b.What)}{(b.By == null ? "" : " by " + b.By)}{(b.Count > 1 ? " x" + b.Count : "")}{(b.First ? " !" : "")}"));

    static readonly List<Note> Evening =
    [
        N(At(1, 20), Start), N(At(1, 20, 1), Join, "Mia"), N(At(1, 20, 9), Join, "Tom"),
        N(At(1, 20, 20), Advancement, "Mia", "Stone Age"), N(At(1, 20, 21), Advancement, "Tom", "Stone Age"), N(At(1, 20, 25), Advancement, "Tom", "Getting Wood"), N(At(1, 20, 26), Advancement, "Mia", "Getting Wood"),
        N(At(1, 21), Death, "Tom", "Tom hit the ground too hard"), N(At(1, 21, 5), Death, "Tom", "Tom fell from a high place"), N(At(1, 21, 9), Death, "Tom", "Tom fell off a ladder"),
        N(At(1, 23), Advancement, "Mia", "Diamonds!"),
        N(At(2, 1), Leave, "Mia"), N(At(2, 1, 30), Leave, "Tom"), N(At(2, 1, 31), Stop),
    ];

    [Fact]
    public void AnEveningPastMidnightIsOneChapterWithTheSmallThingsMerged()
    {
        var c = Assert.Single(Story.Chapters(Evening, Zone));
        Assert.Equal(new DateOnly(2026, 3, 1), c.Day);
        Assert.Equal("arrive Mia+Tom | goal Mia+Tom Stone Age ! | goals Tom+Mia Getting Wood x2 | death Tom fall x3 ! | goal Mia Diamonds! ! | end Tom", Short(c));
        Assert.Equal(("start", "Tom", 329), (c.Title, c.A, c.Minutes));
        Assert.Equal([("Tom", 321, 3), ("Mia", 299, 0)], c.Players.Select(p => (p.Name, p.Minutes, p.Deaths)));
    }

    [Fact]
    public void FirstsCountOnceAndTheBiggestThingNamesTheDay()
    {
        var notes = Evening.Concat([
            N(At(3, 20), Join, "Mia"), N(At(3, 20, 5), Join, "Zoe"), N(At(3, 21), Advancement, "Zoe", "Diamonds!"), N(At(3, 21, 1), Advancement, "Mia", "Some Mod's Challenge", big: true), N(At(3, 22), Leave, "Zoe"), N(At(3, 22), Leave, "Mia"),
            N(At(20, 20), Join, "Tom"), N(At(20, 20, 30), Advancement, "Tom", "Free the End", big: true), N(At(20, 21), Leave, "Tom"),
            N(At(21, 20), Join, "Tom"), N(At(21, 21), Leave, "Tom")]).ToList();
        var book = Story.Chapters(notes, Zone);
        Assert.Equal([1, 2, 3, 4], book.Select(c => c.N));
        Assert.Equal("arrive Mia | new Zoe ! | goals Zoe Diamonds! | goal Mia Some Mod's Challenge ! | end Mia", Short(book[1]));
        Assert.Equal(("new", "Zoe"), (book[1].Title, book[1].A));
        Assert.Equal("back Tom x18 | goal Tom Free the End !", Short(book[2]));
        Assert.Equal(("goal", "Tom", "Free the End"), (book[2].Title, book[2].A, book[2].B));
        Assert.Equal(("alone", "Tom"), (book[3].Title, book[3].A));
    }

    [Fact]
    public void ADayWithoutPlayersHasNoChapter() =>
        Assert.Empty(Story.Chapters([N(At(1, 8), Start), N(At(1, 9), Crash), N(At(2, 8), Start), N(At(2, 9), Stop)], Zone));

    [Fact]
    public void ACrashEndsEveryonesTimeAndSeveralAreOne()
    {
        var c = Assert.Single(Story.Chapters([N(At(1, 20), Join, "Mia"), N(At(1, 21), Crash), N(At(1, 21, 1), Start), N(At(1, 21, 2), Join, "Mia"), N(At(1, 21, 32), Crash)], Zone));
        Assert.Equal("arrive Mia | crash  x2", Short(c));
        Assert.Equal(90, c.Players[0].Minutes);
    }

    [Fact]
    public void WhoeverIsStillOnIsOnUntilNow()
    {
        List<Note> notes = [N(At(1, 20), Join, "Mia")];
        Assert.Equal(0, Story.Chapters(notes, Zone)[0].Minutes); // the server is off: nobody knows how long
        Assert.Equal(45, Story.Chapters(notes, Zone, until: At(1, 20, 45))[0].Minutes);
        // Two days on end are two chapters.
        Assert.Equal(2, Story.Chapters([.. notes, N(At(2, 12), Death, "Mia", "Mia drowned"), N(At(2, 13), Leave, "Mia")], Zone).Count);
    }

    [Fact]
    public void PlayersCanBeLeftOut()
    {
        List<Note> notes = [.. Evening, N(At(2, 1, 40), Join, "Tom"), N(At(2, 1, 41), Death, "Tom", "Tom was slain by Mia", "Mia", pvp: true)];
        var c = Assert.Single(Story.Chapters(notes, Zone, ["mia"]));
        Assert.DoesNotContain("Mia", System.Text.Json.JsonSerializer.Serialize(c));
        Assert.Contains("goal Tom Stone Age !", Short(c));
    }

    [Theory]
    [InlineData("Tom tried to swim in lava to escape Zombie", "lava")]
    [InlineData("Tom fell out of the world", "void")]
    [InlineData("Tom was slain by Zombie using fell from", "slain")]
    [InlineData("Tom was blown up by Creeper", "blast")]
    [InlineData("Tom was shot by Skeleton", "shot")]
    [InlineData("Tom hugged a mod's new thing", "other")]
    [InlineData(null, "other")]
    public void KnowsWhatADeathWas(string? text, string cause) => Assert.Equal(cause, Story.Cause(text));

    [Fact]
    public void YearsOfNotesAreReadInAMoment()
    {
        var notes = Enumerable.Range(0, 100_000).Select(i => N(At(1, 0).AddMinutes(i * 10), (i % 4) switch { 0 => Join, 1 => Death, 2 => Advancement, _ => Leave }, "P" + i / 4 % 7, i % 4 == 1 ? "P fell from a high place" : "Thing " + i % 90)).ToList();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var book = Story.Chapters(notes, Zone);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
        Assert.All(book, c => Assert.InRange(c.Beats.Count, 1, 40));
    }

    // ---------- the storyteller ----------

    static string Facts => Storyteller.Facts(Story.Chapters(Evening, Zone)[0], Zone);

    [Fact]
    public void TheAiGetsOnlyTheFacts()
    {
        Assert.StartsWith("Players that day: Tom and Mia.", Facts);
        Assert.Contains("21:00: Tom died from a fall 3 times.", Facts);
        Assert.Contains("23:00: Mia got the advancement \"Diamonds!\", the first ever on this server.", Facts);
    }

    [Fact]
    public void WhatTheAiMadeUpIsThrownAway()
    {
        const string good = "Night fell, and Mia and Tom came online. Tom fell three times. At 23:00 Mia found Diamonds!";
        Assert.Equal(good, Storyteller.Check(good, Facts));
        Assert.Equal(good, Storyteller.Check("**" + good + "** Then Steve joined.", Facts)); // a name that isn't there
        foreach (var made in new[] { "Tom fell 17 times.", "Tom fell nine times.", "In March they built.", "The Nether opened.", "He was sad.", "Zorblax cheered.", "See https://example.com now.", "<b>Tom</b> fell.", "Tom fell and" })
            Assert.Equal(good, Storyteller.Check(good + " " + made, Facts));
        Assert.Null(Storyteller.Check("Steve found 12 emeralds. Alex cried. Bob built a castle. Tom fell.", Facts));
        Assert.Null(Storyteller.Check("", Facts));
    }

    [Fact]
    public async Task ToldOnceKeptAndGoneWhenTheFactsChange()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hp-tell-" + Guid.NewGuid().ToString("N"))).FullName;
        new ServerConfig { Name = "Story", Loader = "paper", McVersion = "1.21.8" }.Save(dir);
        var s = new ServerInstance(dir, new Hub());
        foreach (var n in Evening) s.Story.Add(n);
        var book = Storyteller.Book(s);
        var day = book[0].Day.ToString("yyyy-MM-dd");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Storyteller.TellAsync(s, day, "opera"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Storyteller.TellAsync(s, "2020-01-01", "epic"));
        string? asked = null;
        using var ai = new AssistantTests.FakeAi(body => { asked = body; return (200, """{"message":{"content":"Night fell. Tom and Mia came online. Steve cried. Mia found Diamonds!"}}"""); });
        var was = ScriptAi.BaseUrl;
        ScriptAi.BaseUrl = ai.Url;
        try { await Storyteller.TellAsync(s, day, "news"); }
        finally { ScriptAi.BaseUrl = was; }
        Assert.Contains("newspaper", asked);
        Assert.Equal(("news", "Night fell. Tom and Mia came online. Mia found Diamonds!"), (Storyteller.Read(s, book)[day].Style, Storyteller.Read(s, book)[day].Text));

        Json.Write(s.Story.ToldFile, new Dictionary<string, Storyteller.Told> { [day] = new("epic", "Tom fell.", "not these facts") });
        Assert.Empty(Storyteller.Read(s, book));
        s.Story.Delete();
        Assert.False(File.Exists(s.Story.ToldFile));
    }
}
