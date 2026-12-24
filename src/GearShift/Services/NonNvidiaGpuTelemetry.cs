using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using GearShift.Models;

namespace GearShift.Services;

// Telemetría de solo lectura para GPUs AMD / Intel cuando no hay NVIDIA NVAPI.
// Usa DXGI para nombre y VRAM real (>4 GB), WMI para driver y contadores de Windows para carga/VRAM en uso.
internal static class NonNvidiaGpuTelemetry
{
    private const uint VendorMicrosoft = 0x1414;
    private static readonly Guid IidDxgiFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    private static string _cachedName = "";
    private static string _cachedDriver = "";
    private static int _cachedVramTotalMb;
    private static bool _adapterProbed;

    private static readonly object CounterLock = new();
    private static PerformanceCounter[]? _engineCounters;
    private static PerformanceCounter[]? _vramCounters;
    private static DateTime _lastCounterRefresh = DateTime.MinValue;

    public static GpuSnapshot Read()
    {
        EnsureAdapterMetadata();
        if (string.IsNullOrWhiteSpace(_cachedName))
            return new GpuSnapshot { IsAvailable = false, SupportsControl = false };

        var (loadPct, vramUsedMb) = ReadLiveCounters();
        var fanText = LocalizationService.CurrentLanguage == "en" ? "Read-only" : "Solo lectura";

        return new GpuSnapshot
        {
            IsAvailable = true,
            SupportsControl = false,
            Name = _cachedName,
            DriverVersion = _cachedDriver,
            GpuLoadPercent = loadPct,
            VramUsedMb = vramUsedMb,
            VramTotalMb = _cachedVramTotalMb,
            FanMode = fanText,
            FanIsManual = false,
            LastError = ""
        };
    }

    private static void EnsureAdapterMetadata()
    {
        if (_adapterProbed) return;
        _adapterProbed = true;

        try
        {
            if (TryReadDxgiAdapter(out var dxgiName, out var vramMb))
            {
                _cachedName = dxgiName;
                _cachedVramTotalMb = vramMb;
            }
        }
        catch { }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, DriverVersion, AdapterRAM FROM Win32_VideoController");
            foreach (ManagementObject obj in searcher.Get())
            {
                var name = (obj["Name"]?.ToString() ?? "").Trim();
                if (string.IsNullOrEmpty(name) ||
                    name.Contains("Microsoft Basic", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrEmpty(_cachedName))
                    _cachedName = name;

                if (string.IsNullOrEmpty(_cachedDriver))
                    _cachedDriver = (obj["DriverVersion"]?.ToString() ?? "").Trim();

                if (_cachedVramTotalMb <= 0 && obj["AdapterRAM"] is uint ramBytes && ramBytes > 0)
                    _cachedVramTotalMb = (int)(ramBytes / (1024 * 1024));

                if (!string.IsNullOrEmpty(_cachedName) && !string.IsNullOrEmpty(_cachedDriver))
                    break;
            }
        }
        catch { }
    }

