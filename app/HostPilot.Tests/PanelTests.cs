using System.Runtime.CompilerServices;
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
}
