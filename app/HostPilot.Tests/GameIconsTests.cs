using System.Buffers.Binary;
using HostPilot.Core;

namespace HostPilot.Tests;

public class GameIconsTests
{
    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10, .. new byte[40]];

    /// <summary>A Windows icon with these pictures in it.</summary>
    static byte[] Ico(params (int size, int bits, byte[] pic)[] all)
    {
        var b = new List<byte>([0, 0, 1, 0, (byte)all.Length, 0]);
        var at = 6 + 16 * all.Length;
        foreach (var (size, bits, pic) in all)
        {
            var e = new byte[16];
            e[0] = e[1] = (byte)size;
            e[4] = 1;
            e[6] = (byte)bits;
            BinaryPrimitives.WriteInt32LittleEndian(e.AsSpan(8), pic.Length);
            BinaryPrimitives.WriteInt32LittleEndian(e.AsSpan(12), at);
            at += pic.Length;
            b.AddRange(e);
        }
        foreach (var x in all) b.AddRange(x.pic);
        return [.. b];
    }

    static byte[] Bmp(byte fill) => [.. Enumerable.Repeat(fill, 64)];

    [Fact]
    public void TheLargestPictureOfAnIconIsKept()
    {
        // 256 is written as 0 in an icon file, and that one is a PNG on its own.
        Assert.Equal(Png, GameIcons.Biggest(Ico((16, 32, Bmp(1)), (0, 32, Png), (48, 32, Bmp(2)))));
        // Same size twice: the one with more colours.
        Assert.Equal(Ico((48, 32, Bmp(2))), GameIcons.Biggest(Ico((48, 8, Bmp(1)), (48, 32, Bmp(2)), (32, 32, Bmp(3)))));
        Assert.Equal("image/x-icon", GameIcons.TypeOf(GameIcons.Biggest(Ico((32, 32, Bmp(3))))));
        Assert.Equal(Png, GameIcons.Biggest(Png));
    }

    [Fact]
    public void BrokenPicturesAreNeverUsed()
    {
        Assert.Null(GameIcons.Biggest([]));
        Assert.Null(GameIcons.Biggest("<html>Sign in</html>"u8.ToArray()));
        Assert.Null(GameIcons.Biggest([0, 0, 1, 0]));
        Assert.Null(GameIcons.Biggest([0, 0, 1, 0, 200, 0, 1, 2, 3]));
        // It says the picture is further on than the file goes.
        var cut = Ico((32, 32, Bmp(1)));
        Assert.Null(GameIcons.Biggest(cut[..^10]));
        BinaryPrimitives.WriteUInt32LittleEndian(cut.AsSpan(18), uint.MaxValue);
        Assert.Null(GameIcons.Biggest(cut));
    }

    [Theory]
    [InlineData("ARK: Survival Evolved Dedicated Server", "ark survival evolved")]
    [InlineData("Garry's Mod", "garrys mod")]
    [InlineData("V Rising server", "v rising")]
    [InlineData("  Core  Keeper ", "core keeper")]
    [InlineData("Server", "server")]
    public void GamesAreFoundByTheirPlainName(string title, string name) => Assert.Equal(name, GameIcons.GameName(title));

    [Fact]
    public void EveryGameHasOne() =>
        Assert.Empty(Games.All.Select(g => g.Id).Append("minecraft").Except([.. GameIcons.Games, Games.Custom, "lobby"]));

    [Fact]
    public async Task UnknownGamesHaveNone()
    {
        Assert.Null(await GameIcons.OfAsync("../servers"));
        Assert.Null(await GameIcons.NamedAsync("server"[..1]));
    }

    [LiveFact]
    public async Task EveryIconArrives()
    {
        foreach (var g in GameIcons.Games) Assert.True(await GameIcons.OfAsync(g) is { Length: > 500 }, g);
        Assert.NotNull(await GameIcons.NamedAsync("Core Keeper Dedicated Server"));
    }
}
