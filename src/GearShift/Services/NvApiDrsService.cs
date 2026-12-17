using System;
using System.IO;
using System.Runtime.InteropServices;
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

    private const uint SettingRebarEnable = 0x000F00BA;
    private const uint SettingRebarOptions = 0x000F00BB;
    private const uint SettingLowLatencyMode = 0x0005F543;
    private const uint SettingFrameLimiterV3 = 0x10835002;
    private const uint SettingShaderCacheSize = 0x00D89813;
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

    private static string BackupPath => Path.Combine(AppDataPaths.SharedDirectory, "nvdrs-backup.json");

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

    private static IntPtr _lib;
    private static QueryInterfaceFn? _query;
    private static bool _probed;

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
        return init() == 0;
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
            var lowLat = (int)ReadDword(getSetting, session, profile, SettingLowLatencyMode, 0);
            var fps = (int)ReadDword(getSetting, session, profile, SettingFrameLimiterV3, 0);
            var cacheRaw = ReadDword(getSetting, session, profile, SettingShaderCacheSize, 0);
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

    public static bool ApplyGlobalSettings(NvDrsSettingsSnapshot settings, out string message)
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

        if (createSession is null || destroySession is null || loadSettings is null ||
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

            if (!File.Exists(BackupPath))
            {
                var prev = ReadGlobalSettings();
                if (!prev.Available)
                {
                    message = L.Tr("No se pudo leer la configuración actual para crear el respaldo; no se aplicó nada.");
                    return false;
                }

                try
                {
                    Directory.CreateDirectory(AppDataPaths.SharedDirectory);
                    File.WriteAllText(BackupPath, JsonSerializer.Serialize(prev, new JsonSerializerOptions { WriteIndented = true }));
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
            rc |= WriteDword(setSetting, session, profile, SettingRebarEnable, settings.RebarEnabled ? 1u : 0u);
            rc |= WriteDword(setSetting, session, profile, SettingRebarOptions, settings.RebarEnabled ? 1u : 0u);
            rc |= WriteDword(setSetting, session, profile, SettingLowLatencyMode, (uint)Math.Clamp(settings.LowLatencyMode, 0, 2));
            rc |= WriteDword(setSetting, session, profile, SettingFrameLimiterV3, settings.FrameRateLimitFps > 0 ? (uint)settings.FrameRateLimitFps : 0u);

            var cacheVal = settings.ShaderCachePreset switch
            {
                1 => 0x2800u,
                2 => 0xFFFFFFFFu,
                _ => 0u
            };
            rc |= WriteDword(setSetting, session, profile, SettingShaderCacheSize, cacheVal);
            rc |= WriteDword(setSetting, session, profile, SettingPowerManagement, settings.PowerMode == 1 ? 1u : 0u);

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
            var prev = JsonSerializer.Deserialize<NvDrsSettingsSnapshot>(File.ReadAllText(BackupPath));
            if (prev is null)
            {
                message = L.Tr("El respaldo de NvAPI_DRS está dañado.");
                return false;
            }
            var ok = ApplyGlobalSettings(prev, out message);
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
