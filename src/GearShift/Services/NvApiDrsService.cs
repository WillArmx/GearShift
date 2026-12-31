using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Services;

public sealed class NvDrsSettingsSnapshot
{
    public bool Available { get; init; }
    private string _statusMessage = "";
    public string StatusMessage
    {
        get => LocalizationService.Tr(_statusMessage);
        init => _statusMessage = value;
    }
    public bool RebarEnabled { get; set; }
    public int LowLatencyMode { get; set; } // 0 = Off, 1 = On, 2 = Ultra
    public int FrameRateLimitFps { get; set; } // 0 = Sin límite
    public int ShaderCachePreset { get; set; } // 0 = Default, 1 = 10 GB, 2 = Ilimitado
    public int PowerMode { get; set; } // 0 = Normal, 1 = Máximo rendimiento
}

// Acceso directo a NvAPI_DRS en nvapi64.dll usando el layout exacto de NVDRS_SETTING_V1
// (12 320 bytes) y respaldo local en JSON antes de modificar el perfil global.
public static class NvApiDrsService
{
    private const uint IdInitialize = 0x0150E828;
    private const uint IdDrsCreateSession = 0x0694D52E;
    private const uint IdDrsDestroySession = 0xDAD9CFF8;
    private const uint IdDrsLoadSettings = 0x375DBD6B;
    private const uint IdDrsSaveSettings = 0xFCBC7E14;
    private const uint IdDrsGetBaseProfile = 0xDA8466A0;
    private const uint IdDrsSetSetting = 0x577DD202;
    private const uint IdDrsGetSetting = 0x73BF8338;
    private const uint IdDrsRestoreAllDefaults = 0x5927B094;
    private const uint IdDrsCreateProfile = 0xCC176068;
    private const uint IdDrsDeleteProfile = 0x17093206;
    private const uint IdDrsGetProfileInfo = 0x61CD6FD6;
    private const uint IdDrsFindProfileByName = 0x7E4A9A0B;
    private const uint IdDrsCreateApplication = 0x4347A9DE;
    private const uint IdDrsFindApplicationByName = 0xEEE566B2;
    private const uint IdDrsDeleteProfileSetting = 0xE4A26362;

    private const uint SettingRebarEnable = 0x000F00BA;
    private const uint SettingRebarOptions = 0x000F00BB;
    // Ajustes reales de baja latencia: 0x0005F543 solo refleja el estado del Panel de
    // control y el driver rechaza escribirlo vía DRS. «On» usa 1 fotograma pre-renderizado
    // y «Ultra» añade Ultra Low Latency.
    private const uint SettingUltraLowLatencyEnabled = 0x10835000;
    private const uint SettingMaxPreRenderedFrames = 0x007BA09E;
    private const uint SettingFrameLimiterV3 = 0x10835002;
    private const uint SettingShaderCacheSize = 0x00AC8497; // PS_SHADERDISKCACHE_MAX_SIZE_ID (MB)
    private const uint SettingPowerManagement = 0x1057EB71;

    // Layout exacto de _NVDRS_SETTING_V1 en nvapi.h:
    // version (4) + settingName[2048 wchar] (4096) + settingId (4) + settingType (4) +
    // settingLocation (4) + isCurrentPredefined (4) + isPredefinedValid (4) +
    // predefinedValue (4100) + currentValue (4100) = 12320 bytes.
    private const int NvdrsSettingSize = 12320;
    private const uint NvdrsSettingVersion = (1u << 16) | NvdrsSettingSize;
    private const int OffSettingId = 4100;
    private const int OffSettingType = 4104;
    private const int OffIsCurrentPredefined = 4112;
    private const int OffCurrentValue = 8220;

    // Layout de _NVDRS_PROFILE_V1 y _NVDRS_APPLICATION_V1/V4 en nvapi.h.
    private const int NvdrsProfileSize = 4116;
    private const uint NvdrsProfileVersion = (1u << 16) | NvdrsProfileSize;
    private const int OffProfileName = 4;
    private const int OffProfileIsPredefined = 4104;
    private const int OffProfileNumOfApps = 4108;
    private const int NvdrsApplicationV1Size = 12296;
    private const uint NvdrsApplicationV1Version = (1u << 16) | NvdrsApplicationV1Size;
    private const int NvdrsApplicationV4Size = 20492;
    private const uint NvdrsApplicationV4Version = (4u << 16) | NvdrsApplicationV4Size;
    private const int OffAppIsPredefined = 4;
    private const int OffAppName = 8;
    private const int OffAppUserFriendlyName = 4104;
    private const int OffAppFileInFolder = 12296;
    private const int OffAppFlags = 16392;
    private const int OffAppCommandLine = 16396;
    private const int NvapiIncompatibleStructVersion = -9;
    private const int NvapiDeviceNotFound = -6;
    private const int NvapiSettingNotFound = -160;
    private const int NvapiProfileNotFound = -163;

