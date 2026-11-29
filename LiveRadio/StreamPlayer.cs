using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Networking;

namespace LiveRadio
{
    public enum RadioState { Idle, Looking, Connecting, Live, Problem }

    /// <summary>
    /// Plays an internet radio link on this machine only. Every player's game opens the same link, so a live stream needs no clock sync.
    /// Understands direct MP3 streams and .m3u / .pls playlists. The bytes are collected by a UnityWebRequest and decoded to sound by a
    /// built-in MP3 decoder (NLayer), because Unity's own audio loader cannot play endless live streams. HLS (.m3u8) streams are played chunk by chunk
    /// (MPEG transport stream chunks with AAC, decoded by SharpJaad, or MP3). Plain AAC and Ogg streams are reported as unsupported.
    /// </summary>
    public class StreamPlayer : MonoBehaviour
    {
        public AudioSource Source { get; private set; }
        public RadioState State { get; private set; } = RadioState.Idle;
        public string Message { get; private set; } = "";
        public string Url { get; private set; } = "";

        /// <summary>The song now playing, when the station sends titles; empty otherwise.</summary>
        public string Track { get; private set; } = "";
        public string CoverUrl { get; private set; } = "";

        /// <summary>Raised on the main thread when the station announces a new song: title and cover picture link (may be empty).</summary>
        public event Action<string, string> TrackChanged;

        private Coroutine run;
        private UnityWebRequest request;
        private IPcmSource pump;

        /// <summary>Hands the audio the server sends to the decoder as it arrives, so an endless stream is fine. Song titles go to the filter.</summary>
        private sealed class Receiver : DownloadHandlerScript
        {
            private readonly IcyFilter filter;
            private bool metaChecked;
            public UnityWebRequest Owner;
            public long Total;

            public Receiver(IcyFilter filter) : base(new byte[32768]) { this.filter = filter; }

            protected override bool ReceiveData(byte[] data, int dataLength)
            {
                if (data == null || dataLength < 1) return false;
                if (!metaChecked && Owner != null)
                {
                    metaChecked = true;   // the headers are in by the time the first bytes arrive
                    if (int.TryParse(Owner.GetResponseHeader("icy-metaint"), out int every) && every > 0) filter.SetMetaInt(every);
                }
                filter.Feed(data, dataLength);
                Total += dataLength;
                return true;
            }

            protected override void CompleteContent() { }
            protected override byte[] GetData() => null;
        }

        private Receiver receiver;

        private void Awake()
        {
            Source = gameObject.AddComponent<AudioSource>();
            Source.playOnAwake = false;
            Source.loop = true;                // the live clip is a rolling window that the decoder keeps filling
            Source.spatialBlend = 1f;
            Source.dopplerLevel = 0f;
            Source.spread = 60f;
            Source.rolloffMode = AudioRolloffMode.Linear;
            Source.minDistance = 3f;
            Source.maxDistance = 24f;
            Source.volume = 0f;
        }

        public void SetSound(float volume, float range)
        {
            Source.volume = volume;
            Source.maxDistance = Mathf.Max(range, Source.minDistance + 1f);
        }

        public void Play(string url)
        {
            Stop();
            Url = url;
            run = StartCoroutine(Safe(Run(url)));
        }

        public void Stop()
        {
            if (run != null) StopCoroutine(run);
            run = null;
            Release();
            Url = "";
            Track = "";
            CoverUrl = "";
            Set(RadioState.Idle, "");
        }

        private void OnDestroy() => Release();

        private void Release()
        {
            if (request != null)
            {
                try { request.Abort(); request.Dispose(); } catch { /* already gone */ }
                request = null;
            }
            if (pump != null) { pump.Dispose(); pump = null; }
            receiver = null;
            if (Source != null)
            {
                Source.Stop();
                var clip = Source.clip;
                Source.clip = null;
                if (clip != null) Destroy(clip);
            }
        }

        private void Set(RadioState state, string message)
        {
            State = state;
            Message = message;
        }

        private static void Note(string text) => Plugin.Log.LogInfo("Radio: " + text);

