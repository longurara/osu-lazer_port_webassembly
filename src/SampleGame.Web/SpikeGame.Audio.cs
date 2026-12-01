using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using osu.Framework.Audio.Sample;
using osu.Framework.Audio.Track;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Sprites;
using osu.Framework.Input.Events;
using osu.Framework.IO.Stores;
using osuTK.Input;

namespace SampleGame.Web
{
    /// <summary>
    /// Audio test: M loads the .osz given by ?map= and plays its song, Space pauses/resumes, Right seeks +5s, S plays a hitsound.
    /// </summary>
    public partial class SpikeGame
    {
        private readonly string mapName;
        private readonly string baseUrl;

        private Track? track;
        private Sample? hitsound;
        private SpriteText audioText = null!;

        private SpriteText createAudioText() => audioText = new SpriteText
        {
            Anchor = Anchor.TopRight,
            Origin = Anchor.TopRight,
            Y = 40,
            Margin = new osu.Framework.Graphics.MarginPadding(10),
            Font = FontUsage.Default.With(size: 24),
            Text = string.IsNullOrEmpty(mapName) ? "audio: no ?map=" : "audio: press M to load",
        };

        private bool loadingMap;

        private bool handleAudioKey(KeyDownEvent e)
        {
            switch (e.Key)
            {
                case Key.M when !loadingMap && track == null && !string.IsNullOrEmpty(mapName):
                    loadingMap = true;
                    audioText.Text = "audio: downloading map...";
                    loadMap().ContinueWith(t =>
                    {
                        if (t.Exception != null)
                            Schedule(() => audioText.Text = $"audio: failed {t.Exception.InnerException?.Message}");
                    });
                    return true;

                case Key.Space when track != null:
                    if (track.IsRunning) track.Stop();
                    else track.Start();
                    return true;

                case Key.Right when track != null:
                    track.Seek(track.CurrentTime + 5000);
                    return true;

                case Key.S when hitsound != null:
                    hitsound.Play();
                    return true;
            }

            return false;
        }

        private async Task loadMap()
        {
            using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };
            byte[] osz = await http.GetByteArrayAsync(Uri.EscapeDataString(mapName)).ConfigureAwait(false);

            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);

            using (var zip = new ZipArchive(new MemoryStream(osz), ZipArchiveMode.Read))
            {
                foreach (var entry in zip.Entries)
                {
                    using var s = entry.Open();
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    files[entry.FullName] = ms.ToArray();
                }
            }

            string? audioFile = files.Keys.FirstOrDefault(k => k.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase) || k.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase));
            string? sampleFile = files.Keys.FirstOrDefault(k => k.EndsWith(".wav", StringComparison.OrdinalIgnoreCase));

            Schedule(() =>
            {
                var store = new InMemoryStore(files);

                if (audioFile != null)
                {
                    track = Audio.GetTrackStore(store).Get(audioFile);
                    track?.Start();
                }

                if (sampleFile != null)
                    hitsound = Audio.GetSampleStore(store).Get(sampleFile);

                audioText.Text = $"audio: {audioFile} (+{files.Count} files)";
            });
        }

        private void updateAudioText()
        {
            if (track == null)
                return;

            audioText.Text = $"audio: {(track.IsLoaded ? "loaded" : "decoding")} {(track.IsRunning ? "playing" : "paused")} "
                             + $"{track.CurrentTime / 1000:0.00}s / {track.Length / 1000:0.0}s{(hitsound != null ? " | S = hitsound" : "")}";
        }

        private sealed class InMemoryStore : IResourceStore<byte[]>
        {
            private readonly Dictionary<string, byte[]> files;

            public InMemoryStore(Dictionary<string, byte[]> files)
            {
                this.files = files;
            }

            public byte[] Get(string name) => files.GetValueOrDefault(name)!;

            public Task<byte[]> GetAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult(Get(name));

            public Stream? GetStream(string name) => files.TryGetValue(name, out var data) ? new MemoryStream(data) : null;

            public IEnumerable<string> GetAvailableResources() => files.Keys;

            public void Dispose()
            {
            }
        }
    }
}
