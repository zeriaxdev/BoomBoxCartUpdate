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
    /// built-in MP3 decoder (NLayer), because Unity's own audio loader cannot play endless live streams. AAC, Ogg and HLS (.m3u8) are reported.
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
        private Mp3Pump pump;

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
                            if (type.Contains("aac") || type.Contains("mp4") || type.Contains("mpegurl") && type.Contains("apple")) { problem = "That stream is AAC or HLS, which this radio cannot play. Look for an MP3 stream."; break; }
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

        // ---- reading a link: direct stream, .m3u or .pls ----

        private static string PathOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath.ToLowerInvariant() : url.ToLowerInvariant();
        private static bool IsPlaylist(string path) => path.EndsWith(".m3u") || path.EndsWith(".pls");
        private static bool IsUnsupported(string path) =>
            path.EndsWith(".aac") || path.EndsWith("-aac") || path.EndsWith("/aac") || path.EndsWith(".m4a") || path.EndsWith(".mp4") || path.EndsWith(".opus") ||
            path.EndsWith(".flac") || path.EndsWith(".wma") || path.EndsWith(".ogg") || path.EndsWith(".oga");

        private IEnumerator Resolve(string url, int depth, Action<string> done, Action<string> fail)
        {
            string path = PathOf(url);
            if (path.EndsWith(".m3u8")) { fail("HLS (.m3u8) streams are not supported. Look for an MP3 stream or a .m3u / .pls link."); yield break; }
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
                    if (IsUnsupported(entryPath) || entryPath.EndsWith(".m3u8")) { sawUnsupported = true; continue; }
                    pick = entry;
                    break;
                }
                if (pick == null) { fail(sawUnsupported ? "That playlist only has AAC, Ogg or HLS streams, which this radio cannot play." : "That playlist is empty."); yield break; }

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
