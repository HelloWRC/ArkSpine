using System.Numerics;
using System.Text.Json;
using ArkSpine.Checks;
using ArkSpine.Core.Catalog;
using ArkSpine.Core.Playback;
using ArkSpine.Graphics;

var output = Path.GetFullPath(args.Length > 0 ? args[0] : "artifacts/checks");
Directory.CreateDirectory(output);
var catalogFolder = Path.Join(output, "..", "metadata");
var options = BehaviorOptions.Default with { Mode = Behavior.Idle };
int passed = 0;
void Check(bool ok, string label)
{
    if (!ok) throw new Exception("Failed: " + label);
    Console.WriteLine("PASS " + label);
    passed++;
}

var model = ModelData.Load(TestRig.Atlas, TestRig.Json, TestRig.Png);
var binary = ModelData.Load(TestRig.Atlas, TestRig.Binary(), TestRig.Png);
var missingHash = System.Text.Encoding.UTF8.GetString(TestRig.Json).Replace("\"hash\":\"test\",", "");
Check(ModelData.Load(TestRig.Atlas, System.Text.Encoding.UTF8.GetBytes(missingHash), TestRig.Png).Standing.Usable,
    "optional JSON header hash");
Check(model.Animations.Has(Behavior.Sleep) && model.Animations.Has(Behavior.Lift) &&
    model.Animations.Has(Behavior.Interact), "JSON skeleton, action families and pickup");
Check(binary.Skeleton.Bones.Count == 1 && binary.Standing.Usable, "binary 3.8 skeleton");
// Preserve the original pixel-probe positions irrespective of the scene default.
var rigged = new Actor(ModelData.Load(TestRig.Atlas, TestRig.MaskedMesh, TestRig.Png), options) { ScalePercent = 90 };
rigged.Update(0, 230, 200);
var firstMesh = rigged.Mesh.Vertices.ToArray();
Check(rigged.Mesh.Ranges.Length == 2 && rigged.Mesh.Ranges[0].Mode == Spine.BlendMode.Normal &&
      rigged.Mesh.Ranges[1].Mode == Spine.BlendMode.Additive && rigged.Mesh.Ranges[1].Count == 6,
      "mask ends before additive slot; original draw order preserved");
Check(rigged.Mesh.Bounds.Left > -33 && rigged.Mesh.Bounds.Right > 44 && firstMesh.Any(p => p.Dark.Y > .1f),
      "clipped geometry and two-color tint");
for (int i = 0; i < 5; i++) rigged.Update(.1f, 230, 200);
Check(!firstMesh.SequenceEqual(rigged.Mesh.Vertices.ToArray()), "weighted bones and deform animation");
using (var surface = new SpineSurface(rigged.Model.Texture))
{
    surface.Draw(rigged.Mesh, 230, 200, 1, false);
    byte[] frame = surface.ReadBgra();
    Check(frame[(100 * 230 + 120) * 4 + 3] > 0 && frame[(100 * 230 + 20) * 4 + 3] == 0, "clipped D3D11 frame");
}
var toy = new Actor(model, options, new Random(15)) { ScalePercent = 90 };
void Frames(int count)
{
    for (int i = 0; i < count; i++) toy.Update(1 / 60f, 360, 200);
}

Frames(1);
Check(toy.HitTest(new(180, 100)) && !toy.HitTest(new(92, 20)) && !toy.HitTest(new(0, 100)), "mesh and transparency hit testing");
foreach (var software in new[] { false, true })
{
    using var surface = new SpineSurface(model.Texture, software);
    Console.WriteLine($"Direct3D driver: {(surface.Software ? "WARP" : "hardware")}");
    surface.Draw(toy.Mesh, 360, 200, 2, false);
    var pixels = surface.ReadBgra();
    Check(surface.Width == 720 && surface.Height == 400 && pixels[3] == 0 &&
          pixels[(200 * 720 + 360) * 4 + 3] == 255, "transparent render target, DPI x2");
    int covered = 0, partial = 0;
    for (int i = 0; i < pixels.Length; i += 4)
    {
        byte a = pixels[i+3];
        if (a > 0) covered++;
        if (a is > 0 and < 255) partial++;
        if (Math.Max(pixels[i], Math.Max(pixels[i+1], pixels[i+2])) > a + 1)
            throw new Exception("Expected premultiplied alpha.");
        (pixels[i], pixels[i+2]) = (pixels[i+2], pixels[i]);
    }
    Check(covered > 30000 && partial > 20, "premultiplied color and antialiased edges");
    File.WriteAllBytes(Path.Join(output, software ? "warp.png" : "device.png"), TestRig.Encode(720, 400, pixels));
    surface.Draw(toy.Mesh, 180, 100, 1, false);
    Check(surface.ReadBgra().Length == 72000, "resize and readback");
}

