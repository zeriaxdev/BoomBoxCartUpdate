using System;
using System.Collections.Generic;
using System.IO;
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

        public void Add(byte[] data, int length)
        {
            if (length <= 0) return;
            var copy = new byte[length];
            Buffer.BlockCopy(data, 0, copy, 0, length);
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
    /// Decodes an MP3 stream on a background thread into a ring of sound samples that the audio thread reads.
    /// No Unity types here, so it can be tested on its own.
    /// </summary>
    internal sealed class Mp3Pump : IDisposable
    {
        private readonly ByteQueue input;
        private readonly Thread worker;
        private readonly object gate = new object();
        private float[] ring;
        private int head, count;
        private volatile bool stop;

        public volatile int SampleRate;
        public volatile int Channels;
        public volatile string Error;
        public volatile bool Ended;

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
                    SampleRate = rate;
                    Channels = channels;

                    var block = new float[1152 * channels];
                    while (!stop)
                    {
                        int n = file.ReadSamples(block, 0, block.Length);
                        if (n <= 0) break;
                        Push(block, n);
                    }
                }
            }
            catch (Exception e) { if (!stop) Error = e.GetType().Name + ": " + e.Message; }
            finally { Ended = true; }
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
