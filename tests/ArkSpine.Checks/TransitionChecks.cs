using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using ArkSpine.Core.Playback;
using ArkSpine.Graphics;

namespace ArkSpine.Checks;

internal static class TransitionChecks
{
    private const int Width = 320, Height = 180;
    private static Actor Create(ModelData data, Behavior mode = Behavior.Idle) =>
        new(data, BehaviorOptions.Default with { Mode = mode }, new Random(1));

    private static ModelData Edit(Action<JsonObject> change)
    {
        var json = JsonNode.Parse(TestRig.Json)!;
        change(json["animations"]!.AsObject());
        return ModelData.Load(TestRig.Atlas, JsonSerializer.SerializeToUtf8Bytes(json), TestRig.SideTexture());
    }

    private static string Sequence(Actor actor, int frames, int fps = 60)
    {
        var clips = new List<string> { actor.CurrentClip };
        for (int i = 0; i < frames; ++i)
        {
            actor.Update(1f / fps, Width, Height);
            if (actor.CurrentClip != clips[^1]) clips.Add(actor.CurrentClip);
        }
        return string.Join(" ", clips);
    }

    internal static void Run(ModelData data, Action<bool, string> check)
    {
        Names(check);
        Native(data, check);
        Interruptions(data, check);
        Blend(check);
        Reflection(check);
    }

    private static void Names(Action<bool, string> check)
    {
        static AnimationLibrary Library(params string[] names) => new(names.Select(name =>
            new Spine.Animation(name, new Spine.ExposedList<Spine.Timeline>(), .2f)));
        var random = new Random(1);
        var clips = Library("Sit_to_Sleep", "Move2Idle", "RelaxToSit", "Sit -> Move",
            "Wake_Up", "StandUp", "Sleep_Interact", "Relax", "Move", "Sit", "Sleep", "Interact", "Pick_Up");
        string? Route(Behavior from, Behavior to) =>
            clips.Link(clips.Choose(from, random), clips.Choose(to, random))?.Name;
        check(clips.Rest.Main.Name == "Relax" && clips.Choose(Behavior.Lift, random).Main.Name == "Pick_Up" &&
              clips.Choose(Behavior.Sit, random).Main.Name == "Sit", "bridges never replace playable clips or pickup");
        check(Route(Behavior.Sit, Behavior.Sleep) == "Sit_to_Sleep" && Route(Behavior.Sleep, Behavior.Sit) == null &&
              Route(Behavior.Walk, Behavior.Idle) == "Move2Idle" && Route(Behavior.Idle, Behavior.Sit) == "RelaxToSit" &&
              Route(Behavior.Sit, Behavior.Walk) == "Sit -> Move" && Route(Behavior.Sleep, Behavior.Interact) == "Sleep_Interact",
              "directional names, aliases and separators resolve only in the intended direction");
        check(Route(Behavior.Sleep, Behavior.Idle) == "Wake_Up" && Route(Behavior.Sit, Behavior.Idle) == "StandUp",
              "dedicated wake and stand clips");
        var variants = Library("Relax", "C1/SitBegin", "Sit_Loop_C1", "C1-Sit-End", "C2_Sit_End",
            "C2_Sleep_Loop", "SleepLoop_C1", "C1_Sit_to_Sleep", "C2_Sit_to_Sleep", "C1_SleepExit");
        var sit = variants.Choose(Behavior.Sit, random);
        var sleep = variants.Choose(Behavior.Sleep, random, sit);
        check(sit.Begin?.Name == "C1/SitBegin" && sit.End?.Name == "C1-Sit-End" && sleep.Main.Name == "SleepLoop_C1" &&
              sleep.End?.Name == "C1_SleepExit" && variants.Link(sit, sleep)?.Name == "C1_Sit_to_Sleep",
              "variant-aware begin, loop, end and direct route stay together");
        var other = Library("Idle", "C1_Sit", "C2_Sleep", "C1_Sit_to_Sleep", "C2_Sit_to_Sleep");
        check(other.Link(other.Choose(Behavior.Sit, random), other.Choose(Behavior.Sleep, random)) == null,
              "an outfit-specific transition never crosses variants");
        var numbered = Library("Idle", "Sit_Loop01", "SitBegin02", "Sit_Loop02", "Sit_End_02", "IdleToSit_02");
        check(Enumerable.Range(0, 20).All(_ => numbered.Choose(Behavior.Sit, random, numbered.Rest) is
            { Begin.Name: "SitBegin02", Main.Name: "Sit_Loop02", End.Name: "Sit_End_02" }),
            "neutral pose prefers the numbered variant with a direct connection");
        var incomplete = Library("IdleToSit", "SleepBegin", "Sit_End", "Default", "Move");
        check(!incomplete.Has(Behavior.Sit) && !incomplete.Has(Behavior.Sleep) && incomplete.Rest.Main.Name == "Default",
              "orphaned entrances and exits do not unlock a mode or become fallback idle");
    }

