using ArkSpine.Core.Playback;

namespace ArkSpine.Checks;

internal static class FrameRateChecks
{
    public static void Run(ModelData model, Action<bool, string> check)
    {
        var defaults = FrameRates.Defaults;
        check(defaults.ForSupply(true) == FrameRate.Display && defaults.ForSupply(false) == FrameRate.Fps30,
            "AC uses every compositor tick, battery defaults to 30 FPS");
        check(FrameRates.FromStorage(75, null) == defaults &&
              FrameRates.FromStorage(60, 0) == new FrameRates(FrameRate.Fps60, FrameRate.Display) &&
              FrameRates.FromStorage(30, -1) == new FrameRates(FrameRate.Fps30, FrameRate.Fps30),
            "global preference validation and independent recovery");

        var pacer = new FramePacer();
        foreach (int hz in new[] { 24, 30, 48, 60, 75, 90, 120, 144, 165, 240 })
        {
            foreach (var rate in Enum.GetValues<FrameRate>())
            {
                pacer.Reset();
                int frames = 0;
                double seconds = 0;
                for (int i = 1; i <= hz * 10; i++)
                {
                    var stamp = TimeSpan.FromSeconds(i / (double)hz);
                    if (!pacer.TryAdvance(stamp, rate, out float dt)) continue;
                    frames++;
                    seconds += dt;
                    if (pacer.TryAdvance(stamp, rate, out _)) throw new Exception("Duplicate callback drew twice.");
                }
                int target = rate == FrameRate.Display ? hz : Math.Min((int)rate, hz);
                if (frames != 10 * target || Math.Abs(seconds - 10) > .001)
                    throw new Exception($"{hz} Hz, {rate}: {frames} submitted in {seconds:F5}s; expected {target * 10}.");
            }
            check(true, $"30/60/display cadence and elapsed time at {hz} Hz");
        }

        foreach (double hz in new[] { 59.94, 119.88, 143.86 })
        {
            foreach (var rate in Enum.GetValues<FrameRate>())
            {
                pacer.Reset();
                int frames = 0;
                for (int i = 1; i <= 3600; i++)
                {
                    double time = i / hz + .0004 * Math.Sin(i * 1.3);
                    if (pacer.TryAdvance(TimeSpan.FromSeconds(time), rate, out _)) frames++;
                }
                double expected = rate == FrameRate.Display ? hz : Math.Min(hz, (int)rate);
                if (Math.Abs(frames * hz / 3600 - expected) > .1)
                    throw new Exception($"Drift at {hz} Hz, {rate}: {frames} drawn");
            }
            check(true, $"no drift with fractional refresh and jitter at {hz} Hz");
        }

        pacer.Reset();
        double elapsed = 0;
        int[] counts = new int[4];
        var modes = new[] { FrameRate.Display, FrameRate.Fps30, FrameRate.Fps60, FrameRate.Display };
        for (int i = 1; i <= 480; i++)
        {
            int group = (i - 1) / 120;
            if (pacer.TryAdvance(TimeSpan.FromSeconds(i / 120d), modes[group], out float dt))
            {
                elapsed += dt;
                counts[group]++;
            }
        }
        check(counts.SequenceEqual([120, 30, 60, 120]) && Math.Abs(elapsed - 4) < .001,
            "live policy switch without resetting animation time");
        check(pacer.TryAdvance(TimeSpan.FromSeconds(10), FrameRate.Fps30, out _) &&
              !pacer.TryAdvance(TimeSpan.FromSeconds(10.001), FrameRate.Fps30, out _),
            "stall does not produce a catch-up burst");

        var results = new List<float>();
        foreach (var rate in Enum.GetValues<FrameRate>())
        {
            var actor = new Actor(model, BehaviorOptions.Default with { Mode = Behavior.Walk });
            pacer.Reset();
            for (int i = 1; i <= 288; ++i)
                if (pacer.TryAdvance(TimeSpan.FromSeconds(i / 144d), rate, out float dt))
                    actor.Update(dt, 1024, 180);
            results.Add(actor.Center);
        }
        check(results.Min() > .5f && results.Max() - results.Min() < .0001f, "same walk distance at every rate");
    }
}
