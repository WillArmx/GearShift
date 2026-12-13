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
using ThemeMode = GearShift.Services.ThemeMode;

namespace GearShift.ViewModels;

public sealed partial class MainViewModel
{
    public string DebloatSearchText
    {
        get => _debloatSearchText;
        set
        {
            _debloatSearchText = value ?? "";
            OnPropertyChanged();
            RunOnUI(() => DebloatTweaks.Refresh());
            OnPropertyChanged(nameof(DebloatVisibleCount));
            OnPropertyChanged(nameof(DebloatSelectionSummary));
        }
    }
    public string RevertSearchText
    {
        get => _revertSearchText;
        set
        {
            _revertSearchText = value ?? "";
            OnPropertyChanged();
            RunOnUI(() => RevertibleTweaks.Refresh());
            OnPropertyChanged(nameof(RevertibleVisibleCount));
            OnPropertyChanged(nameof(RevertibleSelectionSummary));
        }
    }

    private static bool MatchesListSearch(Tweak tweak, string search)
    {
        var query = search.Trim();
        if (query.Length == 0) return true;

        return tweak.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || tweak.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || tweak.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (tweak.Notes?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            || tweak.StatusNote.Contains(query, StringComparison.OrdinalIgnoreCase);
    }


    private bool Filter(object obj)
    {
        if (obj is not Tweak t || t.Category == TweakCategory.Debloat)
            return false;

        // Fuera de su versión o build, un ajuste solo permanece si se puede revertir.
        if (!t.IsSupported && !t.IsApplied && !t.HasRestoreData) return false;

        var categoryMatches = SelectedCategory switch
        {
            "Todos" => true,
            "Recomendados" => t.Recommended,
            "Privacidad" => t.Category == TweakCategory.Privacidad,
            "Rendimiento" => t.Category == TweakCategory.Rendimiento,
            "Red" => t.Category == TweakCategory.Red,
            "Gaming" => t.Category == TweakCategory.Gaming,
            "Sistema" => t.Category == TweakCategory.Sistema,
            "Apariencia" => t.Category == TweakCategory.Apariencia,
            _ => true
        };
        if (!categoryMatches) return false;

        if (SelectedRiskFilter != "Todos los niveles"
            && !string.Equals(t.Risk.ToString(), SelectedRiskFilter, StringComparison.OrdinalIgnoreCase))
            return false;

        var query = TweakSearchText.Trim();
        if (query.Length == 0) return true;

        return t.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || t.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
            || t.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
            || (t.Notes?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
            || t.Category.ToString().Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void Tweak_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Tweak.IsSelected))
        {
            OnPropertyChanged(nameof(TweakSelectionSummary));
            OnPropertyChanged(nameof(RevertibleSelectionSummary));
            OnPropertyChanged(nameof(HasTweakSelection));
            OnPropertyChanged(nameof(HasRevertSelection));
            if (sender is Tweak { Category: TweakCategory.Debloat })
            {
                OnPropertyChanged(nameof(DebloatSelectionSummary));
                OnPropertyChanged(nameof(HasDebloatSelection));
            }
        }
        else if (e.PropertyName is nameof(Tweak.IsApplied) or nameof(Tweak.IsStateVerified)
            or nameof(Tweak.HasRestoreData) or nameof(Tweak.CanRevert) or nameof(Tweak.CanApply))
        {
            OnPropertyChanged(nameof(HasTweakSelection));
            OnPropertyChanged(nameof(HasDebloatSelection));
            OnPropertyChanged(nameof(HasRevertSelection));
            OnPropertyChanged(nameof(TweakSummaryShort));
            RunOnUI(() =>
            {
                DebloatTweaks.Refresh();
                RevertibleTweaks.Refresh();
            });
            OnPropertyChanged(nameof(DebloatVisibleCount));
            OnPropertyChanged(nameof(DebloatSelectionSummary));
            OnPropertyChanged(nameof(RevertibleCount));
            OnPropertyChanged(nameof(RevertibleVisibleCount));
            OnPropertyChanged(nameof(RevertibleSelectionSummary));
        }
    }

    /// <summary>
    /// Un ajuste solo entra en la lista si su sistema y su build coinciden: los de Windows 11
    /// aparecen únicamente a partir de la compilación donde funcionan (por ejemplo Recall en 24H2).
    /// </summary>
    private static bool IsTargetSupported(Tweak t, SystemSnapshot s)
    {
        var target = t.Target switch
        {
            WindowsTarget.Windows11Only => s.IsWindows11,
            WindowsTarget.Windows10Only => s.IsWindows10,
            _ => true
        };
        return target && t.MatchesBuild(s.BuildNumber);
    }

    public void SelectRecommended()
    {
        foreach (var t in AllTweaks.Where(t => t.Category != TweakCategory.Debloat))
            t.IsSelected = t.Recommended && t.Risk == RiskLevel.Seguro && t.CanApply && !t.IsAction;
        RunOnUI(() => FilteredTweaks.Refresh());
        AppendLog("TWEAKS recomendados seleccionados. Debloat se gestiona por separado.");
    }

