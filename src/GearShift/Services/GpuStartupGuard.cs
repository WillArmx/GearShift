using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace GearShift.Services;

/// <summary>
/// Guarda el arranque de la personalización de GPU para evitar bucles de bloqueo cuando
/// una configuración guardada es inestable y "aplicar al arranque" está activo.
/// </summary>
public sealed class GpuStartupGuard : IDisposable
{
    private const int StabilityWindowSeconds = 120;
    private const int MaxIncidents = 2;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _markerPath;
    private readonly string _incidentsPath;
    private readonly string _bypassPath;
    private readonly string _activePath;
    private readonly Func<bool> _isSafeMode;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<string> _sessionToken;
    private readonly TimeSpan _stabilityWindow;
    private readonly object _sync = new();

    private Timer? _windowTimer;
    private int _incidents;
    private bool _disposed;
    private bool _markerCorrupt;
    private string _lastError = "";
    private string? _blockedProfileId;
    private DateTimeOffset? _blockedSince;
    private string? _blockedGpuId;
    private string? _blockedDriverVersion;

    public GpuStartupGuard(string directory, Func<bool>? isSafeMode = null, Func<DateTimeOffset>? now = null,
        TimeSpan? stabilityWindow = null, Func<string>? sessionToken = null)
    {
        _markerPath = Path.Combine(directory, "gpu-startup-pending.json");
        _incidentsPath = Path.Combine(directory, "gpu-startup-incidents.txt");
        _bypassPath = Path.Combine(directory, "gpu-safemode-bypass.txt");
        _activePath = Path.Combine(directory, "gpu-profile-active.json");
        _isSafeMode = isSafeMode ?? IsSafeModeDefault;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _sessionToken = sessionToken ?? DefaultSessionToken;
        _stabilityWindow = stabilityWindow ?? TimeSpan.FromSeconds(StabilityWindowSeconds);
        _incidents = ReadIncidentsFromDisk();
        lock (_sync) RefreshMarkerFieldsCore(out _);
    }

    /// <summary>Hay un marcador pendiente (válido o corrupto): el arranque anterior no terminó la ventana.</summary>
    public bool IsBlocked
    {
        get
        {
            lock (_sync)
            {
                RefreshMarkerFieldsCore(out var exists);
                return exists;
            }
        }
    }

    /// <summary>El marcador existe pero no se pudo leer como JSON válido.</summary>
    public bool MarkerCorrupt
    {
        get { lock (_sync) return _markerCorrupt; }
    }

    /// <summary>El sistema está en modo seguro y no se deben escribir valores en la GPU.</summary>
    public bool IsSafeMode => _isSafeMode() && !BypassSafeModeActive;

    /// <summary>Número de incidencias registradas (persistido y releído desde disco).</summary>
    public int Incidents
    {
        get
        {
            lock (_sync)
            {
                if (File.Exists(_incidentsPath)) _incidents = ReadIncidentsFromDisk();
                return _incidents;
            }
        }
    }

    /// <summary>Tras dos incidencias se deshabilitó aplicar al arranque.</summary>
    public bool StartupDisabledByIncidents => Incidents >= MaxIncidents;

    /// <summary>Perfil del marcador pendiente, si lo hay.</summary>
    public string? BlockedProfileId { get { lock (_sync) return _blockedProfileId; } }

    /// <summary>Momento en que se escribió el marcador pendiente, si lo hay.</summary>
    public DateTimeOffset? BlockedSince { get { lock (_sync) return _blockedSince; } }

    /// <summary>GPU del marcador pendiente, si lo hay.</summary>
    public string? BlockedGpuId { get { lock (_sync) return _blockedGpuId; } }

    /// <summary>Controlador del marcador pendiente, si lo hay.</summary>
    public string? BlockedDriverVersion { get { lock (_sync) return _blockedDriverVersion; } }

    /// <summary>Último error de escritura/borrado duradero; vacío si no hubo.</summary>
    public string LastError { get { lock (_sync) return _lastError; } }

    /// <summary>La ventana de estabilidad está en curso.</summary>
    public bool StabilityWindowActive { get { lock (_sync) return _windowTimer is not null; } }

    public event Action? StateChanged = delegate { };

