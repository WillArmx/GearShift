using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using GearShift.Models;

using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

// Binding dinámico a nvapi64.dll vía nvapi_QueryInterface (sin NuGet ni DLLs extra).
// Los IDs y structs siguen NvAPIWrapper; no quitar campos Reserved porque el driver los lee al escribir.
internal static class NvApi
{
    internal const int Ok = 0;
    internal const int NotSupported = -3; // NVAPI_NO_IMPLEMENTATION / función no exportada
    internal const int FeatureNotSupported = -104; // NVAPI_NOT_SUPPORTED: función presente, no disponible aquí

    /// <summary>
    /// True cuando el controlador no implementa la función o esta no está disponible para
    /// esta GPU/driver (NVAPI_NO_IMPLEMENTATION / NVAPI_NOT_SUPPORTED, referencia oficial:
    /// https://docs.nvidia.com/nvapi/group__nvapistatus.html). En generaciones antiguas
    /// (Maxwell GTX 900, Pascal GTX 1000) es normal para las interfaces introducidas en
    /// generaciones posteriores y no debe tratarse como un fallo de la operación.
    /// </summary>
    public static bool IsUnsupported(int status) => status == NotSupported || status == FeatureNotSupported;

    // Índice de enfriador que solicita información/control de todos los enfriadores
    // (NVAPI_COOLER_TARGET_ALL = 7). Referencia: https://docs.nvidia.com/nvapi/group__gpucooler.html
    internal const uint CoolerTargetAll = 7;

    // Enlaces NVAPI dinámicos. Referencia pública de las funciones oficiales:
    // https://docs.nvidia.com/nvapi/ (grupos gpupstate, gpuclock, gputhermal y gpucooler).
    // Las funciones privadas (curva V/F, rieles de voltaje, ClientFanCoolers, SetCoolerLevels)
    // no figuran en la referencia pública; sus IDs y estructuras se cotejaron con las
    // cabeceras NVAPI y con implementaciones open source verificadas (nvapioc, NvAPIWrapper).
    private const uint IdInitialize = 0x0150E828;
    private const uint IdEnumPhysicalGpus = 0xE5AC921F;
    private const uint IdGetFullName = 0xCEEE8E9F;
    private const uint IdGetAllClockFrequencies = 0xDCB616C3;
    private const uint IdGetThermalSettings = 0xE3640A56;
    private const uint IdGetCoolerSettings = 0x0DA141340;
    private const uint IdSetCoolerLevels = 0x891FA0AE;
    private const uint IdRestoreCoolerSettings = 0x8F6ED0FB;
    private const uint IdGetTachReading = 0x5F608315;
    private const uint IdGetCurrentFanSpeedLevel = 0xBD71F0C9;
    private const uint IdGetCurrentVoltage = 0x465F9BCF;
    private const uint IdGetDynamicPstatesInfoEx = 0x60DED2ED;
    private const uint IdGetPstates20 = 0x6FF81213;
    private const uint IdSetPstates20 = 0x0F4DAE6B;
    // API privada de rieles de voltaje (confirmada en NVIDIA RTX 2080 / driver 621.24).
    private const uint IdGetVoltageRailInfo = 0x2C73AFDC;
    private const uint IdGetVoltageRailControl = 0xA3070DB0;
    private const uint IdSetVoltageRailControl = 0x87C55C8A;
    private const uint IdGetVfpCurve = 0x21537AD4;
    // Familia de puntos V/F del controlador de relojes: información, control y escritura.
    private const uint IdGetVfInfo = 0x507B4B59;
    private const uint IdGetVfControl = 0x23F1B133;
    private const uint IdSetVfPointControl = 0x0733E009;
    private const uint IdClientFanCoolersGetInfo = 0xFB85B01E;
    private const uint IdClientFanCoolersGetStatus = 0x35AED5E8;
    private const uint IdClientFanCoolersGetControl = 0x814B209F;
    private const uint IdClientFanCoolersSetControl = 0xA58971A5;

    private static readonly object Sync = new();
    [ThreadStatic] private static byte[]? _zeroBuffer;
    // La clave incluye el tipo de delegado: un mismo ID se puede invocar con firmas distintas.
    private static readonly Dictionary<(uint Id, Type Type), Delegate> FnCache = new();
    private static IntPtr _library;
    private static QueryInterfaceFn? _query;
    private static bool _loadAttempted;
    private static string _loadError = "";

    public static bool IsAvailable
    {
        get { EnsureLoaded(); return _library != IntPtr.Zero; }
    }

    public static string LoadError => L.Tr(_loadError);