    internal static ModelData BridgeRig() => Edit(clips =>
    {
        clips["Sleep_Begin"] = JsonNode.Parse("""
            {"bones":{"toy":{"rotate":[{},{"time":0.25,"angle":-15}]}}}
            """);
        clips["Sit_to_Sleep"] = JsonNode.Parse("""
            {"bones":{"toy":{
                "rotate":[{},{"time":0.14,"angle":4},{"time":0.42,"angle":-15}],
                "translate":[{"y":-15},{"time":0.14,"y":-18},{"time":0.42,"y":0}],
                "scale":[{"y":0.7},{"time":0.14,"y":0.64},{"time":0.42,"y":1}]
            }}}
            """);
        clips["SleepToIdle"] = JsonNode.Parse("""
            {"bones":{"toy":{"rotate":[{"angle":-15},{"time":0.24,"angle":0}]}}}
            """);
        clips["IdleToMove"] = JsonNode.Parse("""
            {"bones":{"toy":{"rotate":[{},{"time":0.2,"angle":-5}]}}}
            """);
    });

    private static void Native(ModelData data, Action<bool, string> check)
    {
        var rig = BridgeRig();
        var actor = Create(rig, Behavior.Sit);
        Sequence(actor, 30);
        actor.SetMode(Behavior.Sleep);
        check(Sequence(actor, 45) == "Sit_to_Sleep Sleep", "native A-to-B takes precedence over both exit and entrance");
        actor.SetMode(Behavior.Walk);
        check(Sequence(actor, 50) == "SleepToIdle IdleToMove Move", "two directional bridges can connect via rest");
        actor.SetMode(Behavior.Sleep);
        check(Sequence(actor, 40) == "Sleep_Begin Sleep", "use an available entrance when there is no dedicated pair");
        actor.SetMode(Behavior.Sit);
        check(Sequence(actor, 40) == "SleepToIdle Sit_Begin Sit_Loop", "directional exit can lead into segmented entry");
        actor.Interact();
        check(Sequence(actor, 70) == "Sit_End Interact Sit_Begin Sit_Loop",
              "touch uses the native exit and resumes through the native entrance");
        actor.PlaySpecialOnce();
        check(Sequence(actor, 80) == "Sit_End Special Sit_Begin Sit_Loop", "one-shot uses the same native transition path");
        actor.BeginDrag(new(160, 130));
        string pickup = Sequence(actor, 40);
        actor.EndDrag();
        check(pickup == "Sit_End PickUp" && Sequence(actor, 36) == "Sit_Begin Sit_Loop" && !actor.IsLanding,
              "pickup and release play the applicable native segments exactly once");
        var auto = new Actor(data, BehaviorOptions.Default with
            { Walk = false, Sleep = false, Special = false, Activity = 100 }, new Random(68));
        check(Sequence(auto, 1200).StartsWith("Idle Sit_Begin Sit_Loop Sit_End Idle", StringComparison.Ordinal),
              "automatic behavior enters and leaves via native segments");
        foreach (int fps in new[] { 30, 60, 144 })
        {
            actor = Create(rig, Behavior.Sit);
            Sequence(actor, fps);
            actor.SetMode(Behavior.Walk);
            // 0.18 s exit + 0.20 s entry. The rounding error applies once to the whole route.
            int frames = (int)Math.Ceiling(.38 * fps);
            bool timing = Sequence(actor, frames - 1, fps) == "Sit_End IdleToMove";
            actor.Update(1f / fps, Width, Height);
            check(timing && actor.CurrentClip == "Move", $"segment timing carries fractional frames at {fps} FPS");
        }
    }

