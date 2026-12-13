using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace GearShift.Views.Controls;

/// <summary>Indicador vectorial sin temporizador: solo cambia cuando NVAPI publica un valor.</summary>
public partial class GpuRadialGauge : UserControl
{
    private const double StartAngle = 135;
    private const double SweepAngle = 270;

    public static readonly DependencyProperty TitleProperty = Register<string>(nameof(Title), "");
    public static readonly DependencyProperty ValueTextProperty = Register<string>(nameof(ValueText), "—");
    public static readonly DependencyProperty UnitProperty = Register<string>(nameof(Unit), "");
    public static readonly DependencyProperty DetailProperty = Register<string>(nameof(Detail), "");
    public static readonly DependencyProperty ValueProperty = Register<double>(nameof(Value), 0);
    public static readonly DependencyProperty MaximumProperty = Register<double>(nameof(Maximum), 100);
    public static readonly DependencyProperty IsActiveProperty = Register<bool>(nameof(IsActive), true);
    public static readonly DependencyProperty WarningAtProperty = Register<double>(nameof(WarningAt), double.NaN);
    public static readonly DependencyProperty CriticalAtProperty = Register<double>(nameof(CriticalAt), double.NaN);
    public static readonly DependencyProperty GaugeBrushProperty = Register<Brush?>(nameof(GaugeBrush), null);

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string ValueText { get => (string)GetValue(ValueTextProperty); set => SetValue(ValueTextProperty, value); }
    public string Unit { get => (string)GetValue(UnitProperty); set => SetValue(UnitProperty, value); }
    public string Detail { get => (string)GetValue(DetailProperty); set => SetValue(DetailProperty, value); }
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }
    public double Maximum { get => (double)GetValue(MaximumProperty); set => SetValue(MaximumProperty, value); }
    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    public double WarningAt { get => (double)GetValue(WarningAtProperty); set => SetValue(WarningAtProperty, value); }
    public double CriticalAt { get => (double)GetValue(CriticalAtProperty); set => SetValue(CriticalAtProperty, value); }
    public Brush? GaugeBrush { get => (Brush?)GetValue(GaugeBrushProperty); set => SetValue(GaugeBrushProperty, value); }

    public GpuRadialGauge() => InitializeComponent();

    private static DependencyProperty Register<T>(string name, T defaultValue)
        => DependencyProperty.Register(name, typeof(T), typeof(GpuRadialGauge),
            new PropertyMetadata(defaultValue, OnVisualPropertyChanged));

    private static void OnVisualPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var gauge = (GpuRadialGauge)d;
        gauge.Redraw();
        AutomationProperties.SetName(gauge, $"{gauge.Title}: {gauge.ValueText} {gauge.Unit}. {gauge.Detail}");
    }

    private void Root_Loaded(object sender, RoutedEventArgs e) => Redraw();

    private void Redraw()
    {
        if (TrackPath is null || ProgressPath is null || ScaleCanvas is null) return;
        TrackPath.Data = CreateArc(1);
        DrawScale();

        var maximum = Maximum > 0 ? Maximum : 100;
        var fraction = IsActive ? Math.Clamp(Value / maximum, 0, 1) : 0;
        ProgressPath.Data = fraction > 0.001 ? CreateArc(fraction) : null;

        var brushKey = !double.IsNaN(CriticalAt) && Value >= CriticalAt ? "DangerBrush"
            : !double.IsNaN(WarningAt) && Value >= WarningAt ? "WarnBrush"
            : null;
        if (brushKey is not null)
            ProgressPath.SetResourceReference(Shape.StrokeProperty, brushKey);
        else if (GaugeBrush is not null)
            ProgressPath.Stroke = GaugeBrush;
        else
            ProgressPath.SetResourceReference(Shape.StrokeProperty, "SuccessBrush");
    }

    private void DrawScale()
    {
        ScaleCanvas.Children.Clear();
        for (var i = 0; i <= 10; i++)
        {
            var angle = StartAngle + SweepAngle * i / 10;
            var outer = PointAt(angle, 57);
            var inner = PointAt(angle, i % 5 == 0 ? 52 : 54);
            var tick = new Line
            {
                X1 = inner.X, Y1 = inner.Y, X2 = outer.X, Y2 = outer.Y,
                StrokeThickness = i % 5 == 0 ? 1.5 : 1,
                IsHitTestVisible = false
            };
            tick.SetResourceReference(Shape.StrokeProperty, "ChartGridBrush");
            ScaleCanvas.Children.Add(tick);
        }
    }

    private static PathGeometry CreateArc(double fraction)
    {
        var endAngle = StartAngle + SweepAngle * Math.Clamp(fraction, 0, 1);
        var figure = new PathFigure { StartPoint = PointAt(StartAngle, 49), IsClosed = false };
        figure.Segments.Add(new ArcSegment
        {
            Point = PointAt(endAngle, 49),
            Size = new Size(49, 49),
            IsLargeArc = endAngle - StartAngle > 180,
            SweepDirection = SweepDirection.Clockwise
        });
        return new PathGeometry(new[] { figure });
    }

    private static Point PointAt(double angle, double radius)
    {
        var radians = angle * Math.PI / 180;
        return new Point(61 + Math.Cos(radians) * radius, 61 + Math.Sin(radians) * radius);
    }
}