    /// <summary>
    /// Resuelve de una vez todos los punteros que se usarán. Evita que la primera llamada a
    /// una API privada (curva V/F, rieles de voltaje) bloquee un hilo en mitad de una edición.
    /// </summary>
    public static void Warmup()
    {
        if (!IsAvailable) return;
        Fn<InitializeFn>(IdInitialize);
        Fn<EnumPhysicalGpusFn>(IdEnumPhysicalGpus);
        Fn<GetFullNameFn>(IdGetFullName);
        Fn<GetThermalSettingsFn>(IdGetThermalSettings);
        Fn<GetAllClockFrequenciesFn>(IdGetAllClockFrequencies);
        Fn<GetCurrentVoltageFn>(IdGetCurrentVoltage);
        Fn<GetCoolerSettingsFn>(IdGetCoolerSettings);
        Fn<GetTachReadingFn>(IdGetTachReading);
        Fn<GetCurrentFanSpeedLevelFn>(IdGetCurrentFanSpeedLevel);
        Fn<GetPstates20Fn>(IdGetPstates20);
        Fn<SetPstates20Fn>(IdSetPstates20);
        Fn<SetCoolerLevelsFn>(IdSetCoolerLevels);
        Fn<RestoreCoolerSettingsFn>(IdRestoreCoolerSettings);
        Fn<ClientFanCoolersGetStatusFn>(IdClientFanCoolersGetStatus);
        Fn<ClientFanCoolersGetControlFn>(IdClientFanCoolersGetControl);
        Fn<ClientFanCoolersSetControlFn>(IdClientFanCoolersSetControl);
        Fn<RawStructFn>(IdGetVoltageRailInfo);
        Fn<RawStructFn>(IdGetVoltageRailControl);
        Fn<RawStructFn>(IdSetVoltageRailControl);
        Fn<RawStructFn>(IdGetVfpCurve);
        Fn<RawStructFn>(IdGetVfInfo);
        Fn<RawStructFn>(IdGetVfControl);
        Fn<RawStructFn>(IdSetVfPointControl);
    }

    private static void EnsureLoaded()
    {
        lock (Sync)
        {
            if (_loadAttempted) return;
            _loadAttempted = true;

            var libraryName = IntPtr.Size == 8 ? "nvapi64.dll" : "nvapi.dll";
            if (!NativeLibrary.TryLoad(libraryName, out _library))
            {
                _loadError = L.Tr("No se encontró {0}.", libraryName);
                return;
            }

            var queryPointer = NativeLibrary.GetExport(_library, "nvapi_QueryInterface");
            if (queryPointer == IntPtr.Zero)
            {
                _loadError = L.Tr("nvapi_QueryInterface no está disponible.");
                return;
            }

            _query = Marshal.GetDelegateForFunctionPointer<QueryInterfaceFn>(queryPointer);
        }
    }

    private static T? Fn<T>(uint id) where T : Delegate
    {
        EnsureLoaded();
        if (_query is null) return null;

        lock (Sync)
        {
            var key = (id, typeof(T));
            if (FnCache.TryGetValue(key, out var cached)) return (T)cached;

            var pointer = _query(id);
            if (pointer == IntPtr.Zero) return null;

            var function = Marshal.GetDelegateForFunctionPointer<T>(pointer);
            FnCache[key] = function;
            return function;
        }
    }

    // ---------- Funciones generales ----------

    public static int Initialize()
    {
        var fn = Fn<InitializeFn>(IdInitialize);
        return fn is null ? NotSupported : fn();
    }

    public static int EnumPhysicalGpus(IntPtr[] handles, out uint count)
    {
        var fn = Fn<EnumPhysicalGpusFn>(IdEnumPhysicalGpus);
        if (fn is null) { count = 0; return NotSupported; }
        return fn(handles, out count);
    }

    public static int GetFullName(IntPtr gpu, out string name)
    {
        var text = NvShortString.Create();
        var fn = Fn<GetFullNameFn>(IdGetFullName);
        var status = fn is null ? NotSupported : fn(gpu, ref text);
        name = text.Value;
        return status;
    }

    // ---------- Telemetría ----------

    public static int GetThermalSettings(IntPtr gpu, out ThermalSettings settings, uint target = 15)
    {
        settings = ThermalSettings.Create();
        var fn = Fn<GetThermalSettingsFn>(IdGetThermalSettings);
        // 15 = NVAPI_THERMAL_TARGET_ALL. Algunos controladores ignoran el filtro GPU (1)
        // y solo rellenan la estructura cuando se piden todos los sensores.
        return fn is null ? NotSupported : fn(gpu, target, ref settings);
    }

    public static int GetAllClockFrequencies(IntPtr gpu, out ClockFrequencies clocks)
    {
        clocks = ClockFrequencies.Create();
        var fn = Fn<GetAllClockFrequenciesFn>(IdGetAllClockFrequencies);
        return fn is null ? NotSupported : fn(gpu, ref clocks);
    }

