using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using SharpJaad.AAC;

namespace LiveRadio
{
    /// <summary>Sound made by a decoder thread, ready for the audio thread to take.</summary>
    internal interface IPcmSource : IDisposable
    {
        int SampleRate { get; }
        int Channels { get; }
        /// <summary>How many interleaved samples are ready.</summary>
        int Buffered { get; }
        string Error { get; }
        bool Ended { get; }
        void Read(float[] destination);
    }

    /// <summary>
    /// Reading HLS (".m3u8") streams: a playlist that lists short chunks of audio, which a player downloads one after another.
    /// This reads the two kinds of playlist: the master (which lists the same stream at several bitrates) and the media playlist (the chunks).
    /// </summary>
    internal static class Hls
    {
        internal sealed class Variant
        {
            public string Url;
            public int Bandwidth;
            public string Codecs = "";
        }

        internal sealed class Segment
        {
            public long Sequence;
            public string Url;
            public double Duration;
            public bool Discontinuity;   // the sound is not a continuation of the previous chunk
        }

        internal sealed class MediaPlaylist
        {
            public readonly List<Segment> Segments = new List<Segment>();
            public double TargetDuration = 6;
            public bool Ended;       // a finished recording rather than a live stream
            public bool Encrypted;
            public bool FragmentedMp4;
        }

        public static bool IsMaster(string text) => text.IndexOf("#EXT-X-STREAM-INF", StringComparison.Ordinal) >= 0;

        public static string Resolve(string baseUrl, string uri)
        {
            try { return new Uri(new Uri(baseUrl), uri.Trim()).AbsoluteUri; }
            catch (UriFormatException) { return uri.Trim(); }
        }

        /// <summary>Attribute lists look like  BANDWIDTH=128000,CODECS="mp4a.40.2,avc1.4d401e"  (commas inside quotes belong to the value).</summary>
        private static string Attribute(string line, string key)
        {
            int colon = line.IndexOf(':');
            if (colon < 0) return "";
            string list = line.Substring(colon + 1);
            int start = 0;
            bool quoted = false;
            for (int i = 0; i <= list.Length; i++)
            {
                if (i < list.Length && list[i] == '"') quoted = !quoted;
                if (i == list.Length || (list[i] == ',' && !quoted))
                {
                    string part = list.Substring(start, i - start);
                    int eq = part.IndexOf('=');
                    if (eq > 0 && string.Equals(part.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase)) return part.Substring(eq + 1).Trim().Trim('"');
                    start = i + 1;
                }
            }
            return "";
        }

        public static List<Variant> ParseMaster(string text, string baseUrl)
        {
            var variants = new List<Variant>();
            Variant pending = null;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#EXT-X-STREAM-INF", StringComparison.Ordinal))
                {
                    pending = new Variant { Codecs = Attribute(line, "CODECS") };
                    int.TryParse(Attribute(line, "BANDWIDTH"), NumberStyles.Integer, CultureInfo.InvariantCulture, out pending.Bandwidth);
                }
                else if (!line.StartsWith("#", StringComparison.Ordinal) && pending != null)
                {
                    pending.Url = Resolve(baseUrl, line);
                    variants.Add(pending);
                    pending = null;
                }
            }
            return variants;
        }

        /// <summary>The variant to play: audio only, and a bitrate near 128 kbps (good sound, small chunks); plain AAC-LC or MP3 before HE-AAC.</summary>
        public static Variant Pick(List<Variant> variants)
        {
            Variant best = null;
            double bestScore = double.MaxValue;
            foreach (var v in variants)
            {
                string codecs = v.Codecs.ToLowerInvariant();
                if (codecs.Contains("avc1") || codecs.Contains("hvc1") || codecs.Contains("hev1") || codecs.Contains("vp09")) continue;   // has video
                double score = Math.Abs((v.Bandwidth > 0 ? v.Bandwidth : 128000) - 128000);
                if (codecs.Contains("mp4a.40.5") || codecs.Contains("mp4a.40.29")) score += 200000;   // HE-AAC: only if nothing else fits
                if (score < bestScore) { bestScore = score; best = v; }
            }
            return best;
        }

