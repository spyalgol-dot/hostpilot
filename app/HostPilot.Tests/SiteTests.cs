using HostPilot.Core;
using Jint;

namespace HostPilot.Tests;

/// <summary>The website writes an invite's steps itself, from the link. They have to say the same as the app's own.</summary>
public sealed class SiteTests
{
    static Engine Site() => new Engine().Execute(File.ReadAllText(Path.Combine(TrustTests.SiteDir(), "invite.js")));

    [Fact]
    public void TheWebsiteWritesTheSameStepsAsTheApp()
    {
        var js = Site();
        foreach (var f in TrustTests.Kinds())
        {
            js.SetValue("raw", TrustTests.Inside(Invite.Link(f)).ToJsonString());
            js.Execute("""
                var invite = HostPilotInvite.read(JSON.parse(raw));
                var line = s => [s.title, s.text, s.copy || '', s.linkName || '', s.link || ''].join('|');
                var steps = HostPilotInvite.steps(invite).map(line).join('\n'), phone = HostPilotInvite.phone(invite).map(line).join('\n');
                var troubles = HostPilotInvite.troubles(invite).map(t => t.sees + '|' + t.do).join('\n');
                """);
            Assert.Equal(Lines(Invite.Steps(f)), js.GetValue("steps").AsString());
            Assert.Equal(Lines(Invite.OnPhone(f)), js.GetValue("phone").AsString());
            Assert.Equal(string.Join('\n', Invite.Troubles(f).Select(t => $"{t.Sees}|{t.Do}")), js.GetValue("troubles").AsString());
        }

        static string Lines(List<Invite.Step> steps) => string.Join('\n', steps.Select(s => $"{s.Title}|{s.Text}|{s.Copy}|{s.LinkName}|{s.Link}"));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"v":2,"n":"x","g":"minecraft","c":"playit","a":"a.b:1"}""")]
    [InlineData("""{"v":1,"n":"x","g":"minecraft","c":"playit","a":"call 0800 1234 now"}""")]
    [InlineData("""{"v":1,"n":"x","g":"minecraft","c":"somewhere","a":"a.b:1"}""")]
    [InlineData("""{"v":1,"n":{"a":1},"g":"minecraft","c":"playit","a":"a.b:1"}""")]
    public void ALinkThatIsNoInviteIsRefused(string raw) => Assert.True(Site().SetValue("raw", raw).Evaluate("HostPilotInvite.read(JSON.parse(raw)) === null").AsBoolean());

    [Fact]
    public void ALinkCantPointFriendsAnywhereElse()
    {
        var js = Site().SetValue("raw", """
            {"v":1,"n":"x","g":"minecraft","c":"tailscale","a":"pc.ts.net:1","mc":"1.21","k":"https://tailscale.com.evil.example/x","m":"https://evil.example/map","s":"x y","h":"javascript:1","o":[["a","b c"],"x",["ok","fine"]]}
            """);
        Assert.Equal("||||fine", js.Evaluate("(f => [f.key, f.map, f.sync, f.home, f.others.map(o => o.command).join()].join('|'))(HostPilotInvite.read(JSON.parse(raw)))").AsString());
    }
}
