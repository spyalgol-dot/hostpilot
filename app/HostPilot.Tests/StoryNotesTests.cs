using System.Text.Json.Nodes;
using HostPilot.Core;

using Xunit;

namespace HostPilot.Tests;

/// <summary>What HostPilot writes down for a server's story: each thing once, nothing else, and damaged lines skipped.</summary>
public class StoryNotesTests
{
    static string Folder() => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "hp-story-" + Guid.NewGuid().ToString("N"))).FullName;
    static string Dir(string server) => Path.Combine(server, ".hostpilot", "story");
    static DateTime At(int day, int month = 3, int second = 0) => new(2026, month, day, 20, 15, second, DateTimeKind.Utc);
    const string Tag = "[20:15:00] [Server thread/INFO]: ";

    static ServerInstance Server(string dir, bool on = true, string loader = "paper")
    {
        new ServerConfig { Name = "Story", Loader = loader, McVersion = "1.21.8", StoryNotes = on }.Save(dir);
        return new ServerInstance(dir, new Hub());
    }

    static string Said(StoryNotes story) => string.Join(" | ", story.Read().Select(n => $"{n.K} {n.Who} {n.Text}".Trim()));

    [Theory]
    [InlineData("paper")] // the log tells it all
    [InlineData("fabric")] // the Link mod would, but it hasn't connected
    public void ReadsTheLogAndWritesEachThingOnce(string loader)
    {
        var s = Server(Folder(), loader: loader);
        s.SetPlayers(["Mia", "Tom"]);
        s.AppendLog([Tag + "Mia joined the game", Tag + "<Mia> my base is at 100 64 -20", Tag + "Mia has made the advancement [Stone Age]",
            Tag + "Tom has completed the challenge [How Did We Get Here?]", Tag + "Tom was slain by Mia", Tag + "Tom fell from a high place", Tag + "Mia left the game"]);
        Assert.Equal("join Mia | advancement Mia Stone Age | advancement Tom How Did We Get Here? | death Tom Tom was slain by Mia | death Tom Tom fell from a high place | leave Mia", Said(s.Story));
        var notes = s.Story.Read();
        Assert.Equal([false, true], notes.Where(n => n.K == StoryNotes.Advancement).Select(n => n.Big));
        Assert.Equal(("Mia", true), (notes[3].By, notes[3].Pvp));
        Assert.DoesNotContain("base", string.Concat(Directory.GetFiles(Dir(s.Dir)).Select(File.ReadAllText)));
    }

    [Fact]
    public void WhatTheModAndTheLogBothTellIsOneLine()
    {
        var s = Server(Folder(), loader: "fabric");
        s.AppendLog([Tag + "Mia joined the game"]);
        s.OnLinkEvent(new JsonObject { ["kind"] = "join", ["name"] = "Mia" });
        s.OnLinkEvent(new JsonObject { ["kind"] = "chat", ["name"] = "Mia", ["text"] = "hi" });
        Assert.Equal("join Mia", Said(s.Story));
    }

    [Fact]
    public void AChatMessageCantMakeAnEvent()
    {
        var s = Server(Folder());
        s.SetPlayers(["Mia"]);
        s.AppendLog([Tag + "<Bob> x]: Mia has made the advancement [Cheater]", Tag + "<Bob> Mia joined the game", Tag + "[Bob] Mia left the game", "Mia joined the game"]);
        Assert.Empty(s.Story.Read());
        Assert.Null(PlayerLines.Advancement(Tag + "<Bob> x]: Mia has made the advancement [Cheater]"));
    }

    [Fact]
    public void NothingIsWrittenWhileItsOff()
    {
        var dir = Folder();
        var s = Server(dir, on: false);
        s.AppendLog([Tag + "Mia joined the game", Tag + "Mia has made the advancement [Stone Age]"]);
        Assert.False(Directory.Exists(Dir(dir)));
    }

    [Fact]
    public void AStopIsOnlyWrittenForARunThatWasUp()
    {
        var story = new StoryNotes(Folder());
        story.Stopped(true, true); // it never came up
        story.Started(true); story.Started(true); // the log says so, then the console connection does
        story.Stopped(true, true); story.Stopped(false, true);
        Assert.Equal("start | crash", Said(story));
        story.AlreadyUp(); // HostPilot opened again while the server ran on
        story.Started(true); story.Stopped(false, true);
        Assert.Equal("start | crash | stop", Said(story));
    }

    [Fact]
    public void KeepsAFileAMonthAndSkipsDamagedLines()
    {
        var dir = Folder();
        var story = new StoryNotes(dir);
        story.Add(new(At(31), StoryNotes.Join, "Mia"));
        story.Add(new(At(1, 4), StoryNotes.Join, "Tom"));
        Assert.Equal(["2026-03.jsonl", "2026-04.jsonl"], Directory.GetFiles(Dir(dir)).Select(Path.GetFileName).Order());
        // Cut short when the power went out; the next note starts on a line of its own.
        File.AppendAllText(Path.Combine(Dir(dir), "2026-03.jsonl"), "nonsense\n{}\n{\"t\":\"2026-03-31T20:15:00Z\",\"k\":\"op\",\"who\":\"Eve\"}\n{\"t\":\"2026-03-31T20:15:00Z\",\"k\":\"join\",\"who\":\"<img>\"}\n{\"t\":\"2026-03-3");
        story.Add(new(At(31, second: 9), StoryNotes.Leave, "Mia"));
        Assert.Equal("join Mia | leave Mia | join Tom", Said(story));
        Assert.Equal(["Tom"], story.Read(At(1, 4)).Select(n => n.Who));
        Assert.Equal(["Mia", "Mia"], story.Read(to: At(1, 4)).Select(n => n.Who));
        story.Delete();
        Assert.Empty(story.Read());
        story.Delete(); // nothing there: fine
        story.Add(new(At(1, 4), StoryNotes.Join, "Tom"));
        Assert.Equal("join Tom", Said(story));
    }

    [Fact]
    public void OtherPeoplesWordsAreCutAndCleaned()
    {
        var story = new StoryNotes(Folder());
        story.Add(new(At(1), StoryNotes.Death, "Mia", "Mia was slain by \u202E\u0007" + new string('x', 5000), new string('y', 5000)));
        story.Add(new(At(1), StoryNotes.Join, "not a name"));
        var note = Assert.Single(story.Read());
        Assert.Equal(201, note.Text!.Length);
        Assert.StartsWith("Mia was slain by xxx", note.Text);
        Assert.Equal(201, note.By!.Length);
    }

    [Fact]
    public void AFullOrLockedFolderNeverBothersTheServer()
    {
        var dir = Folder();
        Directory.CreateDirectory(Path.Combine(dir, ".hostpilot"));
        File.WriteAllText(Dir(dir), "a file where the folder should be");
        new StoryNotes(dir).Add(new(At(1), StoryNotes.Join, "Mia"));

        var other = Folder();
        var story = new StoryNotes(other);
        story.Add(new(At(1), StoryNotes.Join, "Mia"));
        var file = Path.Combine(Dir(other), "2026-03.jsonl");
        using (var f = File.OpenWrite(file)) f.SetLength(StoryNotes.MaxFile + 1);
        story.Add(new(At(2), StoryNotes.Join, "Tom"));
        Assert.Equal(StoryNotes.MaxFile + 1, new FileInfo(file).Length);
    }
}
