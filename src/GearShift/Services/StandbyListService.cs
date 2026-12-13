using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace GearShift.Services;

public sealed record MemoryListSnapshot(
    long StandbyMb,
    long ModifiedMb,
    long FreeMb,
    long ZeroedMb,
    bool Supported);

public sealed record TimerMeasureResult(
    double RequestedMs,
    double AverageWakeMs,
    double P99WakeMs,
    double MaxWakeMs,
    double JitterMs,
    string Verdict,
    double[] SamplesMs,
    double? SystemTimerCurrentMs = null,
    double? SystemTimerMinMs = null,
    double? SystemTimerMaxMs = null);

// Lectura de la Standby List, resolución del temporizador del kernel
// (NtQueryTimerResolution) y latencia de despertar de Thread.Sleep(1).
public static class StandbyListService
{
    public static readonly string StatusPath = Path.Combine(
        AppDataPaths.SharedDirectory, "standby-state.txt");

    private const int SystemMemoryListInformation = 0x50;
    private const int MemoryPurgeStandbyList = 4;

    [DllImport("ntdll.dll")]
    private static extern int NtQuerySystemInformation(
        int infoClass, IntPtr info, int length, out int returnLength);

    [DllImport("ntdll.dll")]
    private static extern int NtSetSystemInformation(
        int infoClass, IntPtr info, int length);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryTimerResolution(
        out uint maximumResolution, out uint minimumResolution, out uint currentResolution);

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_MEMORY_LIST_INFORMATION
    {
        public UIntPtr ZeroPageCount;
        public UIntPtr FreePageCount;
        public UIntPtr ModifiedPageCount;
        public UIntPtr ModifiedNoWritePageCount;
        public UIntPtr BadPageCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)]
        public UIntPtr[] PageCountByPriority;
        public UIntPtr RepurposedPagesByPriority0;
        public UIntPtr RepurposedPagesByPriority1;
        public UIntPtr RepurposedPagesByPriority2;
        public UIntPtr RepurposedPagesByPriority3;
        public UIntPtr RepurposedPagesByPriority4;
        public UIntPtr RepurposedPagesByPriority5;
        public UIntPtr RepurposedPagesByPriority6;
        public UIntPtr RepurposedPagesByPriority7;
        public UIntPtr ModifiedPageCountPageFile;
    }

    public static MemoryListSnapshot GetMemoryListSnapshot()
    {
        MemoryService.EnsureProfilePrivilege();
        var size = Marshal.SizeOf<SYSTEM_MEMORY_LIST_INFORMATION>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            var status = NtQuerySystemInformation(SystemMemoryListInformation, buffer, size, out _);
            if (status != 0)
                return new MemoryListSnapshot(0, 0, 0, 0, false);

            var info = Marshal.PtrToStructure<SYSTEM_MEMORY_LIST_INFORMATION>(buffer);
            var pageMb = Environment.SystemPageSize / (1024.0 * 1024.0);

            ulong standbyPages = 0;
            if (info.PageCountByPriority is not null)
            {
                foreach (var p in info.PageCountByPriority)
                    standbyPages += p.ToUInt64();
            }

            var standbyMb = (long)Math.Round(standbyPages * pageMb);
            var modifiedMb = (long)Math.Round(info.ModifiedPageCount.ToUInt64() * pageMb);
            var freeMb = (long)Math.Round(info.FreePageCount.ToUInt64() * pageMb);
            var zeroedMb = (long)Math.Round(info.ZeroPageCount.ToUInt64() * pageMb);

            return new MemoryListSnapshot(standbyMb, modifiedMb, freeMb + zeroedMb, zeroedMb, true);
        }
        catch
        {
            return new MemoryListSnapshot(0, 0, 0, 0, false);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static bool PurgeStandbyOnly(out long freedStandbyMb)
    {
        var before = GetMemoryListSnapshot();
        freedStandbyMb = 0;
        MemoryService.EnsureProfilePrivilege();

        var cmd = Marshal.AllocHGlobal(sizeof(int));
        try
        {
            Marshal.WriteInt32(cmd, MemoryPurgeStandbyList);
            var status = NtSetSystemInformation(SystemMemoryListInformation, cmd, sizeof(int));
            if (status != 0) return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(cmd);
        }

        var after = GetMemoryListSnapshot();
        freedStandbyMb = Math.Max(0, before.StandbyMb - after.StandbyMb);
        return true;
    }

    public static (bool Supported, double CurrentMs, double MinMs, double MaxMs) QuerySystemTimerResolution()
    {
        try
        {
            if (NtQueryTimerResolution(out var coarsest100Ns, out var finest100Ns, out var current100Ns) != 0)
                return (false, 0, 0, 0);

            return (
                true,
                Math.Round(current100Ns / 10_000.0, 2),
                Math.Round(finest100Ns / 10_000.0, 2),
                Math.Round(coarsest100Ns / 10_000.0, 2));
        }
        catch
        {
            return (false, 0, 0, 0);
        }
    }

    /// <summary>
    /// Mide cuánto tarda Windows en despertar de Thread.Sleep(1) repetido (latencia de
    /// despertar del planificador, distinta de la resolución del reloj en NtQueryTimerResolution).
    /// </summary>
    public static TimerMeasureResult MeasureSleepPrecision(int samples = 30)
    {
        var deltas = new double[samples];
        var sw = new Stopwatch();
        double sum = 0;
        double max = 0;
        double min = double.MaxValue;

        for (var i = 0; i < samples; i++)
        {
            sw.Restart();
            Thread.Sleep(1);
            sw.Stop();
            var ms = sw.Elapsed.TotalMilliseconds;
            deltas[i] = ms;
            sum += ms;
            if (ms > max) max = ms;
            if (ms < min) min = ms;
        }

        var avg = sum / samples;
        Array.Sort(deltas);
        var p99 = deltas[Math.Clamp((int)Math.Ceiling(samples * 0.99) - 1, 0, samples - 1)];
        var jitter = max - min;
        var sysTimer = QuerySystemTimerResolution();

        var verdict = avg <= 1.6
            ? "Despertar rápido (~1 ms): planificador con baja latencia."
            : avg <= 2.5
                ? "Despertar moderado (~2 ms): depende del planificador y C-states."
                : "Despertar estándar (~15.6 ms): resolución por defecto del reloj o ahorro de energía activo.";

        return new TimerMeasureResult(
            1.0,
            Math.Round(avg, 2),
            Math.Round(p99, 2),
            Math.Round(max, 2),
            Math.Round(jitter, 2),
            verdict,
            deltas,
            sysTimer.Supported ? sysTimer.CurrentMs : null,
            sysTimer.Supported ? sysTimer.MinMs : null,
            sysTimer.Supported ? sysTimer.MaxMs : null);
    }
}
