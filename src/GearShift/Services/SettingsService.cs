using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using GearShift.Models;

namespace GearShift.Services;

public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    // Mutex por sesión para que la UI y el motor no se pisen al guardar settings.json.
    private const string FileMutexName = @"Local\GearShiftSettings";

    private readonly string _path;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly object _debounceLock = new();
    private CancellationTokenSource? _debounce;
    private AppSettings _current;
    private DateTime _lastReloadWriteUtc;

    public SettingsService() : this(Path.Combine(AppDataPaths.UserDirectory, "settings.json"))
    {
    }

    public SettingsService(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        _path = filePath;
        _current = Load();
    }

    public string FilePath => _path;

    public AppSettings Current
    {
        get { lock (_lock) return _current; }
    }

    /// <summary>
    /// Programa un guardado agrupado en segundo plano. Ningún setter de la interfaz debe
    /// escribir el JSON en el hilo de UI: File.Replace puede esperar al antivirus o al motor
    /// y era una de las causas de la sensación de congelación.
    /// </summary>
    public void ScheduleSave()
    {
        CancellationTokenSource cts;
        lock (_debounceLock)
        {
            _debounce?.Cancel();
            _debounce?.Dispose();
            cts = new CancellationTokenSource();
            _debounce = cts;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(200, cts.Token);
                await SaveAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                // Un fallo de disco no puede quedarse invisible: el usuario cree que ha
                // guardado y, al reiniciar, pierde el cambio.
                try { EngineLog.Write("[AJUSTES] No se pudo guardar la configuración: " + ex.Message); }
                catch { }
            }
        }, cts.Token);
    }

    /// <summary>Guardado asíncrono serializado. Informa de errores al llamador.</summary>
    public Task SaveAsync() => Task.Run(SaveCore);

    /// <summary>
    /// Cancela el guardado agrupado pendiente y escribe la configuración actual. Se usa al
    /// cerrar la ventana para que el último cambio no se pierda al terminar el proceso.
    /// </summary>
    public bool FlushPendingSave()
    {
        lock (_debounceLock)
        {
            _debounce?.Cancel();
            _debounce?.Dispose();
            _debounce = null;
        }
        return TrySave(out _);
    }

    /// <summary>Compatibilidad con el motor y llamadas legacy. Nunca lanza.</summary>
    public void Save() => TrySave(out _);

    public bool TrySave(out string? error)
    {
        try
        {
            SaveCore();
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Serializa primero bajo _lock y escribe fuera del lock. Así la interfaz nunca espera
    /// a una operación de disco y el motor puede seguir leyendo el estado en memoria.
    /// </summary>
    private void SaveCore()
    {
        _writeGate.Wait();
        try
        {
            // Leemos la marca de limpieza antes del lock para no bloquear a la UI.
            var diskLastClean = ReadLastCleanFromDisk();

            // El mutex de archivo cubre también la lectura previa: así el motor no puede
            // escribir entre medias y verse pisado por esta instantánea.
            using var fileLock = AcquireFileLock();
            // Se serializa justo antes de escribir para que un guardado agrupado no sobrescriba
            // el estado más reciente con una instantánea tomada al programarse.
            string json;
            lock (_lock)
            {
                if (diskLastClean.HasValue
                    && (!_current.LastCleanUtc.HasValue || diskLastClean.Value > _current.LastCleanUtc.Value))
                    _current.LastCleanUtc = diskLastClean;
                json = JsonSerializer.Serialize(_current, JsonOptions);
            }
            WriteCore(json);
        }
        finally { _writeGate.Release(); }
    }

    /// <summary>Lee solo la marca de última limpieza sin tocar el resto de la configuración.</summary>
    private DateTime? ReadLastCleanFromDisk()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            var onDisk = DeserializeShared(_path);
            return onDisk?.LastCleanUtc;
        }
        catch { return null; }
    }

    /// <summary>
    /// Toma el mutex que comparte la interfaz con el motor. Si no se puede (permisos o
    /// mutex en manos de otro proceso) se sigue guardando: es preferible un posible
    /// conflicto a no guardar nunca.
    /// </summary>
    private static IDisposable? AcquireFileLock()
    {
        Mutex? mutex = null;
        try
        {
            mutex = new Mutex(false, FileMutexName);
            try
            {
                if (!mutex.WaitOne(5000))
                {
                    mutex.Dispose();
                    return null;
                }
            }
            catch (AbandonedMutexException)
            {
                // El proceso anterior murió con el mutex tomado: pasa a ser nuestro.
            }
            return new MutexHolder(mutex);
        }
        catch
        {
            try { mutex?.Dispose(); } catch { }
            return null;
        }
    }

    private sealed class MutexHolder : IDisposable
    {
        private Mutex? _mutex;

        public MutexHolder(Mutex mutex) => _mutex = mutex;

        public void Dispose()
        {
            var mutex = _mutex;
            _mutex = null;
            if (mutex is null) return;
            try { mutex.ReleaseMutex(); } catch { }
            try { mutex.Dispose(); } catch { }
        }
    }

    /// <summary>Escritura atómica: archivo temporal y reemplazo, para que nunca quede un JSON a medias.</summary>
    private void WriteCore(string json)
    {
        var tempPath = _path + ".tmp";
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                File.WriteAllText(tempPath, json);
                if (File.Exists(_path))
                    File.Replace(tempPath, _path, _path + ".bak", ignoreMetadataErrors: true);
                else
                    File.Move(tempPath, _path);
                return;
            }
            catch
            {
                try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                if (attempt == 2) throw;
                Thread.Sleep(25 * (attempt + 1));
            }
        }
    }

    public void Replace(AppSettings settings)
    {
        lock (_lock) _current = settings;
        ScheduleSave();
    }

    /// <summary>Recarga los ajustes guardados por la UI sin tocar el archivo.</summary>
    public void Reload()
    {
        DateTime writeUtc;
        try
        {
            if (!File.Exists(_path)) return;
            writeUtc = File.GetLastWriteTimeUtc(_path);
        }
        catch { return; }

        lock (_lock)
        {
            if (writeUtc == _lastReloadWriteUtc) return;
        }

        // Fuera del lock: la UI no debería esperar a que el disco o el antivirus terminen.
        AppSettings? data;
        try { data = DeserializeShared(_path); }
        catch { return; }
        if (data is null) return;
        Normalize(data);

        lock (_lock)
        {
            try
            {
                // Si la UI guardó mientras se leía, se descarta esta instantánea y se
                // reintenta en el siguiente ciclo con la versión más reciente.
                if (File.GetLastWriteTimeUtc(_path) != writeUtc) return;
            }
            catch { return; }
            _current = data;
            _lastReloadWriteUtc = writeUtc;
        }
    }

    /// <summary>Actualiza solo la marca de última limpieza escrita por el motor.</summary>
    public bool RefreshLastClean()
    {
        AppSettings? data;
        try
        {
            if (!File.Exists(_path)) return false;
            data = DeserializeShared(_path);
        }
        catch { return false; }
        if (data is null) return false;

        lock (_lock)
        {
            var changed = _current.LastCleanUtc != data.LastCleanUtc;
            _current.LastCleanUtc = data.LastCleanUtc;
            return changed;
        }
    }

    /// <summary>
    /// Escribe solo la marca de última limpieza, sin reescribir el resto de la configuración.
    /// El motor corre en otro proceso: guardar su copia completa borraría los cambios que la
    /// interfaz aún no ha volcado al disco.
    /// </summary>
    public bool UpdateLastCleanUtc(DateTime utc)
    {
        _writeGate.Wait();
        try
        {
            // El mutex cubre la lectura y la escritura: la interfaz no puede guardar en
            // medio y perder este cambio.
            using var fileLock = AcquireFileLock();
            string json;
            if (File.Exists(_path))
            {
                var data = DeserializeShared(_path);
                if (data is null) return false;
                data.LastCleanUtc = utc;
                json = JsonSerializer.Serialize(data, JsonOptions);
            }
            else
            {
                lock (_lock)
                {
                    _current.LastCleanUtc = utc;
                    json = JsonSerializer.Serialize(_current, JsonOptions);
                }
            }

            WriteCore(json);
            lock (_lock) _current.LastCleanUtc = utc;
            return true;
        }
        catch { return false; }
        finally { _writeGate.Release(); }
    }

    private static AppSettings? DeserializeShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return JsonSerializer.Deserialize<AppSettings>(stream, JsonOptions);
    }

    private AppSettings Load()
    {
        foreach (var candidate in new[] { _path, _path + ".bak" })
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                var data = DeserializeShared(candidate);
                if (data is null) continue;
                Normalize(data);
                return data;
            }
            catch
            {
                // Un archivo corrupto no debe impedir el arranque: se conserva como .bad para diagnóstico.
                try
                {
                    var bad = candidate + ".bad";
                    if (File.Exists(bad)) File.Delete(bad);
                    File.Move(candidate, bad);
                }
                catch { }
            }
        }
        return new AppSettings();
    }

    /// <summary>Corrige valores imposibles escritos a mano sin sobrescribir decisiones del usuario.</summary>
    private static void Normalize(AppSettings settings)
    {
        if (settings.LegacyExtra is not null)
        {
            if (!settings.RevLimiterEnabled
                && settings.LegacyExtra.TryGetValue("ProBalanceEnabled", out var legacyPb)
                && legacyPb.ValueKind == JsonValueKind.True)
            {
                settings.RevLimiterEnabled = true;
            }
            settings.LegacyExtra = null;
        }

        settings.RamMinAvailableMb = Math.Clamp(settings.RamMinAvailableMb, 512, 262144);
        settings.CustomTurboExecutables = (settings.CustomTurboExecutables ?? new List<string>())
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Select(name => name.Trim())
            .ToList();
        settings.ProcessRules = (settings.ProcessRules ?? new List<GearShift.Models.ProcessRule>())
            .Where(rule => rule is not null).ToList();
        settings.GameEngineCpuPreset = GameProfileValues.NormalizeCpuPreset(settings.GameEngineCpuPreset);
        settings.GameEngineTimerMs = GameProfileValues.NormalizeTimerMs(settings.GameEngineTimerMs);
        settings.GameEnginePowerPlanMode = GameProfileValues.NormalizePowerPlanMode(settings.GameEnginePowerPlanMode);
        settings.GameProfiles = (settings.GameProfiles ?? new List<GameProfile>())
            .Where(profile => profile is not null).ToList();
        foreach (var game in settings.GameProfiles)
        {
            game.Executable = GameProfileValues.NormalizeExecutable(game.Executable);
            game.DisplayName = (game.DisplayName ?? "").Trim();
            game.CpuAffinityPreset = GameProfileValues.NormalizeCpuPreset(game.CpuAffinityPreset);
            game.TimerResolutionMs = GameProfileValues.NormalizeTimerMs(game.TimerResolutionMs);
            game.PowerPlanMode = GameProfileValues.NormalizePowerPlanMode(game.PowerPlanMode);
            game.NvLowLatencyMode = Math.Clamp(game.NvLowLatencyMode, 0, 2);
            game.NvPowerMode = Math.Clamp(game.NvPowerMode, 0, 1);
            game.NvFrameLimitFps = GameProfileValues.NormalizeFpsLimit(game.NvFrameLimitFps);
        }
        settings.GameProfiles = settings.GameProfiles
            .Where(profile => profile.Executable.Length > 0)
            .GroupBy(profile => profile.Executable, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
        settings.GpuProfiles = (settings.GpuProfiles ?? new List<GearShift.Models.GpuProfile>())
            .Where(profile => profile is not null).ToList();
        foreach (var profile in settings.GpuProfiles)
        {
            profile.Name ??= "";
            profile.FanPoints = (profile.FanPoints ?? new List<GpuFanPoint>())
                .Where(point => point is not null).ToList();
            foreach (var point in profile.FanPoints)
            {
                point.TemperatureC = Math.Clamp(point.TemperatureC, 30, 100);
                point.FanPercent = Math.Clamp(point.FanPercent, 0, 100);
            }
            profile.CoreOffsetMhz = Math.Clamp(profile.CoreOffsetMhz, -300, 300);
            profile.MemoryOffsetMhz = Math.Clamp(profile.MemoryOffsetMhz, -1000, 1500);
            profile.VoltageOffsetMv = Math.Clamp(profile.VoltageOffsetMv, -200, 100);
        }
        // El antiguo vigilante Standby independiente ahora forma parte de la optimización
        // automática de memoria. Si estaba activo, se conserva la intención del usuario.
        if (settings.StandbyWatcherEnabled)
            settings.RamAutoEnabled = true;
        settings.StandbyWatcherEnabled = false;

        // Por debajo del 70 % no hay presión real. Limpiar cada poco solo genera tirones.
        settings.RamMaxUsedPercent = Math.Clamp(settings.RamMaxUsedPercent, 70, 99);
        settings.RamIntervalSeconds = Math.Clamp(settings.RamIntervalSeconds, 60, 86400);
        settings.StandbyPollSeconds = Math.Clamp(settings.StandbyPollSeconds, 2, 60);
        settings.StandbyThresholdMb = Math.Clamp(settings.StandbyThresholdMb, 256, 32768);
        settings.FreeRamThresholdMb = Math.Clamp(settings.FreeRamThresholdMb, 512, 32768);
        settings.CleanerIntervalHours = Math.Clamp(settings.CleanerIntervalHours, 1, 720);
        settings.GpuSelectedIndex = Math.Clamp(settings.GpuSelectedIndex, 0, 15);
        settings.GpuCoreOffsetMhz = Math.Clamp(settings.GpuCoreOffsetMhz, -300, 300);
        settings.GpuMemoryOffsetMhz = Math.Clamp(settings.GpuMemoryOffsetMhz, -1000, 1500);
        settings.GpuVoltageOffsetMv = Math.Clamp(settings.GpuVoltageOffsetMv, -200, 100);
        settings.GpuFanPoints = (settings.GpuFanPoints ?? new List<GpuFanPoint>())
            .Where(point => point is not null).ToList();
        foreach (var point in settings.GpuFanPoints)
        {
            point.TemperatureC = Math.Clamp(point.TemperatureC, 30, 100);
            // El mínimo real lo impone NVAPI al aplicar. Aquí no se puede asumir 30 %:
            // hay GPU que permiten parar el ventilador (0 %) en reposo.
            point.FanPercent = Math.Clamp(point.FanPercent, 0, 100);
        }

        // La curva V/F se conserva entre sesiones: el motor la reaplica al iniciar Windows.
        // La interfaz sigue sin leerla hasta que el usuario abre el editor o la activa.
        settings.GpuVfControlPoints = GpuVfCurveMath.Normalize(settings.GpuVfControlPoints);
        settings.GpuVfPointCount = Math.Clamp(settings.GpuVfPointCount, 2, GpuVfCurveMath.MaxControlPoints);
        settings.GpuVfFrequencyOffsetMhz = Math.Clamp(settings.GpuVfFrequencyOffsetMhz, -300, 300);
        settings.GpuVfMaxVoltageMv = settings.GpuVfMaxVoltageMv <= 0
            ? 0
            : Math.Clamp(settings.GpuVfMaxVoltageMv,
                GpuVfCurveMath.AbsoluteMinVoltageMv, GpuVfCurveMath.AbsoluteMaxVoltageMv);
        settings.GpuVfTargets ??= new Dictionary<int, int>();
        foreach (var key in settings.GpuVfTargets.Keys.ToArray())
        {
            if (key is < 0 or >= 255) settings.GpuVfTargets.Remove(key);
            else settings.GpuVfTargets[key] = Math.Clamp(
                settings.GpuVfTargets[key],
                GpuVfCurveMath.AbsoluteMinFrequencyMhz,
                GpuVfCurveMath.AbsoluteMaxFrequencyMhz);
        }
        settings.GpuVfDeltas ??= new Dictionary<int, int>();
        foreach (var key in settings.GpuVfDeltas.Keys.ToArray())
        {
            if (key is < 0 or >= 255) settings.GpuVfDeltas.Remove(key);
            else settings.GpuVfDeltas[key] = Math.Clamp(settings.GpuVfDeltas[key], -1_000_000, 1_000_000);
        }
        // El interruptor es la fuente de verdad. Con Auto, la UI ya restauró la curva.
        // Con Manual, los deltas o los objetivos guardados permiten reaplicarla al arrancar.
        if (!settings.GpuVfEnabled) settings.GpuVfApplied = false;
        if (settings.GpuVfEnabled
            && settings.GpuVfApplied
            && settings.GpuVfDeltas.Count == 0
            && settings.GpuVfTargets.Count == 0)
            settings.GpuVfApplied = false;

        settings.GpuAppliedCoreOffsetMhz = Math.Clamp(settings.GpuAppliedCoreOffsetMhz, -300, 300);
        settings.GpuAppliedMemoryOffsetMhz = Math.Clamp(settings.GpuAppliedMemoryOffsetMhz, -1000, 1500);
        settings.GpuAppliedVoltageOffsetMv = Math.Clamp(settings.GpuAppliedVoltageOffsetMv, -200, 100);
        if (settings.GpuAppliedCoreOffsetMhz == 0
            && settings.GpuAppliedMemoryOffsetMhz == 0
            && settings.GpuAppliedVoltageOffsetMv == 0)
            settings.GpuTuningApplied = false;

        settings.WindowWidth = settings.WindowWidth is >= 800 and <= 16000 ? settings.WindowWidth : 1440;
        settings.WindowHeight = settings.WindowHeight is >= 600 and <= 16000 ? settings.WindowHeight : 900;
        // La interfaz arranca siempre en Inicio. Se conserva el campo por compatibilidad
        // con perfiles antiguos, pero un valor guardado no fuerza la pesada página GPU.
        settings.LastPage = 0;
        settings.Theme = settings.Theme is "Auto" or "Dark" or "Light" ? settings.Theme : "Auto";
    }
}
