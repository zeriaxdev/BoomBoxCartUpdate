using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using NLayer;

namespace LiveRadio
{
    /// <summary>
    /// A queue of bytes that the network side fills and the decoder reads as a plain non-seekable Stream.
    /// Read blocks until bytes arrive, so the decoder thread simply waits while the stream buffers.
    /// </summary>
    internal sealed class ByteQueue : Stream
    {
        private readonly Queue<byte[]> chunks = new Queue<byte[]>();
        private readonly object gate = new object();
        private byte[] current;
        private int offset;
        private long queued, consumed;
        private bool finished, aborted;

        /// <summary>Never let the backlog grow without limit: past this, the oldest bytes are dropped (the decoder re-syncs on the next frame).</summary>
        private const long MaxQueued = 1_500_000;

        public long Queued { get { lock (gate) return queued; } }

        public void Add(byte[] data, int length) => Add(data, 0, length);

        public void Add(byte[] data, int offset, int length)
        {
            if (length <= 0) return;
            var copy = new byte[length];
            Buffer.BlockCopy(data, offset, copy, 0, length);
            lock (gate)
            {
                if (queued > MaxQueued) { chunks.Clear(); current = null; queued = 0; }
                chunks.Enqueue(copy);
                queued += length;
                Monitor.PulseAll(gate);
            }
        }

        public void Finish() { lock (gate) { finished = true; Monitor.PulseAll(gate); } }
        public void Abort() { lock (gate) { aborted = true; Monitor.PulseAll(gate); } }

        public override int Read(byte[] buffer, int index, int count)
        {
            lock (gate)
            {
                while (true)
                {
                    if (aborted) return 0;
                    if (current != null && offset < current.Length)
                    {
                        int take = Math.Min(count, current.Length - offset);
                        Buffer.BlockCopy(current, offset, buffer, index, take);
                        offset += take;
                        queued -= take;
                        consumed += take;
                        return take;
                    }
                    if (chunks.Count > 0) { current = chunks.Dequeue(); offset = 0; continue; }
                    if (finished) return 0;
                    Monitor.Wait(gate, 200);
                }
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        /// <summary>The decoder tracks where it is by how many bytes it has been handed, even on a live stream.</summary>
        public override long Position { get { lock (gate) return consumed; } set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// Radio servers can mix song titles into the stream ("ICY metadata"): after every N audio bytes comes one length byte (times 16)
    /// and that many bytes of text such as StreamTitle='Artist - Song';StreamUrl='cover.jpg';. This passes only the audio on and
    /// reports each title that differs from the one before. N is the "icy-metaint" header; 0 means the stream has no metadata.
    /// </summary>
    internal sealed class IcyFilter
    {
        private static readonly Regex Title = new Regex("StreamTitle='(.*?)'(;|$)", RegexOptions.Singleline);
        private static readonly Regex Url = new Regex("StreamUrl='(.*?)'(;|$)", RegexOptions.Singleline);

        private readonly ByteQueue queue;
        private readonly Action<string, string> onTitle;
        private readonly byte[] meta = new byte[4096];
        private int metaInt, untilMeta, metaLeft, metaFill, phase;   // phase: 0 audio, 1 length byte, 2 text
        private string lastTitle = "";

        public IcyFilter(ByteQueue queue, Action<string, string> onTitle)
        {
            this.queue = queue;
            this.onTitle = onTitle;
        }

        public void SetMetaInt(int bytes) { metaInt = bytes; untilMeta = bytes; phase = 0; }

        public void Feed(byte[] data, int length)
        {
            int i = 0;
            while (i < length)
            {
                if (metaInt <= 0) { queue.Add(data, i, length - i); return; }

                if (phase == 0)
                {
                    int take = Math.Min(untilMeta, length - i);
                    queue.Add(data, i, take);
                    i += take;
                    untilMeta -= take;
                    if (untilMeta == 0) phase = 1;
                }
                else if (phase == 1)
                {
                    metaLeft = data[i++] * 16;
                    metaFill = 0;
                    if (metaLeft == 0) { phase = 0; untilMeta = metaInt; } else phase = 2;
                }
                else
                {
                    int take = Math.Min(metaLeft, length - i);
                    Array.Copy(data, i, meta, metaFill, take);
                    i += take;
                    metaFill += take;
                    metaLeft -= take;
                    if (metaLeft == 0) { Report(); phase = 0; untilMeta = metaInt; }
                }
            }
        }

        private void Report()
        {
            string text;
            try { text = new UTF8Encoding(false, true).GetString(meta, 0, metaFill); }
            catch (ArgumentException) { text = Encoding.GetEncoding("ISO-8859-1").GetString(meta, 0, metaFill); }   // older stations use Latin-1

            var title = Title.Match(text);
            if (!title.Success) return;
            string name = title.Groups[1].Value.Trim().Trim('\0');
            if (name.Length == 0 || name == lastTitle) return;
            lastTitle = name;

            var url = Url.Match(text);
            onTitle(name, url.Success ? url.Groups[1].Value.Trim() : "");
        }
    }

    /// <summary>
    /// Decodes an MP3 stream on a background thread into a ring of sound samples that the audio thread reads.
    /// No Unity types here, so it can be tested on its own.
    /// </summary>
    internal sealed class Mp3Pump : IPcmSource
    {
        private readonly ByteQueue input;
        private readonly Thread worker;
        private readonly object gate = new object();
        private float[] ring;
        private int head, count;
        private volatile bool stop;

        private volatile int rateOut, channelsOut;
        private volatile string errorOut;
        private volatile bool endedOut;

        public int SampleRate => rateOut;
        public int Channels => channelsOut;
        public string Error => errorOut;
        public bool Ended => endedOut;

        public Mp3Pump(ByteQueue input)
        {
            this.input = input;
            worker = new Thread(Run) { IsBackground = true, Name = "LiveRadio decoder" };
            worker.Start();
        }

        /// <summary>How many interleaved samples are ready to play.</summary>
        public int Buffered { get { lock (gate) return count; } }

        private void Run()
        {
            try
            {
                using (var file = new MpegFile(input))
                {
                    int rate = file.SampleRate, channels = file.Channels;
                    if (rate <= 0 || channels <= 0) throw new InvalidDataException("no audio format found");
                    lock (gate) ring = new float[rate * channels * 4];
                    rateOut = rate;
                    channelsOut = channels;

                    var block = new float[1152 * channels];
                    while (!stop)
                    {
                        int n = file.ReadSamples(block, 0, block.Length);
                        if (n <= 0) break;
                        Push(block, n);
                    }
                }
            }
            catch (Exception e) { if (!stop) errorOut = e.GetType().Name + ": " + e.Message; }
            finally { endedOut = true; }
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

        /// <summary>Called by the audio thread: fill with what is ready and silence for the rest.</summary>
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