        /// <summary>Runs a coroutine and turns any exception into a visible problem (an exception would otherwise end it silently, leaving "Connecting" on screen for ever).</summary>
        private IEnumerator Safe(IEnumerator inner)
        {
            while (true)
            {
                object step;
                try
                {
                    if (!inner.MoveNext()) yield break;
                    step = inner.Current;
                }
                catch (Exception e)
                {
                    Plugin.Log.LogError("Radio: " + e);
                    Release();
                    Set(RadioState.Problem, "Something went wrong: " + e.Message);
                    yield break;
                }
                yield return step;
            }
        }

        // ---- the work: look up the link, connect, play, reconnect when the stream drops ----

        private IEnumerator Run(string input)
        {
            int drops = 0;
            while (true)
            {
                Set(RadioState.Looking, "Looking up the stream...");
                string stream = null, problem = null;
                yield return Resolve(input, 0, s => stream = s, e => problem = e);
                if (stream == null) { Note("could not read the link: " + problem); Set(RadioState.Problem, problem ?? "Could not read that link."); yield break; }
                if (PathOf(stream).EndsWith(".m3u8")) { yield return RunHls(stream); yield break; }   // HLS: a playlist of short chunks

                Set(RadioState.Connecting, "Connecting...");
                var attempts = new List<string>();
                if (stream.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) attempts.Add("https://" + stream.Substring(7));
                attempts.Add(stream);
                int index = 0;
                string attempt = attempts[0];
                bool wasLive = false;
                problem = null;

                while (true)
                {
                    Release();
                    Note("connecting to " + attempt);

                    var queue = new ByteQueue();
                    pump = new Mp3Pump(queue);
                    var filter = new IcyFilter(queue, (title, cover) =>
                    {
                        Track = title;
                        CoverUrl = cover;
                        Note("now playing: " + title);
                        try { TrackChanged?.Invoke(title, cover); }
                        catch (Exception e) { Plugin.Log.LogWarning("Radio: the song notice failed: " + e.Message); }
                    });
                    receiver = new Receiver(filter);
                    request = new UnityWebRequest(attempt, UnityWebRequest.kHttpVerbGET, receiver, null);
                    receiver.Owner = request;
                    request.SetRequestHeader("User-Agent", "LiveRadio/" + Plugin.Version + " (Unity)");
                    request.SetRequestHeader("Icy-MetaData", "1");    // ask the station to mix its song titles into the stream
                    string sendError = null;
                    try { request.SendWebRequest(); }
                    catch (Exception e) { sendError = e.Message; }   // Unity refuses plain http links right here, with an exception

                    float started = Time.realtimeSinceStartup, lastMove = started;
                    long lastBytes = 0;
                    bool playing = false, headersSeen = false;
                    problem = null;
                    if (sendError != null)
                    {
                        Note("could not start: " + sendError);
                        problem = sendError.IndexOf("nsecure", StringComparison.OrdinalIgnoreCase) >= 0
                            ? "The game blocks plain http links, and this station has no https link."
                            : "Could not connect: " + sendError;
                    }

                    while (sendError == null && !request.isDone)
                    {
                        long bytes = receiver.Total;
                        float now = Time.realtimeSinceStartup;
                        if (bytes != lastBytes) { lastBytes = bytes; lastMove = now; }

                        if (!headersSeen && request.responseCode != 0)
                        {
                            headersSeen = true;
                            string type = (request.GetResponseHeader("Content-Type") ?? "").ToLowerInvariant();
                            Note($"answered HTTP {request.responseCode}, {type}");
                            if (request.responseCode >= 400) { problem = $"The station answered with an error ({request.responseCode})."; break; }
                            if (type.Contains("aac") || type.Contains("mp4")) { problem = "That stream is AAC, which this radio can only play inside an HLS (.m3u8) link. Look for an MP3 stream or the .m3u8 link."; break; }
                            if (type.Contains("mpegurl")) { problem = "That link is a playlist. Add .m3u8, .m3u or .pls to the end of the link."; break; }
                            if (type.Contains("ogg")) { problem = "Ogg streams are not supported yet. Look for an MP3 stream."; break; }
                        }

                        if (!playing && pump.Error != null)
                        {
                            Note("decoder: " + pump.Error);
                            problem = "That does not look like an MP3 stream, so it cannot be played.";
                            break;
                        }

                        if (!playing && pump.SampleRate > 0 && pump.Buffered >= pump.SampleRate * pump.Channels * 1.5f)
                        {
                            var live = pump;
                            var clip = AudioClip.Create("LiveRadio", live.SampleRate * 60, live.Channels, live.SampleRate, true, data => live.Read(data));
                            Source.clip = clip;
                            Source.loop = true;
                            Source.Play();
                            playing = true;
                            wasLive = true;
                            Set(RadioState.Live, "Live");
                            Note($"playing: {live.SampleRate} Hz, {live.Channels} channels");
                        }
                        else if (!playing && now - started > 20f) { problem = $"No sound after 20 seconds (received {bytes} bytes)."; break; }
                        else if (playing && now - lastMove > 15f) { Note("no data for 15 s"); break; }
                        else if (playing && pump.Ended) { Note("decoder ended: " + pump.Error); break; }

                        yield return null;
                    }

                    if (!playing && index + 1 < attempts.Count)
                    {
                        Note("that did not work (" + (problem ?? request.error ?? "no answer") + "), trying " + attempts[index + 1]);
                        index++;
                        attempt = attempts[index];
                        continue;
                    }

                    if (!playing && problem == null && !string.IsNullOrEmpty(request.error)) problem = "Could not connect: " + request.error;
                    if (playing) drops++;
                    break;
                }

                if (wasLive && drops <= 5)
                {
                    Release();
                    Set(RadioState.Connecting, "Stream dropped, reconnecting...");
                    yield return new WaitForSecondsRealtime(Mathf.Min(2f * drops, 8f));
                    continue;
                }

                Release();
                Note("giving up: " + (problem ?? "unknown"));
                Set(RadioState.Problem, wasLive ? "The stream keeps dropping." : (problem ?? "Could not play that link."));
                yield break;
            }
        }

