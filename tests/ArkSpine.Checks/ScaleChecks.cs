using System.Numerics;
using System.Text;
using ArkSpine.Core.Playback;
using ArkSpine.Graphics;

namespace ArkSpine.Checks;

internal static class ScaleChecks
{
    // The effect travels above, beside and below the actor, including the entry and exit clips.
    private const string WideEffect = """
        {
          "skeleton":{"hash":"effect","spine":"3.8.99"},
          "bones":[{"name":"root"},{"name":"toy","parent":"root","y":50},{"name":"effect","parent":"root"}],
          "slots":[{"name":"face","bone":"toy","attachment":"tile"},{"name":"spark","bone":"effect"}],
          "skins":[{"name":"default","attachments":{
            "face":{"tile":{"width":100,"height":100}},
            "spark":{"star":{"path":"tile","width":32,"height":32}}
          }}],
          "animations":{
            "Idle":{"bones":{"toy":{"translate":[{},{"time":1}]}}},
            "Special_Begin":{
              "slots":{"spark":{"attachment":[{"name":"star"}]}},
              "bones":{"effect":{"translate":[{"y":50},{"time":0.25,"y":185},{"time":0.5,"y":80}]}}
            },
            "Special_Loop":{
              "slots":{"spark":{"attachment":[{"name":"star"}]}},
              "bones":{"effect":{"translate":[{"x":-118,"y":80},{"time":0.5,"x":156,"y":100},{"time":1,"x":-118,"y":80}]}}
            },
            "Special_End":{
              "slots":{"spark":{"attachment":[{"name":"star"}]}},
              "bones":{"effect":{"translate":[{"y":80},{"time":0.25,"y":-45},{"time":0.5,"y":50}]}}
            }
          }
        }
        """;

    private static float BodyHeight(Actor actor, float height)
    {
        float bottom = float.PositiveInfinity, top = float.NegativeInfinity;
        foreach (ref readonly var vertex in actor.Mesh.Vertices[..6])
        {
            bottom = Math.Min(bottom, vertex.Position.Y);
            top = Math.Max(top, vertex.Position.Y);
        }
        return .5f * height * (top - bottom);
    }

    public static void Run(string output, Action<bool, string> check)
    {
        var model = ModelData.Load(TestRig.Atlas, Encoding.UTF8.GetBytes(WideEffect), TestRig.Png);
        var options = BehaviorOptions.Default with { Mode = Behavior.Idle };
        var test = new Actor(model, options);
        test.Update(0, 400, 180);
        float initial = BodyHeight(test, 180);
        check(Math.Abs(initial - 86.4f) < .01 && test.ScalePercent == 50,
            "new components reserve headroom at a fixed 50% scale");
        test.ScalePercent = 75;
        test.Update(0, 400, 180);
        check(Math.Abs(BodyHeight(test, 180) - 129.6f) < .01 && test.Current == Behavior.Idle,
            "independent model scaling at constant component size");
        check(Actor.ClampScale(-100) == 25 && Actor.ClampScale(double.NaN) == Actor.DefaultScalePercent &&
            Actor.ClampScale(9999) == 100, "malformed scale restored or bounded");

        int frames = 0, oversized = 0;
        var phases = new HashSet<string>();
        var row = new List<byte[]>();
        using var surface = new SpineSurface(model.Texture);
        foreach (int w in new[] { 90, 320, 800 })
        foreach (int h in new[] { 160, 180 })
        foreach (int percent in new[] { 25, 50, 75, 90, 100 })
        foreach (int side in new[] { -1, 0, 1 })
        {
            var actor = new Actor(model, options) { ScalePercent = percent };
            actor.Update(0, w, h);
            if (side != 0)
            {
                actor.BeginDrag(new Vector2(w * .5f, h * .5f));
                actor.MoveDrag(new Vector2(w * (.5f + side), 50));
                actor.Update(.1f, w, h);
                actor.EndDrag();
                for (int i = 0; i < 12; ++i) actor.Update(.05f, w, h);
            }
            var before = BodyHeight(actor, h);
            actor.PlaySpecialOnce();
            for (int i = 0; i < 150; i++)
            {
                actor.Update(1 / 60f, w, h);
                ++frames;
                phases.Add(actor.CurrentClip);
                if (Math.Abs(BodyHeight(actor, h) - before) > .002f)
                    throw new Exception($"Unexpected auto-zoom in {actor.CurrentClip}, {w}x{h}, {percent}%, frame {i}.");
                bool overflow = false;
                foreach (ref readonly var vertex in actor.Mesh.Vertices)
                {
                    var pos = vertex.Position;
                    if (!float.IsFinite(pos.X + pos.Y)) throw new Exception("Invalid vertex.");
                    overflow |= Math.Max(Math.Abs(pos.X), Math.Abs(pos.Y)) > 1.00001f;
                }
                if (overflow)
                {
                    if (percent == 50 && w >= 320)
                        throw new Exception($"Clipped default effect {actor.CurrentClip} at frame {i}");
                    oversized++;
                }
                if (w == 320 && h == 180 && side == 0 && percent == 50 && i is 14 or 59 or 104)
                {
                    surface.Draw(actor.Mesh, w, h, 1, false);
                    row.Add(surface.ReadBgra());
                }
            }
            if (actor.Current != Behavior.Idle || Math.Abs(BodyHeight(actor, h) - before) > .01f)
                throw new Exception("Unstable zoom or failure to restore idle framing.");
        }
        check(phases.SetEquals(["Idle", "Special_Begin", "Special_Loop", "Special_End"]),
            $"{frames} effect frames with invariant body scale at three positions, five scales and six sizes");
        check(oversized > 0, "oversize effects may overflow instead of shrinking a user-sized actor");
        check(row.Count == 3 && row.All(frame => frame.Any(channel => channel != 0)), "D3D entry, peak and exit are visible");
        var composite = new byte[3 * 320 * 180 * 4];
        for (int j = 0; j < row.Count; j++)
        for (int y = 0; y < 180; y++)
        for (int x = 0; x < 320; x++)
        {
            int from = (y * 320 + x) * 4;
            int to = (y * 960 + j * 320 + x) * 4;
            int clear = 255 - row[j][from+3];
            for (int c = 0; c < 3; c++)
                composite[to+c] = (byte)Math.Min(255, row[j][from+2-c] + clear * (x == 0 && j > 0 ? 170 : 240) / 255);
            composite[to+3] = 255;
        }
        File.WriteAllBytes(Path.Join(output, "effect.png"), TestRig.Encode(960, 180, composite));

        var loop = new Actor(model, options with { Mode = Behavior.Special }) { ScalePercent = 100 };
        loop.PrepareThumbnail();
        loop.Update(0, 400, 180);
        float atFull = BodyHeight(loop, 180);
        loop.ScalePercent = 50;
        loop.Update(0, 400, 180);
        check(Math.Abs(BodyHeight(loop, 180) * 2 - atFull) < .01 && loop.CurrentClip == "Special_Loop",
            "live scaling in a fixed special and its thumbnail");
    }
}
