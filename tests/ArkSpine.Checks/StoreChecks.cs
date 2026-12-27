using System.Net;
using System.Text;
using ArkSpine.Core.Catalog;
using ArkSpine.Core.Playback;
using ArkSpine.Core.Storage;

namespace ArkSpine.Checks;

internal static class StoreChecks
{
    private const string Index = """
    {"data":{
       "100_test":{"type":"Operator","style":"BuildingDefault","name":"测试","appellation":"Test","assetList":{".atlas":"Rig.atlas",".skel":"rig.skel",".png":"rig.png"}},
       "100_test_skin#2":{"type":"Operator","style":"BuildingSkin","name":"测试","skinGroupName":"春","assetList":{".atlas":"rig#2.atlas",".skel":"rig#2.skel",".png":"rig#2.png"}},
       "111_bad":{"type":"Operator","style":"BuildingDefault","name":"无效","assetList":{".atlas":"../thing.atlas",".skel":"rig.skel",".png":"rig.png"}},
       "200_illustration":{"type":"DynIllust","style":"BuildingDefault","name":"不应显示","assetList":{".atlas":"rig.atlas",".skel":"rig.skel",".png":"rig.png"}},
       "bad":null
    }}
    """;

    private sealed class Origin : HttpMessageHandler
    {
        public bool Online = true;
        public bool Corrupt;
        public bool BadIndex;
        public bool AwaitCancellation;
        public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly List<Uri> Requests = [];
        public byte[] Voice = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            lock (Requests) Requests.Add(uri);
            if (!Online) throw new HttpRequestException("Offline");
            if (uri.AbsolutePath.EndsWith("/Rig.atlas", StringComparison.Ordinal))
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (!string.IsNullOrEmpty(uri.Fragment) || uri.Host != "raw.githubusercontent.com")
                throw new InvalidOperationException("Unexpected origin or fragment");
            if (AwaitCancellation)
            {
                Started.TrySetResult();
                await Task.Delay(Timeout.Infinite, token);
            }
            await Task.Delay(8, token);
            var body = Path.GetExtension(uri.AbsolutePath) switch
            {
                ".json" => Encoding.UTF8.GetBytes(BadIndex ? "{}" : Index),
                ".atlas" => TestRig.Atlas,
                ".skel" => TestRig.Binary(),
                ".png" => Corrupt ? new byte[5] : TestRig.Png,
                ".ogg" => Voice,
                _ => throw new Exception(uri.ToString())
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) };
        }
    }

    private static async Task<bool> Throws<T>(Func<Task> read) where T : Exception
    {
        try { await read(); return false; }
        catch (T) { return true; }
    }

    public static async Task Run(string root, Action<bool, string> check)
    {
        var origin = new Origin();
        using var http = new HttpClient(origin);
        string tmp = Path.Combine(root, "cache-" + Guid.NewGuid().ToString("N"));
        var store = new AssetStore(tmp, http);
        var token = CancellationToken.None;
        const string key = "100_test_skin#2";
        var initial = await store.ModelsAsync(false, token);
        check(initial.Catalog.Entries.Count == 2 && initial.Catalog.Operators.Count == 1 &&
            initial.Catalog.Operators[0].Matches("TEST"), "operator-only filtering and invalid file handling");
        check(origin.Requests.Count == 1 && !store.IsCached(key), "listing makes no model requests");
        var tasks = Enumerable.Range(0, 5).Select(_ => store.ModelAsync(key, token));
        var models = await Task.WhenAll(tasks);
        check(models.All(m => m.Standing.Usable) && origin.Requests.Count == 4 && store.IsCached(key),
            "five simultaneous consumers, one set of three files");
        check(origin.Requests[1].AbsolutePath.EndsWith("/models/100_test_skin%232/rig%232.atlas", StringComparison.Ordinal),
            "both outfit folder and file use escaped hash");
        origin.Online = false;
        var fresh = new AssetStore(tmp, http);
        var offline = await fresh.ModelAsync(key, token);
        check(offline.Standing.Usable && origin.Requests.Count == 4, "offline cold start without index or network");
        check((await fresh.ModelsAsync(true, token)).Stale, "stale listing survives network failure");
        origin.Online = true;
        origin.BadIndex = true;
        check((await fresh.ModelsAsync(true, token)).Stale, "malformed refresh keeps previous index");
        origin.BadIndex = false;

        origin.Corrupt = true;
        check(await Throws<InvalidDataException>(() => fresh.ModelAsync("100_test", token)) &&
              !fresh.IsCached("100_test") && fresh.IsCached(key), "broken texture rejected before publication");
        origin.Corrupt = false;
        var bundle = Directory.GetFiles(Path.Join(tmp, "models")).Single();
        await File.WriteAllBytesAsync(bundle, [1,2,3]);
        check((await fresh.ModelAsync(key, token)).Standing.Usable, "corrupt cache is refetched");

        using var cancel = new CancellationTokenSource();
        origin.AwaitCancellation = true;
        var first = fresh.ModelAsync("100_test", cancel.Token);
        await origin.Started.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancel.Cancel();
        check(await Throws<OperationCanceledException>(() => first) && !fresh.IsCached("100_test") &&
            !Directory.EnumerateFiles(tmp, "*.partial", SearchOption.AllDirectories).Any(),
            "cancelled choice leaves no partial files");
        origin.AwaitCancellation = false;
        await fresh.ModelAsync("100_test", token);
        check(fresh.IsCached("100_test"), "cancelled choice can be retried");
        check(origin.Requests.Exists(u => u.AbsolutePath.EndsWith("/100_test/Rig.atlas")) &&
              origin.Requests.Exists(u => u.AbsolutePath.EndsWith("/100_test/rig.atlas")), "retry filename casing after a 404");
        check(await Throws<InvalidDataException>(() => fresh.ModelAsync("../untrusted", token)),
            "scene keys cannot specify file paths");

        var clipPath = Path.Join(root, "silent.ogg");
        if (File.Exists(clipPath))
        {
            origin.Voice = await File.ReadAllBytesAsync(clipPath);
            var voice = new VoiceTrack("char_100_test_skin#2", "JP", "voice", origin.Voice.Length + 330,
                [new("CN_034", .75, .25)]);
            var part = VoiceDecoder.DecodeOgg(await fresh.VoiceAsync(voice, token), voice.Clips[0], token);
            check(part.Length == 44 + 44100 / 4 * 2 && part.AsSpan(0, 4).SequenceEqual("RIFF"u8),
                "Vorbis seek and exact quarter-second WAV");
            origin.Online = false;
            check((await new AssetStore(tmp, http).VoiceAsync(voice, token)).SequenceEqual(origin.Voice),
                "valid voice reused offline despite a stale size in the index");
            check(await Throws<InvalidDataException>(() => Task.Run(() =>
                VoiceDecoder.DecodeOgg(origin.Voice, new("past", 2.5, .5), token))), "out-of-range clip rejected");
        }

        // Delete only this run's private fixture directory.
        Directory.Delete(tmp, recursive: true);
    }
}
