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
    /// Understands direct MP3 / Ogg streams and .m3u / .pls playlists. The game's Unity cannot decode AAC or HLS (.m3u8); those are reported.
    /// </summary>
    public class StreamPlayer : MonoBehaviour
    {
        public AudioSource Source { get; private set; }
        public RadioState State { get; private set; } = RadioState.Idle;
        public string Message { get; private set; } = "";
        public string Url { get; private set; } = "";

        private Coroutine run;
        private UnityWebRequest request;

        private void Awake()
        {
            Source = gameObject.AddComponent<AudioSource>();
            Source.playOnAwake = false;
            Source.loop = false;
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
            run = StartCoroutine(Run(url));
        }

        public void Stop()
        {
            if (run != null) StopCoroutine(run);
            run = null;
            Release();
            Url = "";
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

        // ---- the work: look up the link, connect, play, reconnect when the stream drops ----

        private IEnumerator Run(string input)
        {
            int drops = 0;
            while (true)
            {
                Set(RadioState.Looking, "Looking up the stream...");
                string stream = null, problem = null;
                yield return Resolve(input, 0, s => stream = s, e => problem = e);
                if (stream == null) { Set(RadioState.Problem, problem ?? "Could not read that link."); yield break; }

                Set(RadioState.Connecting, "Connecting...");
                string attempt = stream;
                bool triedHttps = false, wasLive = false;
                string error = null;

                while (true)
                {
                    Release();
                    request = UnityWebRequestMultimedia.GetAudioClip(attempt, IsOgg(attempt) ? AudioType.OGGVORBIS : AudioType.MPEG);
                    var handler = (DownloadHandlerAudioClip)request.downloadHandler;
                    handler.streamAudio = true;
                    request.SendWebRequest();

                    float started = Time.realtimeSinceStartup, lastMove = started;
                    ulong lastBytes = 0;
                    bool playing = false;

                    while (!request.isDone)
                    {
                        ulong bytes = request.downloadedBytes;
                        if (bytes != lastBytes) { lastBytes = bytes; lastMove = Time.realtimeSinceStartup; }

                        if (!playing && bytes > 40000 && handler.audioClip != null)
                        {
                            Source.clip = handler.audioClip;
                            Source.Play();
                            playing = true;
                            wasLive = true;
                            Set(RadioState.Live, "Live");
                        }
                        else if (!playing && Time.realtimeSinceStartup - started > 20f) { request.Abort(); break; }       // never started
                        else if (playing && Time.realtimeSinceStartup - lastMove > 15f) { request.Abort(); break; }       // stalled
                        yield return null;
                    }

                    error = request.result == UnityWebRequest.Result.Success ? null : request.error;
                    if (!playing && !triedHttps && attempt.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
                    {
                        // many stations answer on https too; the game may not allow plain http
                        attempt = "https://" + attempt.Substring(7);
                        triedHttps = true;
                        continue;
                    }
                    if (playing) drops++;
                    break;
                }

                if (wasLive && drops <= 5)
                {
                    Set(RadioState.Connecting, "Stream dropped, reconnecting...");
                    yield return new WaitForSecondsRealtime(Mathf.Min(2f * drops, 8f));
                    continue;
                }

                Set(RadioState.Problem, wasLive ? "The stream keeps dropping." : ExplainFailure(error));
                yield break;
            }
        }

        private static string ExplainFailure(string error)
        {
            if (string.IsNullOrEmpty(error)) return "Could not play it. The stream may be AAC or HLS, which the game cannot decode.";
            if (error.IndexOf("nsecure", StringComparison.OrdinalIgnoreCase) >= 0) return "The game blocks plain http links. Try the https version of the link.";
            return "Could not play it: " + error + " (the stream may be AAC or HLS, which the game cannot decode).";
        }

        // ---- reading a link: direct stream, .m3u or .pls ----

        private static string PathOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.AbsolutePath.ToLowerInvariant() : url.ToLowerInvariant();
        private static bool IsOgg(string url) { var p = PathOf(url); return p.EndsWith(".ogg") || p.EndsWith(".oga"); }
        private static bool IsPlaylist(string path) => path.EndsWith(".m3u") || path.EndsWith(".pls");
        private static bool IsUnsupported(string path) =>
            path.EndsWith(".aac") || path.EndsWith("-aac") || path.EndsWith("/aac") || path.EndsWith(".m4a") || path.EndsWith(".mp4") || path.EndsWith(".opus") || path.EndsWith(".flac") || path.EndsWith(".wma");

        private IEnumerator Resolve(string url, int depth, Action<string> done, Action<string> fail)
        {
            string path = PathOf(url);
            if (path.EndsWith(".m3u8")) { fail("HLS (.m3u8) streams are not supported. Look for an MP3 stream or a .m3u / .pls link."); yield break; }
            if (!IsPlaylist(path))
            {
                if (IsUnsupported(path)) { fail("That stream is AAC or another format the game cannot play. Use an MP3 or Ogg stream."); yield break; }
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
                if (pick == null) { fail(sawUnsupported ? "That playlist only has AAC or HLS streams, which the game cannot play." : "That playlist is empty."); yield break; }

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
