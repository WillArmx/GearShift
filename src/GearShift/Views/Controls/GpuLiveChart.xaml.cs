using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using L = GearShift.Services.LocalizationService;

namespace GearShift.Views.Controls;

/// <summary>Historial acotado de 60 muestras reales; no crea temporizadores ni datos simulados.</summary>
public partial class GpuLiveChart : UserControl
{
    private const int MaxSamples = 60;
    private const double LeftPad = 28;
    private const double RightPad = 10;
    private const double TopPad = 8;
    private const double BottomPad = 18;
    private readonly List<double> _temperature = new();
    private readonly List<double> _fan = new();

    public GpuLiveChart() => InitializeComponent();

    public void AddSample(bool available, double temperature, double fan)
    {
        if (!available)
        {
            _temperature.Clear();
            _fan.Clear();
        }
        else
        {
            AddBounded(_temperature, Math.Clamp(temperature, 0, 100));
            AddBounded(_fan, Math.Clamp(fan, 0, 100));
        }
        Redraw();
    }

    private static void AddBounded(List<double> samples, double value)
    {
        samples.Add(value);
        if (samples.Count > MaxSamples) samples.RemoveAt(0);
    }

    private void Surface_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    private void Redraw()
    {
        if (!IsLoaded || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0) return;
        Surface.Children.Clear();
        var width = Math.Max(10, Surface.ActualWidth - LeftPad - RightPad);
        var height = Math.Max(10, Surface.ActualHeight - TopPad - BottomPad);

        foreach (var value in new[] { 0, 50, 100 })
        {
            var y = ToY(value, height);
            AddLine(LeftPad, y, LeftPad + width, y, "ChartGridBrush", 1);
            AddText(value.ToString(), 0, y - 7, 24, 11, TextAlignment.Right);
        }
        AddText(L.Tr("Anterior"), LeftPad, TopPad + height + 4, 60, 11, TextAlignment.Left);
        AddText(L.Tr("Ahora"), LeftPad + width - 52, TopPad + height + 4, 52, 11, TextAlignment.Right);

        if (_temperature.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = L.Tr("Esperando telemetría de NVAPI…"),
                FontSize = 13,
                TextAlignment = TextAlignment.Center,
                Width = width,
                IsHitTestVisible = false
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
            Canvas.SetLeft(empty, LeftPad);
            Canvas.SetTop(empty, TopPad + height / 2 - 9);
            Surface.Children.Add(empty);
            return;
        }

        DrawSeries(_temperature, width, height, "SuccessBrush", true);
        DrawSeries(_fan, width, height, "FanAutoBlueBrush", false);
    }

    private void DrawSeries(IReadOnlyList<double> samples, double width, double height, string brushKey, bool showArea)
    {
        if (samples.Count == 0) return;
        var points = new PointCollection();
        for (var i = 0; i < samples.Count; i++)
        {
            var x = LeftPad + (samples.Count == 1 ? width : width * i / (samples.Count - 1));
            points.Add(new Point(x, ToY(samples[i], height)));
        }

        if (showArea && points.Count > 1)
        {
            var areaPoints = new PointCollection(points);
            areaPoints.Add(new Point(points[^1].X, TopPad + height));
            areaPoints.Add(new Point(points[0].X, TopPad + height));
            var area = new Polygon { Points = areaPoints, IsHitTestVisible = false };
            var color = ResourceColor(brushKey);
            area.Fill = new LinearGradientBrush(
                Color.FromArgb(45, color.R, color.G, color.B),
                Color.FromArgb(0, color.R, color.G, color.B), 90);
            Surface.Children.Add(area);
        }

        if (points.Count > 1)
        {
            var line = new Polyline
            {
                Points = points,
                StrokeThickness = 2,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false
            };
            line.SetResourceReference(Shape.StrokeProperty, brushKey);
            Surface.Children.Add(line);
        }
        else
        {
            // La primera lectura dibuja solo un tramo corto, sin inventar un historial plano.
            var initialPoint = points[0];
            var initial = new Line
            {
                X1 = Math.Max(LeftPad, initialPoint.X - 14), Y1 = initialPoint.Y,
                X2 = initialPoint.X, Y2 = initialPoint.Y,
                StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round, IsHitTestVisible = false
            };
            initial.SetResourceReference(Shape.StrokeProperty, brushKey);
            Surface.Children.Add(initial);
        }

        var last = points[^1];
        var dot = new Ellipse
        {
            Width = 7, Height = 7,
            StrokeThickness = 1.5,
            IsHitTestVisible = false
        };
        dot.SetResourceReference(Shape.FillProperty, brushKey);
        dot.SetResourceReference(Shape.StrokeProperty, "SurfaceBrush");
        Canvas.SetLeft(dot, last.X - 3.5);
        Canvas.SetTop(dot, last.Y - 3.5);
        Surface.Children.Add(dot);
    }

    private static double ToY(double value, double height) => TopPad + height - value / 100 * height;

    private void AddLine(double x1, double y1, double x2, double y2, string brushKey, double thickness)
    {
        var line = new Line { X1 = x1, Y1 = y1, X2 = x2, Y2 = y2, StrokeThickness = thickness, IsHitTestVisible = false };
        line.SetResourceReference(Shape.StrokeProperty, brushKey);
        Surface.Children.Add(line);
    }

    private void AddText(string text, double x, double y, double width, double size, TextAlignment alignment)
    {
        var block = new TextBlock
        {
            Text = text, Width = width, FontSize = size, TextAlignment = alignment,
            TextWrapping = TextWrapping.NoWrap, IsHitTestVisible = false
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        Canvas.SetLeft(block, x);
        Canvas.SetTop(block, y);
        Surface.Children.Add(block);
    }

    private static Color ResourceColor(string key)
        => (Application.Current?.TryFindResource(key) as SolidColorBrush)?.Color ?? Colors.Gray;
}