    public static int GetCurrentVoltage(IntPtr gpu, out uint microVolts)
    {
        var statusStruct = VoltageStatus.Create();
        var fn = Fn<GetCurrentVoltageFn>(IdGetCurrentVoltage);
        var status = fn is null ? NotSupported : fn(gpu, ref statusStruct);
        microVolts = status == Ok ? statusStruct.ValueMicroVolts : 0;
        return status;
    }

    /// <summary>
    /// Carga del motor gráfico en el último segundo (NvAPI_GPU_GetDynamicPstatesInfoEx).
    /// NV_GPU_DYNAMIC_PSTATES_INFO_EX: versión, flags y 8 pares {presente, porcentaje}; el 0 es la GPU.
    /// </summary>
    public static int GetGpuUtilization(IntPtr gpu, out int percent)
    {
        percent = 0;
        var info = new byte[8 + 8 * 8];
        WriteVersion(info, 1);
        var status = CallRaw(gpu, IdGetDynamicPstatesInfoEx, info);
        if (status != Ok) return status;
        if ((ReadU32(info, 8) & 1) == 0) return NotSupported;
        percent = (int)Math.Min(100u, ReadU32(info, 12));
        return Ok;
    }

    public static int GetCoolerSettings(IntPtr gpu, uint target, out CoolerSettings settings)
    {
        settings = CoolerSettings.Create();
        var fn = Fn<GetCoolerSettingsFn>(IdGetCoolerSettings);
        return fn is null ? NotSupported : fn(gpu, target, ref settings);
    }

    public static int GetTachReading(IntPtr gpu, out uint rpm)
    {
        rpm = 0;
        var fn = Fn<GetTachReadingFn>(IdGetTachReading);
        return fn is null ? NotSupported : fn(gpu, out rpm);
    }

    public static int GetCurrentFanSpeedLevel(IntPtr gpu, out uint level)
    {
        level = 0;
        var fn = Fn<GetCurrentFanSpeedLevelFn>(IdGetCurrentFanSpeedLevel);
        return fn is null ? NotSupported : fn(gpu, out level);
    }

    public static int GetPstates20(IntPtr gpu, out PstatesInfo info)
    {
        info = PstatesInfo.Create();
        var fn = Fn<GetPstates20Fn>(IdGetPstates20);
        return fn is null ? NotSupported : fn(gpu, ref info);
    }

    // ---------- Escrituras ----------

    public static int SetPstates20(IntPtr gpu, ref PstatesInfo info)
    {
        var fn = Fn<SetPstates20Fn>(IdSetPstates20);
        return fn is null ? NotSupported : fn(gpu, ref info);
    }

    // ---------- Rieles de voltaje (API privada) ----------

    private const int VoltageRailInfoSize = 0x184C;
    private const int VoltageRailControlSize = 0x0AC8;
    private const int VoltageRailSlot0Offset = 0x48;
    private const int VoltageRailStride = 0x54;

    /// <summary>Llama a una función NVAPI con un buffer sin tipar, con el margen que exigen las API privadas.</summary>
    private static int CallRaw(IntPtr gpu, uint id, byte[] buffer)
    {
        var fn = Fn<RawStructFn>(id);
        if (fn is null) return NotSupported;

        // Las API privadas escriben hasta 8 KB más allá del tamaño declarado en algunos controladores.
        var total = buffer.Length + 8192;
        var ptr = Marshal.AllocHGlobal(total);
        try
        {
            // Copiar un bloque de ceros es mucho más rápido que escribir byte a byte
            // (la curva V/F hace varias llamadas con buffers de ~17 KB).
            var zeros = ZeroBuffer(total);
            Marshal.Copy(zeros, 0, ptr, total);
            Marshal.Copy(buffer, 0, ptr, buffer.Length);
            var status = fn(gpu, ptr);
            Marshal.Copy(ptr, buffer, 0, buffer.Length);
            return status;
        }
        finally { Marshal.FreeHGlobal(ptr); }

    static byte[] ZeroBuffer(int length)
    {
        var buffer = _zeroBuffer;
        if (buffer is null || buffer.Length < length)
        {
            buffer = new byte[length];
            _zeroBuffer = buffer;
        }
        return buffer;
    }
    }

    public static int GetVoltageRailMask(IntPtr gpu, out uint mask)
    {
        mask = 0;
        var buffer = new byte[VoltageRailInfoSize];
        WriteVersion(buffer, 2);
        var status = CallRaw(gpu, IdGetVoltageRailInfo, buffer);
        if (status == Ok) mask = ReadU32(buffer, 4);
        return status;
    }

