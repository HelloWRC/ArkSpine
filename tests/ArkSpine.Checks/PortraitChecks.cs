using System.Numerics;
using System.Text;
using ArkSpine.Core.Catalog;
using ArkSpine.Core.Playback;
using ArkSpine.Core.Storage;
using ArkSpine.Graphics;

namespace ArkSpine.Checks;

internal static class PortraitChecks
{
    private const string Id = "dyn_illust_001_test_skin#1";
    private const string Listing = """
        {"data":{"dyn_illust_001_test_skin#1":{"type":"DynIllust","name":"测试","skinGroupName":"双页",
          "assetList":{".atlas":"rig.atlas",".skel":"rig",".png":["second.png","rig.png"]}}}}
        """;
    private static readonly string Page = Encoding.UTF8.GetString(TestRig.Atlas);
    private static readonly byte[] Atlas = Encoding.UTF8.GetBytes(Page + "\n\n" +
        Page.Replace("rig.png", "second.png").Replace("tile", "other"));
    private static readonly byte[] Skeleton = Encoding.UTF8.GetBytes("""
        {"skeleton":{"hash":"test","spine":"3.8.99"},"bones":[{"name":"root"}],
         "slots":[{"name":"a","bone":"root","attachment":"tile"},{"name":"b","bone":"root","attachment":"other"},
                  {"name":"c","bone":"root","attachment":"tile"}],
         "skins":[{"name":"default","attachments":{
           "a":{"tile":{"x":-100,"width":100,"height":100}},
           "b":{"other":{"width":100,"height":100}},
           "c":{"tile":{"x":100,"width":100,"height":100}}}}],
         "animations":{"Idle":{},"Interact":{"bones":{"root":{"translate":[{"y":0},{"time":0.4,"y":10}]}}}}}
        """);

