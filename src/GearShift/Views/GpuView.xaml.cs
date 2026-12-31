using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GearShift.Models;
using GearShift.Services;
using GearShift.ViewModels;
using GearShift.Views.Controls;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views;

public partial class GpuView : UserControl, IPageActions
{
    private const int MaxVfPoints = 64;
    private const int VfFrequencyStepMhz = 15;
    private const int FixedFanPointCount = 6;
    private const int FanMinTempGapC = 3;

    private readonly Dictionary<int, GpuVfPoint> _vfBase = new();
    private readonly Dictionary<int, int> _vfApplied = new();
    private readonly ObservableCollection<GpuVfControlPoint> _vfControlPoints = new();
    private readonly HashSet<GpuFanPoint> _hookedFanPoints = new();
    private readonly HashSet<GpuVfControlPoint> _hookedVfPoints = new();
    private List<CurveGraph.GraphPoint> _manualFanPoints = new();
    private int _selectedFanIndex = -1;
    private bool _manualVfOverride;
    private bool _syncingGraph;
    private bool _syncingVfPoint;
    private bool _syncingVfLimit;
    private bool _syncingFanText;
    private bool _hooksAttached;
    private bool _vmHooked;
    private string _vfReadFailure = "";

    public GpuView()
    {
        InitializeComponent();

        FanGraph.PointToolTipFormatter = p => L.Tr("{0:0} °C  ->  {1:0} % de ventilador", p.X, p.Y);
        VfGraph.PointToolTipFormatter = p => $"{p.X:0} mV  ->  {p.Y:0} MHz";
        FanGraph.XAxisFormatter = v => $"{v:0} °C";
        FanGraph.YAxisFormatter = v => $"{v:0} %";
        VfGraph.XAxisFormatter = v => $"{v:0} mV";
        VfGraph.YAxisFormatter = v => $"{v:0} MHz";

        Loaded += GpuView_Loaded;
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private async void GpuSubTab_Changed(object sender, RoutedEventArgs e)
    {
        if (GpuMainPanel is null || GpuDrsPanel is null) return;
        GpuMainPanel.Visibility = TabTelemetryVf.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        GpuDrsPanel.Visibility = TabNvDrs.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (TabNvDrs.IsChecked == true && Vm is { } vm && !vm.NvDrsSettings.Available)
            await vm.LoadNvDrsAsync();
    }

    private async void LoadDrs_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.LoadNvDrsAsync();
    }