        // ---- HLS (".m3u8"): a playlist of short chunks of audio, downloaded one after another ----

        private void Fail(string message)
        {
            Release();
            Note("giving up: " + message);
            Set(RadioState.Problem, message);
        }

        private IEnumerator FetchText(string url, Action<string> done, Action<string> fail)
        {
            UnityWebRequest get = null;
            string sendError = null;
            try
            {
                get = UnityWebRequest.Get(url);
                get.timeout = 15;
                get.SetRequestHeader("User-Agent", "LiveRadio/" + Plugin.Version + " (Unity)");
                get.SendWebRequest();
            }
            catch (Exception e) { sendError = e.Message; }
            if (sendError != null) { get?.Dispose(); fail(sendError); yield break; }

            using (get)
            {
                while (!get.isDone) yield return null;
                if (get.result != UnityWebRequest.Result.Success) { fail(get.error ?? "no answer"); yield break; }
                done(get.downloadHandler.text ?? "");
            }
        }

        private IEnumerator FetchBytes(string url, Action<byte[]> done, Action<string> fail)
        {
            UnityWebRequest get = null;
            string sendError = null;
            try
            {
                get = UnityWebRequest.Get(url);
                get.timeout = 20;
                get.SetRequestHeader("User-Agent", "LiveRadio/" + Plugin.Version + " (Unity)");
                get.SendWebRequest();
            }
            catch (Exception e) { sendError = e.Message; }
            if (sendError != null) { get?.Dispose(); fail(sendError); yield break; }

            using (get)
            {
                while (!get.isDone)
                {
                    if (get.downloadedBytes > 6000000UL) { get.Abort(); fail("chunk too big"); yield break; }   // a few seconds of audio is never this big
                    yield return null;
                }
                if (get.result != UnityWebRequest.Result.Success) { fail(get.error ?? "no answer"); yield break; }
                done(get.downloadHandler.data);
            }
        }

