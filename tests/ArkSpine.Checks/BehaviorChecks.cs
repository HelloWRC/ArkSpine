using System.Numerics;
using System.Text;
using ArkSpine.Core.Playback;
using ArkSpine.Graphics;

namespace ArkSpine.Checks;

internal static class BehaviorChecks
{
    private const float Step = 1f / 60;
    private const int Height = 160;
    private const int Width = 384;

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now;
        public override TimeZoneInfo LocalTimeZone { get; } =
            TimeZoneInfo.CreateCustomTimeZone("UTC+8", TimeSpan.FromHours(8), "UTC+8", "UTC+8");
        public override DateTimeOffset GetUtcNow() => _now.ToUniversalTime();
        public void Set(int hour, int minute = 0, int second = 0) =>
            _now = new DateTimeOffset(2026, 12, 26, hour, minute, second, LocalTimeZone.BaseUtcOffset);
    }

    public static void Run(ModelData model, string output, Action<bool, string> check)
    {
        VerifySleep(model, check);
        VerifyChoices(model, check);
        // A deliberately wider walk cycle and a stationary idle make the envelope and bounce measurable.
        var data = ModelData.Load(TestRig.Atlas, Encoding.UTF8.GetBytes("""
            {
              "skeleton":{"hash":"motion","spine":"3.8.99"},
              "bones":[{"name":"root"},{"name":"robot","parent":"root","y":50}],
              "slots":[{"name":"face","bone":"robot","attachment":"tile"}],
              "skins":[{"name":"default","attachments":{"face":{"tile":{"width":100,"height":100}}}}],
              "animations":{
                "Idle":{"bones":{"robot":{"translate":[{},{"time":1}]}}},
                "Move":{"bones":{"robot":{"scale":[{"x":1.16},{"time":0.4,"x":1.16}]}}},
                "Sleep":{"bones":{"robot":{"translate":[{},{"time":1}]}}},
                "PickUp":{"bones":{"robot":{"translate":[{},{"time":1}]}}}
              }
            }
            """), TestRig.SideTexture());
        VerifyWake(TransitionChecks.BridgeRig(), data, check);
        VerifyWalk(data, output, check);
        VerifyTurn(data, check);
        VerifyLanding(data, check);
    }

    private static void VerifySleep(ModelData model, Action<bool, string> check)
    {
        var clock = new Clock();
        var sleepOnly = BehaviorOptions.Default with { Walk = false, Sit = false, Sleep = true, Special = false, Activity = 100 };
        clock.Set(21, 59, 59);
        var automatic = new Actor(model, sleepOnly, new Random(31), clock);
        var fixedSleep = new Actor(model, sleepOnly with { Mode = Behavior.Sleep }, new Random(42), clock);
        bool awake = true;
        for (int i = 0; i < 1200; ++i)
        {
            automatic.Update(.05f, Width, Height);
            awake &= automatic.Current == Behavior.Idle;
        }
        check(awake && !automatic.IsNight, "21:59:59 local: no automatic sleep");
        check(fixedSleep.Current == Behavior.Sleep, "daytime fixed sleep starts immediately");
        clock.Set(22);
        fixedSleep.Update(Step, Width, Height);
        for (int i = 0; i < 300 && automatic.Current != Behavior.Sleep; ++i)
            automatic.Update(.05f, Width, Height);
        check(automatic.Current == Behavior.Sleep && fixedSleep.Current == Behavior.Sleep, "22:00 local: automatic sleep becomes available");
        clock.Set(0);
        fixedSleep.Update(Step, Width, Height);
        bool stayedAsleep = true;
        for (int i = 0; i < 1200; i++)
        {
            if (i == 600) automatic.Configure(sleepOnly with { Activity = 10 });
            automatic.Update(.1f, Width, Height);
            stayedAsleep &= automatic.CurrentClip == "Sleep";
        }
        check(stayedAsleep && fixedSleep.Current == Behavior.Sleep, "no sleep timeout across midnight or activity changes");
        clock.Set(5, 59, 59);
        var grabbed = new Actor(model, sleepOnly with { Mode = Behavior.Sleep }, clock: clock);
        var autoGrabbed = new Actor(model, sleepOnly, new Random(31), clock);
        for (int i = 0; i < 300 && autoGrabbed.Current != Behavior.Sleep; ++i)
            autoGrabbed.Update(.05f, Width, Height);
        grabbed.Update(Step, Width, Height);
        grabbed.BeginDrag(new(Width/2, Height/2));
        autoGrabbed.BeginDrag(new(Width/2, Height/2));
        fixedSleep.Interact();
        check(automatic.IsNight && grabbed.IsHeld, "05:59:59 local: hold and interaction start before dawn");
        clock.Set(6);
        grabbed.EndDrag();
        autoGrabbed.EndDrag();
        automatic.Update(Step, Width, Height);
        for (int i = 0; i < 60; i++) fixedSleep.Update(Step, Width, Height);
        check(!automatic.IsNight && automatic.Current == Behavior.Idle && autoGrabbed.Current == Behavior.Idle,
            "06:00 local: automatic sleep ends, including when released after dawn");
        check(grabbed.Current == Behavior.Sleep && fixedSleep.Current == Behavior.Sleep,
            "manual sleep survives dawn, interaction and drag");
        automatic.SetMode(Behavior.Sleep);
        automatic.PrepareThumbnail();
        automatic.Update(0, Width, Height);
        check(automatic.CurrentClip == "Sleep", "daytime temporary sleep and thumbnail");
        automatic.SetMode(null);
        check(automatic.Current == Behavior.Idle && automatic.Mode == Behavior.Automatic, "restoring auto clears manual sleep");
        clock.Set(12);
        var input = new Actor(model, sleepOnly with { Sleep = false }, clock: clock);
        input.SetMode(Behavior.Sleep);
        input.Interact();
        for (int i = 0; i < 70; ++i) input.Update(Step, Width, Height);
        check(input.Current == Behavior.Sleep && input.Mode == Behavior.Sleep,
            "manual sleep works at noon even with automatic sleep disabled");
        clock.Set(23);
        fixedSleep.Update(Step, Width, Height);
        check(fixedSleep.Current == Behavior.Sleep && fixedSleep.Mode == Behavior.Sleep, "fixed sleep remains active");
        var disabled = new Actor(model, sleepOnly with { Sleep = false }, clock: clock);
        for (int i = 0; i < 700; ++i) disabled.Update(.08f, Width, Height);
        check(disabled.Current == Behavior.Idle, "sleep toggle still applies at night");
    }

    private static void VerifyWake(ModelData model, ModelData noTouch, Action<bool, string> check)
    {
        var clock = new Clock();
        clock.Set(23);
        var options = BehaviorOptions.Default with { Walk = false, Sit = false, Special = false, Activity = 100 };
        var actor = new Actor(model, options, new Random(31), clock);
        void WaitForSleep(Actor subject)
        {
            for (int i = 0; i < 150 && subject.CurrentClip != "Sleep"; i++)
                subject.Update(.05f, Width, Height);
            if (subject.CurrentClip != "Sleep") throw new Exception("Expected automatic sleep");
        }
        WaitForSleep(actor);
        actor.Interact();
        var sequence = new List<string> { actor.CurrentClip };
        for (int i = 0; i < 90; ++i)
        {
            actor.Update(Step, Width, Height);
            if (actor.CurrentClip != sequence[^1]) sequence.Add(actor.CurrentClip);
        }
        check(sequence.SequenceEqual(["SleepToIdle", "Interact", "Idle"]) && !actor.IsTemporaryAction,
            "wake and play interaction once, then wait in idle");
        WaitForSleep(actor);
        actor.BeginDrag(new(Width / 2, Height / 2));
        actor.EndDrag();
        check(actor.Current == Behavior.Idle, "night-time drag wakes automatic sleep after a new sleep draw");
        WaitForSleep(actor);
        actor.PlaySpecialOnce();
        for (int i = 0; i < 90; i++) actor.Update(Step, Width, Height);
        check(actor.Current == Behavior.Idle, "user-triggered special wakes automatic sleep");
        WaitForSleep(actor);
        actor.Configure(options with { Sleep = false });
        check(actor.CurrentClip == "SleepToIdle", "disabling automatic sleep starts waking immediately");
        for (int i = 0; i < 180; ++i) actor.Update(.05f, Width, Height);
        check(actor.CurrentClip == "Idle", "no further sleep while disabled");

        var fallback = new Actor(noTouch, options, new Random(31), clock);
        WaitForSleep(fallback);
        fallback.Interact();
        for (int i = 0; i < 3; i++) fallback.Update(.1f, Width, Height);
        check(fallback.Current == Behavior.Sleep, "fallback interaction hop runs before waking");
        fallback.Update(.05f, Width, Height);
        check(fallback.Current == Behavior.Idle, "missing touch clip still wakes automatic sleep");
    }

    private sealed class Ticket(int index) : Random(1)
    {
        public override int Next(int maxValue) => index % maxValue;
    }

    private static void VerifyChoices(ModelData model, Action<bool, string> check)
    {
        var clock = new Clock();
        Behavior[] Draw(int hour, int tickets, int width = Width)
        {
            clock.Set(hour);
            var choices = new Behavior[tickets];
            for (int i = 0; i < tickets; i++)
            {
                var actor = new Actor(model, BehaviorOptions.Default with { Activity = 100 }, new Ticket(i), clock)
                    { ScalePercent = 100 };
                for (int j = 0; j < 60 && actor.Current == Behavior.Idle; ++j)
                    actor.Update(.1f, width, Height);
                choices[i] = actor.Current;
            }
            return choices.Order().ToArray();
        }
        check(Draw(12, 4).SequenceEqual([Behavior.Walk, Behavior.Walk, Behavior.Sit, Behavior.Special]),
            "daytime walk has twice the weight of each other action");
        check(Draw(23, 5).SequenceEqual([Behavior.Walk, Behavior.Walk, Behavior.Sit, Behavior.Sleep, Behavior.Special]),
            "night-time pool also includes one sleep choice");
        check(Draw(23, 3, 80).SequenceEqual([Behavior.Sit, Behavior.Sleep, Behavior.Special]),
            "narrow slots exclude both walk choices");
    }

    private static void VerifyWalk(ModelData data, string output, Action<bool, string> check)
    {
        var actor = new Actor(data, BehaviorOptions.Default with { Mode = Behavior.Walk }) { ScalePercent = 100 };
        using var surface = new SpineSurface(data.Texture);
        actor.Update(0, Width, Height);
        float left = 1, right = -1;
        bool bounded = true, aligned = true;
        var directions = new HashSet<int>();
        int reversals = 0, previous = 0;
        for (int i = 0; i < 750; ++i)
        {
            float start = actor.Center;
            actor.Update(Step, Width, Height);
            int moving = Math.Sign(actor.Center - start);
            foreach (var v in actor.Mesh.Vertices)
            {
                left = Math.Min(left, v.Position.X);
                right = Math.Max(right, v.Position.X);
                bounded &= Math.Abs(v.Position.X) <= 1.00001f;
            }
            if (moving == 0) continue;
            if (previous != 0 && moving != previous) ++reversals;
            previous = moving;
            // The texture's right edge (nose) must be ahead of its left edge on every moving frame.
            var vertices = actor.Mesh.Vertices;
            var rightEdge = 0f;
            var leftEdge = 0f;
            foreach (var v in vertices)
                if (v.Uv.X > .5f) rightEdge += v.Position.X; else leftEdge += v.Position.X;
            aligned &= Math.Sign(rightEdge - leftEdge) == moving;
            if (directions.Contains(moving) || Math.Abs(actor.Center - .5f) < .09f) continue;
            directions.Add(moving);
            surface.Draw(actor.Mesh, Width, Height, 1, false);
            var bgra = surface.ReadBgra();
            int total = 0, red = 0;
            for (int j = 0; j < bgra.Length; j += 4)
            {
                if (bgra[j+2] > 230 && bgra[j+1] < 90 && bgra[j] < 70)
                {
                    total += (j / 4) % Width;
                    ++red;
                }
                (bgra[j], bgra[j+2]) = (bgra[j+2], bgra[j]);
            }
            check(red > 30 && (total / (float)red - actor.Center * Width) * moving > 30,
                moving > 0 ? "right-facing GPU output" : "left-facing GPU output");
            File.WriteAllBytes(Path.Combine(output, moving > 0 ? "right.png" : "left.png"), TestRig.Encode(Width, Height, bgra));
        }
        Console.WriteLine($"Walk travel: {left:F5} .. {right:F5}, center={actor.Center:R}, turns={reversals}, signs={directions.Count}, aligned={aligned}");
        check(aligned && directions.Count == 2 && reversals >= 3, "facing always agrees with signed motion across turns");
        check(bounded && left <= -.999f && right >= .999f, "full walking range accounts for a wider moving silhouette");
        foreach (var width in new[] { 110, 28, 700, 1, 190, 450 })
        {
            for (int i = 0; i < 90; i++)
            {
                actor.Update(Step, width, Height);
                foreach (var v in actor.Mesh.Vertices) bounded &= Math.Abs(v.Position.X) < 1.0001f;
            }
        }
        check(bounded, "width changes and narrow slots stay bounded");
        actor.Update(Step, 180, Height);
        float narrow = actor.Center;
        for (int i = 0; i < 60; ++i) actor.Update(Step, 180, Height);
        check(narrow == .5f && actor.Center == narrow, "no rapid flipping in a two-pixel travel range");
    }

    private static void VerifyTurn(ModelData data, Action<bool, string> check)
    {
        foreach (int fps in new[] { 30, 60, 120 })
        {
            var actor = new Actor(data, BehaviorOptions.Default with { Mode = Behavior.Walk }) { ScalePercent = 100 };
            float dt = 1f / fps;
            float Extent(bool horizontal)
            {
                float min = float.PositiveInfinity, max = float.NegativeInfinity;
                foreach (var vertex in actor.Mesh.Vertices)
                {
                    float value = horizontal ? vertex.Position.X : vertex.Position.Y;
                    min = Math.Min(min, value);
                    max = Math.Max(max, value);
                }
                return max - min;
            }
            actor.Update(0, Width, Height);
            float width = Extent(true), height = Extent(false);
            float edge = 1 - width / 4;
            for (int i = 0; i < fps * 3 && actor.Center < edge - .00001f; i++)
                actor.Update(dt, Width, Height);
            float last = 1;
            bool smooth = true;
            int frames = fps / 5;
            for (int i = 1; i <= frames; ++i)
            {
                actor.Update(dt, Width, Height);
                float ratio = Extent(true) / width;
                smooth &= (i <= frames / 2 ? ratio < last : ratio > last) &&
                    Math.Abs(actor.Center - edge) < .00001f && Math.Abs(Extent(false) - height) < .00001f &&
                    actor.HitTest(new(edge * Width, Height / 2));
                if (i == frames / 2)
                    smooth &= ratio is > .1f and < .25f && !actor.HitTest(new(edge * Width - 40, Height / 2));
                last = ratio;
            }
            actor.Update(dt, Width, Height);
            check(smooth && Math.Abs(last - 1) < .0001f && actor.Center < edge - .0001f,
                $"200 ms turn at {fps} FPS stays anchored, visible and hittable before departure");
        }
    }

    private static void VerifyLanding(ModelData data, Action<bool, string> check)
    {
        var actor = new Actor(data, BehaviorOptions.Default with { Mode = Behavior.Idle });
        float Size() => actor.Mesh.Vertices.ToArray().Max(v => v.Position.Y) - actor.Mesh.Vertices.ToArray().Min(v => v.Position.Y);
        float Feet() => (1 - actor.Mesh.Vertices.ToArray().Min(v => v.Position.Y)) * Height * .5f;
        actor.Update(0, Width, Height);
        float floor = Feet(), fullSize = Size();
        actor.BeginDrag(new(Width / 2, Height / 2));
        actor.MoveDrag(new(260, 20));
        for (int i = 0; i < 12; ++i) actor.Update(Step, Width, Height);
        float held = Feet(), heldSize = Size();
        actor.EndDrag();
        actor.Update(0, Width, Height);
        check(actor.IsLanding && !actor.IsHeld && Math.Abs(Feet() - held) < .1f &&
              Math.Abs(Size() - heldSize) < .001f && floor - held > 5, "release starts at the actual held height and scale");
        float bounce = 0;
        bool contact = false, valid = true, inAir = false;
        int rebounds = 0;
        for (int i = 0; i < 45; ++i)
        {
            actor.Update(Step, Width, Height);
            if (Math.Abs(Feet() - floor) < .02f) contact = true;
            if (contact)
            {
                bounce = Math.Max(bounce, floor - Feet());
                bool lifted = floor - Feet() > .02f;
                if (lifted && !inAir) rebounds++;
                inAir = lifted;
            }
            valid &= Feet() <= floor + .001f && actor.HitTest(new(actor.Center * Width, Feet() - Height * fullSize / 4)) &&
                Math.Abs(Size() - fullSize) < .001f;
        }
        check(valid && contact && Math.Abs(heldSize - fullSize) < .001f && bounce is > .35f and < 1.2f && rebounds == 1,
            $"one positional rebound ({bounce:F2} DIP), unchanged size on pickup and landing, correct hit region");
        check(!actor.IsLanding && Math.Abs(Feet() - floor) < .01f && Math.Abs(Size() - fullSize) < .001f,
            "spring settles without drift");
        actor.BeginDrag(new(260, 90));
        actor.Update(Step, Width, Height);
        actor.EndDrag();
        actor.Update(.04f, Width, Height);
        actor.BeginDrag(new(260, 90));
        check(actor.IsHeld && !actor.IsLanding, "re-grabbing interrupts the spring");
        actor.CancelDrag();
        check(!actor.IsHeld && !actor.IsLanding, "lost capture or teardown never creates a new bounce");
        foreach (float height in new[] { 120, 160, 180, 320 })
        foreach (float release in new[] { .76f, .9f, .98f })
        {
            var landing = new Landing(release);
            int peaks = 0;
            float previous = (.98f - release) * height, speed = 0, peak = 0;
            for (int i = 0; i < 720; ++i)
            {
                float y = (.98f - landing.Sample(.001f)) * height;
                if (speed > 0 && y <= previous) { peaks++; peak = previous; }
                speed = y - previous;
                previous = y;
            }
            if (peaks != 1 || !landing.Settled || peak > height * .0073f || previous != 0)
                throw new Exception($"Unexpected bounce at height {height}, release {release}: {peaks}, {peak}");
        }
        check(true, "one rebound only, at most 0.73% of height across release points");
        foreach (var step in new[] { 1f / 30, 1f / 120, .075f })
        {
            actor.BeginDrag(new(260, 90));
            actor.MoveDrag(new(-400, 10));
            actor.Update(step, Width, Height);
            actor.EndDrag();
            bool inside = true;
            for (float t = 0; t < .65f; t += step)
            {
                actor.Update(step, Width, Height);
                foreach (var vertex in actor.Mesh.Vertices)
                    inside &= Math.Max(Math.Abs(vertex.Position.X), Math.Abs(vertex.Position.Y)) <= 1.0001f;
            }
            check(inside && !actor.IsLanding && Math.Abs(Feet() - floor) < .01f,
                $"bounded, settled edge drop at {step * 1000:F1} ms per frame");
        }
    }
}
