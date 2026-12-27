using System.Diagnostics;
using System.Numerics;
using ArkSpine.Core.Playback;
using ArkSpine.Graphics;

namespace ArkSpine.Checks;

/// <summary>Record the same actor and D3D draw path as the component, using only the test rig.</summary>
internal static class MotionPreview
{
    private const int Width = 320, Height = 180;

    internal static void Write(string output)
    {
        var model = ModelData.Load(TestRig.Atlas, TestRig.Json, TestRig.SideTexture());
        var walker = new Actor(model, BehaviorOptions.Default with { Mode = Behavior.Walk }, new Random(0));
        Vector2 grab = default;
        Record(Path.Combine(output, "motion.gif"), walker, 380, frame =>
        {
            if (frame == 120)
            {
                grab = new Vector2(walker.Center * Width, Height / 2);
                walker.BeginDrag(grab);
            }
            if (frame is >= 120 and < 150)
            {
                float t = Math.Clamp((frame - 123) / 21f, 0, 1);
                walker.MoveDrag(Vector2.Lerp(grab, new(96, 40), t * t * (3 - 2 * t)));
            }
            if (frame == 150) walker.EndDrag();
            return frame <= 180 || walker.Center < .5f;
        });
        var actor = new Actor(TransitionChecks.BridgeRig(), BehaviorOptions.Default with { Mode = Behavior.Idle })
            { ScalePercent = 75 };
        Record(Path.Combine(output, "transitions.gif"), actor, 247, frame =>
        {
            switch (frame)
            {
                case 20: actor.SetMode(Behavior.Sit); break;
                case 48: actor.SetMode(Behavior.Sleep); break;
                case 94: actor.Interact(); break;
                case 143: actor.SetMode(Behavior.Sit); break;
                case 175: actor.PlaySpecialOnce(); break;
                case 223: actor.SetMode(Behavior.Idle); break;
            }
            return true;
        });
    }

    private static void Record(string path, Actor actor, int frames, Func<int, bool> prepare)
    {
        using var surface = new SpineSurface(actor.Model.Texture);
        var start = new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            ArgumentList =
            {
                "-v", "error", "-y", "-f", "rawvideo", "-pixel_format", "bgra",
                "-video_size", $"{Width}x{Height}", "-framerate", "30", "-i", "pipe:0",
                "-filter_complex", "[0:v]split[x][y];[x]palettegen[p];[y][p]paletteuse=dither=bayer:bayer_scale=4",
                "-loop", "0", path
            }
        };
        using var video = Process.Start(start) ?? throw new InvalidOperationException("需要 FFmpeg。");
        using (var stream = video.StandardInput.BaseStream)
        {
            for (int frame = 0; frame < frames && prepare(frame); frame++)
            {
                actor.Update(1 / 30f, Width, Height);
                surface.Draw(actor.Mesh, Width, Height, 1, false);
                byte[] pixels = surface.ReadBgra();
                // Composite the premultiplied frame over the same solid background every time.
                for (int i = 0; i < pixels.Length; i += 4)
                {
                    int clear = 255 - pixels[i + 3];
                    pixels[i] = (byte)Math.Min(255, pixels[i] + clear * 249 / 255);
                    pixels[i+1] = (byte)Math.Min(255, pixels[i+1] + clear * 243 / 255);
                    pixels[i+2] = (byte)Math.Min(255, pixels[i+2] + clear * 236 / 255);
                    pixels[i+3] = 255;
                }
                stream.Write(pixels);
            }
        }
        video.WaitForExit();
        if (video.ExitCode != 0) throw new InvalidOperationException("预览录制失败。");
    }
}