    private async void ApplyDrs_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.ApplyNvDrsAsync();
    }

    private async void RestorePrevDrs_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RestorePreviousNvDrsAsync();
    }

    private async void RestoreDrs_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        var confirm = ThemedMessageBox.Show(
            L.Tr("Esto restaurará a valores de fábrica TODOS los perfiles del Panel de Control de NVIDIA, incluidos perfiles por juego.\n\n¿Continuar?"),
            L.Tr("Restaurar perfiles NVIDIA"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirm == MessageBoxResult.Yes) await vm.RestoreNvDrsDefaultsAsync();
    }

    public void FocusSearch() { }
    public bool ClearFilters() => false;

    private void GpuView_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_hooksAttached)
        {
            FanGraph.PointsChanged += FanGraph_PointsChanged;
            FanGraph.SelectedPointChanged += FanGraph_SelectedPointChanged;
            FanGraph.ValueEditRequested += FanGraph_ValueEditRequested;
            FanGraph.FlattenRightRequested += FanGraph_FlattenRightRequested;
            FanGraph.ApplyRequested += FanGraph_ApplyRequested;
            VfGraph.PointsChanged += VfGraph_PointsChanged;
            VfGraph.ValueEditRequested += VfGraph_ValueEditRequested;
            VfGraph.OffsetEditRequested += VfGraph_OffsetEditRequested;
            VfGraph.FlattenRightRequested += VfGraph_FlattenRightRequested;
            VfGraph.LockToggleRequested += VfGraph_LockToggleRequested;
            VfGraph.ApplyRequested += VfGraph_ApplyRequested;
            _hooksAttached = true;
        }
        if (!_vmHooked && Vm is { } vm)
        {
            vm.GpuVfCurveUpdated += Vm_GpuVfCurveUpdated;
            vm.PropertyChanged += Vm_PropertyChanged;
            _vmHooked = true;
            if (vm.GpuVfReadFailed)
                _vfReadFailure = vm.GpuVfStatusText;
        }
        SyncFanGraph();
        SyncVfGraph();
        RecordTelemetry();
        Vm?.RefreshGpuStartupStatus();

    }

    private void Vm_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.GpuStatus))
        {
            RecordTelemetry();
        }
        else if (e.PropertyName == nameof(MainViewModel.GpuFanCurveEnabled))
        {
            SyncFanGraph();
        }
        else if (e.PropertyName == nameof(MainViewModel.GpuFanCapabilityText))
        {
            FanGraph.SetBackground(null);
        }
        else if (e.PropertyName == nameof(MainViewModel.GpuVfEnabled))
        {
            VfGraph.IsAutomatic = Vm?.GpuVfEnabled != true;
            SyncVfGraph();
        }
        else if (e.PropertyName == nameof(MainViewModel.GpuVfFrequencyOffsetMhz))
        {
            ConfigureVfGraphBounds();
            RedrawVfGraph();
            UpdateVfStatusText();
        }
        else if (e.PropertyName == nameof(MainViewModel.GpuVfMaxVoltageMv))
        {
            UpdateVfLimitState();
            UpdateVfMaxVoltageSelector();
            RedrawVfGraph();
            UpdateVfStatusText();
        }
        else if (e.PropertyName == nameof(MainViewModel.GpuVfStatusText))
        {
            if (Vm?.GpuVfReadFailed == true && !string.IsNullOrWhiteSpace(Vm.GpuVfStatusText))
                _vfReadFailure = Vm.GpuVfStatusText;
        }
        else if (e.PropertyName == nameof(MainViewModel.IsBusy))
        {
            // El escaneo inicial puede terminar después de abrir la página: sin esto los
            // controles se quedaban deshabilitados hasta el siguiente cambio de GPU.
            UpdateControlStates();
            UpdateVfLimitState();
            SyncFanGraph();
        }
    }

    private void Vm_GpuVfCurveUpdated() => SyncVfGraph();

    private void RecordTelemetry()
    {
        if (Vm is not { } vm || GpuHistory is null) return;
        var status = vm.GpuStatus;
        GpuHistory.AddSample(status.IsAvailable, status.TemperatureC, status.FanPercent);
    }

    public async Task RefreshAsync()
    {
        if (Vm is { } vm) await vm.RefreshGpuAsync();
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.RefreshGpuAsync();
    }

    private async void ApplyFan_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { } vm) await vm.ApplyFanCurveNowAsync();
    }

    private void SyncFanGraph()
    {
        if (Vm is null) return;
        _syncingGraph = true;
        try
        {
            // Nunca se dibuja una curva de referencia inventada: solo los puntos reales del
            // usuario (modo manual) o nada (modo automático, gestiona el controlador).
            FanGraph.SetBackground(null);
            _manualFanPoints = Vm.GpuFanPoints
                .Select((p, i) => new CurveGraph.GraphPoint(p.TemperatureC, p.FanPercent, i)).ToList();
            var manualMode = Vm.GpuFanCurveEnabled;
            FanGraph.IsEditable = manualMode;
            FanGraph.IsAutomatic = !manualMode;
            if (!manualMode) _selectedFanIndex = -1;
            FanGraph.SetPoints(manualMode ? _manualFanPoints : Enumerable.Empty<CurveGraph.GraphPoint>());

            // La línea se dibuja con el comportamiento efectivo exacto (FanCurvePolicy.
            // EffectiveCurve): 100 % forzado desde 83 °C y detención de la curva a 90 °C.
            // Así la gráfica muestra lo que el controlador hace de verdad, no solo los
            // puntos del usuario: no hay ningún mínimo global desde 55 °C.
            FanGraph.SetPreviewCurve(manualMode
                ? FanCurvePolicy.EffectiveCurve(
                        Vm.GpuFanPoints.Select(p => new GpuFanPoint(p.TemperatureC, p.FanPercent)).ToList(),
                        FanMinPercent(),
                        (int)Math.Ceiling(FanGraph.XMin))
                    .Select(p => new CurveGraph.GraphPoint(p.TemperatureC, p.FanPercent))
                    .ToList()
                : null);

            // El marcador en vivo (temperatura y % de ventilador) se enlaza en XAML.
            HookFanPointNotifications();
        }
        finally { _syncingGraph = false; }
    }

    /// <summary>Giro mínimo que impone el controlador en esta GPU (0 si puede parar en reposo).</summary>
    private int FanMinPercent()
        => Vm is null ? 0 : Vm.GpuStatus.CanStopFanAtIdle ? 0 : Math.Max(0, Vm.GpuStatus.FanMinimumLevel);

    private void HookFanPointNotifications()
    {
        foreach (var old in _hookedFanPoints.ToList()) old.PropertyChanged -= FanPoint_PropertyChanged;
        _hookedFanPoints.Clear();
        if (Vm is null) return;
        foreach (var point in Vm.GpuFanPoints)
        {
            point.PropertyChanged += FanPoint_PropertyChanged;
            _hookedFanPoints.Add(point);
        }
    }

    private void FanPoint_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncingGraph || _syncingFanText || sender is not GpuFanPoint point || Vm is null) return;
        // Toda la clampación y la saneadura ocurren dentro de EnforceFanCurveConstraints,
        // que está protegida contra reingreso (_syncingFanText) para no disparar bucles
        // de PropertyChanged al corregir valores.
        EnforceFanCurveConstraints();
        if (!Vm.GpuFanCurveEnabled) Vm.GpuFanCurveEnabled = true;
        Vm.GpuFanPointsEditedFromText();
        SyncFanGraph();
    }

    /// <summary>
    /// Mantiene la curva del ventilador segura: ordena por temperatura, impide que el
    /// ventilador baje al subir la temperatura, separa los puntos al menos <see cref="FanMinTempGapC"/>
    /// °C y conserva la cantidad fija de puntos. Se ejecuta tras cada edición de texto.
    /// </summary>
    private void EnforceFanCurveConstraints()
    {
        if (Vm is null || _syncingFanText) return;
        _syncingFanText = true;
        try
        {
            var points = Vm.GpuFanPoints.ToList(); // mismas referencias que la colección enlazada
            var min = FanMinPercent();

            // Ordenar por temperatura (el gráfico y la tabla lo asumen).
            points.Sort((a, b) => a.TemperatureC.CompareTo(b.TemperatureC));

            // Endpoints permanentes: temperatura fija en el mínimo y máximo del gráfico.
            // Su porcentaje de ventilador sí es editable; la temperatura no.
            const int GraphMinTemp = 30;
            const int GraphMaxTemp = 100;
            if (points.Count > 0)
            {
                points[0].TemperatureC = GraphMinTemp;
                points[0].IsFixed = true;
                points[^1].TemperatureC = GraphMaxTemp;
                points[^1].IsFixed = true;
            }

            for (var i = 0; i < points.Count; i++)
            {
                var p = points[i];
                var temp = p.IsFixed ? p.TemperatureC : Math.Clamp(p.TemperatureC, GraphMinTemp, GraphMaxTemp);
                var fan = Math.Clamp(p.FanPercent, min, 100);

                // Separación mínima entre puntos: evita curvas con dos puntos casi iguales.
                if (i > 0)
                {
                    var prev = points[i - 1];
                    if (!p.IsFixed && temp <= prev.TemperatureC) temp = prev.TemperatureC + FanMinTempGapC;
                    if (!p.IsFixed && temp - prev.TemperatureC < FanMinTempGapC) temp = prev.TemperatureC + FanMinTempGapC;
                    temp = Math.Clamp(temp, GraphMinTemp, GraphMaxTemp);
                }

                // El ventilador nunca debe bajar cuando la temperatura sube: curva monótona.
                if (i > 0 && fan < points[i - 1].FanPercent) fan = points[i - 1].FanPercent;
                fan = Math.Clamp(fan, min, 100);

                p.TemperatureC = temp;
                p.FanPercent = fan;
            }

            // Cantidad fija de puntos: nunca más, nunca menos.
            while (points.Count < FixedFanPointCount)
            {
                var last = points[^1];
                points.Add(new GpuFanPoint(Math.Min(GraphMaxTemp, last.TemperatureC + 10), Math.Min(100, last.FanPercent + 10)));
            }
            while (points.Count > FixedFanPointCount)
            {
                // Nunca borrar los extremos permanentes.
                if (points.Count <= 2) break;
                points.RemoveAt(points.Count - 1);
            }

            // Vuelve a aplicar monotonía tras añadir/quitar puntos extremos.
            points.Sort((a, b) => a.TemperatureC.CompareTo(b.TemperatureC));
            // Reafirmar extremos tras el ordenado.
            if (points.Count > 0)
            {
                points[0].TemperatureC = GraphMinTemp;
                points[0].IsFixed = true;
                points[^1].TemperatureC = GraphMaxTemp;
                points[^1].IsFixed = true;
            }
            for (var i = 1; i < points.Count; i++)
                if (points[i].FanPercent < points[i - 1].FanPercent)
                    points[i].FanPercent = points[i - 1].FanPercent;

            if (!Vm.GpuFanCurveEnabled) Vm.GpuFanCurveEnabled = true;
            // Sincroniza y persiste sin mostrar toast (se muestra al pulsar Aplicar).
            Vm.GpuFanPointsEditedFromText();
        }
        finally { _syncingFanText = false; }
    }

    private void FanGraph_SelectedPointChanged(object? sender, CurveGraph.GraphPoint? point)
        => _selectedFanIndex = point?.Tag is int i && Vm?.GpuFanCurveEnabled == true ? i : -1;

    private void FanGraph_ValueEditRequested(object? sender, CurveGraph.GraphPoint? point)
    {
        if (Vm is null || point is null) return;
        FanGraph.HintText = $"Editar valor del punto: {point.X:0} °C → {point.Y:0} %";
    }

    private void FanGraph_FlattenRightRequested(object? sender, int index)
    {
        if (Vm is null || index < 0 || index >= Vm.GpuFanPoints.Count) return;
        var flattenTo = Vm.GpuFanPoints[index].FanPercent;
        for (var i = index + 1; i < Vm.GpuFanPoints.Count; i++)
            Vm.GpuFanPoints[i].FanPercent = flattenTo;
        Vm.GpuFanPointsEditedFromText();
        EnforceFanCurveConstraints();
        SyncFanGraph();
    }

    private void FanGraph_ApplyRequested(object? sender, EventArgs e)
    {
        if (Vm is { } vm) _ = vm.ApplyFanCurveNowAsync();
    }

    private void VfGraph_ValueEditRequested(object? sender, CurveGraph.GraphPoint? point)
    {
        if (point is null) return;
        VfGraph.HintText = $"Editar valor: {point.X:0} mV → {point.Y:0} MHz";
    }

    private void VfGraph_OffsetEditRequested(object? sender, EventArgs e)
    {
        VfGraph.HintText = "Escribir offset global para toda la curva V/F";
    }

    private void VfGraph_FlattenRightRequested(object? sender, int index)
    {
        if (Vm is null || index < 0 || index >= _vfControlPoints.Count) return;
        var flattenTo = _vfControlPoints[index].FrequencyMhz;
        for (var i = index + 1; i < _vfControlPoints.Count; i++)
            _vfControlPoints[i].FrequencyMhz = flattenTo;
        Vm.SetGpuVfManualEdited(true);
        Vm.SetGpuVfControlPoints(_vfControlPoints);
        RedrawVfGraph();
        UpdateControlStates();
        UpdateVfStatusText();
    }

    private void VfGraph_LockToggleRequested(object? sender, int index)
    {
        // Bloquear/desbloquear punto de voltaje (NVAPI no expide esta opción en todas las GPUs).
        VfGraph.HintText = "Bloqueo de punto no soportado por el controlador actual.";
    }

    private void VfGraph_ApplyRequested(object? sender, EventArgs e)
    {
        if (Vm is { } vm) _ = vm.ApplyGpuVfCurveAsync(Vm.Settings.GpuVfTargets);
    }

    private void NumericOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
        => e.Handled = e.Text.Any(c => !char.IsDigit(c) && c != '-');

    private void NumberBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox box) return;
        box.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        e.Handled = true;
    }

    private void FanPointEditor_GotFocus(object sender, RoutedEventArgs e)
    {
        if (Vm?.GpuFanCurveEnabled != true || (sender as TextBox)?.DataContext is not GpuFanPoint point) return;
        var index = Vm.GpuFanPoints.IndexOf(point);
        if (index >= 0) FanGraph.SelectPointByTag(index);
    }

    private void FanGraph_PointsChanged(object? sender, EventArgs e)
    {
        if (_syncingGraph || Vm is null || !Vm.GpuFanCurveEnabled) return;
        // Conserva el indicador IsFixed de los extremos permanentes al recrear los puntos
        // desde el arrastre del gráfico.
        var updated = FanGraph.GetPoints()
            .Select(p =>
            {
                var original = Vm.GpuFanPoints.FirstOrDefault(fp => fp.TemperatureC == (int)p.X && fp.FanPercent == (int)p.Y);
                return new GpuFanPoint((int)p.X, (int)p.Y, original?.IsFixed ?? false);
            })
            .ToList();
        Vm.ReplaceGpuFanPoints(updated);
        HookFanPointNotifications();
        EnforceFanCurveConstraints();
        SyncFanGraph();
    }

    // ---------- Curva V/F: voltajes reales fijos y frecuencias editables ----------

    /// <summary>Ajusta la gráfica al rango real de la GPU detectada.</summary>
    private void ConfigureVfGraphBounds()
    {
        if (Vm is null) return;
        var points = Vm.GpuVfPoints
            .Where(p => p.VoltageMv > 0 && p.BaseFrequencyMhz > 0)
            .OrderBy(p => p.VoltageMv)
            .ToList();
        if (points.Count == 0)
        {
            VfGraph.XMin = GpuVfCurveMath.DefaultMinVoltageMv;
            VfGraph.XMax = GpuVfCurveMath.DefaultMaxVoltageMv;
            VfGraph.YMin = GpuVfCurveMath.AbsoluteMinFrequencyMhz;
            VfGraph.YMax = 3000;
            VfGraph.XStep = 100;
            VfGraph.YStep = 200;
            return;
        }

        var minVoltage = points[0].VoltageMv;
        var maxVoltage = points[^1].VoltageMv;
        var (minFrequency, maxFrequency) = GpuVfCurveMath.GetFrequencyLimits(points);
        VfGraph.XMin = minVoltage;
        VfGraph.XMax = maxVoltage;
        VfGraph.YMin = minFrequency;
        VfGraph.YMax = maxFrequency + Math.Abs(Vm.GpuVfFrequencyOffsetMhz) + 50;
        VfGraph.XStep = Math.Max(25, RoundToStep((maxVoltage - minVoltage) / 8.0, 25));
        VfGraph.YStep = Math.Max(50, RoundToStep((VfGraph.YMax - minFrequency) / 6.0, 50));
    }

    private static int RoundToStep(double value, int step)
        => Math.Max(step, (int)Math.Round(value / step) * step);

    private void SyncVfGraph()
    {
        if (Vm is null) return;
        var editable = Vm.GpuVfEnabled && Vm.GpuVfPoints.Count > 0;
        _syncingGraph = true;
        try
        {
            _vfBase.Clear();
            _vfApplied.Clear();
            foreach (var point in Vm.GpuVfPoints)
            {
                _vfBase[point.Index] = point;
                _vfApplied[point.Index] = point.TargetFrequencyMhz;
            }

            // Nunca se dibuja una curva de referencia inventada: solo la curva base real
            // leída de la GPU (línea limpia sin marcadores en automático) o nada.
            VfGraph.SetBackground(null);
            VfGraph.IsEditable = editable;
            VfGraph.IsAutomatic = !editable;
            if (!editable)
            {
                VfGraph.MarkerX = double.NaN;
                VfGraph.MarkerLabel = null;
                VfGraph.IsPointDimmed = null;
            }
            ConfigureVfGraphBounds();

            if (editable)
            {
                // Manual: curva base real + controles con voltajes NVAPI fijos.
                var baseCurve = Vm.GpuVfPoints
                    .Where(p => p.VoltageMv > 0 && p.BaseFrequencyMhz > 0)
                    .OrderBy(p => p.VoltageMv)
                    .Select(p => new CurveGraph.GraphPoint(p.VoltageMv, p.BaseFrequencyMhz))
                    .ToList();
                if (baseCurve.Count > 1) VfGraph.SetBackground(baseCurve);

                EnsureControlPoints();
                HookVfPointNotifications();
                UpdateVfMaxVoltageSelector();
                UpdateVfLimitState();
                RedrawVfGraph();
                VfPointEditor.ItemsSource = _vfControlPoints;
            }
            else
            {
                // Automático: solo la curva real detectada, sin controles ficticios.
                if (Vm.GpuVfPoints.Count > 0)
                {
                    var baseCurve = Vm.GpuVfPoints
                        .Where(p => p.VoltageMv > 0 && p.BaseFrequencyMhz > 0)
                        .OrderBy(p => p.VoltageMv)
                        .Select(p => new CurveGraph.GraphPoint(p.VoltageMv, p.BaseFrequencyMhz))
                        .ToList();
                    if (baseCurve.Count > 1) VfGraph.SetBackground(baseCurve);
                }
                VfGraph.SetPoints(Enumerable.Empty<CurveGraph.GraphPoint>());
                VfPointEditor.ItemsSource = null;
            }
            UpdateControlStates();
        }
        finally { _syncingGraph = false; }
        UpdateVfStepHint();
        UpdateVfStatusText();
    }

    private void EnsureControlPoints()
    {
        if (Vm is null) return;
        _manualVfOverride = Vm.Settings.GpuVfManualEdited;
        _vfControlPoints.Clear();

        if (Vm.GpuVfPoints.Count < 2)
        {
            // Sin datos reales: empieza vacío hasta que el usuario active Manual y cargue la curva.
            Vm.SetGpuVfControlPoints(new List<GpuVfControlPoint>());
            return;
        }

        var saved = Vm.Settings.GpuVfControlPoints;
        // Rejilla fija cada 25 mV desde 450 mV. Si hay una curva guardada (incluidas las
        // antiguas de 4–8 puntos), se conserva su forma interpolando los desplazamientos.
        var points = saved.Count >= 2
            ? GpuVfCurveMath.ApplySavedShape(saved, Vm.GpuVfPoints,
                GpuVfCurveMath.GridStartVoltageMv, GpuVfCurveMath.GridStepMv)
            : GpuVfCurveMath.CreateGridPoints(Vm.GpuVfPoints,
                GpuVfCurveMath.GridStartVoltageMv, GpuVfCurveMath.GridStepMv);
        foreach (var point in points) _vfControlPoints.Add(point);

        if (_vfControlPoints.Count >= 2)
        {
            if (!VfPointsEquivalent(saved, _vfControlPoints))
                Vm.SetGpuVfControlPoints(_vfControlPoints);
            if (Vm.Settings.GpuVfPointCount != _vfControlPoints.Count)
                Vm.SetGpuVfPointCount(_vfControlPoints.Count);
        }
        else
        {
            Vm.SetGpuVfControlPoints(new List<GpuVfControlPoint>());
        }
    }

    private static bool VfPointsEquivalent(
        IReadOnlyList<GpuVfControlPoint> first,
        IReadOnlyList<GpuVfControlPoint> second)
        => first.Count == second.Count
           && first.Zip(second).All(pair =>
               pair.First.VoltageMv == pair.Second.VoltageMv
               && pair.First.FrequencyMhz == pair.Second.FrequencyMhz);

    private void HookVfPointNotifications()
    {
        foreach (var old in _hookedVfPoints.ToList()) old.PropertyChanged -= VfControlPoint_PropertyChanged;
        _hookedVfPoints.Clear();
        foreach (var point in _vfControlPoints)
        {
            point.PropertyChanged += VfControlPoint_PropertyChanged;
            _hookedVfPoints.Add(point);
        }
    }

    private void VfControlPoint_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_syncingGraph || _syncingVfPoint || Vm is null) return;

        // El controlador solo admite frecuencias de su rejilla: se ajustan al valor real
        // más cercano para que la vista y el hardware coincidan.
        if (e.PropertyName == nameof(GpuVfControlPoint.FrequencyMhz)
            && sender is GpuVfControlPoint edited)
        {
            var step = VfFrequencyStep;
            if (step > 1)
            {
                var snapped = GpuVfCurveMath.SnapDeltaToStep(
                    edited.FrequencyMhz, edited.BaseFrequencyMhz, step);
                if (snapped != edited.FrequencyMhz)
                {
                    _syncingVfPoint = true;
                    try { edited.FrequencyMhz = snapped; }
                    finally { _syncingVfPoint = false; }
                }
            }
        }

        _manualVfOverride = true;
        Vm.SetGpuVfManualEdited(true);
        Vm.SetGpuVfControlPoints(_vfControlPoints);
        RedrawVfGraph();
        UpdateControlStates();
        UpdateVfStatusText();
    }

    /// <summary>Dibuja los controles; el desplazamiento global se suma como vista previa.</summary>
    private void RedrawVfGraph()
    {
        if (Vm is null || Vm.GpuVfEnabled != true || _vfControlPoints.Count == 0) return;
        var offset = Vm.GpuVfFrequencyOffsetMhz;
        var limit = Vm.GpuVfMaxVoltageMv;
        var (minFrequency, maxFrequency) = GpuVfCurveMath.GetFrequencyLimits(_vfBase.Values);

        // Sync global offset y estado aplicado a cada punto para que el Delta de la tabla se actualice.
        foreach (var p in _vfControlPoints)
        {
            p.GlobalFrequencyOffset = offset;
            p.IsApplied = Vm.Settings.GpuVfApplied;
        }

        var points = _vfControlPoints.Select((p, i) => new CurveGraph.GraphPoint(
            p.VoltageMv,
            Math.Clamp(p.FrequencyMhz + offset, minFrequency, maxFrequency),
            i)).ToList();
        VfGraph.MarkerX = limit > 0 ? limit : double.NaN;
        VfGraph.MarkerLabel = limit > 0 ? $"{limit} mV" : null;
        VfGraph.IsPointDimmed = p => limit > 0 && p.X > limit;
        // La vista previa se fija antes: SetPoints vuelve a dibujar la gráfica.
        VfGraph.SetPreviewCurve(BuildVfPreviewCurve(minFrequency, maxFrequency));
        VfGraph.SetPoints(points);
    }

    /// <summary>
    /// Curva que se aplicará realmente: la curva de fábrica con el desplazamiento de cada
    /// control interpolado. Si no se toca nada, coincide con la curva detectada.
    /// </summary>
    private List<CurveGraph.GraphPoint> BuildVfPreviewCurve(int minFrequency, int maxFrequency)
    {
        var preview = new List<CurveGraph.GraphPoint>();
        if (Vm is null || _vfBase.Count == 0) return preview;

        var targets = GpuVfCurveMath.BuildTargets(
            _vfBase.Values, _vfControlPoints, Vm.GpuVfFrequencyOffsetMhz, Vm.GpuVfMaxVoltageMv);
        foreach (var point in _vfBase.Values
            .Where(p => p.VoltageMv > 0 && p.BaseFrequencyMhz > 0)
            .OrderBy(p => p.VoltageMv))
        {
            var frequency = targets.TryGetValue(point.Index, out var target)
                ? target
                : point.BaseFrequencyMhz;
            preview.Add(new CurveGraph.GraphPoint(
                point.VoltageMv,
                Math.Clamp(frequency, minFrequency, maxFrequency)));
        }
        return preview;
    }

    private Dictionary<int, int> BuildVfTargets()
    {
        if (Vm is null) return new Dictionary<int, int>();
        return GpuVfCurveMath.BuildTargets(
            _vfBase.Values,
            _vfControlPoints,
            Vm.GpuVfFrequencyOffsetMhz,
            Vm.GpuVfMaxVoltageMv);
    }

    private void VfGraph_PointsChanged(object? sender, EventArgs e)
    {
        if (_syncingGraph || Vm is null || !Vm.GpuVfEnabled) return;
        _syncingVfPoint = true;
        try
        {
            var graphPoints = VfGraph.GetPoints();
            var (minFrequency, maxFrequency) = GpuVfCurveMath.GetFrequencyLimits(_vfBase.Values);
            var step = VfFrequencyStep;
            var offset = Vm.GpuVfFrequencyOffsetMhz;
            for (var i = 0; i < _vfControlPoints.Count && i < graphPoints.Count; i++)
            {
                // La gráfica dibuja frecuencia + desplazamiento global: un punto que sigue donde
                // se dibujó no cambia, y en los demás se resta el desplazamiento antes de guardar.
                var drawn = Math.Clamp(_vfControlPoints[i].FrequencyMhz + offset, minFrequency, maxFrequency);
                if (Math.Abs(graphPoints[i].Y - drawn) < 0.5) continue;

                // El voltaje permanece bloqueado en el escalón real detectado; el arrastre
                // vertical solo cambia la frecuencia de ese punto.
                var frequency = Math.Clamp((int)Math.Round(graphPoints[i].Y) - offset, minFrequency, maxFrequency);
                _vfControlPoints[i].FrequencyMhz = GpuVfCurveMath.SnapDeltaToStep(
                    frequency, _vfControlPoints[i].BaseFrequencyMhz, step);
            }
            _manualVfOverride = true;
            Vm.SetGpuVfManualEdited(true);
            Vm.SetGpuVfControlPoints(_vfControlPoints);
            RedrawVfGraph();
            UpdateControlStates();
            UpdateVfStatusText();
        }
        finally { _syncingVfPoint = false; }
    }

    private void AdjustVfFrequency_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null || (sender as Button)?.DataContext is not GpuVfControlPoint point) return;
        var direction = (sender as Button)?.Tag?.ToString();
        // El paso real lo impone la rejilla de la GPU detectada (p. ej. 15 MHz); el valor
        // por defecto solo se usa si la curva aún no reporta un paso reconocible.
        var stepMhz = VfFrequencyStep > 1 ? VfFrequencyStep : VfFrequencyStepMhz;
        var delta = direction == "1" ? stepMhz : -stepMhz;
        var (minFrequency, maxFrequency) = GpuVfCurveMath.GetFrequencyLimits(_vfBase.Values);
        var frequency = Math.Clamp(point.FrequencyMhz + delta, minFrequency, maxFrequency);
        point.FrequencyMhz = GpuVfCurveMath.SnapDeltaToStep(
            frequency, point.BaseFrequencyMhz, VfFrequencyStep);
        point.IsApplied = false;

        var index = _vfControlPoints.IndexOf(point);
        if (index >= 0) VfGraph.SelectPointByTag(index);
    }

    /// <summary>Rellena la lista de límite de voltaje con los voltajes reales de la rejilla.</summary>
    private void UpdateVfMaxVoltageSelector()
    {
        if (VfMaxVoltageCombo is null || Vm is null) return;
        var limit = Vm.GpuVfMaxVoltageMv;
        _syncingVfLimit = true;
        try
        {
            VfMaxVoltageCombo.Items.Clear();
            var voltages = _vfControlPoints.Select(p => p.VoltageMv).Distinct().ToList();
            // Preserve an existing custom/legacy cutoff exactly; otherwise the combo could
            // display a nearby real point while applying a different stored voltage.
            if (limit > 0 && !voltages.Contains(limit)) voltages.Add(limit);
            foreach (var voltage in voltages.OrderBy(v => v))
                VfMaxVoltageCombo.Items.Add(new ComboBoxItem { Content = $"{voltage} mV", Tag = voltage });

            if (limit > 0 && voltages.Count > 0)
            {
                var nearest = voltages.OrderBy(v => Math.Abs(v - limit)).First();
                foreach (ComboBoxItem item in VfMaxVoltageCombo.Items)
                {
                    if (item.Tag is int value && value == nearest)
                    {
                        VfMaxVoltageCombo.SelectedItem = item;
                        break;
                    }
                }
            }
            else
            {
                VfMaxVoltageCombo.SelectedItem = null;
            }
            if (VfMaxVoltageToggle is not null) VfMaxVoltageToggle.IsChecked = limit > 0;
        }
        finally { _syncingVfLimit = false; }
    }

    private void UpdateVfLimitState()
    {
        if (Vm is null) return;
        var limit = Vm.GpuVfMaxVoltageMv;
        foreach (var point in _vfControlPoints)
            point.IsAboveLimit = limit > 0 && point.VoltageMv > limit;
        if (VfMaxVoltageHint is not null)
            VfMaxVoltageHint.Text = limit > 0
                ? L.Tr("Límite activo: {0} mV. Los puntos superiores se aplanan a esa frecuencia (undervolt).", limit)
                : L.Tr("Sin límite: la curva usa todos los voltajes de la GPU.");
        if (VfMaxVoltageCombo is not null) VfMaxVoltageCombo.IsEnabled = Vm.GpuVfEnabled && !Vm.IsBusy;
    }

    private void VfMaxVoltageToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingVfLimit || Vm is null || !Vm.GpuVfEnabled) return;
        if (VfMaxVoltageToggle.IsChecked == true)
        {
            var voltages = _vfControlPoints.Select(p => p.VoltageMv).Distinct().OrderBy(v => v).ToList();
            if (voltages.Count == 0) return;
            var preferred = Vm.GpuVfMaxVoltageMv > 0 ? Vm.GpuVfMaxVoltageMv : 900;
            var nearest = voltages.OrderBy(v => Math.Abs(v - preferred)).First();
            Vm.GpuVfMaxVoltageMv = nearest;
        }
        else
        {
            Vm.GpuVfMaxVoltageMv = 0;
        }
    }

    private void VfMaxVoltageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingVfLimit || Vm is null || !Vm.GpuVfEnabled) return;
        if (VfMaxVoltageCombo.SelectedItem is not ComboBoxItem { Tag: int voltage }) return;
        if (Vm.GpuVfMaxVoltageMv == voltage && VfMaxVoltageToggle.IsChecked == true) return;
        _syncingVfLimit = true;
        try { VfMaxVoltageToggle.IsChecked = true; }
        finally { _syncingVfLimit = false; }
        Vm.GpuVfMaxVoltageMv = voltage;
    }

    /// <summary>Paso de frecuencias admitido por el controlador para esta GPU.</summary>
    private int VfFrequencyStep => Vm is null ? 0 : GpuVfCurveMath.GetFrequencyStepMhz(Vm.GpuVfPoints);

    /// <summary>Muestra el paso real de frecuencias para que el ajuste manual sea preciso.</summary>
    private void UpdateVfStepHint()
    {
        if (VfStepHint is null) return;
        var step = VfFrequencyStep;
        VfStepHint.Text = step > 1
            ? L.Tr("El controlador ajusta a pasos de {0} MHz.", step)
            : L.Tr("El voltaje de cada punto es fijo.");
        VfStepHint.Visibility = step > 1 ? Visibility.Visible : Visibility.Collapsed;

        // El deslizador global se mueve en la misma rejilla que el controlador.
        if (VfFrequencySlider is not null && step > 1)
        {
            VfFrequencySlider.TickFrequency = step;
            VfFrequencySlider.SmallChange = step;
            VfFrequencySlider.LargeChange = step * 2;
        }
    }


    /// <summary>Relee la curva V/F real de la GPU cuando el usuario pulsa «Cargar curva».</summary>
    private async void ReloadVfCurve_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || vm.IsBusy || !vm.GpuVfEnabled) return;
        await vm.LoadGpuVfCurveAsync();
    }

    private void VfGlobalSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingGraph) return;
        ConfigureVfGraphBounds();
        RedrawVfGraph();
        UpdateVfStatusText();
    }

    private void UpdateControlStates()
    {
        var vm = Vm;
        var vfEnabled = vm?.GpuVfEnabled == true;
        var editable = vm is not null && vfEnabled && vm.GpuVfPoints.Count > 0;
        var gpuControl = vm?.GpuStatus is { IsAvailable: true, SupportsControl: true };
        var busy = vm?.IsBusy == true;

        VfMaxVoltageToggle.IsEnabled = editable && !busy;
        VfMaxVoltageCombo.IsEnabled = editable && !busy;
        VfFrequencySlider.IsEnabled = editable && !busy;
        VfFrequencyBox.IsEnabled = editable && !busy;
        VfApplyButton.IsEnabled = editable && !busy;
        VfReloadButton.IsEnabled = vfEnabled && !busy;
        VfRevertButton.IsEnabled = vfEnabled && !busy;

        VfMemorySlider.IsEnabled = gpuControl && !busy;
        VfMemoryBox.IsEnabled = gpuControl && !busy;
        ClockApplyButton.IsEnabled = gpuControl && !busy;
        ClockRevertButton.IsEnabled = vm?.Settings.GpuTuningApplied == true && !busy;

        FanApplyButton.IsEnabled = vm?.GpuFanCurveEnabled == true && !busy;
        FanRevertButton.IsEnabled = vm?.GpuFanCurveEnabled == true && !busy;
    }

    private void UpdateVfStatusText()
    {
        if (Vm is null) return;
        if (!Vm.GpuVfEnabled)
        {
            Vm.GpuVfStatusText = L.Tr("Automático · la GPU conserva su curva de fábrica.");
            return;
        }
        if (Vm.GpuVfPoints.Count == 0 || _vfControlPoints.Count == 0)
        {
            Vm.GpuVfStatusText = _vfReadFailure.Length > 0
                ? _vfReadFailure
                : L.Tr("Pulsa «Cargar curva» para leer la curva real de la GPU.");
            return;
        }
        _vfReadFailure = "";

        var targets = BuildVfTargets();
        var pending = targets.Count(t =>
            !_vfApplied.TryGetValue(t.Key, out var applied) || Math.Abs(t.Value - applied) >= 1);
        var limitPrefix = Vm.GpuVfMaxVoltageMv > 0 ? L.Tr("Límite {0} mV · ", Vm.GpuVfMaxVoltageMv) : "";
        Vm.GpuVfStatusText = limitPrefix + (pending > 0
            ? L.Tr("{0} cambio(s) pendientes · pulsa «Aplicar curva V/F».", pending)
            : Vm.Settings.GpuVfApplied
                ? L.Tr("Curva V/F aplicada y verificada.")
                : L.Tr("Curva lista · pulsa «Aplicar curva V/F» para guardarla."));
    }

    /// <summary>Aplica y guarda únicamente la curva V/F.</summary>
    private async void ApplyVf_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { IsBusy: false, GpuVfEnabled: true } vm) return;
        var targets = BuildVfTargets();
        if (await vm.ApplyGpuVfCurveAsync(targets))
        {
            foreach (var (index, target) in targets) _vfApplied[index] = target;
            // Se relee la curva para mostrar las frecuencias realmente aplicadas.
            await vm.RefreshGpuVfCurveAsync();
            UpdateVfStatusText();
        }
    }

    /// <summary>Restaura únicamente la curva V/F a valores de fábrica.</summary>
    private async void RevertVf_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { IsBusy: false } vm) return;
        var confirm = ThemedMessageBox.Show(
            L.Tr("¿Resetear la curva V/F a valores de fábrica y borrar el desplazamiento de memoria? El ventilador y los relojes no se modificarán."),
            "GearShift", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        if (await vm.RevertGpuVfCurveAsync()) SyncVfGraph();
    }

    /// <summary>Revierte únicamente la curva del ventilador.</summary>
    private async void RevertFan_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { IsBusy: false } vm) return;
        var confirm = ThemedMessageBox.Show(
            L.Tr("¿Revertir solo la curva del ventilador? La curva V/F y los relojes no se modificarán."),
            "GearShift", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;
        await vm.RevertGpuFanCurveAsync();
    }

    /// <summary>Aplica clocks, memoria y voltaje sin tocar las curvas.</summary>
    private async void ApplyClock_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { IsBusy: false } vm) await vm.ApplyGpuSettingsAsync();
    }

    /// <summary>Revierte clocks, memoria y voltaje sin tocar las curvas.</summary>
    private async void RevertClock_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is { IsBusy: false } vm) await vm.RevertGpuClockSettingsAsync();
    }

    private void SaveProfile_Click(object sender, RoutedEventArgs e) => Vm?.SaveGpuProfile();

    /// <summary>Aplica un perfil guardado: curva del ventilador y relojes.</summary>
    private async void ApplyProfile_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { IsBusy: false } vm || vm.SelectedGpuProfile is not { } profile) return;
        var confirm = ThemedMessageBox.Show(
            L.Tr("Se aplicará el perfil «{0}» a la GPU.\n\n{1}\n\n¿Deseas continuar?", profile.Name, profile.DetailText),
            L.Tr("Aplicar perfil"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.Yes) return;

        await vm.ApplyGpuProfileAsync(profile);
        SyncFanGraph();
    }

    private void DeleteProfile_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || vm.SelectedGpuProfile is not { } profile) return;
        var confirm = ThemedMessageBox.Show(
            L.Tr("Se quitará el perfil «{0}» de la lista. Los ajustes activos no cambian.\n\n¿Deseas continuar?", profile.Name),
            L.Tr("Quitar perfil"), MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm == MessageBoxResult.Yes) vm.RemoveGpuProfile(profile);
    }

    private void GpuStartupBypassSafeMode_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm) return;
        if (!vm.GpuStartupCanBypassSafeMode) return;

        var confirm = ThemedMessageBox.Show(
            L.T("Str_Gpu_169", "¿Activar el bypass de modo seguro?\n\nEsto permitirá que GearShift escriba en la GPU esta sesión aunque Windows esté en modo seguro. El bypass se desactiva al reiniciar."),
            L.T("Str_Gpu_170", "Bypass de modo seguro"),
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm == MessageBoxResult.Yes)
        {
            vm.GpuStartupBypassSafeMode();
        }
    }
}