    private static void Interruptions(ModelData data, Action<bool, string> check)
    {
        var actor = Create(data, Behavior.Sit);
        Sequence(actor, 30);
        actor.SetMode(Behavior.Walk);
        Sequence(actor, 8);
        actor.SetMode(Behavior.Sleep);
        check(Sequence(actor, 4) == "Sit_End Sleep", "replace a pending destination without replaying the exit");
        actor.SetMode(Behavior.Sit);
        Sequence(actor, 2);
        actor.SetMode(Behavior.Idle);
        Sequence(actor, 24);
        check(actor.CurrentClip == "Idle" && actor.Mesh.Outgoing == null, "interrupt an entrance without a stale queued hold");
        actor.SetMode(Behavior.Sit);
        Sequence(actor, 25);
        actor.Interact();
        actor.PlaySpecialOnce();
        actor.Interact();
        actor.BeginDrag(new(160, 120));
        actor.Update(.02f, Width, Height);
        actor.EndDrag();
        check(Sequence(actor, 50) == "Sit_Begin Sit_Loop" && !actor.IsTemporaryAction && !actor.IsLanding,
              "a fast drop during a pending exit cancels stale temporary actions");
        foreach (var initial in new[] { Behavior.Idle, Behavior.Sit })
        {
            bool follows = true;
            for (int frame = 0; frame < 11; ++frame)
            {
                actor = Create(data, initial);
                Sequence(actor, 30);
                float originalHeight = actor.Mesh.Bounds.Height;
                actor.SetMode(initial == Behavior.Sit ? Behavior.Idle : Behavior.Sit);
                Sequence(actor, frame);
                float start = Math.Abs(actor.Mesh.Bounds.Height - originalHeight);
                actor.SetMode(initial);
                for (int i = 0; i < 15; ++i)
                {
                    actor.Update(1f / 60, Width, Height);
                    float distance = Math.Abs(actor.Mesh.Bounds.Height - originalHeight);
                    follows &= distance <= start + .25f && (i <= frame || distance <= .25f);
                }
            }
            check(follows, $"reversing the native segment returns directly to {initial} from every intermediate frame");
        }
        var variants = Edit(clips =>
        {
            foreach (var phase in new[] { "Begin", "Loop", "End" })
            {
                clips["C1_Sit_" + phase] = clips["Sit_" + phase]!.DeepClone();
                clips["C2_Sit_" + phase] = clips["Sit_" + phase]!.DeepClone();
                clips.Remove("Sit_" + phase);
            }
        });
        actor = Create(variants, Behavior.Sit);
        Sequence(actor, 20);
        string original = actor.CurrentClip;
        bool restored = true;
        for (int i = 0; i < 16; ++i)
        {
            actor.Interact();
            Sequence(actor, 22);
            actor.PlaySpecialOnce();
            Sequence(actor, 55);
            restored &= actor.CurrentClip == original;
        }
        check(restored, "nested temporary actions restore the exact original loop variant");
        bool stable = true;
        for (int frame = 0; frame < 240; ++frame)
        {
            actor.SetMode((Behavior)(1 + frame % 5));
            if (frame % 5 == 0) actor.Interact();
            actor.Update(1f / 120, Width, Height);
            stable &= actor.Mesh.Bounds.Usable && actor.Mesh.Count > 0;
        }
        actor.SetMode(Behavior.Sit);
        Sequence(actor, 50);
        check(stable && actor.CurrentClip == original && !actor.IsTemporaryAction,
              "rapid input leaves finite geometry and honors the final selection");
        actor.SetMode(Behavior.Sleep);
        actor.PrepareThumbnail();
        actor.Update(0, Width, Height);
        check(actor.CurrentClip == "Sleep" && actor.Mesh.Outgoing == null,
              "scene thumbnail bypasses in-flight native transitions");
    }

    private static void Blend(Action<bool, string> check)
    {
        var data = Edit(clips =>
        {
            clips["Idle"] = JsonNode.Parse("""{"bones":{"toy":{"translate":[{},{"time":1}]}}}""");
            clips["Sleep"] = JsonNode.Parse("""{"bones":{"toy":{"translate":[{"y":35},{"time":1,"y":35}]}}}""");
        });
        var actor = Create(data);
        actor.Update(0, Width, Height);
        float before = actor.Mesh.Bounds.Bottom;
        actor.SetMode(Behavior.Sleep);
        float previous = 0;
        bool smooth = true;
        for (int frame = 1; frame <= 36; ++frame)
        {
            actor.Update(.01f, Width, Height);
            float t = frame / 36f, y = actor.Mesh.Bounds.Bottom - before;
            smooth &= Math.Abs(y - 35 * t * t * (3 - 2 * t)) < .001f && y >= previous &&
                      Math.Abs(actor.Mesh.Bounds.Height - 100) < .001f && actor.Mesh.Outgoing == null;
            previous = y;
        }
        check(smooth && Math.Abs(previous - 35) < .001f, "fallback eases bones monotonically at constant scale");
        actor.SetMode(Behavior.Walk);
        float Speed()
        {
            float start = actor.Center;
            actor.Update(1f / 60, Width, Height);
            return actor.Center - start;
        }
        float first = Speed();
        Sequence(actor, 30);
        float cruise = Speed();
        actor.SetMode(Behavior.Idle);
        float brake = Speed();
        Sequence(actor, 20);
        check(first > 0 && first < cruise * .05f && brake < cruise && brake > cruise * .9f && Speed() == 0,
              "walking eases into motion and brakes as the walk pose fades");
    }