    public static int GetVoltageRailControl(IntPtr gpu, uint mask, out byte[] control)
    {
        control = new byte[VoltageRailControlSize];
        WriteVersion(control, 2);
        WriteU32(control, 4, mask);
        var status = CallRaw(gpu, IdGetVoltageRailControl, control);
        if (status != Ok) control = Array.Empty<byte>();
        return status;
    }

    private static int SetVoltageRailControl(IntPtr gpu, uint mask, byte[] control)
    {
        if (control.Length != VoltageRailControlSize) return -5;
        var buffer = (byte[])control.Clone();
        WriteVersion(buffer, 2);
        WriteU32(buffer, 4, mask);
        return CallRaw(gpu, IdSetVoltageRailControl, buffer);
    }

    public static int GetVoltageRailOffsetMicroVolts(IntPtr gpu, uint mask, int slot, out int offsetUv)
    {
        offsetUv = 0;
        var status = GetVoltageRailControl(gpu, mask, out var control);
        if (status != Ok || control.Length == 0) return status;
        var at = VoltageRailSlot0Offset + slot * VoltageRailStride + 4;
        if (at + 4 > control.Length) return -5;
        offsetUv = BitConverter.ToInt32(control, at);
        return Ok;
    }

    public static int SetVoltageRailOffsetMicroVolts(
        IntPtr gpu, uint mask, int slot, int offsetUv, out int readbackUv)
    {
        readbackUv = 0;
        var status = GetVoltageRailControl(gpu, mask, out var control);
        if (status != Ok || control.Length == 0) return status;

        var primary = VoltageRailSlot0Offset + slot * VoltageRailStride + 4;
        var alternate = primary + 4;
        if (alternate + 4 > control.Length) return -5;
        WriteI32(control, primary, offsetUv);
        WriteI32(control, alternate, offsetUv);
        status = SetVoltageRailControl(gpu, mask, control);
        if (status != Ok) return status;

        status = GetVoltageRailControl(gpu, mask, out var updated);
        if (status != Ok) return status;
        readbackUv = BitConverter.ToInt32(updated, primary);
        return Ok;
    }

    // Estructura de la curva V/F (API privada 0x21537AD4). El controlador expone hasta
    // 127 puntos reales; cada entrada ocupa 28 bytes con la frecuencia en kHz y el
    // voltaje en µV en las dos primeras posiciones.
    private const int VfpCurveBufferBytes = 0x1C28;
    private const int VfpCurveEntriesOffset = 0x48;
    private const int VfpCurveEntryBytes = 0x1C;
    private const int VfpCurveNumClocksOffset = 0x14;
    private const int VfpCurvePointCount = 127;

    // Familia moderna de puntos V/F del controlador de relojes:
    //   0x507B4B59 → información de los puntos válidos (máscara y tipo de cada punto)
    //   0x21537AD4 → estado de cada punto (frecuencia y voltaje actuales y de fábrica)
    //   0x23F1B133 → control actual de cada punto (delta de frecuencia en kHz)
    //   0x0733E009 → escribe el control de cada punto
    // Todas comparten una máscara de 8 palabras (255 puntos) a partir del byte 4.
    private const int VfPointCapacity = 255;
    private const int VfMaskOffset = 4;
    private const int VfMaskWords = 8;

    private const int VfInfoBytes = 4 + 32 + 32 + VfPointCapacity * 24;
    private const int VfInfoEntriesOffset = 68;
    private const int VfInfoEntryBytes = 24;

    private const int VfStatusBytes = 4 + 32 + 1 + 64 + VfPointCapacity * 348;
    private const int VfStatusEntriesOffset = 101;
    private const int VfStatusEntryBytes = 348;

    private const int VfControlBytes = 4 + 32 + 32 + VfPointCapacity * 36;
    private const int VfControlEntriesOffset = 68;
    private const int VfControlEntryBytes = 36;
    private const int VfControlOffsetField = 20;

    private static void WriteFullMask(byte[] buffer)
    {
        for (var i = 0; i < 4; i++) WriteU32(buffer, 4 + i * 4, 0xFFFFFFFF);
    }

    /// <summary>Escribe una máscara de puntos (8 palabras) en una estructura V/F.</summary>
    private static void WriteVfMask(byte[] buffer, IReadOnlyList<int> indices)
    {
        var words = new uint[VfMaskWords];
        foreach (var index in indices)
        {
            if (index < 0 || index >= VfPointCapacity) continue;
            words[index / 32] |= 1u << (index % 32);
        }
        for (var i = 0; i < VfMaskWords; i++) WriteU32(buffer, VfMaskOffset + i * 4, words[i]);
    }

    /// <summary>Devuelve los índices de los puntos marcados en una máscara V/F.</summary>
    private static List<int> ReadVfMask(byte[] buffer)
    {
        var indices = new List<int>();
        for (var word = 0; word < VfMaskWords; word++)
        {
            var value = BitConverter.ToUInt32(buffer, VfMaskOffset + word * 4);
            for (var bit = 0; bit < 32; bit++)
                if ((value & (1u << bit)) != 0) indices.Add(word * 32 + bit);
        }
        return indices;
    }