    /// <summary>Lee el marcador pendiente si es válido y actualiza las propiedades Blocked*.</summary>
    public bool TryReadMarker(out StartupMarker? marker)
    {
        lock (_sync)
        {
            RefreshMarkerFieldsCore(out _, out marker);
            return marker is not null;
        }
    }

    /// <summary>
    /// Inicia una aplicación al arranque. Escribe el marcador de forma atómica y sincronizada
    /// con disco y arranca la ventana de estabilidad.
    /// </summary>
    public bool BeginApply(string profileId, string gpuId, string driverVersion)
    {
        var changed = false;
        lock (_sync)
        {
            if (_disposed) return false;
            if (File.Exists(_markerPath)) return false;
            if (_isSafeMode() && !BypassSafeModeActiveCore()) return false;

            var marker = new StartupMarker
            {
                ProfileId = profileId,
                GpuId = gpuId,
                DriverVersion = driverVersion,
                TimestampUtc = _now(),
                SessionToken = _sessionToken()
            };
            if (!DurableIo.WriteAllTextAtomic(_markerPath, JsonSerializer.Serialize(marker, JsonOptions), out var error))
            {
                _lastError = error;
                return false;
            }

            _lastError = "";
            _blockedProfileId = profileId;
            _blockedSince = marker.TimestampUtc;
            _blockedGpuId = gpuId;
            _blockedDriverVersion = driverVersion;
            _markerCorrupt = false;

            DisposeTimerCore();
            _windowTimer = new Timer(_ => OnStabilityWindowElapsed(), null,
                _stabilityWindow, Timeout.InfiniteTimeSpan);
            changed = true;
        }
        if (changed) StateChanged?.Invoke();
        return true;
    }

    private void OnStabilityWindowElapsed()
    {
        if (CompleteWindowCore(fromTimer: true)) StateChanged?.Invoke();
    }

    private bool CompleteWindowCore(bool fromTimer)
    {
        lock (_sync)
        {
            if (fromTimer && (_disposed || _windowTimer is null)) return false;
            DisposeTimerCore();
            if (!DurableIo.DeleteIfExists(_markerPath, out var error))
            {
                _lastError = error;
                return false;
            }
            _lastError = "";
            ClearBlockedFieldsCore();
            // Las incidencias no se reinician aquí: un perfil puede superar la ventana y bloquear
            // el equipo minutos después. Solo el usuario las borra al volver a habilitar el arranque.
            return true;
        }
    }

    /// <summary>Registra una incidencia mientras un perfil está activo (TDR, fallo del motor, apagado).</summary>
    public void RecordIncident()
    {
        var changed = false;
        lock (_sync)
        {
            var count = Math.Min(MaxIncidents, ReadIncidentsFromDisk() + 1);
            if (DurableIo.WriteAllTextAtomic(_incidentsPath, count.ToString(), out var error))
                _lastError = "";
            else
                _lastError = error;
            _incidents = count;

            // Una incidencia durante la ventana invalida la aplicación: el marcador se conserva
            // para que el siguiente arranque bloquee la reaplicación automática.
            if (_windowTimer is not null) DisposeTimerCore();
            changed = true;
        }
        if (changed) StateChanged?.Invoke();
    }

    /// <summary>Completa la ventana de estabilidad y limpia el marcador.</summary>
    public void CompleteStabilityWindow()
    {
        if (CompleteWindowCore(fromTimer: false)) StateChanged?.Invoke();
    }

