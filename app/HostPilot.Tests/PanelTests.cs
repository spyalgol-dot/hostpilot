using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using HostPilot.Core;
using Jint;
using Xunit;

namespace HostPilot.Tests;

/// <summary>The panel's own logic, run from the files the window loads.</summary>
public class PanelTests
{
    static string Root([CallerFilePath] string here = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "HostPilot", "wwwroot"));

    /// <summary>Runs `code` with everything a panel file exports in reach, as `m`, and gives what it returns as text.</summary>
    static string Run(string file, string code)
    {
        var engine = new Engine(o => o.EnableModules(Root()));
        engine.SetValue("m", engine.Modules.Import("./" + file));
        return engine.Evaluate($"JSON.stringify((() => {{ {code} }})())").AsString();
    }

    [Fact]
    public void ServersWithTheSameNameAreToldApart()
    {
        const string code = """
            const list = [{ id: 'smp-2', name: 'SMP' }, { id: 'zoo', name: 'Alpha' }, { id: 'smp', name: 'smp ' }];
            return m.inOrder(list, (a, b) => a.trim().toLowerCase() < b.trim().toLowerCase() ? -1 : a.trim().toLowerCase() > b.trim().toLowerCase() ? 1 : 0)
              .map(s => [s.id, s.twin || 0]);
            """;
        Assert.Equal("""[["zoo",0],["smp",1],["smp-2",2]]""", Run("order.js", code));
    }

    [Fact]
    public void AServerWithANameOfItsOwnStaysTheSameObject() => // so its card isn't drawn again for nothing
        Assert.Equal("true", Run("order.js", "const s = { id: 'a', name: 'constructor' }; return m.inOrder([s], () => 0)[0] === s;"));

    [Theory]
    [InlineData(0, "[0]")]
    [InlineData(39, "[0]")]
    [InlineData(79, "[0]")] // up to twice as many as asked for
    [InlineData(80, "[40]")]
    [InlineData(500, "[440]")]
    public void ALongListIsDrawnFromItsLastPart(int lines, string from) =>
        Assert.Equal(from, Run("order.js", $"return [m.older(Array.from({{ length: {lines} }}, (_, i) => ({{ i }})), null, 40)];"));

    [Fact]
    public void ReadingBackStaysAtTheSameLine()
    {
        const string code = """
            const list = Array.from({ length: 200 }, (_, i) => ({ i })), top = list[90];
            // As it was, with ten new lines, with twenty old ones dropped off the front, and once it's gone itself.
            return [m.older(list, top, 40), m.older([...list, ...Array(10).fill({})], top, 40), m.older(list.slice(20), top, 40), m.older(list.slice(150), top, 40)];
            """;
        Assert.Equal("[90,90,70,0]", Run("order.js", code));
    }

    /// <summary>The Assistant follows a new answer only while its newest message is in view.</summary>
    [Theory]
    [InlineData(1186, "true")] // at the end of 1986 pixels in a box of 800
    [InlineData(1150, "true")]
    [InlineData(1146, "false")]
    [InlineData(0, "false")]
    public void OnlyAReaderAtTheEndIsTakenToWhatsNew(int top, string follows) =>
        Assert.Equal(follows, Run("order.js", $"return m.atEnd({{ scrollHeight: 1986, clientHeight: 800, scrollTop: {top} }});"));

    /// <summary>"Where do I …?" opens a page of the Ctrl+K list or a single setting, and leaves every other question alone.</summary>
    [Theory]
    [InlineData("where do I change the difficulty?", "Difficulty")]
    [InlineData("Where can I turn off PvP", "Players can hurt each other")]
    [InlineData("where's the world seed", "World seed")]
    [InlineData("how do I change the view distance", "View distance")]
    [InlineData("where do I give it more RAM", null)] // "give it more" fits nothing: that's for the AI
    [InlineData("where do I set the memory", "Memory")]
    [InlineData("where are my backups?", "Backups")]
    [InlineData("open the console", "Console")]
    [InlineData("take me to the settings", "Settings")]
    [InlineData("please show me the players page", "Players")]
    [InlineData("where do I change the theme?", "Appearance")]
    [InlineData("where is the port", "Port")]
    [InlineData("how do I set up a custom server", null)]
    [InlineData("where do diamonds spawn in 1.21", null)]
    [InlineData("open the pod bay doors", null)]
    [InlineData("Set the difficulty to hard", null)]
    [InlineData("why is my server lagging?", null)]
    public void AskingWhereOpensTheRightPlace(string asked, string? label)
    {
        const string places = """
            [{ label: 'Console', keywords: 'open What the server prints, and a place to type commands' }, { label: 'Players', keywords: 'open Everyone who has been on, and what they may do' },
             { label: 'Backups', keywords: 'open World Copies of the world, and what happens every day' }, { label: 'World', keywords: 'open World Share it, send it, or play on another one' },
             { label: 'Settings', keywords: 'open More How the game plays, looks and runs' }, { label: 'Settings: Performance', keywords: 'change option' },
             ...m.SPOTS.minecraft.map(([label, keywords]) => ({ label, keywords })), { label: 'Appearance', keywords: 'theme colour color dark light' }]
            """;
        Assert.Equal(JsonSerializer.Serialize(label), Run("chaos.js", $"return m.findPlace({JsonSerializer.Serialize(asked)}, {places})?.label ?? null;"));
    }

    [Theory]
    [InlineData("Make me a hardcore server with dungeons for 6 friends", "words")]
    [InlineData("please create a server called Fun", "words")]
    [InlineData("Can you set up a server for my friends with voice chat", "words")]
    [InlineData("I want a creative SMP", "words")]
    [InlineData("make me a Valheim server", "valheim")]
    [InlineData("start the server", null)]
    [InlineData("make a backup of the server", null)]
    [InlineData("make a server backup", null)]
    [InlineData("set up a discord bot for my server", null)]
    [InlineData("how do I make a server?", null)]
    [InlineData("I need an invite link for my server", null)]
    public void AskingForAServerOpensNewServer(string asked, string? opens) => Assert.Equal(JsonSerializer.Serialize(opens), Run("chaos.js", $$"""
        const r = m.newServerFrom({{JsonSerializer.Serialize(asked)}}, [{ id: 'minecraft', name: 'Minecraft' }, { id: 'valheim', name: 'Valheim' }]);
        return r && (r.game ?? (r.words ? 'words' : '?'));
        """));

    [Theory]
    [InlineData("restore yesterday's backup", """{"file":"b"}""")]
    [InlineData("Go back to the latest backup", """{"file":"d"}""")] // the newest one has a problem
    [InlineData("restore the backup from friday", """{"file":"a"}""")]
    [InlineData("I want to restore a backup", """{"file":null}""")]
    [InlineData("restore the backup from monday", """{"none":true}""")]
    [InlineData("make a backup", "null")]
    [InlineData("back up every 6 hours", "null")]
    [InlineData("restore the backup of my essay", "null")]
    public void AskingForABackupFindsIt(string asked, string found) => Assert.Equal(found, Run("chaos.js", $$"""
        const at = (d, h) => new Date(2026, 11, d, h).toISOString();
        return m.backupFrom({{JsonSerializer.Serialize(asked)}}, [{ file: 'a', time: at(25, 9) }, { file: 'b', time: at(27, 20) }, { file: 'c', time: at(27, 8) },
          { file: 'd', time: at(28, 6) }, { file: 'e', time: at(28, 9), problem: 'damaged' }], new Date(2026, 11, 28, 12)); /* a Monday */
        """));

    /// <summary>A setting that gets another name or other words has to change in both places.</summary>
    [Fact]
    public void EverySettingItPointsAtIsThere()
    {
        var settings = File.ReadAllText(Path.Combine(Root(), "settings.js"));
        foreach (var spot in JsonNode.Parse(Run("chaos.js", "return [...m.SPOTS.minecraft, ...m.SPOTS.other];"))!.AsArray())
        {
            Assert.Contains((string)spot![3]!, settings);
            Assert.Contains($"id: '{(string)spot[2]!}'", settings);
        }
    }

    [Fact]
    public void AnIslandIsTheSameEveryTimeAndDrawsInEveryState()
    {
        const string code = """
            const bad = [];
            for (const look of m.looks) for (const state of ['running', 'stopped', 'crashed']) for (const size of ['big', 'small']) {
              const svg = m.island({ id: 'smp', look, state, size });
              if (!/^<svg [^>]*viewBox="[-\d. ]+"/.test(svg) || !svg.endsWith('</svg>') || /NaN|undefined|null/.test(svg)
                || (svg.match(/<path/g) || []).length < 3 || (svg.match(/<g/g) || []).length !== (svg.match(/<\/g>/g) || []).length) bad.push([look, state, size]);
            }
            return [m.looks.length > 5, bad, new Set(['running', 'stopped', 'crashed'].map(state => m.island({ id: 'smp', look: 'meadow', state }))).size,
              m.island({ id: 'a', look: 'snow' }) !== m.island({ id: 'b', look: 'snow' })];
            """;
        Assert.Equal("[true,[],3,true]", Run("islands.js", code));
        Assert.Equal(Run("islands.js", "return m.island({ id: 'smp', look: 'cave' });"), Run("islands.js", "return m.island({ id: 'smp', look: 'cave' });")); // also after a restart
    }

    [Fact]
    public void EveryGameHasAnIslandThatFits()
    {
        var games = System.Text.Json.JsonSerializer.Serialize(Games.All.Select(g => g.Id).Append("custom").Append("no-such-game"));
        Assert.Equal("[]", Run("islands.js", $"return {games}.filter(g => !m.looks.includes(m.lookOf('x', g)) || !m.looks.includes(m.lookOf('x', '')));"));
        Assert.Equal("[true,true]", Run("islands.js", "return [m.lookOf('smp', '') === m.lookOf('smp', ''), new Set(['a','b','c','d','e','f','g','h','i','j'].map(x => m.lookOf(x, ''))).size > 2];"));
    }

    [Fact]
    public void AServersNameOrFolderNeverEndsUpInTheDrawing() =>
        Assert.Equal("false", Run("islands.js", "return /img|onerror/.test(m.island({ id: '\"><img onerror=x>', look: 'meadow' }));"));

    [Fact]
    public void AChapterIsNamedAfterItsBiggestMoment()
    {
        const string code = """
            const t = (title, a, b) => m.titleOf({ title, a, b });
            return [t('goal', 'Mia', 'Free the End'), t('goal', 'Mia', 'Stone Age'), t('new', 'Mia'), t('rivals', 'Mia', 'Rob'), t('alone', 'Mia'), t('quiet'), t('something newer')];
            """;
        Assert.Equal("""["The dragon falls","Stone Age","Mia arrives","Mia against Rob","Mia, all alone","A quiet day","A quiet day"]""", Run("chapters.js", code));
    }

    [Fact]
    public void AQuietWhileOrABigMomentStartsANewParagraph()
    {
        const string code = """
            const at = (time, k) => ({ t: `2026-12-27T${time}:00Z`, k });
            const cut = beats => m.paragraphs(beats).map(p => p.length);
            return [cut([]), cut([at('10:00', 'arrive'), at('10:10', 'death'), at('11:30', 'death'), at('11:31', 'goal'), at('11:40', 'goals'), at('11:50', 'end')]),
              cut(Array.from({ length: 12 }, () => at('10:00', 'death')))];
            """;
        Assert.Equal("[[],[2,1,2,1],[5,5,2]]", Run("chapters.js", code));
    }

    /// <summary>A name doesn't say who somebody is, so no sentence of the story may guess it.</summary>
    [Fact]
    public void TheStoryNeverSaysHeOrShe() =>
        Assert.DoesNotMatch(@"(?i)\b(he|she|him|his|her|hers)\b", string.Join("\n", System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(Path.Combine(Root(), "story.js")) + File.ReadAllText(Path.Combine(Root(), "tale.js")) + File.ReadAllText(Path.Combine(Root(), "friend.js")) + File.ReadAllText(Path.Combine(Root(), "night.js")), "html`[^`]*`").Select(x => x.Value)));

    [Fact]
    public void ChaosHasAFaceForEveryMood()
    {
        const string code = """
            const moods = ['calm', 'think', 'glad', 'oops'], ink = moods.map(k => m.face(k).ink);
            return [new Set(ink).size, m.face('no such mood').ink === ink[0],
              moods.every(k => Object.values(m.face(k)).every(d => /^(M\d+ \d+h\d+v1h-\d+z)+$/.test(d)))];
            """;
        Assert.Equal("[4,true,true]", Run("chaos.js", code));
    }
}