    /// <summary>Lee la curva V/F real de la GPU con la frecuencia y el voltaje de cada escalón.</summary>
    public static int GetVfpCurve(IntPtr gpu, out List<GpuVfPoint> points)
    {
        points = new List<GpuVfPoint>();

        var curve = new byte[VfpCurveBufferBytes];
        WriteVersion(curve, 1);
        WriteFullMask(curve);
        // El controlador espera el número de relojes que se quieren devolver.
        WriteI32(curve, VfpCurveNumClocksOffset, 15);
        var status = CallRaw(gpu, IdGetVfpCurve, curve);
        if (status != Ok) return status;

        for (var i = 0; i < VfpCurvePointCount; i++)
        {
            var at = VfpCurveEntriesOffset + i * VfpCurveEntryBytes;
            var frequencyKhz = BitConverter.ToInt32(curve, at);
            var voltageUv = BitConverter.ToInt32(curve, at + 4);
            if (frequencyKhz <= 0 || voltageUv <= 0) continue;

            points.Add(new GpuVfPoint(i, voltageUv / 1000, frequencyKhz / 1000));
        }

        return Ok;
    }

    /// <summary>
    /// Información de los puntos V/F válidos: máscara de puntos y tipo de cada escalón.
    /// </summary>
    public static int GetVfInfo(IntPtr gpu, out List<int> validIndices, out Dictionary<int, int> pointTypes)
    {
        validIndices = new List<int>();
        pointTypes = new Dictionary<int, int>();

        var info = new byte[VfInfoBytes];
        WriteVersion(info, 1);
        var status = CallRaw(gpu, IdGetVfInfo, info);
        if (status != Ok) return status;

        validIndices = ReadVfMask(info);
        foreach (var index in validIndices)
        {
            var at = VfInfoEntriesOffset + index * VfInfoEntryBytes;
            pointTypes[index] = BitConverter.ToInt32(info, at);
        }
        return Ok;
    }

    /// <summary>
    /// Estado de cada punto V/F: frecuencia y voltaje actuales y, si el controlador los
    /// publica, los valores de fábrica (línea base) de cada escalón.
    /// </summary>
    public static int GetVfStatus(IntPtr gpu, IReadOnlyList<int> indices, out List<GpuVfPoint> points)
    {
        points = new List<GpuVfPoint>();

        var status = new byte[VfStatusBytes];
        WriteVersion(status, 3);
        WriteVfMask(status, indices);
        var result = CallRaw(gpu, IdGetVfpCurve, status);
        if (result != Ok) return result;

        foreach (var index in indices)
        {
            var at = VfStatusEntriesOffset + index * VfStatusEntryBytes;
            var frequencyKhz = BitConverter.ToInt32(status, at + 4);
            var voltageUv = BitConverter.ToInt32(status, at + 8);
            if (frequencyKhz <= 0 || voltageUv <= 0) continue;

            // La tupla de fábrica solo existe en Some GPUs; si está vacía se usa la actual.
            var baseFrequencyKhz = BitConverter.ToInt32(status, at + 12);
            var baseVoltageUv = BitConverter.ToInt32(status, at + 16);
            if (baseFrequencyKhz <= 0) baseFrequencyKhz = frequencyKhz;
            if (baseVoltageUv <= 0) baseVoltageUv = voltageUv;

            var point = new GpuVfPoint(index, voltageUv / 1000, baseFrequencyKhz / 1000)
            {
                TargetFrequencyMhz = frequencyKhz / 1000,
                BaseFrequencyKhz = baseFrequencyKhz,
                BaseVoltageUv = baseVoltageUv
            };
            points.Add(point);
        }
        return Ok;
    }

    /// <summary>Lee el delta de frecuencia (kHz) aplicado a cada punto V/F.</summary>
    public static int GetVfControl(IntPtr gpu, IReadOnlyList<int> indices, out int[] offsetsKhz)
    {
        offsetsKhz = new int[VfPointCapacity];

        var control = new byte[VfControlBytes];
        WriteVersion(control, 1);
        WriteVfMask(control, indices);
        var status = CallRaw(gpu, IdGetVfControl, control);
        if (status != Ok) return status;

        foreach (var index in indices)
        {
            var at = VfControlEntriesOffset + index * VfControlEntryBytes;
            offsetsKhz[index] = BitConverter.ToInt32(control, at + VfControlOffsetField);
        }
        return Ok;
    }

