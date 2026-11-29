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

namespace GearShift.Views;

public partial class GpuView : UserControl, IPageActions
{
    private const int MaxVfPoints = 8;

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
    private bool _hooksAttached;
    private bool _vmHooked;

    public GpuView()
    {
        InitializeComponent();

        FanGraph.PointToolTipFormatter = p => $"{p.X:0} °C  ->  {p.Y:0} % de ventilador";
        VfGraph.PointToolTipFormatter = p => $"{p.X:0} mV  ->  {p.Y:0} MHz";
        FanGraph.XAxisFormatter = v => $"{v:0} °C";
        FanGraph.YAxisFormatter = v => $"{v:0} %";
        VfGraph.XAxisFormatter = v => $"{v:0} mV";
        VfGraph.YAxisFormatter = v => $"{v:0} MHz";

        Loaded += GpuView_Loaded;
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    public void FocusSearch() { }
    public bool ClearFilters() => false;

    private void GpuView_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_hooksAttached)
        {
            FanGraph.PointsChanged += FanGraph_PointsChanged;
            FanGraph.SelectedPointChanged += FanGraph_SelectedPointChanged;
            VfGraph.PointsChanged += VfGraph_PointsChanged;
            VfGraph.SelectedPointChanged += VfGraph_SelectedPointChanged;
            _hooksAttached = true;
        }
        if (!_vmHooked && Vm is { } vm)
        {
            vm.GpuVfCurveUpdated += Vm_GpuVfCurveUpdated;
            vm.PropertyChanged += Vm_PropertyChanged;
            _vmHooked = true;
        }
        SyncFanGraph();
        SyncVfGraph();
        RecordTelemetry();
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
        else if (e.PropertyName == nameof(MainViewModel.GpuVfFrequencyOffsetMhz) && !_manualVfOverride)
        {
            RedrawVfGraph();
            UpdateVfStatusText();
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
            HookFanPointNotifications();
        }
        finally { _syncingGraph = false; }
    }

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
        if (_syncingGraph || sender is not GpuFanPoint point || Vm is null) return;
        var min = Vm.GpuStatus.CanStopFanAtIdle ? 0 : Math.Max(0, Vm.GpuStatus.FanMinimumLevel);
        point.TemperatureC = Math.Clamp(point.TemperatureC, 30, 100);
        point.FanPercent = Math.Clamp(point.FanPercent, min, 100);
        if (!Vm.GpuFanCurveEnabled) Vm.GpuFanCurveEnabled = true;
        Vm.GpuFanPointsEditedFromText();
        SyncFanGraph();
    }

    private void FanGraph_SelectedPointChanged(object? sender, CurveGraph.GraphPoint? point)
        => _selectedFanIndex = point?.Tag is int i && Vm?.GpuFanCurveEnabled == true ? i : -1;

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

    private void AddFanPoint_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        var points = Vm.GpuFanPoints.ToList();
        if (points.Count >= 16) return;
        var last = points.OrderBy(p => p.TemperatureC).LastOrDefault();
        points.Add(new GpuFanPoint(last is null ? 50 : Math.Min(100, last.TemperatureC + 10),
                                   last is null ? 40 : Math.Min(100, last.FanPercent + 10)));
        Vm.ReplaceGpuFanPoints(points);
        if (!Vm.GpuFanCurveEnabled) Vm.GpuFanCurveEnabled = true;
        SyncFanGraph();
    }

    private void RemoveFanPoint_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null || (sender as Button)?.DataContext is not GpuFanPoint point) return;
        var points = Vm.GpuFanPoints.Where(p => !ReferenceEquals(p, point)).ToList();
        if (points.Count < 2) return;
        Vm.ReplaceGpuFanPoints(points);
        if (!Vm.GpuFanCurveEnabled) Vm.GpuFanCurveEnabled = true;
        SyncFanGraph();
    }

    private void FanGraph_PointsChanged(object? sender, EventArgs e)
    {
        if (_syncingGraph || Vm is null || !Vm.GpuFanCurveEnabled) return;
        Vm.ReplaceGpuFanPoints(FanGraph.GetPoints()
            .Select(p => new GpuFanPoint((int)p.X, (int)p.Y))
            .ToList());
        HookFanPointNotifications();
    }

    // ---------- Curva V/F: cuatro puntos visibles, el resto interpolado ----------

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

            if (editable)
            {
                // Manual: línea base real + puntos de control editables del usuario.
                var baseCurve = Vm.GpuVfPoints
                    .Where(p => p.VoltageMv > 0 && p.BaseFrequencyMhz > 0)
                    .OrderBy(p => p.VoltageMv)
                    .Select(p => new CurveGraph.GraphPoint(p.VoltageMv, p.BaseFrequencyMhz))
                    .ToList();
                if (baseCurve.Count > 1) VfGraph.SetBackground(baseCurve);

                EnsureControlPoints();
                HookVfPointNotifications();
                RedrawVfGraph();
                VfPointEditor.ItemsSource = _vfControlPoints;
            }
            else
            {
                // Automático: curva base real como línea limpia si existe; nada si no hay datos reales.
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
        UpdateVfStatusText();
    }

    private void EnsureControlPoints()
    {
        if (Vm is null) return;
        _manualVfOverride = Vm.Settings.GpuVfManualEdited;
        _vfControlPoints.Clear();

        var saved = Vm.Settings.GpuVfControlPoints;
        if (saved.Count >= 2)
        {
            foreach (var point in saved.Take(MaxVfPoints))
                _vfControlPoints.Add(new GpuVfControlPoint(
                    Math.Clamp(point.VoltageMv, GpuVfCurveMath.MinVoltageMv, GpuVfCurveMath.MaxVoltageMv),
                    Math.Clamp(point.FrequencyMhz, GpuVfCurveMath.MinFrequencyMhz, GpuVfCurveMath.MaxFrequencyMhz)));
            return;
        }

        // Solo se derivan puntos de control de la curva base real leída de la GPU. Nunca se
        // presenta una curva de fábrica inventada como si fuera datos detectados.
        if (Vm.GpuVfPoints.Count >= 2)
        {
            foreach (var point in GpuVfCurveMath.CreateDefaultPoints(Vm.GpuVfPoints))
                _vfControlPoints.Add(new GpuVfControlPoint(point.VoltageMv, point.FrequencyMhz));
            Vm.SetGpuVfControlPoints(_vfControlPoints);
        }
        else
        {
            // Sin datos reales: empieza vacío hasta que el usuario pulse «Cargar curva».
            Vm.SetGpuVfControlPoints(new List<GpuVfControlPoint>());
        }
    }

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
        _manualVfOverride = true;
        Vm.SetGpuVfManualEdited(true);
        Vm.SetGpuVfControlPoints(_vfControlPoints);
        RedrawVfGraph();
        UpdateControlStates();
        UpdateVfStatusText();
    }

    /// <summary>Dibuja solo los puntos de control; el offset global se aplica como vista previa.</summary>
    private void RedrawVfGraph()
    {
        if (Vm is null || Vm.GpuVfEnabled != true || _vfControlPoints.Count == 0) return;
        var offset = _manualVfOverride ? 0 : Vm.GpuVfFrequencyOffsetMhz;
        var points = _vfControlPoints.Select((p, i) => new CurveGraph.GraphPoint(
            p.VoltageMv,
            Math.Clamp(p.FrequencyMhz + offset, GpuVfCurveMath.MinFrequencyMhz, GpuVfCurveMath.MaxFrequencyMhz),
            i)).ToList();
        VfGraph.SetPoints(points);
    }

    private static int InterpolateFrequency(IReadOnlyList<GpuVfControlPoint> points, int voltageMv)
        => GpuVfCurveMath.Interpolate(points, voltageMv);

    private Dictionary<int, int> BuildVfTargets()
    {
        if (Vm is null) return new Dictionary<int, int>();
        return GpuVfCurveMath.BuildTargets(
            _vfBase.Values,
            _vfControlPoints,
            Vm.GpuVfFrequencyOffsetMhz,
            _manualVfOverride);
    }

    /// <summary>
    /// Busca un voltaje libre en el hueco más grande. Si no cabe un punto nuevo con el
    /// margen mínimo, devuelve <c>null</c> y el botón no añade nada.
    /// </summary>
    private static int? FindVfInsertVoltage(IReadOnlyList<int> controlPoints)
    {
        var used = controlPoints.OrderBy(v => v).ToList();
        if (used.Count == 0) return 900;

        var bestGap = 0;
        var candidate = 0;
        for (var i = 0; i < used.Count - 1; i++)
        {
            var gap = used[i + 1] - used[i];
            if (gap <= bestGap) continue;
            bestGap = gap;
            candidate = used[i] + gap / 2;
        }

        if (used[0] - GpuVfCurveMath.MinVoltageMv > bestGap)
        {
            bestGap = used[0] - GpuVfCurveMath.MinVoltageMv;
            candidate = used[0] - bestGap / 2;
        }

        if (GpuVfCurveMath.MaxVoltageMv - used[^1] > bestGap)
        {
            bestGap = GpuVfCurveMath.MaxVoltageMv - used[^1];
            candidate = used[^1] + bestGap / 2;
        }

        if (bestGap < GpuVfCurveMath.MinimumVoltageGapMv) return null;
        if (used.Any(v => Math.Abs(v - candidate) < GpuVfCurveMath.MinimumVoltageGapMv))
            return null;
        return candidate;
    }

    private void VfGraph_PointsChanged(object? sender, EventArgs e)
    {
        if (_syncingGraph || Vm is null || !Vm.GpuVfEnabled) return;
        _syncingVfPoint = true;
        try
        {
            _vfControlPoints.Clear();
            foreach (var point in VfGraph.GetPoints())
            {
                _vfControlPoints.Add(new GpuVfControlPoint(
                    Math.Clamp((int)Math.Round(point.X), GpuVfCurveMath.MinVoltageMv, GpuVfCurveMath.MaxVoltageMv),
                    Math.Clamp((int)Math.Round(point.Y), GpuVfCurveMath.MinFrequencyMhz, GpuVfCurveMath.MaxFrequencyMhz)));
            }
            _manualVfOverride = true;
            Vm.SetGpuVfManualEdited(true);
            Vm.SetGpuVfControlPoints(_vfControlPoints);
            VfPointEditor.ItemsSource = _vfControlPoints;
            HookVfPointNotifications();
            UpdateControlStates();
            UpdateVfStatusText();
        }
        finally { _syncingVfPoint = false; }
    }

    private void VfGraph_SelectedPointChanged(object? sender, CurveGraph.GraphPoint? point) { }

    private void AddVfPoint_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null || _vfControlPoints.Count >= MaxVfPoints) return;
        var voltage = FindVfInsertVoltage(_vfControlPoints.Select(p => p.VoltageMv).ToList());
        if (voltage is null) return;
        _vfControlPoints.Add(new GpuVfControlPoint(
            voltage.Value,
            InterpolateFrequency(_vfControlPoints, voltage.Value)));
        var sorted = _vfControlPoints.OrderBy(p => p.VoltageMv).ToList(); _vfControlPoints.Clear(); foreach (var p in sorted) _vfControlPoints.Add(p);
        _manualVfOverride = true;
        Vm.SetGpuVfManualEdited(true);
        Vm.SetGpuVfControlPoints(_vfControlPoints);
        HookVfPointNotifications();
        VfPointEditor.ItemsSource = _vfControlPoints;
        RedrawVfGraph();
        UpdateControlStates();
        UpdateVfStatusText();
    }

    private void RemoveVfPoint_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null || (sender as Button)?.DataContext is not GpuVfControlPoint point) return;
        if (_vfControlPoints.Count <= 2) return;
        _vfControlPoints.Remove(point);
        Vm.SetGpuVfControlPoints(_vfControlPoints);
        HookVfPointNotifications();
        VfPointEditor.ItemsSource = _vfControlPoints;
        RedrawVfGraph();
        UpdateControlStates();
        UpdateVfStatusText();
    }




    /// <summary>Actualiza los extremos visibles de la perilla sin depender de que se haya fijado.</summary>


    private async void ReloadVfCurve_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { } vm || vm.IsBusy || !vm.GpuVfEnabled) return;
        await vm.LoadGpuVfCurveAsync();
    }

    private void VfGlobalSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingGraph || _manualVfOverride) return;
        RedrawVfGraph();
        UpdateVfStatusText();
    }

    private void UpdateControlStates()
    {
        var editable = Vm?.GpuVfEnabled == true && Vm.GpuVfPoints.Count > 0;
        VfReloadButton.IsEnabled = Vm?.GpuVfEnabled == true && !Vm.IsBusy;
        VfAddPointButton.IsEnabled = editable && _vfControlPoints.Count < MaxVfPoints;
        VfFrequencySlider.IsEnabled = editable && !_manualVfOverride;
        VfFrequencyBox.IsEnabled = editable && !_manualVfOverride;
        VfVoltageSlider.IsEnabled = editable && !_manualVfOverride;
        VfVoltageOffsetBox.IsEnabled = editable && !_manualVfOverride;
        VfMemorySlider.IsEnabled = editable;
        VfMemoryBox.IsEnabled = editable;
    }

    private void UpdateVfStatusText()
    {
        if (Vm is null) return;
        if (!Vm.GpuVfEnabled)
        {
            Vm.GpuVfStatusText = "Modo automático: la curva V/F de fábrica permanece en la GPU.";
            return;
        }
        if (Vm.GpuVfPoints.Count == 0 || _vfControlPoints.Count == 0)
        {
            Vm.GpuVfStatusText = "Pulsa «Cargar curva» para leer la curva V/F actual de la GPU.";
            return;
        }

        var targets = BuildVfTargets();
        var pending = targets.Count(t =>
            !_vfApplied.TryGetValue(t.Key, out var applied) || Math.Abs(t.Value - applied) >= 1);
        Vm.GpuVfStatusText = _manualVfOverride
            ? pending > 0
                ? $"Edición manual: {pending} punto(s) pendientes de aplicar."
                : "Edición manual: la curva coincide con la GPU."
            : pending > 0
                ? $"{pending} punto(s) pendientes. Pulsa «Aplicar cambios» para escribirlos en la GPU."
                : "Curva de fábrica. Ajusta los controles globales o mueve un punto de la gráfica.";
    }

    /// <summary>Aplica todos los cambios de GPU (relojes, voltaje y curva V/F) de una sola vez.</summary>
    private async void ApplyVf_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is not { IsBusy: false, GpuVfEnabled: true } vm) return;
        var targets = BuildVfTargets();
        if (await vm.ApplyGpuAllAsync(targets, applyVoltageOffset: !_manualVfOverride))
        {
            foreach (var (index, target) in targets) _vfApplied[index] = target;
            UpdateVfStatusText();
        }
    }

    private async void Reset_Click(object sender, RoutedEventArgs e)
    {
        var confirm = MessageBox.Show(
            "¿Restaurar los relojes, voltaje, curva V/F y ventilador de la GPU a su estado anterior?",
            "GearShift", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (confirm == MessageBoxResult.Yes && Vm is { } vm)
            await vm.ResetGpuDefaultsAsync();
    }
}