    private sealed class Origin : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            var uri = request.RequestUri!;
            if (uri.Fragment.Length > 0 || (!uri.AbsolutePath.EndsWith("models_data.json") &&
                !uri.AbsolutePath.Contains("/models_illust/dyn_illust_001_test_skin%231/"))) throw new Exception(uri.ToString());
            byte[] body = uri.Segments.Last() switch
            {
                "models_data.json" => Encoding.UTF8.GetBytes(Listing),
                "rig.atlas" => Atlas, "rig" => Skeleton, "rig.png" => TestRig.Png,
                "second.png" => TestRig.Encode(128, 128, new byte[128 * 128 * 4]),
                _ => throw new InvalidOperationException()
            };
            return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(body) });
        }
    }

    public static async Task Run(Action<bool, string> check)
    {
        var origin = new Origin();
        using var http = new HttpClient(origin);
        var tmp = Directory.CreateTempSubdirectory("ArkSpinePortrait");
        try
        {
            var store = new AssetStore(tmp.FullName, http);
            var list = (await store.ModelsAsync(false, default, true)).Catalog;
            check(origin.Requests == 1 && list.Entries[Id].OperatorKey == "001_test", "portrait listing is metadata only");
            var model = await store.ModelAsync(Id, default);
            var cached = await new AssetStore(tmp.FullName, http).ModelAsync(Id, default);
            check(origin.Requests == 5 && model.Textures.Count == 2 && cached.Textures.Count == 2, "extensionless rig and offline multi-page bundle");
            var frame = new PortraitFrame(Left: 0, Top: 0, Right: 1, Bottom: 1);
            var p = new Portrait(cached, frame);
            var layered = ModelData.Load(TestRig.LayeredAtlas, TestRig.LayeredJson,
                new Dictionary<string, byte[]> { ["sky.png"] = TestRig.Hills(), ["rig.png"] = TestRig.Png });
            var art = new Portrait(layered, frame);
            art.Update(0, 100, 103);
            check(art.Mesh.Count == 12 && art.Mesh.Ranges[0].Page == 1 && art.Mesh.Ranges[1].Page == 0,
                "preserve original scenery behind the subject, even with a shared background root");
            using var render = new SpineSurface(layered.Textures);
            render.Draw(art.Mesh, 100, 103, 1, false);
            check(render.ReadBgra()[3] == 255, "original background is visible during idle");
            art.Interact();
            art.Update(.1f, 100, 103);
            check(art.Reacting && art.Mesh.Count == 12, "interaction preserves original background");
            p.Update(0, 300, 100);
            check(p.Mesh.Ranges.ToArray().Select(r => r.Page).SequenceEqual([0, 1, 0]), "preserve page switches within a blend mode");
            check(p.HitTest(new(50,50)) && !p.HitTest(new(150,50)) && p.HitTest(new(250,50)), "page-specific alpha hit testing");
            using var surface = new SpineSurface(cached.Textures);
            surface.Draw(p.Mesh, 300, 100, 1, false);
            var pixels = surface.ReadBgra();
            int Alpha(int x) => pixels[(50 * 300 + x) * 4 + 3];
            check(Alpha(50) == 255 && Alpha(150) == 0 && Alpha(250) == 255, "D3D11 page selection including return to first texture");
            p.Frame = frame with { Right = .3f, X = .6f };
            p.Update(0, 300, 100);
            check(p.HitTest(new(80,50)) && !p.HitTest(new(280,50)), "region follows pan and excludes visible art");
            var fill = p.Frame.Reset(true);
            check(fill.Map(cached.Standing, new(300,200)).Size == new Vector2(600,200) &&
                fill.Reset().Right == .3f && fill.Reset().Map(cached.Standing, new(300,200)).Origin == new Vector2(0,50),
                "cover, contain and reset preserve interaction rectangle");
            var moved = fill.Adjust(cached.Standing, new(300,200), false, 4, new(30,20));
            var stretched = moved.Adjust(cached.Standing, new(300,200), false, 2, new(150,100));
            check(moved.X == .6f && moved.Y == .6f && stretched.Zoom == 2, "frame move and uniform corner zoom");
            var region = fill.Adjust(cached.Standing, new(300,200), true, 4, new(60, 0));
            check(region.Left == .1f && region.Right == .4f, "interaction drag uses image scale");
            var clipped = region.Adjust(cached.Standing, new(300,200), true, 0, new(500,500));
            check(clipped.Left < clipped.Right && clipped.Top < clipped.Bottom, "region cannot invert");
            p.Interact();
            check(p.Reacting, "portrait interaction");
            for (int i = 0; i < 50; i++) p.Update(.02f, 300, 100);
            check(!p.Reacting, "returns to looping idle");
        }
        finally { tmp.Delete(true); }
    }

    // Optional format-only audit. Do not store models or retrieve their artwork.
    public static async Task CheckFormats(ModelCatalog catalog)
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        int loaded = 0, interactive = 0;
        await Parallel.ForEachAsync(catalog.Entries.Values, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (item, token) =>
        {
            try
            {
                async Task<byte[]> Read(string file)
                {
                    try { return await http.GetByteArrayAsync(item.FileUri(file), token); }
                    catch (HttpRequestException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound && item.AlternateUri(file) is { } lower)
                    { return await http.GetByteArrayAsync(lower, token); }
                }
                var model = ModelData.Load(await Read(item.Atlas), await Read(item.Skeleton),
                    item.Textures.ToDictionary(t => t, _ => TestRig.Png, StringComparer.OrdinalIgnoreCase));
                if (!model.Animations.Rest.Main.Name.Equals("Idle", StringComparison.OrdinalIgnoreCase) || !model.Standing.Usable) throw new InvalidDataException();
                if (model.Animations.Has(Behavior.Interact)) Interlocked.Increment(ref interactive);
                else Console.WriteLine($"NO INTERACT {item.Key} {string.Join(",", model.Skeleton.Animations.Select(a => a.Name))}");
                var portrait = new Portrait(model, new PortraitFrame());
                portrait.Update(0, 600, 400);
                if (portrait.Mesh.Count == 0) throw new InvalidDataException("empty subject");
                Interlocked.Increment(ref loaded);
                Console.WriteLine($"FORMAT {item.Key} {model.Skeleton.Version} {model.Animations.Rest.Main.Name}");
            }
            catch (Exception ex) { Console.WriteLine($"UNVERIFIED {item.Key} {ex.Message}"); }
        });
        Console.WriteLine($"FORMAT TOTAL {loaded}/{catalog.Entries.Count}, interaction {interactive}");
        if (loaded != catalog.Entries.Count) throw new Exception("Incomplete portrait compatibility audit.");
    }
}