    /// <summary>Elimina el marcador sin completar la ventana (p. ej. el usuario desactivó el arranque).</summary>
    public void ClearMarker()
    {
        lock (_sync)
        {
            DisposeTimerCore();
            if (!DurableIo.DeleteIfExists(_markerPath, out var error))
                _lastError = error;
            else
                _lastError = "";
            ClearBlockedFieldsCore();
        }
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Retira un bloqueo anterior, pero respeta el marcador de una aplicación en curso: mientras
    /// dura su ventana de estabilidad es lo único que detendría un perfil inestable tras un bloqueo.
    /// </summary>
    public void ClearStaleMarker()
    {
        lock (_sync)
        {
            RefreshMarkerFieldsCore(out _, out var marker);
            if (marker is not null && string.Equals(marker.SessionToken, _sessionToken(), StringComparison.Ordinal))
            {
                var age = _now() - marker.TimestampUtc;
                if (age >= TimeSpan.Zero && age < _stabilityWindow) return;
            }
        }
        ClearMarker();
    }

    /// <summary>Reinicia el contador de incidencias (por ejemplo, tras una revalidación manual).</summary>
    public void ResetIncidents()
    {
        lock (_sync) ResetIncidentsCore();
        StateChanged?.Invoke();
    }

    /// <summary>
    /// Activa el bypass manual de modo seguro para la sesión de Windows actual. Se guarda en
    /// disco con el identificador de arranque para que el motor (otro proceso) lo respete;
    /// un reinicio cambia el identificador y deja el bypass sin efecto.
    /// </summary>
    public void BypassSafeMode()
    {
        lock (_sync)
        {
            if (!DurableIo.WriteAllTextAtomic(_bypassPath, _sessionToken(), out var error))
                _lastError = error;
            else
                _lastError = "";
        }
        StateChanged?.Invoke();
    }

    /// <summary>Indica si el bypass de modo seguro está activo en la sesión actual.</summary>
    public bool BypassSafeModeActive
    {
        get { lock (_sync) return BypassSafeModeActiveCore(); }
    }

    private bool BypassSafeModeActiveCore()
    {
        try
        {
            if (!File.Exists(_bypassPath)) return false;
            var stored = File.ReadAllText(_bypassPath).Trim();
            return stored.Length > 0 && string.Equals(stored, _sessionToken(), StringComparison.Ordinal);
        }
        catch { return false; }
    }

    /// <summary>Registra el perfil activo actual para detectar cierres o apagados inesperados.</summary>
    public bool MarkProfileActive(string profileId, string gpuId, string driverVersion)
    {
        lock (_sync)
        {
            var record = new ActiveProfileInfo
            {
                ProfileId = profileId,
                GpuId = gpuId,
                DriverVersion = driverVersion,
                StartedUtc = _now(),
                SessionToken = _sessionToken()
            };
            var ok = DurableIo.WriteAllTextAtomic(_activePath, JsonSerializer.Serialize(record, JsonOptions), out var error);
            _lastError = ok ? "" : error;
            return ok;
        }
    }

    /// <summary>Lee el último perfil activo registrado, si lo hay.</summary>
    public bool TryReadActiveProfile(out ActiveProfileInfo? info)
    {
        lock (_sync)
        {
            info = null;
            try
            {
                if (!File.Exists(_activePath)) return false;
                var parsed = JsonSerializer.Deserialize<ActiveProfileInfo>(File.ReadAllText(_activePath), JsonOptions);
                if (parsed is null || string.IsNullOrWhiteSpace(parsed.ProfileId)) return false;
                info = parsed;
                return true;
            }
            catch { return false; }
        }
    }

    /// <summary>Limpia el registro de perfil activo.</summary>
    public void ClearActiveProfile()
    {
        lock (_sync)
        {
            if (!DurableIo.DeleteIfExists(_activePath, out var error)) _lastError = error;
            else _lastError = "";
        }
    }

    /// <summary>
    /// Se llama al iniciar el motor. Si queda un perfil activo de otro arranque de Windows, el
    /// equipo se reinició sin un cierre ordenado: cuenta como incidencia y devuelve true.
    /// </summary>
    public bool RecordUnexpectedShutdown()
    {
        if (!TryReadActiveProfile(out var active) || active is null) return false;
        ClearActiveProfile();
        if (string.Equals(active.SessionToken, _sessionToken(), StringComparison.Ordinal)) return false;
        RecordIncident();
        return true;
    }

    private void RefreshMarkerFieldsCore(out bool exists)
        => RefreshMarkerFieldsCore(out exists, out _);

    private void RefreshMarkerFieldsCore(out bool exists, out StartupMarker? marker)
    {
        marker = null;
        try
        {
            exists = File.Exists(_markerPath);
            if (!exists)
            {
                _markerCorrupt = false;
                ClearBlockedFieldsCore();
                return;
            }
            var json = File.ReadAllText(_markerPath);
            var parsed = JsonSerializer.Deserialize<StartupMarker>(json, JsonOptions);
            if (parsed is null || string.IsNullOrWhiteSpace(parsed.ProfileId))
            {
                _markerCorrupt = true;
                ClearBlockedFieldsCore();
                return;
            }
            marker = parsed;
            _markerCorrupt = false;
            _blockedProfileId = parsed.ProfileId;
            _blockedGpuId = parsed.GpuId;
            _blockedDriverVersion = parsed.DriverVersion;
            _blockedSince = parsed.TimestampUtc;
        }
        catch
        {
            exists = File.Exists(_markerPath);
            _markerCorrupt = exists;
            ClearBlockedFieldsCore();
        }
    }

    private void ClearBlockedFieldsCore()
    {
        _blockedProfileId = null;
        _blockedSince = null;
        _blockedGpuId = null;
        _blockedDriverVersion = null;
    }

    private void DisposeTimerCore()
    {
        var timer = _windowTimer;
        _windowTimer = null;
        timer?.Dispose();
    }

    private void ResetIncidentsCore()
    {
        _incidents = 0;
        if (!DurableIo.DeleteIfExists(_incidentsPath, out var error)) _lastError = error;
        else _lastError = "";
    }

    private int ReadIncidentsFromDisk()
    {
        try
        {
            if (File.Exists(_incidentsPath) && int.TryParse(File.ReadAllText(_incidentsPath), out var incidents))
                return Math.Clamp(incidents, 0, MaxIncidents);
        }
        catch { }
        return 0;
    }

    private static bool IsSafeModeDefault()
    {
        try
        {
            // SM_CLEANBOOT = 0x45: distinto de cero cuando Windows está en modo seguro.
            return NativeMethods.GetSystemMetrics(0x45) != 0;
        }
        catch { return false; }
    }

    /// <summary>Identificador estable del arranque actual de Windows (hora de arranque).</summary>
    internal static string DefaultSessionToken()
    {
        try
        {
            // SystemTimeOfDayInformation = 3.
            var info = new byte[48];
            var status = NativeMethods.NtQuerySystemInformation(3, info, info.Length, out _);
            if (status == 0) return BootToken(info);
        }
        catch { }

        // Respaldo: hora de arranque aproximada (redondeada a 10 minutos).
        var boot = DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);
        return (boot.ToUnixTimeSeconds() / 600).ToString();
    }