        public static MediaPlaylist ParseMedia(string text, string baseUrl)
        {
            var playlist = new MediaPlaylist();
            long sequence = 0;
            double duration = 0;
            bool discontinuity = false;
            foreach (string raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (line.Length == 0) continue;
                if (line.StartsWith("#EXT-X-TARGETDURATION:", StringComparison.Ordinal))
                    double.TryParse(line.Substring(22), NumberStyles.Float, CultureInfo.InvariantCulture, out playlist.TargetDuration);
                else if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.Ordinal))
                    long.TryParse(line.Substring(22), NumberStyles.Integer, CultureInfo.InvariantCulture, out sequence);
                else if (line.StartsWith("#EXTINF:", StringComparison.Ordinal))
                {
                    string value = line.Substring(8);
                    int comma = value.IndexOf(',');
                    double.TryParse(comma >= 0 ? value.Substring(0, comma) : value, NumberStyles.Float, CultureInfo.InvariantCulture, out duration);
                }
                else if (line == "#EXT-X-DISCONTINUITY") discontinuity = true;
                else if (line == "#EXT-X-ENDLIST") playlist.Ended = true;
                else if (line.StartsWith("#EXT-X-KEY:", StringComparison.Ordinal))
                {
                    string method = Attribute(line, "METHOD");
                    if (method.Length > 0 && !string.Equals(method, "NONE", StringComparison.OrdinalIgnoreCase)) playlist.Encrypted = true;
                }
                else if (line.StartsWith("#EXT-X-MAP:", StringComparison.Ordinal)) playlist.FragmentedMp4 = true;
                else if (!line.StartsWith("#", StringComparison.Ordinal))
                {
                    playlist.Segments.Add(new Segment { Sequence = sequence++, Url = Resolve(baseUrl, line), Duration = duration, Discontinuity = discontinuity });
                    duration = 0;
                    discontinuity = false;
                }
            }
            return playlist;
        }
    }

    /// <summary>
    /// Takes the audio out of an MPEG transport stream (what most HLS chunks are): 188-byte packets carrying several streams. The program tables
    /// say which packet number holds the audio; the audio packets are put together into PES packets, whose payload is the audio itself.
    /// </summary>
    internal sealed class TsAudio
    {
        public enum Kind { None, Aac, Mpeg }

        private const int PacketSize = 188;
        private readonly Action<byte[], int, int> onAudio;
        private readonly byte[] leftover = new byte[PacketSize];
        private int leftoverLength;
        private int pmtPid = -1, audioPid = -1;

        public Kind Format { get; private set; } = Kind.None;

        public TsAudio(Action<byte[], int, int> onAudio) { this.onAudio = onAudio; }

        /// <summary>A new chunk that does not continue the last one.</summary>
        public void Reset() { leftoverLength = 0; }

        public void Feed(byte[] data, int length)
        {
            int position = 0;

            // finish a packet that was cut at the end of the last piece
            if (leftoverLength > 0)
            {
                int need = PacketSize - leftoverLength;
                int take = Math.Min(need, length);
                Buffer.BlockCopy(data, 0, leftover, leftoverLength, take);
                leftoverLength += take;
                position = take;
                if (leftoverLength < PacketSize) return;
                Packet(leftover, 0);
                leftoverLength = 0;
            }

            while (length - position >= PacketSize)
            {
                if (data[position] != 0x47)
                {
                    int next = Array.IndexOf(data, (byte)0x47, position + 1, length - position - 1);   // lost the beat: find the next packet start
                    if (next < 0) return;
                    position = next;
                    continue;
                }
                Packet(data, position);
                position += PacketSize;
            }

            if (position < length)
            {
                Buffer.BlockCopy(data, position, leftover, 0, length - position);
                leftoverLength = length - position;
            }
        }

        private void Packet(byte[] d, int o)
        {
            bool start = (d[o + 1] & 0x40) != 0;
            int pid = ((d[o + 1] & 0x1F) << 8) | d[o + 2];
            int adaptation = (d[o + 3] >> 4) & 3;
            if (adaptation == 0 || adaptation == 2) return;   // no payload

            int p = o + 4;
            if (adaptation == 3) p += 1 + d[p];
            int end = o + PacketSize;
            if (p >= end) return;

            if (pid == 0) ReadPat(d, p, end, start);
            else if (pid == pmtPid) ReadPmt(d, p, end, start);
            else if (pid == audioPid) Audio(d, p, end, start);
        }

        private void ReadPat(byte[] d, int p, int end, bool start)
        {
            if (!start || pmtPid >= 0) return;
            p += 1 + d[p];                                   // pointer field
            if (p + 8 > end) return;
            int sectionEnd = Math.Min(end, p + 3 + (((d[p + 1] & 0x0F) << 8) | d[p + 2]) - 4);
            for (int q = p + 8; q + 4 <= sectionEnd; q += 4)
            {
                int program = (d[q] << 8) | d[q + 1];
                if (program != 0) { pmtPid = ((d[q + 2] & 0x1F) << 8) | d[q + 3]; return; }
            }
        }

        private void ReadPmt(byte[] d, int p, int end, bool start)
        {
            if (!start || audioPid >= 0) return;
            p += 1 + d[p];
            if (p + 12 > end) return;
            int sectionEnd = Math.Min(end, p + 3 + (((d[p + 1] & 0x0F) << 8) | d[p + 2]) - 4);
            int q = p + 12 + (((d[p + 10] & 0x0F) << 8) | d[p + 11]);
            while (q + 5 <= sectionEnd)
            {
                int type = d[q];
                int pid = ((d[q + 1] & 0x1F) << 8) | d[q + 2];
                int info = ((d[q + 3] & 0x0F) << 8) | d[q + 4];
                if (type == 0x0F) { audioPid = pid; Format = Kind.Aac; return; }                  // AAC in ADTS packaging
                if (type == 0x03 || type == 0x04) { audioPid = pid; Format = Kind.Mpeg; return; }   // MPEG audio (MP3)
                q += 5 + info;
            }
        }

        private void Audio(byte[] d, int p, int end, bool start)
        {
            if (start)
            {
                // a PES packet: 00 00 01, stream id, length (2), flags (2), header length, then the header and the audio
                if (p + 9 > end || d[p] != 0 || d[p + 1] != 0 || d[p + 2] != 1) return;
                p += 9 + d[p + 8];
                if (p >= end) return;
            }
            onAudio(d, p, end - p);
        }
    }

    /// <summary>Cuts a stream of ADTS-wrapped AAC into single frames. Each frame has a 7 (or 9) byte header that says its size, profile, rate and channels.</summary>
    internal sealed class AdtsFrames
    {
        private byte[] buffer = new byte[1 << 16];
        private int length;

        public void Add(byte[] data, int offset, int count)
        {
            if (length + count > buffer.Length)
            {
                if (length + count > (1 << 21)) length = 0;   // far too much without a frame: start over
                if (length + count > buffer.Length) Array.Resize(ref buffer, Math.Max(buffer.Length * 2, length + count));
            }
            Buffer.BlockCopy(data, offset, buffer, length, count);
            length += count;
        }

        public void Clear() { length = 0; }

        public bool Next(out int profile, out int rateIndex, out int channels, out byte[] frame)
        {
            profile = rateIndex = channels = 0;
            frame = null;
            int position = 0;
            bool found = false;

            while (length - position >= 7)
            {
                if (buffer[position] == 0xFF && (buffer[position + 1] & 0xF6) == 0xF0)
                {
                    int header = (buffer[position + 1] & 1) == 1 ? 7 : 9;   // 9 when a checksum is present
                    int size = ((buffer[position + 3] & 3) << 11) | (buffer[position + 4] << 3) | (buffer[position + 5] >> 5);
                    if (size >= header && size <= 8192)
                    {
                        if (length - position < size) break;   // the rest has not arrived yet
                        profile = (buffer[position + 2] >> 6) & 3;
                        rateIndex = (buffer[position + 2] >> 2) & 15;
                        channels = ((buffer[position + 2] & 1) << 2) | (buffer[position + 3] >> 6);
                        frame = new byte[size - header];
                        Buffer.BlockCopy(buffer, position + header, frame, 0, frame.Length);
                        position += size;
                        found = true;
                        break;
                    }
                }
                position++;   // not a frame start: look further
            }

            if (position > 0)
            {
                Buffer.BlockCopy(buffer, position, buffer, 0, length - position);
                length -= position;
            }
            return found;
        }
    }

    /// <summary>Decodes AAC (as ADTS) on a background thread, like Mp3Pump does for MP3, into a ring of samples for the audio thread.</summary>
    internal sealed class AacPump : IPcmSource
    {
        private readonly ByteQueue input;
        private readonly Thread worker;
        private readonly object gate = new object();
        private float[] ring;
        private int head, count;
        private volatile bool stop;
        private volatile int rate, channelCount;
        private volatile string error;
        private volatile bool ended;

        public int SampleRate => rate;
        public int Channels => channelCount;
        public string Error => error;
        public bool Ended => ended;
        public int Buffered { get { lock (gate) return count; } }

        public AacPump(ByteQueue input)
        {
            this.input = input;
            worker = new Thread(Run) { IsBackground = true, Name = "LiveRadio AAC decoder" };
            worker.Start();
        }

        private void Run()
        {
            try
            {
                var frames = new AdtsFrames();
                var chunk = new byte[16384];
                var sample = new SampleBuffer();
                Decoder decoder = null;
                float[] floats = new float[0];
                int bad = 0;

                while (!stop)
                {
                    int n = input.Read(chunk, 0, chunk.Length);
                    if (n <= 0) break;
                    frames.Add(chunk, 0, n);

                    while (!stop && frames.Next(out int profile, out int rateIndex, out int channels, out byte[] frame))
                    {
                        if (decoder == null)
                        {
                            var config = new DecoderConfig();
                            config.SetProfile((Profile)(profile + 1));                       // ADTS counts profiles from 0, AAC object types from 1
                            config.SetSampleFrequency((SampleFrequency)rateIndex);
                            config.SetChannelConfiguration((ChannelConfiguration)channels);
                            decoder = new Decoder(config);
                        }

                        try { decoder.DecodeFrame(frame, sample); }
                        catch (AACException) { if (++bad > 200 && rate == 0) throw; continue; }   // one bad frame is skipped; a stream of nothing but bad frames is not AAC

                        byte[] pcm = sample.Data;
                        if (pcm == null || sample.SampleRate <= 0 || sample.Channels <= 0) continue;
                        int samples = pcm.Length / 2;
                        if (samples == 0) continue;

                        if (ring == null)
                        {
                            lock (gate) ring = new float[sample.SampleRate * sample.Channels * 4];
                            rate = sample.SampleRate;
                            channelCount = sample.Channels;
                        }

                        if (floats.Length < samples) floats = new float[samples];
                        bool big = sample.BigEndian;
                        for (int i = 0; i < samples; i++)
                        {
                            short value = big ? (short)((pcm[2 * i] << 8) | pcm[2 * i + 1]) : (short)(pcm[2 * i] | (pcm[2 * i + 1] << 8));
                            floats[i] = value / 32768f;
                        }
                        Push(floats, samples);
                    }
                }
            }
            catch (Exception e) { if (!stop) error = e.GetType().Name + ": " + e.Message; }
            finally { ended = true; }
        }

        private void Push(float[] data, int n)
        {
            int done = 0;
            while (done < n && !stop)
            {
                lock (gate)
                {
                    int free = ring.Length - count;
                    if (free > 0)
                    {
                        int take = Math.Min(free, n - done);
                        int tail = (head + count) % ring.Length;
                        int first = Math.Min(take, ring.Length - tail);
                        Array.Copy(data, done, ring, tail, first);
                        if (take > first) Array.Copy(data, done + first, ring, 0, take - first);
                        count += take;
                        done += take;
                        continue;
                    }
                }
                Thread.Sleep(10);   // the ring is full: wait for the sound card to catch up
            }
        }

        public void Read(float[] destination)
        {
            int got = 0;
            lock (gate)
            {
                if (ring != null)
                {
                    got = Math.Min(destination.Length, count);
                    int first = Math.Min(got, ring.Length - head);
                    Array.Copy(ring, head, destination, 0, first);
                    if (got > first) Array.Copy(ring, 0, destination, first, got - first);
                    head = (head + got) % ring.Length;
                    count -= got;
                }
            }
            for (int i = got; i < destination.Length; i++) destination[i] = 0f;
        }

        public void Dispose()
        {
            stop = true;
            input.Abort();
        }
    }
}
