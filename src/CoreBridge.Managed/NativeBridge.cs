using System;
using System.Runtime.CompilerServices;

namespace CoreBridge.Managed
{
    /// <summary>
    /// Native InternalCall bridge to CoreBridge.Native.asi.
    /// Raw extern methods match SPEC.md 5.2; Try* helpers delegate through
    /// NoInlining wrappers so CLR JIT SecurityException / MissingMethodException
    /// in offline hosts is caught cleanly inside the Try* catch block.
    /// </summary>
    public static class NativeBridge
    {
        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern long QpcNowTicks();

        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern long QpcFrequency();

        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern int IsProfilerEnabled();

        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void EmitProfileSample(
            uint probeId,
            long startTicks,
            long endTicks,
            ulong tag,
            uint flags);

        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void EmitRouteEvent(
            uint eventKind,
            uint resultType,
            long durationTicks,
            ulong actorId,
            ulong lotId,
            uint flags);

        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void EmitFrameTick(long simTickCount, long qpcTicks);

        [MethodImpl(MethodImplOptions.InternalCall)]
        public static extern void GetProcessMemoryStats32(
            out uint totalVaKb,
            out uint committedVaKb,
            out uint largestFreeKb,
            out uint totalFreeKb,
            out long monoUsedBytes);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static long InvokeQpcNowTicks()
        {
            return QpcNowTicks();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static long InvokeQpcFrequency()
        {
            return QpcFrequency();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int InvokeIsProfilerEnabled()
        {
            return IsProfilerEnabled();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void InvokeEmitProfileSample(
            uint probeId,
            long startTicks,
            long endTicks,
            ulong tag,
            uint flags)
        {
            EmitProfileSample(probeId, startTicks, endTicks, tag, flags);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void InvokeEmitRouteEvent(
            uint eventKind,
            uint resultType,
            long durationTicks,
            ulong actorId,
            ulong lotId,
            uint flags)
        {
            EmitRouteEvent(eventKind, resultType, durationTicks, actorId, lotId, flags);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void InvokeEmitFrameTick(long simTickCount, long qpcTicks)
        {
            EmitFrameTick(simTickCount, qpcTicks);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void InvokeGetProcessMemoryStats32(
            out uint totalVaKb,
            out uint committedVaKb,
            out uint largestFreeKb,
            out uint totalFreeKb,
            out long monoUsedBytes)
        {
            GetProcessMemoryStats32(
                out totalVaKb,
                out committedVaKb,
                out largestFreeKb,
                out totalFreeKb,
                out monoUsedBytes);
        }

        public static bool TryQpcNowTicks(out long ticks)
        {
            try
            {
                ticks = InvokeQpcNowTicks();
                return true;
            }
            catch (Exception)
            {
                ticks = 0L;
                return false;
            }
        }

        public static bool TryQpcFrequency(out long frequency)
        {
            try
            {
                frequency = InvokeQpcFrequency();
                return true;
            }
            catch (Exception)
            {
                frequency = 0L;
                return false;
            }
        }

        public static bool TryIsProfilerEnabled(out bool enabled)
        {
            try
            {
                enabled = InvokeIsProfilerEnabled() != 0;
                return true;
            }
            catch (Exception)
            {
                enabled = false;
                return false;
            }
        }

        public static bool TryEmitProfileSample(
            uint probeId,
            long startTicks,
            long endTicks,
            ulong tag,
            uint flags)
        {
            try
            {
                InvokeEmitProfileSample(probeId, startTicks, endTicks, tag, flags);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool TryEmitRouteEvent(
            uint eventKind,
            uint resultType,
            long durationTicks,
            ulong actorId,
            ulong lotId,
            uint flags)
        {
            try
            {
                InvokeEmitRouteEvent(eventKind, resultType, durationTicks, actorId, lotId, flags);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool TryEmitFrameTick(long simTickCount, long qpcTicks)
        {
            try
            {
                InvokeEmitFrameTick(simTickCount, qpcTicks);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public static bool TryGetProcessMemoryStats32(
            out uint totalVaKb,
            out uint committedVaKb,
            out uint largestFreeKb,
            out uint totalFreeKb,
            out long monoUsedBytes)
        {
            try
            {
                InvokeGetProcessMemoryStats32(
                    out totalVaKb,
                    out committedVaKb,
                    out largestFreeKb,
                    out totalFreeKb,
                    out monoUsedBytes);
                return true;
            }
            catch (Exception)
            {
                totalVaKb = 0U;
                committedVaKb = 0U;
                largestFreeKb = 0U;
                totalFreeKb = 0U;
                monoUsedBytes = 0L;
                return false;
            }
        }
    }
}