    public void SelectVisibleTweaks()
    {
        foreach (var t in FilteredTweaks.Cast<Tweak>())
            if (t.CanApply) t.IsSelected = true;
        AppendLog("Se marcaron los tweaks visibles que todavía no están aplicados.");
    }

    public void ClearVisibleTweaks()
    {
        foreach (var t in FilteredTweaks.Cast<Tweak>())
            t.IsSelected = false;
        AppendLog("Se limpió la selección de los tweaks visibles.");
    }

    public void ClearSelection()
    {
        foreach (var t in AllTweaks.Where(t => t.Category != TweakCategory.Debloat))
            t.IsSelected = false;
        RunOnUI(() => FilteredTweaks.Refresh());
    }

    public void SelectAllDebloat()
    {
        foreach (var tweak in AllTweaks.Where(t => t.Category == TweakCategory.Debloat))
            tweak.IsSelected = tweak.CanApply;
        AppendLog("Todos los paquetes Debloat disponibles fueron seleccionados.");
    }

    public void ClearDebloatSelection()
    {
        foreach (var tweak in AllTweaks.Where(t => t.Category == TweakCategory.Debloat))
            tweak.IsSelected = false;
        OnPropertyChanged(nameof(DebloatSelectionSummary));
    }

    public void ApplyDebloatProfile(DebloatProfileKind kind)
    {
        var profile = DebloatProfileCatalog.Get(kind);
        ClearDebloatSelection();

        int count = 0;
        foreach (var tweak in AllTweaks.Where(t => t.Category == TweakCategory.Debloat))
        {
            if (!tweak.CanApply || !profile.Includes(tweak)) continue;
            tweak.IsSelected = true;
            count++;
        }

        StatusText = $"Debloat {profile.Name}: {count} operaciones seleccionadas. Revisa la lista antes de ejecutar.";
        AppendLog($"Perfil Debloat '{profile.Name}': {count} operaciones seleccionadas. {profile.Description}");
        OnPropertyChanged(nameof(DebloatSelectionSummary));
    }

    public (int ok, int fail) ApplyDebloatSelected() => ApplySelected(TweakCategory.Debloat);

    public void ApplyProfile(ProfileKind kind)
    {
        var profile = ProfileCatalog.Get(kind);
        foreach (var t in AllTweaks.Where(t => t.Category != TweakCategory.Debloat))
            t.IsSelected = false;

        int count = 0;
        foreach (var t in AllTweaks)
        {
            if (t.Category == TweakCategory.Debloat || !t.CanApply)
                continue;
            if (profile.Includes(t, System)) { t.IsSelected = true; count++; }
        }

        StatusText = $"Perfil {profile.Name}: {count} tweaks seleccionados. Revisa la lista y confirma Aplicar.";
        AppendLog($"Perfil '{profile.Name}': {count} tweaks seleccionados. {profile.Description}");
        RunOnUI(() => FilteredTweaks.Refresh());
    }


    public void CreateRestorePoint()
    {
        BusyProgress = 0; StatusText = LocalizationService.T("Str_Busy_RestorePoint", "Creando punto de restauración…");
        var (ok, msg) = RestorePointService.Create();
        AppendLog($"[RESTAURACIÓN] {(ok ? "OK" : "ERROR")} - {msg}", ok ? LogLevel.Success : LogLevel.Error);
        StatusText = msg;
    }

    /// <summary>Reinicia el shell para que aplique ajustes de apariencia sin reiniciar el equipo.</summary>
    public void RestartExplorer()
    {
        StatusText = "Reiniciando el Explorador...";
        // El reinicio espera hasta 4 s a que Windows relance el shell: se hace fuera del
        // hilo de UI para que la ventana no se congele durante la espera.
        Task.Run(() => _processService.RestartShell())
            .ContinueWith(task =>
            {
                var ok = task.Status == TaskStatus.RanToCompletion && task.Result;
                RunOnUI(() =>
                {
                    AppendLog(ok
                            ? "[EXPLORADOR] Explorador reiniciado; los cambios de apariencia ya están visibles."
                            : "[EXPLORADOR] No se pudo reiniciar el Explorador. Inícialo manualmente desde el Administrador de tareas.",
                        ok ? LogLevel.Success : LogLevel.Warning);
                    StatusText = ok
                        ? "Explorador reiniciado."
                        : "No se pudo reiniciar el Explorador; ábrelo desde el Administrador de tareas.";
                });
            });
    }

    public void ExecuteSystemAction(string tweakId)
    {
        var tweak = _catalogTweaks.FirstOrDefault(t => t.Id == tweakId);
        if (tweak is null) { StatusText = $"Tweak {tweakId} no encontrado."; return; }
        StatusText = $"Ejecutando: {tweak.Name}...";
        var res = _tweakService.Apply(tweak, message => AppendLog(message));
        AppendLog($"[ACCIÓN] {tweak.Name}: {(res.Success ? "OK" : "ERROR")} - {res.Message}",
            res.Success ? LogLevel.Success : LogLevel.Error);
        StatusText = res.Success ? $"Acción completada: {tweak.Name}." : $"Error en acción: {tweak.Name}.";
    }

    // ---------- Inicio de Windows ----------

}
