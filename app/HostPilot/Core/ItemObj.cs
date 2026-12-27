using System.Globalization;
using System.Numerics;

namespace HostPilot.Core;

/// <summary>
/// Shapes that Forge and NeoForge mods keep as .obj files (triangles instead of boxes), with the .mtl beside them that
/// says which texture goes where. Read line by line, and only as many faces as an item may have.
/// </summary>
static class ItemObj
{
    /// <param name="resolve">Turns "#plates" into the texture the model means by it.</param>
    public static void Add(ItemArt art, string shape, string? colours, bool flip, Func<string, string?> resolve, List<Side> to, int most)
    {
        if (art.Text(shape) is not { } text) return;
        var (points, spots, looks) = (new List<Vector3>(), new List<Vector2>(), new Dictionary<string, (Bitmap4? t, uint tint)>());
        (Bitmap4? t, uint tint) now = default;
        if (colours != null) Looks(colours);
        foreach (var line in text.Split('\n'))
        {
            var w = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (w.Length < 2) continue;
            switch (w[0])
            {
                case "v" when w.Length >= 4: points.Add(new Vector3(F(w[1]), F(w[2]), F(w[3])) * 16); break;
                case "vt" when w.Length >= 3: spots.Add(new(F(w[1]), flip ? 1 - F(w[2]) : F(w[2]))); break;
                case "mtllib" when colours == null: Looks(w[1].Contains(':') ? w[1] : shape[..(shape.LastIndexOf('/') + 1)] + w[1]); break;
                case "usemtl": now = looks.GetValueOrDefault(w[1]); break;
                case "f" when now.t != null:
                    // Round the face from its first corner, one triangle at a time.
                    for (var i = 2; i + 1 < w.Length && to.Count < most; i++)
                        if (Corner(w[1]) is { } a && Corner(w[i]) is { } b && Corner(w[i + 1]) is { } c)
                            to.Add(new(a.p, b.p, c.p, a.uv, b.uv, c.uv, now.t, now.tint, ItemShape.Lit, true, true));
                    break;
            }
        }

        // "3/7/2": the point, its place on the texture, and a direction nobody needs here. Below zero counts from the end.
        (Vector3 p, Vector2 uv)? Corner(string s)
        {
            var n = s.Split('/');
            var (p, t) = (At(n[0], points.Count), n.Length > 1 ? At(n[1], spots.Count) : null);
            return p is { } i ? (points[i], t is { } j ? spots[j] : default) : null;
        }

        static int? At(string s, int count) => int.TryParse(s, CultureInfo.InvariantCulture, out var n) && (n < 0 ? count + n : n - 1) is var i && i >= 0 && i < count ? i : null;

        void Looks(string file)
        {
            var name = "";
            foreach (var line in (art.Text(file) ?? "").Split('\n'))
            {
                var w = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (w.Length < 2) continue;
                if (w[0] == "newmtl") looks[name = w[1]] = (null, 0xFFFFFF);
                else if (looks.TryGetValue(name, out var l))
                    if (w[0] == "map_Kd" && resolve(w[^1]) is { } texture) looks[name] = l with { t = art.Texture(texture) };
                    else if (w[0] is ['K', 'd'] && w.Length >= 4) looks[name] = l with { tint = B(w[1]) << 16 | B(w[2]) << 8 | B(w[3]) };
            }
        }

        static uint B(string s) => (uint)(Math.Clamp(F(s), 0, 1) * 255);
        static float F(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f) ? f : 0;
    }
}
