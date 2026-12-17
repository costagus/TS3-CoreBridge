using System;

namespace CoreBridge.Managed
{
    /// <summary>
    /// Value-type sample record stored inside ProfilerCollector's fixed ring buffer.
    /// </summary>
    public struct ProfileSampleRecord
    {
        public uint ProbeId;
        public long StartTicks;
        public long EndTicks;
        public ulong Tag;
        public uint Flags;
        public uint Reserved;
    }

    /// <summary>
    /// Fixed-size zero-allocation struct ring buffer for P0/managed profiler samples.
    /// </summary>
    public sealed class ProfilerCollector
    {
        public const int DefaultCapacity = 4096;

        private readonly ProfileSampleRecord[] mBuffer;
        private readonly int mCapacity;
        private readonly object mSync;
        private int mHead;
        private int mTail;
        private int mCount;
        private long mTotalRecorded;
        private long mDroppedCount;
        private long mTotalFlushed;

        public ProfilerCollector()
            : this(DefaultCapacity)
        {
        }

        public ProfilerCollector(int capacity)
        {
            if (capacity <= 0)
            {
                throw new ArgumentOutOfRangeException("capacity", "Capacity must be positive.");
            }

            mCapacity = capacity;
            mBuffer = new ProfileSampleRecord[capacity];
            mSync = new object();
            mHead = 0;
            mTail = 0;
            mCount = 0;
            mTotalRecorded = 0L;
            mDroppedCount = 0L;
            mTotalFlushed = 0L;
        }

        public int Capacity
        {
            get { return mCapacity; }
        }

        public int Count
        {
            get
            {
                lock (mSync)
                {
                    return mCount;
                }
            }
        }

        public long TotalRecorded
        {
            get
            {
                lock (mSync)
                {
                    return mTotalRecorded;
                }
            }
        }

        public long DroppedCount
        {
            get
            {
                lock (mSync)
                {
                    return mDroppedCount;
                }
            }
        }

        public long TotalFlushed
        {
            get
            {
                lock (mSync)
                {
                    return mTotalFlushed;
                }
            }
        }

        /// <summary>
        /// Zero-heap-allocation sample recording into the fixed ring buffer.
        /// Overwrites the oldest slot if the ring buffer is full.
        /// </summary>
        public void RecordSample(uint probeId, long startTicks, long endTicks, ulong tag, uint flags)
        {
            lock (mSync)
            {
                mBuffer[mTail].ProbeId = probeId;
                mBuffer[mTail].StartTicks = startTicks;
                mBuffer[mTail].EndTicks = endTicks;
                mBuffer[mTail].Tag = tag;
                mBuffer[mTail].Flags = flags;
                mBuffer[mTail].Reserved = 0U;

                mTail++;
                if (mTail >= mCapacity)
                {
                    mTail = 0;
                }

                if (mCount == mCapacity)
                {
                    mHead++;
                    if (mHead >= mCapacity)
                    {
                        mHead = 0;
                    }
                    mDroppedCount++;
                }
                else
                {
                    mCount++;
                }

                mTotalRecorded++;
            }
        }

        public bool TryPeek(int index, out ProfileSampleRecord record)
        {
            lock (mSync)
            {
                if (index < 0 || index >= mCount)
                {
                    record = new ProfileSampleRecord();
                    return false;
                }

                int slot = mHead + index;
                if (slot >= mCapacity)
                {
                    slot -= mCapacity;
                }
                record = mBuffer[slot];
                return true;
            }
        }

        public int Drain(ProfileSampleRecord[] destination, int maxCount)
        {
            if (destination == null)
            {
                throw new ArgumentNullException("destination");
            }

            if (maxCount <= 0 || destination.Length == 0)
            {
                return 0;
            }

            int limit = maxCount;
            if (limit > destination.Length)
            {
                limit = destination.Length;
            }

            lock (mSync)
            {
                int toCopy = mCount < limit ? mCount : limit;
                for (int i = 0; i < toCopy; i++)
                {
                    destination[i] = mBuffer[mHead];
                    mHead++;
                    if (mHead >= mCapacity)
                    {
                        mHead = 0;
                    }
                }
                mCount -= toCopy;
                return toCopy;
            }
        }

        public void Clear()
        {
            lock (mSync)
            {
                mHead = 0;
                mTail = 0;
                mCount = 0;
            }
        }

        /// <summary>
        /// Flushes buffered samples to CoreBridge.Native via NativeBridge.TryEmitProfileSample.
        /// If native calls are unbound (offline test), leaves samples buffered and returns 0.
        /// </summary>
        public int FlushToNative()
        {
            int flushed = 0;

            while (true)
            {
                ProfileSampleRecord rec;
                lock (mSync)
                {
                    if (mCount == 0)
                    {
                        break;
                    }
                    rec = mBuffer[mHead];
                }

                if (!NativeBridge.TryEmitProfileSample(
                    rec.ProbeId,
                    rec.StartTicks,
                    rec.EndTicks,
                    rec.Tag,
                    rec.Flags))
                {
                    break;
                }

                lock (mSync)
                {
                    if (mCount > 0)
                    {
                        mHead++;
                        if (mHead >= mCapacity)
                        {
                            mHead = 0;
                        }
                        mCount--;
                        mTotalFlushed++;
                        flushed++;
                    }
                }
            }

            return flushed;
        }
    }
}