    private static (int LoadPercent, int VramUsedMb) ReadLiveCounters()
    {
        lock (CounterLock)
        {
            try
            {
                if (_engineCounters is null || (DateTime.UtcNow - _lastCounterRefresh).TotalSeconds > 30)
                {
                    DisposeCounters();
                    _lastCounterRefresh = DateTime.UtcNow;

                    if (PerformanceCounterCategory.Exists("GPU Engine"))
                    {
                        var cat = new PerformanceCounterCategory("GPU Engine");
                        var names = cat.GetInstanceNames()
                            .Where(n => n.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase) ||
                                        n.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase))
                            .Take(24)
                            .ToArray();
                        _engineCounters = names
                            .Select(n => new PerformanceCounter("GPU Engine", "Utilization Percentage", n, true))
                            .ToArray();
                        foreach (var c in _engineCounters)
                        {
                            try { _ = c.NextValue(); } catch { }
                        }
                    }

                    if (PerformanceCounterCategory.Exists("GPU Adapter Memory"))
                    {
                        var cat = new PerformanceCounterCategory("GPU Adapter Memory");
                        var names = cat.GetInstanceNames().Take(8).ToArray();
                        _vramCounters = names
                            .Select(n => new PerformanceCounter("GPU Adapter Memory", "Dedicated Usage", n, true))
                            .ToArray();
                    }
                }

                double load = 0;
                if (_engineCounters is not null)
                {
                    foreach (var c in _engineCounters)
                    {
                        try { load += c.NextValue(); } catch { }
                    }
                }

                long vramBytes = 0;
                if (_vramCounters is not null)
                {
                    foreach (var c in _vramCounters)
                    {
                        try
                        {
                            var val = (long)c.NextValue();
                            if (val > vramBytes) vramBytes = val;
                        }
                        catch { }
                    }
                }

                return (Math.Clamp((int)Math.Round(load), 0, 100), (int)(vramBytes / (1024 * 1024)));
            }
            catch
            {
                return (0, 0);
            }
        }
    }

    private static void DisposeCounters()
    {
        if (_engineCounters is not null)
        {
            foreach (var c in _engineCounters) c.Dispose();
            _engineCounters = null;
        }
        if (_vramCounters is not null)
        {
            foreach (var c in _vramCounters) c.Dispose();
            _vramCounters = null;
        }
    }

    private static bool TryReadDxgiAdapter(out string name, out int vramTotalMb)
    {
        name = "";
        vramTotalMb = 0;

        var guid = IidDxgiFactory1;
        if (CreateDXGIFactory1(ref guid, out var factoryPtr) != 0 || factoryPtr == IntPtr.Zero)
            return false;

        try
        {
            var factory = (IDXGIFactory1)Marshal.GetObjectForIUnknown(factoryPtr);
            try
            {
                for (uint i = 0; factory.EnumAdapters1(i, out var adapter) == 0; i++)
                {
                    try
                    {
                        if (adapter.GetDesc1(out var desc) == 0 && desc.VendorId != VendorMicrosoft)
                        {
                            var mb = (int)(desc.DedicatedVideoMemory.ToUInt64() / (1024UL * 1024UL));
                            if (mb >= vramTotalMb)
                            {
                                name = (desc.Description ?? "").TrimEnd('\0', ' ');
                                vramTotalMb = mb;
                            }
                        }
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(adapter);
                    }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
        }
        finally
        {
            Marshal.Release(factoryPtr);
        }

        return !string.IsNullOrEmpty(name);
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        [PreserveSig] int SetPrivateData(ref Guid Name, uint DataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface(ref Guid Name, IntPtr pUnknown);
        [PreserveSig] int GetPrivateData(ref Guid Name, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int GetParent(ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int EnumAdapters(uint Adapter, out IntPtr ppAdapter);
        [PreserveSig] int MakeWindowAssociation(IntPtr WindowHandle, uint Flags);
        [PreserveSig] int GetWindowAssociation(out IntPtr pWindowHandle);
        [PreserveSig] int CreateSwapChain(IntPtr pDevice, IntPtr pDesc, out IntPtr ppSwapChain);
        [PreserveSig] int CreateSoftwareAdapter(IntPtr Module, out IntPtr ppAdapter);
        [PreserveSig] int EnumAdapters1(uint Adapter, out IDXGIAdapter1 ppAdapter);
        [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool IsCurrent();
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        [PreserveSig] int SetPrivateData(ref Guid Name, uint DataSize, IntPtr pData);
        [PreserveSig] int SetPrivateDataInterface(ref Guid Name, IntPtr pUnknown);
        [PreserveSig] int GetPrivateData(ref Guid Name, ref uint pDataSize, IntPtr pData);
        [PreserveSig] int GetParent(ref Guid riid, out IntPtr ppParent);
        [PreserveSig] int EnumOutputs(uint Output, out IntPtr ppOutput);
        [PreserveSig] int GetDesc(IntPtr pDesc);
        [PreserveSig] int CheckInterfaceSupport(ref Guid InterfaceName, out long pUMDVersion);
        [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 pDesc);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }
}