toy.SetMode(Behavior.Sit);
Check(toy.CurrentClip == "Sit_Begin", "enter sitting");
Frames(40);
Check(toy.CurrentClip == "Sit_Loop" && toy.Mesh.Bounds.Height < model.Standing.Height * .8f, "sit stays smaller");
toy.Interact();
Check(toy.Current == Behavior.Interact, "touch interrupts");
Frames(75);
Check(toy.CurrentClip == "Sit_Loop", "resume sitting");
toy.PlaySpecialOnce();
Frames(75);
Check(toy.CurrentClip == "Sit_Loop", "one-shot special restores previous mode");
toy.SetMode(Behavior.Special);
Frames(180);
Check(toy.Current == Behavior.Special && !toy.IsTemporaryAction, "fixed special loops");
toy.BeginDrag(new Vector2(180, 100));
toy.MoveDrag(new(-300, -500));
Frames(15);
Check(toy.IsHeld && toy.Mesh.Vertices.ToArray().All(v => Math.Abs(v.Position.X) < 1.001f &&
    Math.Abs(v.Position.Y) < 1.001f), "drag bounded to scene component");
toy.EndDrag();
Frames(30);
Check(!toy.IsHeld && toy.Current == Behavior.Special, "drop returns to fixed special");
toy.SetMode(null);
Check(toy.Mode == Behavior.Idle, "temporary choice did not mutate settings");
toy.SetMode(Behavior.Walk);
var positions = new List<float>();
for (int i = 0; i < 500; i++) { Frames(1); positions.Add(toy.Center); }
Check(positions.Max() - positions.Min() > .4f && positions.All(x => x >= 0 && x <= 1), "walk and turn around");
var idleOnly = new Actor(binary, BehaviorOptions.Default);
for (int i = 0; i < 5000; i++) idleOnly.Update(.1f, 96, 130);
Check(idleOnly.Current == Behavior.Idle, "unsupported actions skipped");
var thumbnail = new Actor(model, options with { Mode = Behavior.Sit });
thumbnail.PrepareThumbnail();
thumbnail.Update(0, 320, 180);
Check(thumbnail.CurrentClip == "Sit_Loop" && thumbnail.Mesh.Bounds.Height < 80, "thumbnail samples seated hold");
var automatic = new Actor(model, BehaviorOptions.Default with { Walk = false, Sleep = false, Special = false }, new Random(9));
var states = new HashSet<Behavior>();
for (int i = 0; i < 700; i++) { automatic.Update(.1f, 360, 200); states.Add(automatic.Current); }
Check(states.SetEquals([Behavior.Idle, Behavior.Sit]), "automatic behavior respects individual toggles");
int Frequency(int activity)
{
    // A night-time sleep would stop both activity counters until interaction.
    var actor = new Actor(model, BehaviorOptions.Default with { Activity = activity, Sleep = false }, new Random(3));
    int count = 0;
    for (int i = 0; i < 1000; i++)
    {
        var previous = actor.Current;
        actor.Update(.1f, 360, 200);
        if (previous != actor.Current) count++;
    }
    return count;
}
Check(Frequency(100) > Frequency(0), "activity changes transition rate");
var onlySpecial = BehaviorOptions.Default with { Walk = false, Sleep = false, Sit = false, Activity = 100 };
var pin = new Actor(model, onlySpecial, new Random(12));
for (int i = 0; i < 300 && pin.Current != Behavior.Special; i++) pin.Update(.03f, 320, 180);
Check(pin.Current == Behavior.Special, "auto-selected special");
pin.SetMode(Behavior.Special);
for (int i = 0; i < 32; i++) pin.Update(.05f, 320, 180);
var beforePin = pin.Mesh.Vertices.ToArray();
pin.Update(.1f, 320, 180);
Check(pin.Current == Behavior.Special && !beforePin.SequenceEqual(pin.Mesh.Vertices.ToArray()),
    "pinning an automatic special keeps animating beyond the first play");
var toggled = new Actor(model, options with { Mode = Behavior.Automatic, Walk = false, Sleep = false, Special = false }, new Random(12));
for (int i = 0; i < 650 && toggled.Current != Behavior.Sit; i++) toggled.Update(.03f, 320, 180);
toggled.Configure(BehaviorOptions.Default with { Walk = false, Sit = false, Sleep = false, Special = false });
for (int i = 0; i < 14; i++) toggled.Update(.03f, 320, 180);
Check(toggled.Current == Behavior.Idle, "disabling a behavior during its entrance");
FrameRateChecks.Run(model, Check);
BehaviorChecks.Run(model, output, Check);
TransitionChecks.Run(model, Check);
ScaleChecks.Run(output, Check);
await StoreChecks.Run(output, Check);
await PortraitChecks.Run(Check);