    /// <summary>
    /// Escribe el delta de frecuencia (kHz) de cada punto V/F. El controlador aplica el
    /// valor respecto a la curva de fábrica; el voltaje de cada escalón no se modifica.
    /// </summary>
    public static int SetVfControl(IntPtr gpu, IReadOnlyList<int> indices, IReadOnlyDictionary<int, int> offsetsKhz)
    {
        var control = new byte[VfControlBytes];
        WriteVersion(control, 1);
        WriteVfMask(control, indices);
        foreach (var (index, delta) in offsetsKhz)
        {
            if (index < 0 || index >= VfPointCapacity) continue;
            var at = VfControlEntriesOffset + index * VfControlEntryBytes;
            WriteI32(control, at + VfControlOffsetField, delta);
        }
        return CallRaw(gpu, IdSetVfPointControl, control);
    }

    /// <summary>
    /// Lee el búfer de control V/F tal cual lo publica el controlador. Permite reescribir
    /// solo los campos de desplazamiento y devolver el resto intactos (lectura-modificación-
    /// escritura), que es lo que espera el controlador.
    /// </summary>
    public static int GetVfControlBuffer(IntPtr gpu, IReadOnlyList<int> indices, out byte[] buffer)
    {
        buffer = new byte[VfControlBytes];
        WriteVersion(buffer, 1);
        WriteVfMask(buffer, indices);
        return CallRaw(gpu, IdGetVfControl, buffer);
    }

    /// <summary>Escribe un búfer de control V/F previamente leído y modificado.</summary>
    public static int SetVfControlBuffer(IntPtr gpu, byte[] buffer)
        => CallRaw(gpu, IdSetVfPointControl, buffer);

    /// <summary>
    /// Escribe los deltas conservando el resto del búfer de control que publica el
    /// controlador (lectura-modificación-escritura). Es la forma que espera el driver:
    /// un búfer nuevo, con los campos de tipo vacíos, no siempre se aplica.
    /// </summary>
    public static int SetVfControlPreserving(
        IntPtr gpu,
        IReadOnlyList<int> indices,
        IReadOnlyDictionary<int, int> offsetsKhz)
    {
        var readStatus = GetVfControlBuffer(gpu, indices, out var buffer);
        if (readStatus != Ok) return SetVfControl(gpu, indices, offsetsKhz);

        foreach (var (index, delta) in offsetsKhz)
        {
            if (index < 0 || index >= VfPointCapacity) continue;
            var at = VfControlEntriesOffset + index * VfControlEntryBytes;
            WriteI32(buffer, at + VfControlOffsetField, delta);
        }
        return SetVfControlBuffer(gpu, buffer);
    }

    private static void WriteVersion(byte[] buffer, int version)
        => WriteU32(buffer, 0, (uint)(buffer.Length | (version << 16)));

    private static void WriteU32(byte[] buffer, int offset, uint value)
        => BitConverter.GetBytes(value).CopyTo(buffer, offset);

    private static void WriteI32(byte[] buffer, int offset, int value)
        => BitConverter.GetBytes(value).CopyTo(buffer, offset);

    private static uint ReadU32(byte[] buffer, int offset)
        => BitConverter.ToUInt32(buffer, offset);

    public static int SetCoolerLevels(IntPtr gpu, uint index, ref CoolerLevels levels, uint count)
    {
        var fn = Fn<SetCoolerLevelsFn>(IdSetCoolerLevels);
        return fn is null ? NotSupported : fn(gpu, index, ref levels, count);
    }

    public static int RestoreCoolerSettings(IntPtr gpu, uint[] indexes, uint count)
    {
        var fn = Fn<RestoreCoolerSettingsFn>(IdRestoreCoolerSettings);
        return fn is null ? NotSupported : fn(gpu, indexes, count);
    }

    // ---------- API de ventiladores de clientes (RTX) ----------

    public static int ClientFanCoolersGetInfo(IntPtr gpu, out FanCoolersInfo info)
    {
        info = FanCoolersInfo.Create();
        var fn = Fn<ClientFanCoolersGetInfoFn>(IdClientFanCoolersGetInfo);
        return fn is null ? NotSupported : fn(gpu, ref info);
    }

    public static int ClientFanCoolersGetStatus(IntPtr gpu, out FanCoolersStatus status)
    {
        status = FanCoolersStatus.Create();
        var fn = Fn<ClientFanCoolersGetStatusFn>(IdClientFanCoolersGetStatus);
        return fn is null ? NotSupported : fn(gpu, ref status);
    }

    public static int ClientFanCoolersGetControl(IntPtr gpu, out FanCoolersControl control)
    {
        control = FanCoolersControl.Create();
        var fn = Fn<ClientFanCoolersGetControlFn>(IdClientFanCoolersGetControl);
        return fn is null ? NotSupported : fn(gpu, ref control);
    }

