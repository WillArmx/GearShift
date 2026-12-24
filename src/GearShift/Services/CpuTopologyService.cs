using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public sealed class CpuTopologyInfo : INotifyPropertyChanged
{
    public int PhysicalCores { get; }
    public int LogicalProcessors { get; }
    public bool HasSmt { get; }
    public bool IsHybrid { get; }
    public int PCoreLogicalCount { get; }
    public int ECoreLogicalCount { get; }
    public int L3CacheCount { get; }
    public bool IsDualCcd { get; }
    public long AllMask { get; }
    public long PCoresMask { get; }
    public long ECoresMask { get; }
    public long Ccd0Mask { get; }
    public long Ccd1Mask { get; }
    public long NoSmtMask { get; }
    private bool CoreDataAvailable { get; }

    public CpuTopologyInfo(
        int physicalCores,
        int logicalProcessors,
        bool hasSmt,
        bool isHybrid,
        int pCoreLogicalCount,
        int eCoreLogicalCount,
        int l3CacheCount,
        bool isDualCcd,
        long allMask,
        long pCoresMask,
        long eCoresMask,
        long ccd0Mask,
        long ccd1Mask,
        long noSmtMask,
        bool coreDataAvailable = true)
    {
        PhysicalCores = physicalCores;
        LogicalProcessors = logicalProcessors;
        HasSmt = hasSmt;
        IsHybrid = isHybrid;
        PCoreLogicalCount = pCoreLogicalCount;
        ECoreLogicalCount = eCoreLogicalCount;
        L3CacheCount = l3CacheCount;
        IsDualCcd = isDualCcd;
        AllMask = allMask;
        PCoresMask = pCoresMask;
        ECoresMask = eCoresMask;
        Ccd0Mask = ccd0Mask;
        Ccd1Mask = ccd1Mask;
        NoSmtMask = noSmtMask;
        CoreDataAvailable = coreDataAvailable;
        L.LanguageChanged += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SummaryText)));
    }

    public string SummaryText
    {
        get
        {
            if (!CoreDataAvailable)
                return L.Tr("{0} hilos lógicos", LogicalProcessors);

            var parts = new List<string> { $"{PhysicalCores}N/{LogicalProcessors}H" };
            if (IsHybrid) parts.Add(L.Tr("Híbrido ({0}P + {1}E)", PCoreLogicalCount, ECoreLogicalCount));
            if (IsDualCcd) parts.Add(L.Tr("Dual CCD ({0}× L3)", L3CacheCount));
            if (!IsHybrid && !IsDualCcd && HasSmt) parts.Add(L.Tr("SMT/HT activo"));
            return string.Join(" · ", parts);
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

// Detecta núcleos físicos, SMT/HT, P/E-Cores y dominios L3 (CCDs), además de los IDs
// reales de CPU Sets para aplicar afinidad suave sin asumir identificadores fijos.
public static class CpuTopologyService
{
    private const int RelationProcessorCore = 0;
    private const int RelationCache = 2;
    private const int RelationAll = 0xFFFF;
    private const uint ProcessSetLimitedInformation = 0x0200;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(
        int relationshipType, IntPtr buffer, ref int returnedLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemCpuSetInformation(
        IntPtr information, uint bufferLength, out uint returnedLength, IntPtr process, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessDefaultCpuSets(IntPtr process, uint[]? cpuSetIds, uint cpuSetIdCount);

    private static CpuTopologyInfo? _cached;
    private static Dictionary<int, uint>? _cpuSetMap;

    public static CpuTopologyInfo Detect()
    {
        if (_cached is not null) return _cached;

        var logicalCount = Math.Clamp(Environment.ProcessorCount, 1, 64);
        var len = 0;
        GetLogicalProcessorInformationEx(RelationAll, IntPtr.Zero, ref len);
        if (len > 0)
        {
            var buffer = Marshal.AllocHGlobal(len);
            try
            {
                if (GetLogicalProcessorInformationEx(RelationAll, buffer, ref len))
                {
                    _cached = ParseLogicalProcessorBuffer(buffer, len, logicalCount);
                    return _cached;
                }
            }
            catch { }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        _cached = ParseLogicalProcessorBuffer(IntPtr.Zero, 0, logicalCount);
        return _cached;
    }

    public static CpuTopologyInfo ParseLogicalProcessorBuffer(IntPtr buffer, int len, int logicalCount)
    {
        logicalCount = Math.Clamp(logicalCount, 1, 64);
        long allMask = logicalCount == 64 ? -1L : (1L << logicalCount) - 1;

        var cores = new List<(long Mask, byte Efficiency)>();
        var l3Masks = new List<long>();
        const int cacheMaskOffset = 40;

        if (buffer != IntPtr.Zero && len > 0)
        {
            var offset = 0;
            while (offset + 8 <= len)
            {
                var relationship = Marshal.ReadInt32(buffer, offset);
                var size = Marshal.ReadInt32(buffer, offset + 4);
                if (size <= 0 || offset + size > len) break;

                if (relationship == RelationProcessorCore && size >= 32 + IntPtr.Size)
                {
                    var efficiency = Marshal.ReadByte(buffer, offset + 9);
                    var groupCount = (ushort)Marshal.ReadInt16(buffer, offset + 30);
                    if (groupCount > 0)
                    {
                        var mask = Marshal.ReadIntPtr(buffer, offset + 32).ToInt64();
                        if (mask != 0) cores.Add((mask, efficiency));
                    }
                }
                else if (relationship == RelationCache && size >= cacheMaskOffset + IntPtr.Size)
                {
                    var level = Marshal.ReadByte(buffer, offset + 8);
                    if (level == 3)
                    {
                        var mask = Marshal.ReadIntPtr(buffer, offset + cacheMaskOffset).ToInt64();
                        if (mask != 0 && !l3Masks.Contains(mask))
                            l3Masks.Add(mask);
                    }
                }

                offset += size;
            }
        }

        if (cores.Count == 0)
        {
            return new CpuTopologyInfo(
                logicalCount, logicalCount, false, false, logicalCount, 0, 1, false,
                allMask, allMask, 0, allMask, 0, allMask,
                coreDataAvailable: false);
        }

        var physicalCores = cores.Count;
        var hasSmt = logicalCount > physicalCores;
        long noSmtMask = 0;
        foreach (var (mask, _) in cores)
        {
            for (var bit = 0; bit < 64; bit++)
            {
                if ((mask & (1L << bit)) != 0)
                {
                    noSmtMask |= 1L << bit;
                    break;
                }
            }
        }

        var maxEff = cores.Max(c => c.Efficiency);
        var minEff = cores.Min(c => c.Efficiency);
        var isHybrid = maxEff > minEff;
        long pMask = 0;
        long eMask = 0;
        int pCount = 0, eCount = 0;

        if (isHybrid)
        {
            foreach (var (mask, eff) in cores)
            {
                if (eff == maxEff)
                {
                    pMask |= mask;
                    pCount += CountBits(mask);
                }
                else
                {
                    eMask |= mask;
                    eCount += CountBits(mask);
                }
            }
        }
        else
        {
            pMask = allMask;
            pCount = logicalCount;
        }

        var isDualCcd = l3Masks.Count >= 2;
        var ccd0 = l3Masks.Count >= 1 ? l3Masks[0] : allMask;
        var ccd1 = l3Masks.Count >= 2 ? l3Masks[1] : 0L;

        return new CpuTopologyInfo(
            physicalCores, logicalCount, hasSmt, isHybrid, pCount, eCount,
            Math.Max(1, l3Masks.Count), isDualCcd,
            allMask, pMask, eMask, ccd0, ccd1, noSmtMask,
            coreDataAvailable: true);
    }

    public static bool ApplyMask(int pid, long mask, bool softCpuSet = false)
    {
        if (mask <= 0) return false;
        if (softCpuSet)
        {
            var ids = ResolveCpuSetIds(mask);
            if (ids.Count > 0)
            {
                var handle = OpenProcess(ProcessSetLimitedInformation, false, pid);
                if (handle != IntPtr.Zero)
                {
                    try
                    {
                        if (SetProcessDefaultCpuSets(handle, ids.ToArray(), (uint)ids.Count))
                            return true;
                    }
                    catch { }
                    finally { CloseHandle(handle); }
                }
            }
        }

        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.ProcessorAffinity = (IntPtr)mask;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static List<uint> ResolveCpuSetIds(long mask)
    {
        var map = _cpuSetMap ??= ReadSystemCpuSetIds();
        var ids = new List<uint>();
        for (var i = 0; i < 64; i++)
        {
            if ((mask & (1L << i)) != 0 && map.TryGetValue(i, out var id))
                ids.Add(id);
        }
        return ids;
    }

    private static Dictionary<int, uint> ReadSystemCpuSetIds()
    {
        var map = new Dictionary<int, uint>();
        try
        {
            GetSystemCpuSetInformation(IntPtr.Zero, 0, out var needed, IntPtr.Zero, 0);
            if (needed == 0) return map;

            var buffer = Marshal.AllocHGlobal((int)needed);
            try
            {
                if (!GetSystemCpuSetInformation(buffer, needed, out var returned, IntPtr.Zero, 0))
                    return map;

                var offset = 0;
                while (offset + 24 <= returned)
                {
                    var size = Marshal.ReadInt32(buffer, offset);
                    var type = Marshal.ReadInt32(buffer, offset + 4);
                    if (size <= 0 || offset + size > returned) break;

                    if (type == 0)
                    {
                        var id = (uint)Marshal.ReadInt32(buffer, offset + 8);
                        var group = (ushort)Marshal.ReadInt16(buffer, offset + 12);
                        var logicalIndex = Marshal.ReadByte(buffer, offset + 14);
                        if (group == 0 && logicalIndex < 64)
                            map[logicalIndex] = id;
                    }
                    offset += size;
                }
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
        catch { }

        return map;
    }

    public static string FormatMask(long mask)
    {
        if (mask <= 0) return "Todos";
        var cores = new List<int>();
        for (var i = 0; i < 64; i++)
            if ((mask & (1L << i)) != 0) cores.Add(i);
        return cores.Count == 0 ? "Todos" : $"CPU {string.Join(",", cores)}";
    }

    private static int CountBits(long value)
    {
        var count = 0;
        for (var i = 0; i < 64; i++)
            if ((value & (1L << i)) != 0) count++;
        return count;
    }
}