if (File.Exists(Path.Combine(catalogFolder, "models_data.json")))
{
    var models = ModelCatalog.Parse(File.ReadAllBytes(Path.Combine(catalogFolder, "models_data.json")));
    var voices = VoiceCatalog.Parse(File.ReadAllBytes(Path.Combine(catalogFolder, "voice_data.json")));
    var portraits = ModelCatalog.ParsePortraits(File.ReadAllBytes(Path.Combine(catalogFolder, "models_data.json")));
    Check(portraits.Entries.Count >= 102 && portraits.Entries.Values.Count(c => c.Textures.Length > 1) >= 6 &&
        portraits.Entries.Values.Count(c => !Path.HasExtension(c.Skeleton)) >= 4, $"portrait index: {portraits.Entries.Count} models");
    Check(portraits.Operators.Single(g => g.Name == "阿米娅").Outfits.Select(c => c.OperatorKey).Distinct().Count() >= 3 && portraits.Entries.Values.All(c => c.IsPortrait),
        "distinct operator forms; portrait-only picker");
    Check(voices.Find(portraits.Entries["dyn_illust_003_kalts_boc#6"], "CN")?.Id == "char_003_kalts_boc#6" &&
          voices.Find(portraits.Entries["dyn_illust_2014_nian"], "CN")?.Id == "char_2014_nian", "portrait voice keys");
    if (args.Contains("--check-portrait-formats")) await PortraitChecks.CheckFormats(portraits);
    int defaults = models.Entries.Values.Count(c => c.IsDefault);
    Check(defaults >= 441 && models.Entries.Count >= 981, $"metadata: {defaults} operators and {models.Entries.Count-defaults} costumes");
    Check(models.Entries.Values.All(c => !c.FileUri(c.Atlas).OriginalString.Contains('#')), "escaped costume paths");
    Check(models.Entries["1037_amiya3"].OperatorKey == "002_amiya", "alternate ID, no # suffix");
    var tracks = models.Entries.Values.Select(c => voices.Find(c, "CN")).OfType<VoiceTrack>().ToList();
    Check(tracks.Count >= 820 && tracks.All(t => t.Clips.Length > 0), $"voice metadata: {tracks.Count} matching CN outfits");
    Check(voices.Find(models.Entries["003_kalts_boc#6"], "CN")?.Id == "char_003_kalts_boc#6" &&
          voices.Find(models.Entries["002_amiya_winter#1"], "CN")?.Id == "char_002_amiya", "costume match and operator fallback");
    if (File.Exists(Path.Combine(catalogFolder, "Models.files.json")) && File.Exists(Path.Combine(catalogFolder, "Voice.files.json")))
    {
        Dictionary<string, long> Files(string part)
        {
            using var file = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(catalogFolder, part + ".files.json")));
            return file.RootElement.EnumerateArray().ToDictionary(r => r.GetProperty("path").GetString()!,
                r => r.GetProperty("size").GetInt64(), StringComparer.Ordinal);
        }
        static string PathFor(Uri uri) => Uri.UnescapeDataString(uri.AbsolutePath.Split("/main/")[1]);
        var modelFiles = Files("Models");
        int fallbacks = 0;
        foreach (var item in models.Entries.Values.Concat(portraits.Entries.Values))
        {
            foreach (var name in item.Textures.Prepend(item.Atlas).Prepend(item.Skeleton))
            {
                if (modelFiles.ContainsKey(PathFor(item.FileUri(name)))) continue;
                if (item.AlternateUri(name) is not { } alternate || !modelFiles.ContainsKey(PathFor(alternate)))
                    throw new Exception("Missing record for " + item.Key);
                fallbacks++;
            }
        }
        Check(true, $"tree-only audit: {models.Entries.Count * 3 + portraits.Entries.Values.Sum(c => c.Textures.Length + 2)} model paths including {fallbacks} case corrections");
        var soundFiles = Files("Voice");
        using var json = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(catalogFolder, "voice_data.json")));
        int soundCount = 0, different = 0;
        foreach (var row in json.RootElement.GetProperty("data").EnumerateObject())
        foreach (var lang in row.Value.GetProperty("variations").EnumerateObject())
        {
            string key = row.Name["char_".Length..];
            var track = voices.Find(key, key, lang.Name);
            if (track == null) continue;
            long size = soundFiles[PathFor(track.FileUri)];
            if (size != track.FileSize) different++;
            soundCount++;
        }
        Check(soundCount > 0, $"tree-only audit: {soundCount} voice paths including {different} stale lengths");
    }
}
if (args.Contains("--preview")) MotionPreview.Write(output);
Console.WriteLine($"{passed} checks passed.");