    public static int ClientFanCoolersSetControl(IntPtr gpu, ref FanCoolersControl control)
    {
        var fn = Fn<ClientFanCoolersSetControlFn>(IdClientFanCoolersSetControl);
        return fn is null ? NotSupported : fn(gpu, ref control);
    }

    public static string StatusText(int status) => L.Tr(status switch
    {
        Ok => "correcto",
        -1 => "error genérico",
        -2 => "biblioteca NVAPI no disponible",
        -3 => "función no soportada por el controlador",
        -4 => "NVAPI no inicializada",
        -5 => "argumento inválido",
        -6 => "no se encontró una GPU NVIDIA",
        -7 => "no hay más elementos",
        -8 => "handle inválido",
        -9 => "no hay memoria",
        -10 => "operación no soportada",
        -11 => "versión de estructura incompatible",
        -12 => "el dispositivo no es una GPU física",
        -13 => "no se puede abrir el archivo",
        -14 => "ya existe una interfaz",
        -15 => "no se encontró el archivo",
        -100 => "se esperaba un handle de GPU lógica",
        -101 => "se esperaba un handle de GPU física",
        -102 => "se esperaba un handle de pantalla",
        -103 => "combinación de parámetros inválida",
        -104 => "función no soportada por esta GPU/controlador",
        -108 => "dispositivo ocupado",
        -137 => "se requieren privilegios de administrador",
        _ => L.Tr("código {0}", status)
    });