        /// <summary>
        /// Plays an HLS stream: read the playlist (picking a 128 kbps audio version from a master playlist), then keep downloading the newest chunks,
        /// never more than about 14 seconds ahead of what has been played. The chunks are MPEG transport streams; the audio inside is AAC or MP3.
        /// </summary>
        private IEnumerator RunHls(string url)
        {
            Set(RadioState.Connecting, "Connecting...");
            Note("HLS stream: " + url);

            string address = url, text = null, problem = null;
            var tries = new List<string>();
            if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) tries.Add("https://" + url.Substring(7));   // the game blocks plain http
            tries.Add(url);
            foreach (string candidate in tries)
            {
                problem = null;
                yield return FetchText(candidate, t => text = t, e => problem = e);
                if (text != null) { address = candidate; break; }
            }
            if (text == null) { Fail("Could not load the playlist: " + problem); yield break; }

            if (Hls.IsMaster(text))
            {
                var pick = Hls.Pick(Hls.ParseMaster(text, address));
                if (pick == null) { Fail("That stream has no audio-only version."); yield break; }
                Note($"using the {pick.Bandwidth / 1000} kbps version ({pick.Codecs})");
                address = pick.Url;
                text = null;
                yield return FetchText(address, t => text = t, e => problem = e);
                if (text == null) { Fail("Could not load the playlist: " + problem); yield break; }
            }

            var playlist = Hls.ParseMedia(text, address);
            if (playlist.Encrypted) { Fail("That stream is encrypted, which this radio cannot play."); yield break; }
            if (playlist.FragmentedMp4) { Fail("That HLS stream uses MP4 chunks, which this radio cannot play yet. Look for an MP3 stream."); yield break; }
            if (playlist.Segments.Count == 0) { Fail("That playlist has no audio in it."); yield break; }

            var queue = new ByteQueue();
            var demux = new TsAudio((d, o, n) => queue.Add(d, o, n));
            long next = playlist.Segments[Math.Max(0, playlist.Segments.Count - 3)].Sequence;   // start a few chunks behind the live edge
            double fetched = 0;
            float started = Time.realtimeSinceStartup, playStart = 0f, lastChunk = started;
            bool playing = false;
            int errors = 0, chunks = 0;

            void TryStart()
            {
                if (playing || pump == null || pump.Error != null) return;
                if (pump.SampleRate > 0 && pump.Buffered >= pump.SampleRate * pump.Channels * 1.5f)
                {
                    var live = pump;
                    Source.clip = AudioClip.Create("LiveRadio", live.SampleRate * 60, live.Channels, live.SampleRate, true, data => live.Read(data));
                    Source.loop = true;
                    Source.Play();
                    playing = true;
                    playStart = Time.realtimeSinceStartup;
                    Set(RadioState.Live, "Live");
                    Note($"playing: {live.SampleRate} Hz, {live.Channels} channels");
                }
            }