    private static void Reflection(Action<bool, string> check)
    {
        const string reflected = """{"bones":{"toy":{"scale":[{"x":-1},{"time":1,"x":-1}]}}}""";
        var data = Edit(clips =>
        {
            clips["Idle"] = JsonNode.Parse("""{"bones":{"toy":{"scale":[{"x":1},{"time":1,"x":1}]}}}""");
            clips["Sleep"] = JsonNode.Parse(reflected);
            clips["PickUp"] = JsonNode.Parse(reflected);
        });
        var authored = Edit(clips =>
        {
            clips["IdleToSleep"] = JsonNode.Parse(reflected);
            clips["Sleep"] = JsonNode.Parse(reflected);
        });
        var native = Create(authored);
        native.Update(0, Width, Height);
        native.SetMode(Behavior.Sleep);
        native.Update(.02f, Width, Height);
        check(native.CurrentClip == "IdleToSleep" && native.Mesh.Outgoing == null,
            "preserve an authored flip inside a dedicated transition");
        var unkeyed = Create(authored, Behavior.Sleep);
        Sequence(unkeyed, 75);
        unkeyed.SetMode(Behavior.Idle);
        unkeyed.Update(0, Width, Height);
        unkeyed.Update(1f / 60, Width, Height);
        check(unkeyed.Mesh.Outgoing != null, "detect a return to setup orientation after a zero-time boundary");
        foreach (bool software in new[] { false, true })
        {
            using var surface = new SpineSurface(data.Texture, software);
            string device = surface.Software ? "WARP" : "D3D11";
            var actor = Create(data);
            byte[] Frame(float seconds)
            {
                actor.Update(seconds, Width, Height);
                surface.Draw(actor.Mesh, Width, Height, 1, false);
                return surface.ReadBgra();
            }
            var right = new Vector2(Width / 2f + .45f * Height * .48f, Height * (.98f - .52f * .48f));
            var left = new Vector2(Width - right.X, right.Y);
            var idle = Frame(0);
            actor.SetMode(Behavior.Sleep);
            var start = Frame(0);
            bool hit = actor.HitTest(right) && !actor.HitTest(left);
            check(actor.Mesh.Outgoing != null && actor.Mesh.OutgoingOpacity == 1 && start.SequenceEqual(idle),
                $"{device} reflection starts on the intact previous pose");
            Frame(.055f);
            var middle = Frame(.055f);
            Frame(.06f);
            hit &= actor.HitTest(left) && !actor.HitTest(right);
            var end = Frame(.06f);
            int changed = 0, error = 0;
            for (int i = 0; i < end.Length; ++i)
            {
                if (idle[i] != end[i]) changed++;
                error = Math.Max(error, Math.Abs(middle[i] * 2 - (idle[i] + end[i])));
            }
            check(changed > 100 && error <= 3 && actor.Mesh.Outgoing == null,
                $"{device} mirrored midpoint blends complete premultiplied frames including alpha");
            check(hit, $"{device} hit testing follows the dominant silhouette during a reflection");
            actor.SetMode(Behavior.Idle);
            var partlyAwake = Frame(.07f);
            actor.SetMode(Behavior.Sleep);
            var reversed = Frame(0);
            check(partlyAwake.Zip(reversed).All(p => Math.Abs(p.First - p.Second) <= 1),
                $"{device} reverse a reflection without flashing the opposite pose");
            Frame(.1f);
            actor.SetMode(Behavior.Idle);
            Frame(.04f);
            actor.Update(.02f, Width + 64, Height);
            surface.Draw(actor.Mesh, Width + 64, Height, 1, false);
            check(actor.Mesh.Outgoing == null && surface.ReadBgra().Length == (Width + 64) * Height * 4,
                $"{device} resize drops the old snapshot and render target");
            actor = Create(data);
            Frame(0);
            actor.SetMode(Behavior.Sleep);
            Frame(.03f);
            actor.BeginDrag(right);
            var moved = right - new Vector2(72, 20);
            actor.MoveDrag(moved);
            var dragging = Frame(.01f);
            int Alpha(Vector2 point) => dragging[4 * ((int)point.Y * Width + (int)point.X) + 3];
            check(actor.Mesh.Outgoing != null && actor.HitTest(moved) && !actor.HitTest(right) &&
                  Alpha(moved) > 190 && Alpha(right) == 0,
                $"{device} drag translates the fading pose, its cached image and hit targets together");
            actor.ScalePercent = 80;
            Frame(0);
            check(actor.Mesh.Outgoing == null, $"{device} manual scaling invalidates the previous projection");
        }
    }
}
