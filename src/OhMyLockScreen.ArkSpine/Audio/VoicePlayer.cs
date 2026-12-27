using System.Diagnostics;
using ArkSpine.Core.Playback;
using ArkSpine.Core.Storage;
using OhMyLockScreen.Core;
using OhMyLockScreen.Shared.Abstractions.Services.Scene;
using OhMyLockScreen.Shared.Controls.Scene;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage;
using Windows.Storage.Streams;
using Windows.UI.Core;

namespace OhMyLockScreen.ArkSpine.Audio;

internal sealed class VoicePlayer(CoreDispatcher dispatcher) : IDisposable
{
    private MediaPlayer? _player;
    private MediaSource? _source;
    private IRandomAccessStream? _stream;
    private CancellationTokenSource? _pending;
    public event Action<string?>? Status;

    private static string PathFor(Guid id) => Path.Combine(ApplicationData.Current.LocalFolder.Path,
        Plugin.Id, "Recordings", id.ToString("N"));

    public static string? Resolve(VoiceBinding clip, SceneBlobUriConverter? scene)
    {
        if (clip.InScene) return scene?.ResolveFilePath(clip.Id);
        return Guid.TryParseExact(clip.Id, "N", out var guid) ? PathFor(guid) : null;
    }

    public static async Task<VoiceBinding> ImportAsync(StorageFile file, string key, string language,
        bool embed, Guid sceneId, CancellationToken token)
    {
        var extension = file.FileType.ToLowerInvariant();
        _ = Mime(extension);
        using var input = await file.OpenStreamForReadAsync();
        if (input.Length is <= 0 or > AssetStore.MaxAudio) throw new InvalidDataException("请选择 16 MB 以内的音频。");
        byte[] bytes = new byte[input.Length];
        await input.ReadExactlyAsync(bytes, token);
        if (extension == ".ogg")
        {
            // Store the original Ogg; validate that both import paths support decoding it.
            await Task.Run(() => VoiceDecoder.DecodeOgg(bytes, null, token), token);
        }
        if (embed)
        {
            var blobs = IAppHost.GetRequiredService<ISceneBlobStorageService>();
            using var data = new MemoryStream(bytes, writable: false);
            var blob = await blobs.ImportAsync(sceneId, data, token);
            return new(key, language, blob, extension, true);
        }

        var id = Guid.NewGuid();
        await AssetStore.WriteAtomicAsync(PathFor(id), bytes, token);
        return new(key, language, id.ToString("N"), extension, false);
    }

    private static string Mime(string format) => format switch
    {
        ".wav" or ".ogg" => "audio/wav", ".mp3" => "audio/mpeg", ".m4a" => "audio/mp4",
        _ => throw new InvalidDataException("请选择 WAV、OGG、MP3 或 M4A 音频。")
    };

    public async Task PlayAsync(OperatorSettings settings, SceneBlobUriConverter? scene)
    {
        Stop();
        if (!settings.VoiceEnabled || settings.Volume <= 0 || settings.Selection is not { } model) return;
        var operation = _pending = new CancellationTokenSource();
        var token = operation.Token;
        try
        {
            var recording = settings.Recording;
            var language = settings.Language;
            var file = recording == null ? null : Resolve(recording, scene);
            var payload = await Task.Run<(byte[]? Data, string Mime)>(async () =>
            {
                if (recording != null && file != null && File.Exists(file))
                {
                    await using var source = File.OpenRead(file);
                    if (source.Length is <= 0 or > AssetStore.MaxAudio) throw new InvalidDataException();
                    var bytes = new byte[source.Length];
                    await source.ReadExactlyAsync(bytes, token);
                    return (recording.Format == ".ogg" ? VoiceDecoder.DecodeOgg(bytes, null, token) : bytes,
                            Mime(recording.Format));
                }
                var voices = await Plugin.Assets.VoicesAsync(false, token);
                var track = voices.Catalog.Find(model.Key, model.OperatorKey, language);
                if (track == null) return (null, string.Empty);
                var combined = await Plugin.Assets.VoiceAsync(track, token);
                return (VoiceDecoder.DecodeOgg(combined, track.Clips[Random.Shared.Next(track.Clips.Length)], token),
                        "audio/wav");
            }, token).ConfigureAwait(false);
            if (token.IsCancellationRequested) return;
            await ViewThread.RunAsync(dispatcher, () =>
            {
                if (token.IsCancellationRequested || _pending != operation) return;
                if (payload.Data == null)
                {
                    Status?.Invoke("没有该语言的互动语音，可以导入本地音频。");
                    return;
                }
                _stream = new MemoryStream(payload.Data, writable: false).AsRandomAccessStream();
                _source = MediaSource.CreateFromStream(_stream, payload.Mime);
                _player = new MediaPlayer { Volume = settings.Volume / 100, AudioCategory = MediaPlayerAudioCategory.SoundEffects };
                _player.CommandManager.IsEnabled = false;
                _player.MediaFailed += OnFailed;
                _player.MediaEnded += OnEnded;
                _player.Source = _source;
                _player.Play();
                Status?.Invoke(null);
            }).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            Debug.WriteLine(error);
            try
            {
                if (!token.IsCancellationRequested) await ViewThread.RunAsync(dispatcher, () =>
                {
                    if (token.IsCancellationRequested || _pending != operation) return;
                    Stop();
                    Status?.Invoke("语音播放失败，请检查网络或音频文件。");
                });
            }
            catch (Exception closed) { Debug.WriteLine(closed); }
        }
        finally
        {
            Interlocked.CompareExchange(ref _pending, null, operation);
            operation.Dispose();
        }
    }

    private void OnFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args) => Complete(sender, true);
    private void OnEnded(MediaPlayer sender, object args) => Complete(sender, false);

    private async void Complete(MediaPlayer sender, bool error)
    {
        try
        {
            await dispatcher.TryRunAsync(CoreDispatcherPriority.Normal, () =>
            {
                if (_player != sender) return;
                Stop();
                if (error) Status?.Invoke("此设备无法播放该音频。");
            });
        }
        catch (Exception ex) { Debug.WriteLine(ex); } // The owning window may already be closed.
    }

    public void Stop()
    {
        ViewThread.Cancel(ref _pending);
        if (_player != null)
        {
            _player.MediaFailed -= OnFailed;
            _player.MediaEnded -= OnEnded;
            _player.Pause();
            _player.Source = null;
            _player.Dispose();
            _player = null;
        }
        _source?.Dispose();
        _stream?.Dispose();
        _source = null;
        _stream = null;
    }

    public void Dispose() => Stop();
}