            while (true)
            {
                TryStart();
                float now = Time.realtimeSinceStartup;
                if (!playing && pump != null && pump.Error != null) { Note("decoder: " + pump.Error); Fail("The audio in that stream cannot be decoded."); yield break; }
                if (!playing && now - started > 40f) { Fail("No sound after 40 seconds."); yield break; }

                // do not get more than ~14 s ahead of what has been played
                if (playing && fetched - (now - playStart) > 14.0) { yield return null; continue; }

                var chunk = playlist.Segments.Find(s => s.Sequence >= next);
                if (chunk == null)
                {
                    if (playlist.Ended) yield break;   // a finished recording: everything has been fetched
                    if (playing && now - lastChunk > 45f) { Fail("The stream stopped."); yield break; }

                    // a live playlist grows: wait a little, then read it again
                    float wait = Mathf.Clamp((float)playlist.TargetDuration / 2f, 1f, 4f);
                    for (float t = 0f; t < wait; t += Time.unscaledDeltaTime) { TryStart(); yield return null; }
                    text = null;
                    problem = null;
                    yield return FetchText(address, t => text = t, e => problem = e);
                    if (text != null) { playlist = Hls.ParseMedia(text, address); errors = 0; }
                    else if (++errors > 6) { Fail("The stream stopped answering: " + problem); yield break; }
                    continue;
                }

                if (chunk.Sequence > next) Note($"missed {chunk.Sequence - next} chunk(s), jumping ahead");

                byte[] data = null;
                problem = null;
                yield return FetchBytes(chunk.Url, b => data = b, e => problem = e);
                if (data == null)
                {
                    if (++errors > 6) { Fail("Could not download the stream: " + problem); yield break; }
                    Note("chunk failed (" + problem + "), reading the playlist again");
                    for (float t = 0f; t < 1f; t += Time.unscaledDeltaTime) { TryStart(); yield return null; }
                    text = null;
                    yield return FetchText(address, t => text = t, e => problem = e);
                    if (text != null)
                    {
                        playlist = Hls.ParseMedia(text, address);
                        if (playlist.Segments.Count > 0 && next < playlist.Segments[0].Sequence) next = playlist.Segments[0].Sequence;   // it dropped out of the live window
                    }
                    continue;
                }

                errors = 0;
                if (chunk.Discontinuity) demux.Reset();
                demux.Feed(data, data.Length);
                fetched += chunk.Duration > 0 ? chunk.Duration : playlist.TargetDuration;
                next = chunk.Sequence + 1;
                lastChunk = Time.realtimeSinceStartup;
                chunks++;

                if (pump == null && demux.Format != TsAudio.Kind.None)
                {
                    Note("audio in the chunks: " + demux.Format);
                    pump = demux.Format == TsAudio.Kind.Aac ? (IPcmSource)new AacPump(queue) : new Mp3Pump(queue);
                }
                if (pump == null && chunks >= 3) { Fail("No audio found in that stream."); yield break; }
            }
        }

        // ---- reading a link: direct stream, .m3u or .pls ----

        private static string PathOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath.ToLowerInvariant() : url.ToLowerInvariant();
        private static bool IsPlaylist(string path) => path.EndsWith(".m3u") || path.EndsWith(".pls");
        private static bool IsUnsupported(string path) =>
            path.EndsWith(".aac") || path.EndsWith("-aac") || path.EndsWith("/aac") || path.EndsWith(".m4a") || path.EndsWith(".mp4") || path.EndsWith(".opus") ||
            path.EndsWith(".flac") || path.EndsWith(".wma") || path.EndsWith(".ogg") || path.EndsWith(".oga");

        private IEnumerator Resolve(string url, int depth, Action<string> done, Action<string> fail)
        {
            string path = PathOf(url);
            if (!IsPlaylist(path))
            {
                if (IsUnsupported(path)) { fail("That stream is AAC, Ogg or another format this radio cannot play. Use an MP3 stream."); yield break; }
                done(url);
                yield break;
            }
            if (depth > 2) { fail("That playlist points to other playlists too many times."); yield break; }

            using (var get = UnityWebRequest.Get(url))
            {
                get.timeout = 12;
                yield return get.SendWebRequest();
                if (get.result != UnityWebRequest.Result.Success) { fail("Could not download the playlist: " + get.error); yield break; }

                string text = get.downloadHandler.text ?? "";
                if (text.Length > 200000) text = text.Substring(0, 200000);

                string pick = null;
                bool sawUnsupported = false;
                foreach (string entry in ParsePlaylist(text, path.EndsWith(".pls")))
                {
                    string entryPath = PathOf(entry);
                    if (IsUnsupported(entryPath)) { sawUnsupported = true; continue; }
                    pick = entry;
                    break;
                }
                if (pick == null) { fail(sawUnsupported ? "That playlist only has AAC or Ogg streams, which this radio cannot play." : "That playlist is empty."); yield break; }

                if (IsPlaylist(PathOf(pick))) yield return Resolve(pick, depth + 1, done, fail);
                else done(pick);
            }
        }

        internal static List<string> ParsePlaylist(string text, bool pls)
        {
            var found = new List<string>();
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                if (pls)
                {
                    int eq = line.IndexOf('=');
                    if (eq > 0 && line.StartsWith("File", StringComparison.OrdinalIgnoreCase)) line = line.Substring(eq + 1).Trim(); else continue;
                }
                if (line.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || line.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) found.Add(line);
            }
            return found;
        }
    }
}
