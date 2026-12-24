using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using GearShift.Models;
using GearShift.Services;
using GearShift.Tweaks;
using L = GearShift.Services.LocalizationService;
using ThemeMode = GearShift.Services.ThemeMode;

namespace GearShift.ViewModels;

public sealed partial class MainViewModel
{
    public long MemoryTotalMb
    {
        get => _memoryTotalMb;
        private set
        {
            _memoryTotalMb = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MemoryCompactText));
            OnPropertyChanged(nameof(MemorySummary));
        }
    }
    public long MemoryAvailableMb
    {
        get => _memoryAvailableMb;
        private set
        {
            _memoryAvailableMb = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MemoryCompactText));
            OnPropertyChanged(nameof(MemorySummary));
        }
    }
    public long MemoryUsedMb { get => _memoryUsedMb; private set { _memoryUsedMb = value; OnPropertyChanged(); } }
    public double MemoryUsedPercent
    {
        get => _memoryUsedPercent;
        private set
        {
            _memoryUsedPercent = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MemoryPressureText));
            OnPropertyChanged(nameof(MemorySummary));
            OnPropertyChanged(nameof(MemoryUsedText));
        }
    }
    public string MemorySummary => L.Tr("{0:N0} MB disponibles de {1:N0} MB ({2:0.#}% en uso)",
        MemoryAvailableMb, MemoryTotalMb, MemoryUsedPercent);
    public string MemoryUsedText => L.Tr("{0:0.#}% en uso", MemoryUsedPercent);
    /// <summary>Versión corta para la tira de indicadores de Inicio.</summary>
    public string MemoryCompactText => L.Tr("{0:N0} de {1:N0} MB libres", MemoryAvailableMb, MemoryTotalMb);
    public string MemoryPressureText => MemoryUsedPercent switch
    {
        >= 90 => L.Tr("Crítica"),
        >= 80 => L.Tr("Alta"),
        >= 60 => L.Tr("Moderada"),
        _ => L.Tr("Holgada")
    };
    public string RamCleanResultText { get => L.Tr(_ramCleanResultText); set { _ramCleanResultText = value; OnPropertyChanged(); } }
    public string CleanResultText { get => L.Tr(_cleanResultText); set { _cleanResultText = value; OnPropertyChanged(); } }
    public string CleanerScanText { get => L.Tr(_cleanerScanText); set { _cleanerScanText = value; OnPropertyChanged(); } }
    public bool HasCleanerScan { get; private set; }

    public void RefreshMemory()
    {
        ApplyMemoryStatus(_memoryService.GetStatus());
        UpdateMemoryHistory();
        _memoryRefreshTicks++;
        // El motor escribe settings.json desde otro proceso: leerlo en el hilo de UI podía
        // esperar al archivo. Se consulta en segundo plano y solo cada 5 tics.
        if (_memoryRefreshTicks % 5 == 0)
        {
            _ = Task.Run(() =>
            {
                if (_settingsService.RefreshLastClean())
                    RunOnUI(() => OnPropertyChanged(nameof(LastCleanText)));
            });
        }
    }

    /// <summary>Enumera procesos en segundo plano para no bloquear la interfaz.</summary>
    public async Task RefreshTopMemoryAsync()
    {
        if (_topMemoryRefreshRunning) return;
        _topMemoryRefreshRunning = true;
        try
        {
            var rows = await Task.Run(() => _processService.TopMemoryConsumers(5));
            TopMemoryProcesses.Clear();
            foreach (var row in rows) TopMemoryProcesses.Add(row);
        }
        catch { }
        finally { _topMemoryRefreshRunning = false; }
    }

    private void ApplyMemoryStatus(MemoryStatus status)
    {
        MemoryTotalMb = status.TotalMb;
        MemoryAvailableMb = status.AvailableMb;
        MemoryUsedMb = status.UsedMb;
        MemoryUsedPercent = status.UsedPercent;
        OnPropertyChanged(nameof(MemorySummary));
        OnPropertyChanged(nameof(MemoryPressureText));
    }

    private void UpdateMemoryHistory()
    {
        _memoryHistory.Add(Math.Clamp(MemoryUsedPercent, 0, 100));
        while (_memoryHistory.Count > 60) _memoryHistory.RemoveAt(0);

        const double width = 560;
        const double height = 120;
        var points = new PointCollection();
        if (_memoryHistory.Count == 1)
        {
            var y = height - _memoryHistory[0] / 100.0 * height;
            points.Add(new Point(0, y));
            points.Add(new Point(width, y));
        }
        else
        {
            for (int i = 0; i < _memoryHistory.Count; i++)
            {
                var x = i * width / Math.Max(1, _memoryHistory.Count - 1);
                var y = height - _memoryHistory[i] / 100.0 * height;
                points.Add(new Point(x, y));
            }
        }

        MemoryHistoryPoints = points;
        OnPropertyChanged(nameof(MemoryHistoryPoints));

        // Área rellena bajo la curva: los mismos puntos más las esquinas inferiores.
        var area = new PointCollection(points);
        if (area.Count > 0)
        {
            area.Add(new Point(width, height));
            area.Add(new Point(0, height));
        }
        MemoryHistoryAreaPoints = area;
        OnPropertyChanged(nameof(MemoryHistoryAreaPoints));
        MemoryHistorySummary = _memoryHistory.Count == 0
            ? "Recopilando muestras..."
            : L.Tr("{0} muestras · pico {1:0.#}%", _memoryHistory.Count, _memoryHistory.Max());
        OnPropertyChanged(nameof(MemoryHistorySummary));
    }

    private HashSet<string>? CustomGameSet()
        => Settings.CustomTurboExecutables.Count > 0
            ? new HashSet<string>(Settings.CustomTurboExecutables, StringComparer.OrdinalIgnoreCase)
            : null;

    public async void CleanMemoryNow()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "Analizando y limpiando procesos secundarios...";

        try
        {
            var customGames = CustomGameSet();
            var result = await Task.Run(() => _memoryService.Clean(customGameExecutables: customGames));
            ApplyMemoryStatus(result.status);
            UpdateMemoryHistory();
            if (!result.gameDetected) await RefreshTopMemoryAsync();

            var standby = result.standbyPurged ? L.Tr("Standby purgada") : L.Tr("Standby conservada");
            if (result.detectionFailed)
            {
                RamCleanResultText = "Limpieza omitida: no se pudo verificar la protección de procesos.";
                AppendLog(L.Tr("[RAM] Limpieza omitida: no se pudo verificar la protección de procesos."), LogLevel.Warning);
                StatusText = "Limpieza omitida: no se pudo validar la protección de procesos.";
                return;
            }

            if (result.gameDetected)
            {
                RamCleanResultText = L.Tr("{0} MB liberados · {1} procesos ajustados · juego protegido · {2}.",
                    result.recoveredMb, result.trimmedProcesses, standby);
                AppendLog(L.Tr("[RAM] {0} MB recuperados; {1} procesos secundarios ajustados; juego protegido. {2}.",
                        result.recoveredMb, result.trimmedProcesses, standby), LogLevel.Success);
                StatusText = L.Tr("Memoria optimizada con el juego protegido: {0} MB liberados.", result.recoveredMb);
                return;
            }

            RamCleanResultText = L.Tr("{0} MB liberados · {1} procesos ajustados · {2} protegidos · {3}.",
                result.recoveredMb, result.trimmedProcesses, result.protectedProcesses, standby);
            AppendLog(L.Tr("[RAM] {0} MB recuperados; {1} procesos ajustados; {2} protegidos. {3}.",
                    result.recoveredMb, result.trimmedProcesses, result.protectedProcesses, standby), LogLevel.Success);
            StatusText = L.Tr("Memoria liberada: {0} MB. {1}.", result.recoveredMb, standby);
        }
        catch (Exception ex)
        {
            StatusText = "No se pudo completar la limpieza de memoria.";
            AppendLog(L.Tr("[RAM] Error: {0}", ex.Message), LogLevel.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task PurgeStandbyAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "Purgando la lista Standby...";

        try
        {
            var customGames = CustomGameSet();
            var result = await Task.Run(() => _memoryService.PurgeStandby(customGames));
            // La tarjeta del vigilante muestra sus propias cifras y su propio mensaje:
            // tras una purga manual deben reflejar el estado real, igual que en la automática.
            var snapshot = await Task.Run(StandbyListService.GetMemoryListSnapshot);
            ApplyMemoryStatus(result.status);
            StandbySnapshot = snapshot;
            UpdateMemoryHistory();
            RamCleanResultText = result.gameDetected
                ? "Purga cancelada: hay un juego abierto."
                : result.detectionFailed
                    ? "Purga cancelada: no se pudo verificar la protección."
                    : result.standbyPurged
                        ? L.Tr("{0} MB liberados al purgar Standby.", result.recoveredMb)
                        : "No se pudo purgar Standby. Ejecuta GearShift como administrador.";
            StandbyActionText = RamCleanResultText;
            AppendLog(RamCleanResultText, result.standbyPurged ? LogLevel.Success : LogLevel.Warning);
            StatusText = RamCleanResultText;
        }
        catch (Exception ex)
        {
            StatusText = "No se pudo purgar la lista Standby.";
            AppendLog(L.Tr("[RAM] Error al purgar Standby: {0}", ex.Message), LogLevel.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------- Procesos ----------

    public async void ScanCleanerNow()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "Analizando archivos y cachés...";

        try
        {
            var settings = Settings;
            var scan = await Task.Run(() => _cleanerService.Scan(settings));
            ApplyCleanerScan(scan);
            AppendLog(L.Tr("[LIMPIADOR] Análisis: {0} elementos, {1} recuperables.", scan.TotalItems, scan.TotalSizeText));
            StatusText = L.Tr("Análisis completado: {0} recuperables.", scan.TotalSizeText);
        }
        catch (Exception ex)
        {
            StatusText = "No se pudo analizar el espacio recuperable.";
            AppendLog(L.Tr("[LIMPIADOR] Error de análisis: {0}", ex.Message), LogLevel.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ApplyCleanerScan(CleanScanResult scan)
    {
        HasCleanerScan = true;
        OnPropertyChanged(nameof(HasCleanerScan));
        CleanerCategories.Clear();
        foreach (var category in scan.Categories) CleanerCategories.Add(category);
        CleanerScanText = scan.TotalItems == 0 && scan.TotalBytes == 0
            ? "No hay elementos que limpiar con la selección actual."
            : L.Tr("{0:N0} elementos · {1} recuperables.", scan.TotalItems, scan.TotalSizeText);
    }

    public async void CleanNow()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "Limpiando archivos y caché...";

        try
        {
            var settings = Settings;
            var customGames = CustomGameSet();
            var (result, scan) = await Task.Run(() =>
            {
                var clean = _cleanerService.Clean(settings, customGames);
                return (clean, _cleanerService.Scan(settings));
            });
            // Solo se escribe esa marca: un guardado completo pisaría los cambios del motor.
            ApplyCleanerScan(scan);
            CleanResultText = L.Tr("{0} elementos · {1}\n{2}", result.Items, result.SizeText, result.Details);
            OnPropertyChanged(nameof(LastCleanText));
            if (result.Skipped)
            {
                StatusText = result.Details;
                AppendLog(L.Tr("[LIMPIADOR] {0}", result.Details), LogLevel.Info);
                return;
            }

            var cleanUtc = DateTime.UtcNow;
            settings.LastCleanUtc = cleanUtc;
            await Task.Run(() => _settingsService.UpdateLastCleanUtc(cleanUtc));
            OnPropertyChanged(nameof(LastCleanText));
            AppendLog(L.Tr("[LIMPIADOR] {0} elementos, {1}.", result.Items, result.SizeText),
                result.Items > 0 ? LogLevel.Success : LogLevel.Info);
            StatusText = L.Tr("Limpieza completada: {0} elementos ({1}).", result.Items, result.SizeText);
        }
        catch (Exception ex)
        {
            StatusText = "No se pudo completar la limpieza.";
            AppendLog(L.Tr("[LIMPIADOR] Error: {0}", ex.Message), LogLevel.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Limpieza rápida de temporales desde Inicio, con el mismo motor que el Limpiador.</summary>
    public async Task QuickCleanTempAsync()
    {
        if (IsBusy)
        {
            // Sin este aviso, pulsar durante el escaneo inicial no daba ninguna señal.
            StatusText = "Espera a que termine la tarea en curso para limpiar los temporales.";
            return;
        }
        IsBusy = true;
        StatusText = "Limpiando archivos temporales...";

        try
        {
            var customGames = CustomGameSet();
            var result = await Task.Run(() => _cleanerService.CleanTempOnly(customGames));
            CleanResultText = L.Tr("{0} elementos · {1}\n{2}", result.Items, result.SizeText, result.Details);
            if (result.Skipped)
            {
                StatusText = result.Details;
                AppendLog(L.Tr("[LIMPIADOR] {0}", result.Details), LogLevel.Info);
                return;
            }
            AppendLog(L.Tr("[LIMPIADOR] Temporales: {0} elementos, {1}.", result.Items, result.SizeText),
                result.Items > 0 ? LogLevel.Success : LogLevel.Info);
            StatusText = L.Tr("Temporales limpiados: {0} elementos ({1}).", result.Items, result.SizeText);
        }
        catch (Exception ex)
        {
            StatusText = "No se pudieron limpiar los temporales.";
            AppendLog(L.Tr("[LIMPIADOR] Error al limpiar temporales: {0}", ex.Message), LogLevel.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    // ---------- Apariencia ----------

}