    private static string BackupPath => Path.Combine(AppDataPaths.SharedDirectory, "nvdrs-backup.json");
    private static string GameBackupPrefix => Path.Combine(AppDataPaths.SharedDirectory, "nvdrs-game-");
    private const string OwnProfilePrefix = "GearShift: ";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr QueryInterfaceFn(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CreateSessionFn(out IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionFn(IntPtr session);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetBaseProfileFn(IntPtr session, out IntPtr profile);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetSetSettingFn(IntPtr session, IntPtr profile, uint settingId, IntPtr settingStruct);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetSettingFn(IntPtr session, IntPtr profile, IntPtr settingStruct);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FindProfileByNameFn(IntPtr session, [MarshalAs(UnmanagedType.LPWStr)] string profileName, out IntPtr profile);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetProfileInfoFn(IntPtr session, IntPtr profile, IntPtr profileInfo);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CreateProfileFn(IntPtr session, IntPtr profileInfo, out IntPtr profile);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DeleteProfileFn(IntPtr session, IntPtr profile);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CreateApplicationFn(IntPtr session, IntPtr profile, IntPtr application);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FindApplicationByNameFn(IntPtr session, [MarshalAs(UnmanagedType.LPWStr)] string appName, out IntPtr profile, IntPtr application);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DeleteProfileSettingFn(IntPtr session, IntPtr profile, uint settingId);

    private static IntPtr _lib;
    private static QueryInterfaceFn? _query;
    private static bool _probed;
    private static int _initStatus;

    private static bool EnsureReady()
    {
        if (!_probed)
        {
            _probed = true;
            if (NativeLibrary.TryLoad("nvapi64.dll", out _lib))
            {
                if (NativeLibrary.TryGetExport(_lib, "nvapi_QueryInterface", out var p) && p != IntPtr.Zero)
                    _query = Marshal.GetDelegateForFunctionPointer<QueryInterfaceFn>(p);
            }
        }
        if (_query is null) return false;
        var initPtr = _query(IdInitialize);
        if (initPtr == IntPtr.Zero) return false;
        var init = Marshal.GetDelegateForFunctionPointer<InitFn>(initPtr);
        _initStatus = init();
        return _initStatus == 0;
    }

    private static T? Resolve<T>(uint id) where T : Delegate
    {
        if (_query is null) return null;
        var ptr = _query(id);
        return ptr == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer<T>(ptr);
    }

    public static NvDrsSettingsSnapshot ReadGlobalSettings()
    {
        if (!EnsureReady())
        {
            return new NvDrsSettingsSnapshot
            {
                Available = false,
                StatusMessage = "Driver NVIDIA / nvapi64.dll no disponible en este equipo."
            };
        }

        var createSession = Resolve<CreateSessionFn>(IdDrsCreateSession);
        var destroySession = Resolve<SessionFn>(IdDrsDestroySession);
        var loadSettings = Resolve<SessionFn>(IdDrsLoadSettings);
        var getBaseProfile = Resolve<GetBaseProfileFn>(IdDrsGetBaseProfile);
        var getSetting = Resolve<GetSetSettingFn>(IdDrsGetSetting);

        if (createSession is null || destroySession is null || loadSettings is null || getBaseProfile is null || getSetting is null)
        {
            return new NvDrsSettingsSnapshot
            {
                Available = false,
                StatusMessage = "Las funciones NvAPI_DRS no están disponibles en este controlador."
            };
        }

        if (createSession(out var session) != 0 || session == IntPtr.Zero)
            return new NvDrsSettingsSnapshot { Available = false, StatusMessage = "No se pudo abrir sesión NvAPI_DRS." };

        try
        {
            if (loadSettings(session) != 0 || getBaseProfile(session, out var profile) != 0 || profile == IntPtr.Zero)
                return new NvDrsSettingsSnapshot { Available = false, StatusMessage = "No se pudo leer el perfil global de NVIDIA." };

            var rebar = ReadDword(getSetting, session, profile, SettingRebarEnable, 0) == 1;
            var ull = ReadDword(getSetting, session, profile, SettingUltraLowLatencyEnabled, 0);
            var preRender = ReadDword(getSetting, session, profile, SettingMaxPreRenderedFrames, 0);
            var lowLat = ull == 1 ? 2 : (preRender == 1 ? 1 : 0);
            var fps = (int)ReadDword(getSetting, session, profile, SettingFrameLimiterV3, 0);
            // El valor de fábrica ya supera los 10 GB: solo cuenta uno fijado por el usuario.
            var cacheRaw = TryReadSetting(getSetting, session, profile, SettingShaderCacheSize, out var cacheValue, out var cacheDefault)
                && !cacheDefault ? cacheValue : 0u;
            var power = (int)ReadDword(getSetting, session, profile, SettingPowerManagement, 0);

            var cachePreset = cacheRaw switch
            {
                0xFFFFFFFF => 2,
                >= 0x2800 => 1,
                _ => 0
            };

            return new NvDrsSettingsSnapshot
            {
                Available = true,
                StatusMessage = "Perfil global NVIDIA cargado vía NvAPI_DRS.",
                RebarEnabled = rebar,
                LowLatencyMode = Math.Clamp(lowLat, 0, 2),
                FrameRateLimitFps = fps is > 0 and <= 1000 ? fps : 0,
                ShaderCachePreset = cachePreset,
                PowerMode = power == 1 ? 1 : 0
            };
        }
        finally
        {
            destroySession(session);
        }
    }

    /// <summary>
    /// Hay valores previos del perfil global y una GPU NVIDIA donde devolverlos. Una DLL que quedó
    /// de un controlador anterior no cuenta: sin GPU no hay perfil que restaurar.
    /// </summary>
    public static bool HasPreviousBackup
    {
        get
        {
            if (!File.Exists(BackupPath)) return false;
            return EnsureReady() || (_query is not null && _initStatus != NvapiDeviceNotFound);
        }
    }

    // Valores en bruto del perfil global antes del primer cambio. Los respaldos anteriores
    // guardaban NvDrsSettingsSnapshot (valores simplificados) y no traen «Settings».
    private sealed class GlobalBackup
    {
        public Dictionary<string, GameSettingBackup>? Settings { get; set; }
    }

    private static readonly uint[] GlobalSettingIds =
    {
        SettingRebarEnable, SettingRebarOptions, SettingUltraLowLatencyEnabled, SettingMaxPreRenderedFrames,
        SettingFrameLimiterV3, SettingShaderCacheSize, SettingPowerManagement
    };

    /// <summary>
    /// Escribe solo las opciones que difieren de la configuración actual; las demás conservan su
    /// valor en bruto aunque la página las muestre simplificadas.
    /// </summary>
    public static bool ApplyGlobalSettings(NvDrsSettingsSnapshot settings, out string message)
        => ApplyGlobalSettings(settings, writeAll: false, out message);

    private static bool ApplyGlobalSettings(NvDrsSettingsSnapshot settings, bool writeAll, out string message)
    {
        if (!EnsureReady())
        {
            message = L.Tr("nvapi64.dll no disponible.");
            return false;
        }

        var createSession = Resolve<CreateSessionFn>(IdDrsCreateSession);
        var destroySession = Resolve<SessionFn>(IdDrsDestroySession);
        var loadSettings = Resolve<SessionFn>(IdDrsLoadSettings);
        var saveSettings = Resolve<SessionFn>(IdDrsSaveSettings);
        var getBaseProfile = Resolve<GetBaseProfileFn>(IdDrsGetBaseProfile);
        var getSetting = Resolve<GetSetSettingFn>(IdDrsGetSetting);
        var setSetting = Resolve<SetSettingFn>(IdDrsSetSetting);
        var deleteSetting = Resolve<DeleteProfileSettingFn>(IdDrsDeleteProfileSetting);

        if (createSession is null || destroySession is null || loadSettings is null || deleteSetting is null ||
            saveSettings is null || getBaseProfile is null || getSetting is null || setSetting is null)
        {
            message = L.Tr("Funciones DRS no disponibles en este driver.");
            return false;
        }

        // Un límite bajo reduce los FPS a propósito. Solo se aceptan 0 (libre) o 30-1000.
        if ((settings.FrameRateLimitFps is > 0 and < 30) || settings.FrameRateLimitFps > 1000)
        {
            message = L.Tr("El límite de FPS debe ser 0 (libre) o estar entre 30 y 1000. No se aplicó ningún cambio.");
            return false;
        }

        if (createSession(out var session) != 0 || session == IntPtr.Zero)
        {
            message = L.Tr("No se pudo crear sesión DRS.");
            return false;
        }

        try
        {
            if (loadSettings(session) != 0 || getBaseProfile(session, out var profile) != 0 || profile == IntPtr.Zero)
            {
                message = L.Tr("No se pudo abrir el perfil global de NVIDIA.");
                return false;
            }

            var current = ReadGlobalSettings();
            if (!current.Available)
            {
                message = L.Tr("No se pudo leer la configuración actual para crear el respaldo; no se aplicó nada.");
                return false;
            }

            if (!File.Exists(BackupPath))
            {
                var backup = new GlobalBackup { Settings = ReadRawSettings(getSetting, session, profile, GlobalSettingIds) };
                try
                {
                    Directory.CreateDirectory(AppDataPaths.SharedDirectory);
                    File.WriteAllText(BackupPath, JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }));
                }
                catch (Exception ex)
                {
                    message = L.Tr("No se pudo guardar el respaldo de NVIDIA; no se aplicó nada: {0}", ex.Message);
                    return false;
                }
            }
            else
            {
                try
                {
                    if (JsonSerializer.Deserialize<NvDrsSettingsSnapshot>(File.ReadAllText(BackupPath)) is null)
                    {
                        message = L.Tr("El respaldo de NVIDIA está dañado; no se aplicó nada.");
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    message = L.Tr("El respaldo de NVIDIA no es válido; no se aplicó nada: {0}", ex.Message);
                    return false;
                }
            }

            var rc = 0;
            if (writeAll || settings.RebarEnabled != current.RebarEnabled)
            {
                rc |= WriteDword(setSetting, session, profile, SettingRebarEnable, settings.RebarEnabled ? 1u : 0u);
                rc |= WriteDword(setSetting, session, profile, SettingRebarOptions, settings.RebarEnabled ? 1u : 0u);
            }
            var lowLatency = Math.Clamp(settings.LowLatencyMode, 0, 2);
            if (writeAll || lowLatency != current.LowLatencyMode)
            {
                var currentUll = ReadDword(getSetting, session, profile, SettingUltraLowLatencyEnabled, 0);
                if (lowLatency == 2)
                    rc |= WriteDword(setSetting, session, profile, SettingUltraLowLatencyEnabled, 1u);
                else if (currentUll != 0)
                    rc |= WriteDword(setSetting, session, profile, SettingUltraLowLatencyEnabled, 0u);
                rc |= WriteDword(setSetting, session, profile, SettingMaxPreRenderedFrames, lowLatency >= 1 ? 1u : 0u);
            }
            if (writeAll || settings.FrameRateLimitFps != current.FrameRateLimitFps)
                rc |= WriteDword(setSetting, session, profile, SettingFrameLimiterV3, settings.FrameRateLimitFps > 0 ? (uint)settings.FrameRateLimitFps : 0u);
            if (writeAll || settings.ShaderCachePreset != current.ShaderCachePreset)
                rc |= WriteShaderCache(setSetting, deleteSetting, session, profile, settings.ShaderCachePreset);
            // «Normal» es el valor de fábrica del controlador; 0 sería el modo adaptable.
            if (writeAll || settings.PowerMode != current.PowerMode)
                rc |= settings.PowerMode == 1
                    ? WriteDword(setSetting, session, profile, SettingPowerManagement, 1u)
                    : DeleteSetting(deleteSetting, session, profile, SettingPowerManagement);

            var saveRc = saveSettings(session);
            if (saveRc != 0)
            {
                message = L.Tr("Error al guardar perfil DRS (código {0}).", saveRc);
                return false;
            }

            message = rc == 0
                ? L.Tr("Ajustes globales NVIDIA aplicados y respaldados vía NvAPI_DRS.")
                : L.Tr("Algunos ajustes no fueron aceptados por esta versión del driver; los compatibles se guardaron.");
            return true;
        }
        finally
        {
            destroySession(session);
        }
    }

    public static bool RestorePreviousBackup(out string message)
    {
        if (!File.Exists(BackupPath))
        {
            message = L.Tr("No hay respaldo previo de NvAPI_DRS creado por GearShift.");
            return false;
        }
        try
        {
            var json = File.ReadAllText(BackupPath);
            var raw = JsonSerializer.Deserialize<GlobalBackup>(json)?.Settings;
            var prev = JsonSerializer.Deserialize<NvDrsSettingsSnapshot>(json);
            if (raw is not { Count: > 0 } && prev is not { Available: true })
            {
                message = L.Tr("El respaldo de NvAPI_DRS está dañado.");
                return false;
            }
            var ok = raw is { Count: > 0 }
                ? RestoreGlobalRaw(raw, out message)
                : ApplyGlobalSettings(prev!, writeAll: true, out message);
            if (ok)
            {
                try { File.Delete(BackupPath); } catch { }
                message = L.Tr("Valores previos del perfil global NVIDIA restaurados desde el respaldo.");
            }
            return ok;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    private static bool RestoreGlobalRaw(Dictionary<string, GameSettingBackup> settings, out string message)
    {
        var getBaseProfile = EnsureReady() ? Resolve<GetBaseProfileFn>(IdDrsGetBaseProfile) : null;
        var fns = getBaseProfile is null ? null : ResolveGameFunctions();
        if (getBaseProfile is null || fns is null)
        {
            message = L.Tr("Funciones DRS no disponibles en este driver.");
            return false;
        }
        if (fns.CreateSession(out var session) != 0 || session == IntPtr.Zero)
        {
            message = L.Tr("No se pudo crear sesión DRS.");
            return false;
        }
        try
        {
            if (fns.LoadSettings(session) != 0 || getBaseProfile(session, out var profile) != 0 || profile == IntPtr.Zero)
            {
                message = L.Tr("No se pudo abrir el perfil global de NVIDIA.");
                return false;
            }
            var rc = RestoreSettingsInSession(fns, session, profile, GlobalSettingIds, settings);
            if (rc == 0) rc = fns.SaveSettings(session);
            message = rc == 0 ? "" : L.Tr("Error al guardar perfil DRS (código {0}).", rc);
            return rc == 0;
        }
        finally
        {
            fns.DestroySession(session);
        }
    }

    public static bool RestoreGlobalDefaults(out string message)
    {
        if (!EnsureReady())
        {
            message = L.Tr("nvapi64.dll no disponible.");
            return false;
        }

        var createSession = Resolve<CreateSessionFn>(IdDrsCreateSession);
        var destroySession = Resolve<SessionFn>(IdDrsDestroySession);
        var loadSettings = Resolve<SessionFn>(IdDrsLoadSettings);
        var saveSettings = Resolve<SessionFn>(IdDrsSaveSettings);
        var restoreAll = Resolve<SessionFn>(IdDrsRestoreAllDefaults);

        if (createSession is null || destroySession is null || loadSettings is null || saveSettings is null || restoreAll is null)
        {
            message = L.Tr("No se pudo resolver NvAPI_DRS_RestoreAllDefaults.");
            return false;
        }

        if (createSession(out var session) != 0 || session == IntPtr.Zero)
        {
            message = L.Tr("No se pudo abrir sesión DRS.");
            return false;
        }

        try
        {
            var loadRc = loadSettings(session);
            if (loadRc != 0)
            {
                message = L.Tr("No se pudo cargar el perfil DRS (código {0}).", loadRc);
                return false;
            }

            var rc = restoreAll(session);
            if (rc != 0)
            {
                message = L.Tr("Error al restaurar DRS ({0}).", rc);
                return false;
            }

            var saveRc = saveSettings(session);
            if (saveRc != 0)
            {
                message = L.Tr("Los valores se restauraron, pero no se pudieron guardar (código {0}).", saveRc);
                return false;
            }

            try { if (File.Exists(BackupPath)) File.Delete(BackupPath); } catch { }
            message = L.Tr("Todos los perfiles NVIDIA restaurados a valores de fábrica.");
            return true;
        }
        finally
        {
            destroySession(session);
        }
    }

    public sealed class NvDrsGameProfileSettings
    {
        public int LowLatencyMode { get; set; } = 2;
        public int PowerMode { get; set; } = 1;
        public int FrameRateLimitFps { get; set; }

        /// <summary>0 = valor del controlador, 1 = 10 GB, 2 = ilimitada.</summary>
        public int ShaderCachePreset { get; set; }
    }

    private sealed class GameSettingBackup
    {
        public uint Value { get; set; }
        public bool Predefined { get; set; }
    }

    private sealed class GameProfileBackup
    {
        public string ProfileName { get; set; } = "";
        public bool CreatedProfile { get; set; }
        public Dictionary<string, GameSettingBackup> Settings { get; set; } = new();
    }

    private sealed class GameDrsFunctions
    {
        public required CreateSessionFn CreateSession { get; init; }
        public required SessionFn DestroySession { get; init; }
        public required SessionFn LoadSettings { get; init; }
        public required SessionFn SaveSettings { get; init; }
        public required GetProfileInfoFn GetProfileInfo { get; init; }
        public required FindProfileByNameFn FindProfileByName { get; init; }
        public required CreateProfileFn CreateProfile { get; init; }
        public required DeleteProfileFn DeleteProfile { get; init; }
        public required CreateApplicationFn CreateApplication { get; init; }
        public required FindApplicationByNameFn FindApplicationByName { get; init; }
        public required GetSetSettingFn GetSetting { get; init; }
        public required SetSettingFn SetSetting { get; init; }
        public required DeleteProfileSettingFn DeleteProfileSetting { get; init; }
    }

    private static GameDrsFunctions? ResolveGameFunctions()
    {
        var fns = new GameDrsFunctions
        {
            CreateSession = Resolve<CreateSessionFn>(IdDrsCreateSession)!,
            DestroySession = Resolve<SessionFn>(IdDrsDestroySession)!,
            LoadSettings = Resolve<SessionFn>(IdDrsLoadSettings)!,
            SaveSettings = Resolve<SessionFn>(IdDrsSaveSettings)!,
            GetProfileInfo = Resolve<GetProfileInfoFn>(IdDrsGetProfileInfo)!,
            FindProfileByName = Resolve<FindProfileByNameFn>(IdDrsFindProfileByName)!,
            CreateProfile = Resolve<CreateProfileFn>(IdDrsCreateProfile)!,
            DeleteProfile = Resolve<DeleteProfileFn>(IdDrsDeleteProfile)!,
            CreateApplication = Resolve<CreateApplicationFn>(IdDrsCreateApplication)!,
            FindApplicationByName = Resolve<FindApplicationByNameFn>(IdDrsFindApplicationByName)!,
            GetSetting = Resolve<GetSetSettingFn>(IdDrsGetSetting)!,
            SetSetting = Resolve<SetSettingFn>(IdDrsSetSetting)!,
            DeleteProfileSetting = Resolve<DeleteProfileSettingFn>(IdDrsDeleteProfileSetting)!,
        };
        return fns.CreateSession is null || fns.DestroySession is null || fns.LoadSettings is null ||
               fns.SaveSettings is null || fns.GetProfileInfo is null || fns.FindProfileByName is null ||
               fns.CreateProfile is null || fns.DeleteProfile is null || fns.CreateApplication is null ||
               fns.FindApplicationByName is null || fns.GetSetting is null || fns.SetSetting is null ||
               fns.DeleteProfileSetting is null
            ? null
            : fns;
    }

    private static string NormalizeExecutablePath(string executablePath)
    {
        var text = (executablePath ?? "").Trim().Trim('"');
        try { text = Path.GetFullPath(text); } catch { }
        return text;
    }

    private static string GameBackupPathFor(string executablePath)
    {
        var normalized = NormalizeExecutablePath(executablePath).ToLowerInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))[..20].ToLowerInvariant();
        return GameBackupPrefix + hash + ".json";
    }

    private static void WriteUnicode(IntPtr buffer, int offset, string? text)
    {
        var value = text ?? "";
        var length = Math.Min(value.Length, 2047);
        for (var i = 0; i < length; i++)
            Marshal.WriteInt16(buffer, offset + i * 2, (short)value[i]);
        Marshal.WriteInt16(buffer, offset + length * 2, 0);
    }

    private static string ReadUnicode(IntPtr buffer, int offset)
        => Marshal.PtrToStringUni(IntPtr.Add(buffer, offset)) ?? "";

    private static IntPtr AllocZeroed(int size)
    {
        var ptr = Marshal.AllocHGlobal(size);
        for (var i = 0; i < size; i += 4) Marshal.WriteInt32(ptr, i, 0);
        return ptr;
    }

    private static bool ReadProfileInfo(GameDrsFunctions fns, IntPtr session, IntPtr profile,
        out string name, out bool predefined, out int numOfApps)
    {
        name = "";
        predefined = true;
        numOfApps = 0;
        var ptr = AllocZeroed(NvdrsProfileSize);
        try
        {
            Marshal.WriteInt32(ptr, 0, (int)NvdrsProfileVersion);
            if (fns.GetProfileInfo(session, profile, ptr) != 0) return false;
            name = ReadUnicode(ptr, OffProfileName);
            predefined = Marshal.ReadInt32(ptr, OffProfileIsPredefined) != 0;
            numOfApps = Marshal.ReadInt32(ptr, OffProfileNumOfApps);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static int FindApplication(GameDrsFunctions fns, IntPtr session, string appPath, out IntPtr profile)
    {
        profile = IntPtr.Zero;
        var ptr = AllocZeroed(NvdrsApplicationV4Size);
        try
        {
            Marshal.WriteInt32(ptr, 0, (int)NvdrsApplicationV4Version);
            var rc = fns.FindApplicationByName(session, appPath, out profile, ptr);
            if (rc == NvapiIncompatibleStructVersion)
            {
                Marshal.FreeHGlobal(ptr);
                ptr = AllocZeroed(NvdrsApplicationV1Size);
                Marshal.WriteInt32(ptr, 0, (int)NvdrsApplicationV1Version);
                rc = fns.FindApplicationByName(session, appPath, out profile, ptr);
            }
            if (rc != 0) profile = IntPtr.Zero;
            return rc;
        }
        catch
        {
            profile = IntPtr.Zero;
            return -1;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static int CreateApplication(GameDrsFunctions fns, IntPtr session, IntPtr profile, string appPath, string displayName)
    {
        int Try(int size, uint version)
        {
            var ptr = AllocZeroed(size);
            try
            {
                Marshal.WriteInt32(ptr, 0, (int)version);
                WriteUnicode(ptr, OffAppName, appPath);
                WriteUnicode(ptr, OffAppUserFriendlyName, displayName);
                return fns.CreateApplication(session, profile, ptr);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }

        var rc = Try(NvdrsApplicationV4Size, NvdrsApplicationV4Version);
        if (rc == NvapiIncompatibleStructVersion)
            rc = Try(NvdrsApplicationV1Size, NvdrsApplicationV1Version);
        return rc;
    }

    private static int CreateOwnProfile(GameDrsFunctions fns, IntPtr session, string profileName, out IntPtr profile, out bool created)
    {
        profile = IntPtr.Zero;
        created = false;
        var findRc = fns.FindProfileByName(session, profileName, out var existing);
        if (findRc == 0 && existing != IntPtr.Zero)
        {
            if (!ReadProfileInfo(fns, session, existing, out _, out var predefined, out _) || predefined)
                return -1;
            profile = existing;
            return 0;
        }

        var ptr = AllocZeroed(NvdrsProfileSize);
        try
        {
            Marshal.WriteInt32(ptr, 0, (int)NvdrsProfileVersion);
            WriteUnicode(ptr, OffProfileName, profileName);
            var rc = fns.CreateProfile(session, ptr, out profile);
            if (rc == 0 && profile != IntPtr.Zero) created = true;
            return rc;
        }
        catch
        {
            return -1;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    /// <summary>Valor en bruto de cada ajuste y si es el de fábrica o uno fijado en el perfil.</summary>
    private static Dictionary<string, GameSettingBackup> ReadRawSettings(
        GetSetSettingFn getSetting, IntPtr session, IntPtr profile, uint[] settingIds)
        => settingIds.ToDictionary(id => id.ToString(), id =>
            TryReadSetting(getSetting, session, profile, id, out var value, out var predefined)
                ? new GameSettingBackup { Value = value, Predefined = predefined }
                : new GameSettingBackup { Value = 0, Predefined = true });

    /// <summary>Vuelve al valor del controlador. Si el ajuste no estaba en el perfil, ya lo tiene.</summary>
    private static int DeleteSetting(DeleteProfileSettingFn deleteSetting, IntPtr session, IntPtr profile, uint settingId)
    {
        var rc = deleteSetting(session, profile, settingId);
        return rc == NvapiSettingNotFound ? 0 : rc;
    }

    /// <summary>0 = valor del controlador (se borra el ajuste: escribir 0 sería el tamaño mínimo).</summary>
    private static int WriteShaderCache(SetSettingFn setSetting, DeleteProfileSettingFn deleteSetting,
        IntPtr session, IntPtr profile, int preset) => preset switch
    {
        1 => WriteDword(setSetting, session, profile, SettingShaderCacheSize, 0x2800u),
        2 => WriteDword(setSetting, session, profile, SettingShaderCacheSize, 0xFFFFFFFFu),
        _ => DeleteSetting(deleteSetting, session, profile, SettingShaderCacheSize)
    };

    private static bool TryReadSetting(GetSetSettingFn getSetting, IntPtr session, IntPtr profile, uint settingId,
        out uint value, out bool predefined)
    {
        value = 0;
        predefined = true;
        var ptr = AllocZeroed(NvdrsSettingSize);
        try
        {
            Marshal.WriteInt32(ptr, 0, (int)NvdrsSettingVersion);
            if (getSetting(session, profile, settingId, ptr) != 0) return false;
            value = (uint)Marshal.ReadInt32(ptr, OffCurrentValue);
            predefined = Marshal.ReadInt32(ptr, OffIsCurrentPredefined) != 0;
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static readonly uint[] GameSettingIds =
    {
        SettingUltraLowLatencyEnabled, SettingMaxPreRenderedFrames, SettingPowerManagement, SettingFrameLimiterV3,
        SettingShaderCacheSize
    };

    private static GameProfileBackup? LoadGameBackup(string path, out string error)
    {
        error = "";
        if (!File.Exists(path)) return null;
        try
        {
            var backup = JsonSerializer.Deserialize<GameProfileBackup>(File.ReadAllText(path));
            if (backup is null || string.IsNullOrWhiteSpace(backup.ProfileName))
            {
                error = L.Tr("El respaldo del perfil de juego está incompleto.");
                return null;
            }
            backup.Settings ??= new();
            return backup;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static bool SaveGameBackup(string path, GameProfileBackup backup, out string error)
    {
        error = "";
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(backup, new JsonSerializerOptions { WriteIndented = true }));
            if (File.Exists(path)) File.Replace(tmp, path, null, ignoreMetadataErrors: true);
            else File.Move(tmp, path);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static int RestoreSettingsInSession(GameDrsFunctions fns, IntPtr session, IntPtr profile,
        uint[] settingIds, Dictionary<string, GameSettingBackup> settings)
    {
        var rc = 0;
        foreach (var settingId in settingIds)
        {
            if (!settings.TryGetValue(settingId.ToString(), out var original))
                continue;
            if (original.Predefined)
            {
                var delRc = fns.DeleteProfileSetting(session, profile, settingId);
                // -160 (NVAPI_SETTING_NOT_FOUND) significa que el ajuste nunca llegó a
                // guardarse en el perfil: el estado original ya está restaurado.
                if (delRc != 0 && delRc != NvapiSettingNotFound)
                {
                    var writeRc = WriteDword(fns.SetSetting, session, profile, settingId, original.Value);
                    if (writeRc != NvapiSettingNotFound) rc |= writeRc;
                }
            }
            else
            {
                var writeRc = WriteDword(fns.SetSetting, session, profile, settingId, original.Value);
                if (writeRc != NvapiSettingNotFound) rc |= writeRc;
            }
        }
        return rc;
    }

    /// <summary>
    /// Aplica latencia baja, modo de energía y límite de FPS al perfil DRS que usa el juego.
    /// Guarda el estado original en un respaldo por ejecutable y crea un perfil propio solo
    /// cuando el juego no tiene un perfil utilizable. Nunca toca el perfil global.
    /// </summary>
    public static bool ApplyGameProfile(string executablePath, string displayName, NvDrsGameProfileSettings settings, out string message)
    {
        if (!EnsureReady())
        {
            message = L.Tr("Driver NVIDIA / nvapi64.dll no disponible en este equipo.");
            return false;
        }
        var fns = ResolveGameFunctions();
        if (fns is null)
        {
            message = L.Tr("Las funciones de perfiles por juego NvAPI_DRS no están disponibles en este controlador.");
            return false;
        }
        if ((settings.FrameRateLimitFps is > 0 and < 30) || settings.FrameRateLimitFps > 1000)
        {
            message = L.Tr("El límite de FPS debe ser 0 (libre) o estar entre 30 y 1000. No se aplicó ningún cambio.");
            return false;
        }

        var exePath = NormalizeExecutablePath(executablePath);
        if (exePath.Length == 0)
        {
            message = L.Tr("El proceso del juego no tiene una ruta de ejecutable válida para NVIDIA DRS.");
            return false;
        }
        var backupPath = GameBackupPathFor(exePath);

        if (fns.CreateSession(out var session) != 0 || session == IntPtr.Zero)
        {
            message = L.Tr("No se pudo crear sesión DRS.");
            return false;
        }

        try
        {
            if (fns.LoadSettings(session) != 0)
            {
                message = L.Tr("No se pudo cargar el perfil DRS.");
                return false;
            }

            var backupExists = File.Exists(backupPath);
            var backup = LoadGameBackup(backupPath, out var backupError);
            if (backupExists && backup is null)
            {
                message = L.Tr("El respaldo DRS del juego no es válido; no se aplicó nada: {0}", backupError);
                return false;
            }

            IntPtr profile = IntPtr.Zero;
            IntPtr foundProfile = IntPtr.Zero;

            if (backup is not null)
            {
                if (fns.FindProfileByName(session, backup.ProfileName, out profile) != 0 || profile == IntPtr.Zero)
                {
                    message = L.Tr("El perfil DRS guardado para el juego ya no existe; no se reaplicó.");
                    return false;
                }
            }
            else
            {
                backup = new GameProfileBackup { CreatedProfile = false };

                var findAppRc = FindApplication(fns, session, exePath, out foundProfile);
                if (findAppRc == 0 && foundProfile != IntPtr.Zero &&
                    ReadProfileInfo(fns, session, foundProfile, out var existingName, out var existingPredefined, out var existingApps))
                {
                    // El perfil base/global no se toca nunca: para ese caso se crea uno propio.
                    var isGlobal = existingName.StartsWith("_", StringComparison.Ordinal) ||
                        existingName.Equals("Base Profile", StringComparison.OrdinalIgnoreCase) ||
                        existingName.Equals("Global", StringComparison.OrdinalIgnoreCase);
                    if (!isGlobal)
                    {
                        profile = foundProfile;
                        backup.ProfileName = existingName;
                        backup.CreatedProfile = false;
                    }
                }

                if (profile == IntPtr.Zero)
                {
                    var cleanName = string.IsNullOrWhiteSpace(displayName)
                        ? Path.GetFileNameWithoutExtension(exePath)
                        : displayName.Trim();
                    var profileName = OwnProfilePrefix + cleanName;
                    if (profileName.Length > 200) profileName = profileName[..200];
                    var createProfileRc = CreateOwnProfile(fns, session, profileName, out profile, out var created);
                    if (createProfileRc != 0 || profile == IntPtr.Zero)
                    {
                        message = L.Tr("No se pudo crear el perfil DRS del juego (código {0}).", createProfileRc);
                        return false;
                    }

                    var friendly = string.IsNullOrWhiteSpace(displayName) ? cleanName : displayName.Trim();
                    var createAppRc = CreateApplication(fns, session, profile, exePath, friendly);
                    if (createAppRc != 0)
                    {
                        if (created)
                        {
                            fns.DeleteProfile(session, profile);
                            fns.SaveSettings(session);
                        }
                        message = L.Tr("No se pudo asociar el ejecutable al perfil DRS del juego (código {0}).", createAppRc);
                        return false;
                    }
                    backup.ProfileName = profileName;
                    backup.CreatedProfile = created;
                }

                backup.Settings = ReadRawSettings(fns.GetSetting, session, profile, GameSettingIds);

                if (!SaveGameBackup(backupPath, backup, out var saveBackupError))
                {
                    if (backup.CreatedProfile)
                    {
                        fns.DeleteProfile(session, profile);
                        fns.SaveSettings(session);
                    }
                    message = L.Tr("No se pudo guardar el respaldo DRS del juego; no se aplicó nada: {0}", saveBackupError);
                    return false;
                }
            }

            var lowLatency = Math.Clamp(settings.LowLatencyMode, 0, 2);
            var originalUll = backup.Settings.TryGetValue(SettingUltraLowLatencyEnabled.ToString(), out var ullBackup)
                ? ullBackup
                : null;
            var rcUll = 0;
            if (lowLatency == 2)
                rcUll = WriteDword(fns.SetSetting, session, profile, SettingUltraLowLatencyEnabled, 1u);
            else if (originalUll is { Value: > 0 } || originalUll is { Predefined: false })
                rcUll = WriteDword(fns.SetSetting, session, profile, SettingUltraLowLatencyEnabled, 0u);
            var rcPre = WriteDword(fns.SetSetting, session, profile, SettingMaxPreRenderedFrames, lowLatency >= 1 ? 1u : 0u);
            var rcPower = WriteDword(fns.SetSetting, session, profile, SettingPowerManagement, settings.PowerMode == 1 ? 1u : 0u);
            var rcFps = WriteDword(fns.SetSetting, session, profile, SettingFrameLimiterV3,
                settings.FrameRateLimitFps > 0 ? (uint)settings.FrameRateLimitFps : 0u);
            // Caché de shaders por juego: 10 GB o ilimitada evitan que los shaders de los
            // juegos grandes se expulsen y provoquen tirones al recargar escenas.
            var rcCache = WriteShaderCache(fns.SetSetting, fns.DeleteProfileSetting, session, profile, settings.ShaderCachePreset);
            var rc = rcPre | rcPower | rcFps | rcCache | (lowLatency == 2 ? 0 : rcUll);

            var saveRc = fns.SaveSettings(session);
            if (saveRc != 0)
            {
                RestoreSettingsInSession(fns, session, profile, GameSettingIds, backup.Settings);
                fns.SaveSettings(session);
                if (backup.CreatedProfile)
                {
                    fns.DeleteProfile(session, profile);
                    fns.SaveSettings(session);
                }
                try { File.Delete(backupPath); } catch { }
                message = L.Tr("Error al guardar el perfil DRS del juego (código {0}); se revirtió.", saveRc);
                return false;
            }

            message = rc == 0
                ? (rcUll != 0 && lowLatency == 2
                    ? L.Tr("Perfil NVIDIA del juego aplicado en «{0}»; Ultra Low Latency no está disponible en este driver y se usó latencia baja normal.", backup.ProfileName)
                    : L.Tr("Perfil NVIDIA del juego aplicado en «{0}».", backup.ProfileName))
                : L.Tr("Algunos ajustes NVIDIA del juego no fueron aceptados por este driver; los compatibles se guardaron.");
            return true;
        }
        finally
        {
            fns.DestroySession(session);
        }
    }

    /// <summary>Restaura el perfil DRS del juego y borra el perfil propio si lo creó GearShift.</summary>
    public static bool RemoveGameProfile(string executablePath, out string message)
        => RemoveGameProfileFile(GameBackupPathFor(executablePath), out message);

    private static bool RemoveGameProfileFile(string backupPath, out string message)
    {
        if (!File.Exists(backupPath))
        {
            message = L.Tr("No hay perfil DRS de juego que restaurar.");
            return true;
        }
        var backup = LoadGameBackup(backupPath, out var loadError);
        if (backup is null)
        {
            message = L.Tr("El respaldo DRS del juego no es válido: {0}", loadError);
            return false;
        }
        if (!EnsureReady())
        {
            message = L.Tr("Driver NVIDIA / nvapi64.dll no disponible en este equipo.");
            return false;
        }
        var fns = ResolveGameFunctions();
        if (fns is null)
        {
            message = L.Tr("Las funciones de perfiles por juego NvAPI_DRS no están disponibles en este controlador.");
            return false;
        }
        if (fns.CreateSession(out var session) != 0 || session == IntPtr.Zero)
        {
            message = L.Tr("No se pudo crear sesión DRS.");
            return false;
        }
        try
        {
            if (fns.LoadSettings(session) != 0)
            {
                message = L.Tr("No se pudo cargar el perfil DRS.");
                return false;
            }
            var findRc = fns.FindProfileByName(session, backup.ProfileName, out var profile);
            if (findRc == NvapiProfileNotFound || (findRc == 0 && profile == IntPtr.Zero))
            {
                try { File.Delete(backupPath); } catch { }
                message = L.Tr("El perfil DRS del juego ya no existía; respaldo limpiado.");
                return true;
            }
            if (findRc != 0)
            {
                message = L.Tr("No se pudo abrir el perfil DRS del juego (código {0}). El respaldo se conserva.", findRc);
                return false;
            }

            int rc;
            if (backup.CreatedProfile)
            {
                rc = fns.DeleteProfile(session, profile);
                if (rc == NvapiProfileNotFound) rc = 0;
            }
            else
            {
                rc = RestoreSettingsInSession(fns, session, profile, GameSettingIds, backup.Settings);
            }
            if (rc != 0)
            {
                message = L.Tr("No se pudo restaurar el perfil DRS del juego (código {0}). El respaldo se conserva.", rc);
                return false;
            }
            var saveRc = fns.SaveSettings(session);
            if (saveRc != 0)
            {
                message = L.Tr("No se pudo guardar la restauración DRS del juego (código {0}); el respaldo se conserva.", saveRc);
                return false;
            }
            try { File.Delete(backupPath); } catch { }
            message = L.Tr("Perfil NVIDIA del juego restaurado.");
            return true;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
        finally
        {
            fns.DestroySession(session);
        }
    }

    /// <summary>Recupera perfiles de juego que hayan quedado aplicados tras un cierre inesperado.</summary>
    public static void RecoverStaleGameProfiles()
    {
        try
        {
            if (!Directory.Exists(AppDataPaths.SharedDirectory)) return;
            foreach (var file in Directory.GetFiles(AppDataPaths.SharedDirectory, "nvdrs-game-*.json"))
            {
                try { RemoveGameProfileFile(file, out _); } catch { }
            }
        }
        catch { }
    }

    private static uint ReadDword(GetSetSettingFn getSetting, IntPtr session, IntPtr profile, uint settingId, uint fallback)
    {
        var ptr = Marshal.AllocHGlobal(NvdrsSettingSize);
        try
        {
            for (var i = 0; i < NvdrsSettingSize; i += 4) Marshal.WriteInt32(ptr, i, 0);
            Marshal.WriteInt32(ptr, 0, (int)NvdrsSettingVersion);
            var rc = getSetting(session, profile, settingId, ptr);
            if (rc != 0) return fallback;
            return (uint)Marshal.ReadInt32(ptr, OffCurrentValue);
        }
        catch
        {
            return fallback;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static int WriteDword(SetSettingFn setSetting, IntPtr session, IntPtr profile, uint settingId, uint value)
    {
        var ptr = Marshal.AllocHGlobal(NvdrsSettingSize);
        try
        {
            for (var i = 0; i < NvdrsSettingSize; i += 4) Marshal.WriteInt32(ptr, i, 0);
            Marshal.WriteInt32(ptr, 0, (int)NvdrsSettingVersion);
            Marshal.WriteInt32(ptr, OffSettingId, (int)settingId);
            Marshal.WriteInt32(ptr, OffSettingType, 0); // NVDRS_DWORD_TYPE
            Marshal.WriteInt32(ptr, OffIsCurrentPredefined, 0);
            Marshal.WriteInt32(ptr, OffCurrentValue, (int)value);
            return setSetting(session, profile, ptr);
        }
        catch
        {
            return -1;
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }
}