    /// <summary>
    /// SYSTEM_TIMEOFDAY_INFORMATION: BootTime en el byte 0 y BootTimeBias en el 32. Al corregir el
    /// reloj, Windows desplaza los dos por igual; restarlos deja un valor fijo durante el arranque.
    /// </summary>
    internal static string BootToken(byte[] timeOfDay)
        => (BitConverter.ToInt64(timeOfDay, 0) - BitConverter.ToInt64(timeOfDay, 32)).ToString();

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            DisposeTimerCore();
        }
    }
}

/// <summary>Marcador persistente de una aplicación de GPU en curso al arrancar.</summary>
public sealed class StartupMarker
{
    public string ProfileId { get; set; } = "";
    public string GpuId { get; set; } = "";
    public string DriverVersion { get; set; } = "";
    public DateTimeOffset TimestampUtc { get; set; }
    public string SessionToken { get; set; } = "";
}

/// <summary>Perfil activo registrado para detectar cierres o apagados inesperados.</summary>
public sealed class ActiveProfileInfo
{
    public string ProfileId { get; set; } = "";
    public string GpuId { get; set; } = "";
    public string DriverVersion { get; set; } = "";
    public DateTimeOffset StartedUtc { get; set; }
    public string SessionToken { get; set; } = "";
}

/// <summary>Escritura atómica con volcado explícito a disco para el estado crítico de GPU.</summary>
internal static class DurableIo
{
    public static bool WriteAllTextAtomic(string path, string content, out string error, string? backupPath = null)
    {
        error = "";
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
            var bytes = Encoding.UTF8.GetBytes(content);
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }
            if (backupPath is not null && File.Exists(path))
                File.Replace(temp, path, backupPath, ignoreMetadataErrors: true);
            else
                File.Move(temp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            try { if (File.Exists(temp)) File.Delete(temp); } catch { }
            return false;
        }
    }

    public static bool DeleteIfExists(string path, out string error)
    {
        error = "";
        try
        {
            if (File.Exists(path)) File.Delete(path);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}

internal static class NativeMethods
{
    [DllImport("user32.dll", SetLastError = false)]
    public static extern int GetSystemMetrics(int nIndex);

    [DllImport("ntdll.dll")]
    public static extern int NtQuerySystemInformation(int systemInformationClass, byte[] systemInformation,
        int systemInformationLength, out int returnLength);
}