    // =====================================================================
    // Delegados (cdecl, igual que la ABI de NVAPI)
    // =====================================================================

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr QueryInterfaceFn(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitializeFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnumPhysicalGpusFn(
        [In, Out, MarshalAs(UnmanagedType.LPArray, SizeConst = 64)] IntPtr[] handles,
        out uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetFullNameFn(IntPtr gpu, ref NvShortString name);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetThermalSettingsFn(IntPtr gpu, uint target, ref ThermalSettings settings);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetAllClockFrequenciesFn(IntPtr gpu, ref ClockFrequencies clocks);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetCurrentVoltageFn(IntPtr gpu, ref VoltageStatus status);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetCoolerSettingsFn(IntPtr gpu, uint target, ref CoolerSettings settings);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetTachReadingFn(IntPtr gpu, out uint rpm);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetCurrentFanSpeedLevelFn(IntPtr gpu, out uint level);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetPstates20Fn(IntPtr gpu, ref PstatesInfo info);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetPstates20Fn(IntPtr gpu, ref PstatesInfo info);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RawStructFn(IntPtr gpu, IntPtr data);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetCoolerLevelsFn(IntPtr gpu, uint index, ref CoolerLevels levels, uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RestoreCoolerSettingsFn(
        IntPtr gpu,
        [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] uint[] indexes,
        uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ClientFanCoolersGetInfoFn(IntPtr gpu, ref FanCoolersInfo info);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ClientFanCoolersGetStatusFn(IntPtr gpu, ref FanCoolersStatus status);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ClientFanCoolersGetControlFn(IntPtr gpu, ref FanCoolersControl control);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ClientFanCoolersSetControlFn(IntPtr gpu, ref FanCoolersControl control);

    // =====================================================================
    // Estructuras nativas
    // =====================================================================

    /// <summary>NVAPI_SHORT_STRING: 64 bytes ANSI terminados en cero.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct NvShortString
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 64)] public byte[] Bytes;

        public static NvShortString Create() => new() { Bytes = new byte[64] };

        public string Value
        {
            get
            {
                if (Bytes is null) return "";
                var length = Array.IndexOf(Bytes, (byte)0);
                if (length < 0) length = Bytes.Length;
                return Encoding.ASCII.GetString(Bytes, 0, length).Trim();
            }
        }
    }

    private static uint MakeVersion(Type type, int version)
        => (uint)(Marshal.SizeOf(type) | (version << 16));

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct ThermalSettings
    {
        public uint Version;
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public ThermalSensor[] Sensors;

        public static ThermalSettings Create() => new() { Version = MakeVersion(typeof(ThermalSettings), 2), Sensors = new ThermalSensor[3] };
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct ThermalSensor
    {
        public uint Controller;
        public int DefaultMinTemp;
        public int DefaultMaxTemp;
        public int CurrentTemp;
        public uint Target;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct ClockFrequencies
    {
        public uint Version;
        public uint Reserved;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public ClockDomain[] Domains;

        public static ClockFrequencies Create() => new() { Version = MakeVersion(typeof(ClockFrequencies), 1), Domains = new ClockDomain[32] };
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct ClockDomain
    {
        public uint IsPresent;
        public uint FrequencyKhz;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct VoltageStatus
    {
        public uint Version;
        public uint Unknown1;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] Unknown2;
        public uint ValueMicroVolts;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] Unknown3;

        public static VoltageStatus Create() => new()
        {
            Version = MakeVersion(typeof(VoltageStatus), 1),
            Unknown2 = new uint[8],
            Unknown3 = new uint[8]
        };
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct CoolerSettings
    {
        public uint Version;
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public CoolerSetting[] Coolers;

        public static CoolerSettings Create() => new() { Version = MakeVersion(typeof(CoolerSettings), 1), Coolers = new CoolerSetting[3] };
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct CoolerSetting
    {
        public uint CoolerType;
        public uint Controller;
        public uint DefaultMinimumLevel;
        public uint DefaultMaximumLevel;
        public uint CurrentMinimumLevel;
        public uint CurrentMaximumLevel;
        public uint CurrentLevel;
        public uint DefaultPolicy;
        public uint CurrentPolicy;
        public uint Target;
        public uint ControlMode;
        public uint IsActive;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct CoolerLevels
    {
        public uint Version;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 3)] public CoolerLevel[] Levels;

        public static CoolerLevels Create() => new() { Version = MakeVersion(typeof(CoolerLevels), 1), Levels = new CoolerLevel[3] };
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct CoolerLevel
    {
        public uint Level;
        public uint Policy;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct PstatesInfo
    {
        public uint Version;
        public uint Flags;
        public uint PstateCount;
        public uint ClockCount;
        public uint VoltageCount;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public Pstate[] Pstates;

        public static PstatesInfo Create()
        {
            var result = new PstatesInfo
            {
                Version = MakeVersion(typeof(PstatesInfo), 1),
                Pstates = new Pstate[16]
            };
            for (var i = 0; i < result.Pstates.Length; i++)
            {
                var entry = new Pstate
                {
                    Clocks = new ClockEntry[8],
                    Voltages = new VoltageEntry[4]
                };
                for (var c = 0; c < entry.Clocks.Length; c++) entry.Clocks[c].Frequency = new uint[5];
                result.Pstates[i] = entry;
            }
            return result;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct Pstate
    {
        public uint StateId;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public ClockEntry[] Clocks;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)] public VoltageEntry[] Voltages;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct ClockEntry
    {
        public uint DomainId;
        public uint ClockType;
        public uint Flags;
        public ParameterDelta FrequencyDelta;
        // Unión NVAPI: frecuencia única (1 uint) o rango + dominio de voltaje (5 uints).
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 5)] public uint[] Frequency;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct VoltageEntry
    {
        public uint DomainId;
        public uint Flags;
        public uint ValueMicroVolts;
        public ParameterDelta Delta;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct ParameterDelta
    {
        public int Value;
        public int Min;
        public int Max;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct FanCoolersInfo
    {
        public uint Version;
        public uint Unknown1;
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] Reserved;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public FanInfoEntry[] Entries;

        public static FanCoolersInfo Create()
        {
            var result = new FanCoolersInfo
            {
                Version = MakeVersion(typeof(FanCoolersInfo), 1),
                Reserved = new uint[8],
                Entries = new FanInfoEntry[32]
            };
            for (var i = 0; i < result.Entries.Length; i++) result.Entries[i].Reserved = new uint[8];
            return result;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct FanInfoEntry
    {
        public uint CoolerId;
        public uint Unknown3;
        public uint Unknown4;
        public uint MaximumRpm;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct FanCoolersStatus
    {
        public uint Version;
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] Reserved;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public FanStatusEntry[] Entries;

        public static FanCoolersStatus Create()
        {
            var result = new FanCoolersStatus
            {
                Version = MakeVersion(typeof(FanCoolersStatus), 1),
                Reserved = new uint[8],
                Entries = new FanStatusEntry[32]
            };
            for (var i = 0; i < result.Entries.Length; i++) result.Entries[i].Reserved = new uint[8];
            return result;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct FanStatusEntry
    {
        public uint CoolerId;
        public uint CurrentRpm;
        public uint CurrentMinimumLevel;
        public uint CurrentMaximumLevel;
        public uint CurrentLevel;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct FanCoolersControl
    {
        public uint Version;
        public uint Unknown;
        public uint Count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] Reserved;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)] public FanControlEntry[] Entries;

        public static FanCoolersControl Create()
        {
            var result = new FanCoolersControl
            {
                Version = MakeVersion(typeof(FanCoolersControl), 1),
                Reserved = new uint[8],
                Entries = new FanControlEntry[32]
            };
            for (var i = 0; i < result.Entries.Length; i++) result.Entries[i].Reserved = new uint[8];
            return result;
        }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 8)]
    internal struct FanControlEntry
    {
        public uint CoolerId;
        public uint Level;
        public uint ControlMode;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 8)] public uint[] Reserved;
    }
}
