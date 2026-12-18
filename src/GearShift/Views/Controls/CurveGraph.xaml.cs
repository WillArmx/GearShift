using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace GearShift.Views.Controls;

/// <summary>
/// Editor de curvas estilo Adrenaline: rejilla, curva base de solo lectura y puntos
/// arrastrables. No depende de librerías de gráficos externas; todo se dibuja en un Canvas.
/// </summary>
public sealed partial class CurveGraph : UserControl
{
    /// <summary>Punto de una serie. <see cref="Tag"/> conserva el índice real del punto.</summary>
    public sealed class GraphPoint
    {
        public double X { get; set; }
        public double Y { get; set; }
        public object? Tag { get; set; }

        public GraphPoint(double x, double y, object? tag = null)
        {
            X = x;
            Y = y;
            Tag = tag;
        }
    }

    private const double LeftPad = 44;
    private const double RightPad = 12;
    private const double TopPad = 24;
    private const double BottomPad = 28;
    private const double HandleRadius = 6;

    private readonly List<GraphPoint> _points = new();
    private List<GraphPoint> _background = new();
    private List<GraphPoint> _preview = new();
    private readonly List<Ellipse> _handles = new();
    private Polyline? _curveLine;
    private Polygon? _areaShape;
    private Line? _guideHorizontal;
    private Line? _guideVertical;
    private Border? _guideXBadge;
    private Border? _guideYBadge;
    private TextBlock? _guideXText;
    private TextBlock? _guideYText;
    private int _dragIndex = -1;
    private int _selectedIndex = -1;

    public double XMin { get; set; } = 0;
    public double XMax { get; set; } = 100;
    public double YMin { get; set; } = 0;
    public double YMax { get; set; } = 100;
    public double XStep { get; set; } = 10;
    public double YStep { get; set; } = 10;
    public string XTitle { get; set; } = "";
    public string YTitle { get; set; } = "";

    /// <summary>Si es true, los puntos solo se mueven en vertical (curva V/F).</summary>
    public bool LockX { get; set; }

    /// <summary>Permite añadir puntos con doble clic y borrarlos con clic derecho.</summary>
    public bool AllowAddRemove { get; set; }

    /// <summary>Número máximo de puntos visibles. Cero significa sin límite.</summary>
    public int MaxPoints { get; set; }

    /// <summary>Rellena el área bajo la curva (útil para la curva del ventilador).</summary>
    public bool ShowArea { get; set; }

    /// <summary>Permite arrastrar, añadir y borrar puntos. En modo automático la curva es solo lectura.</summary>
    public bool IsEditable { get; set; } = true;

    /// <summary>
    /// En modo automático la curva se dibuja en gris (valor por defecto del controlador)
    /// y deja de ser editable, sin ocultarse.
    /// </summary>
    public static readonly DependencyProperty IsAutomaticProperty = DependencyProperty.Register(
        nameof(IsAutomatic), typeof(bool), typeof(CurveGraph),
        new PropertyMetadata(false, (d, _) => ((CurveGraph)d).Redraw()));

    public bool IsAutomatic
    {
        get => (bool)GetValue(IsAutomaticProperty);
        set => SetValue(IsAutomaticProperty, value);
    }

    /// <summary>
    /// Dibuja el primer y último punto prolongados en horizontal hasta los bordes del gráfico.
    /// Solo afecta al dibujo: los puntos editables mantienen sus coordenadas reales.
    /// </summary>
    public bool ExtendEndsToEdges { get; set; }

    /// <summary>Formatea el tooltip con las unidades reales de cada serie.</summary>
    public Func<GraphPoint, string>? PointToolTipFormatter { get; set; }

    /// <summary>Formatea el valor del eje X en las guías del punto seleccionado.</summary>
    public Func<double, string>? XAxisFormatter { get; set; }

    /// <summary>Formatea el valor del eje Y en las guías del punto seleccionado.</summary>
    public Func<double, string>? YAxisFormatter { get; set; }

    /// <summary>Línea vertical opcional (por ejemplo, el límite de voltaje máximo).</summary>
    public double MarkerX { get; set; } = double.NaN;

    /// <summary>Etiqueta opcional de la línea vertical.</summary>
    public string? MarkerLabel { get; set; }

    /// <summary>Puntos que se dibujan atenuados (por ejemplo, los que superan un límite).</summary>
    public Func<GraphPoint, bool>? IsPointDimmed { get; set; }

    /// <summary>Se dispara después de cada arrastre, adición o borrado.</summary>
    public event EventHandler? PointsChanged;

    /// <summary>Se dispara cuando cambia el punto seleccionado (o se deselecciona).</summary>
    public event EventHandler<GraphPoint?>? SelectedPointChanged;

    public CurveGraph() => InitializeComponent();

    public int SelectedIndex => _selectedIndex;
    public GraphPoint? SelectedPoint => _selectedIndex >= 0 && _selectedIndex < _points.Count
        ? _points[_selectedIndex]
        : null;

    public void SetBackground(IEnumerable<GraphPoint>? points)
        => _background = points?.ToList() ?? new List<GraphPoint>();

    /// <summary>
    /// Curva que se dibuja en trazo continuo por encima de la de referencia. Permite mostrar
    /// la curva realmente aplicada (por ejemplo, la curva V/F con sus deltas interpolados)
    /// mientras los tiradores siguen siendo solo los puntos de control editables.
    /// </summary>
    public void SetPreviewCurve(IEnumerable<GraphPoint>? points)
    {
        _preview = points?.ToList() ?? new List<GraphPoint>();
        // Sin redibujar, la línea conserva la forma anterior y el usuario no ve el cambio.
        Redraw();
    }

    public void SetPoints(IEnumerable<GraphPoint> points)
    {
        FinishDrag(notify: false);
        _points.Clear();
        _points.AddRange(points);
        if (!LockX) _points.Sort((a, b) => a.X.CompareTo(b.X));
        _selectedIndex = Math.Clamp(_selectedIndex, -1, _points.Count - 1);
        Redraw();
    }

    public IReadOnlyList<GraphPoint> GetPoints() => _points.AsReadOnly();

    /// <summary>Selecciona un punto por su etiqueta (índice V/F) y lo resalta.</summary>
    public void SelectPointByTag(object tag)
    {
        var index = _points.FindIndex(p => Equals(p.Tag, tag));
        SelectPoint(index);
    }

    /// <summary>Cambia un punto desde un editor de texto y publica el cambio.</summary>
    public bool SetPointValue(object tag, double x, double y)
    {
        var index = _points.FindIndex(p => Equals(p.Tag, tag));
        if (index < 0) return false;
        _points[index].X = Math.Clamp(x, XMin, XMax);
        _points[index].Y = Math.Clamp(y, YMin, YMax);
        if (!LockX) _points.Sort((a, b) => a.X.CompareTo(b.X));
        _selectedIndex = index;
        Redraw();
        PointsChanged?.Invoke(this, EventArgs.Empty);
        SelectedPointChanged?.Invoke(this, SelectedPoint);
        return true;
    }

    /// <summary>
    /// Fija la frecuencia de un punto y de todos los que quedan a su derecha (mayor voltaje).
    /// Devuelve el número de puntos modificados. Se usa en la curva V/F para «fijar desde aquí».
    /// </summary>
    public int SetPointAndFollowing(object tag, double y)
    {
        var start = _points.FindIndex(p => Equals(p.Tag, tag));
        if (start < 0) return 0;

        var value = Math.Clamp(y, YMin, YMax);
        var changed = 0;
        for (var i = start; i < _points.Count; i++)
        {
            if (Math.Abs(_points[i].Y - value) < 0.01) continue;
            _points[i].Y = value;
            changed++;
        }
        if (changed == 0) return 0;

        _selectedIndex = start;
        Redraw();
        PointsChanged?.Invoke(this, EventArgs.Empty);
        SelectedPointChanged?.Invoke(this, SelectedPoint);
        return changed;
    }

    private void SelectPoint(int index)
    {
        if (index < -1 || index >= _points.Count) index = -1;
        if (_selectedIndex == index) return;
        _selectedIndex = index;
        Redraw();
        SelectedPointChanged?.Invoke(this, SelectedPoint);
    }

    private double PlotWidth => Math.Max(10, Surface.ActualWidth - LeftPad - RightPad);
    private double PlotHeight => Math.Max(10, Surface.ActualHeight - TopPad - BottomPad);

    private double ToScreenX(double x) => LeftPad + (x - XMin) / (XMax - XMin) * PlotWidth;
    private double ToScreenY(double y) => TopPad + PlotHeight - (y - YMin) / (YMax - YMin) * PlotHeight;
    private double ToDataX(double sx) => XMin + (sx - LeftPad) / PlotWidth * (XMax - XMin);
    private double ToDataY(double sy) => YMin + (TopPad + PlotHeight - sy) / PlotHeight * (YMax - YMin);

    private void Surface_SizeChanged(object sender, SizeChangedEventArgs e) => Redraw();

    public void Redraw()
    {
        if (!IsLoaded || Surface.ActualWidth <= 0 || Surface.ActualHeight <= 0) return;
        Surface.Children.Clear();
        _handles.Clear();
        _curveLine = null;
        _areaShape = null;

        DrawGrid();
        DrawMarker();
        if (ShowArea && _points.Count > 1) DrawArea();
        if (_background.Count > 1) DrawPolyline(_background, "CurveBaseBrush", 1.5, true);
        if (_points.Count == 0) return;

        DrawPolyline(CurveLinePoints(), IsAutomatic ? "CurveIdleLineBrush" : "CurveLineBrush", 2.5, false);
        DrawHandles();
        DrawPointGuides();
    }

    private void DrawGrid()
    {
        // La unidad X va en la esquina superior derecha: abajo se solaparía
        // con la primera etiqueta de la rejilla cuando el rango empieza lejos de cero.
        AddText(XTitle, LeftPad + PlotWidth - 36, 0, 12, "CurveTextBrush");
        var yTitle = new TextBlock
        {
            Text = YTitle,
            FontSize = 12,
            Foreground = ResourceBrush("CurveTextBrush")
        };
        yTitle.SetResourceReference(TextBlock.ForegroundProperty, "CurveTextBrush");
        // La etiqueta del eje Y va justo dentro del área de dibujo para no solaparse con el valor 100.
        Canvas.SetLeft(yTitle, LeftPad + 2);
        Canvas.SetTop(yTitle, 0);
        Surface.Children.Add(yTitle);

        // Los rangos amplios (por ejemplo 400-1300 mV) con el paso por defecto
        // generan decenas de etiquetas que se superponen. Reduce el número de
        // marcas según el espacio disponible sin alterar los datos de la curva.
        var xStep = EffectiveStep(XMin, XMax, XStep, PlotWidth, 46);
        for (var x = XMin; x <= XMax + 0.001; x += xStep)
        {
            var sx = ToScreenX(x);
            AddLine(sx, TopPad, sx, TopPad + PlotHeight, "CurveGridBrush", 1);
            AddText(Math.Round(x).ToString("0"), sx - 18, TopPad + PlotHeight + 5, 12, "CurveTextBrush", 36);
        }

        var yStep = EffectiveStep(YMin, YMax, YStep, PlotHeight, 26);
        for (var y = YMin; y <= YMax + 0.001; y += yStep)
        {
            var sy = ToScreenY(y);
            AddLine(LeftPad, sy, LeftPad + PlotWidth, sy, "CurveGridBrush", 1);
            AddText(Math.Round(y).ToString("0"), 2, sy - 7, 12, "CurveTextBrush", 38);
        }

        AddLine(LeftPad, TopPad, LeftPad, TopPad + PlotHeight, "CurveGridBrush", 1);
        AddLine(LeftPad, TopPad + PlotHeight, LeftPad + PlotWidth, TopPad + PlotHeight, "CurveGridBrush", 1);
    }

    /// <summary>Paso de rejilla que garantiza espacio suficiente entre etiquetas.</summary>
    private static double EffectiveStep(double min, double max, double requestedStep, double available, double minSpacing)
    {
        var span = Math.Max(0, max - min);
        var step = requestedStep > 0 ? requestedStep : 1;
        if (span <= 0 || available <= 0) return step;

        var maxTicks = Math.Max(1, Math.Floor(available / minSpacing));
        while (span / step > maxTicks && step < span) step *= 2;
        return step;
    }

    private void DrawMarker()
    {
        if (double.IsNaN(MarkerX) || MarkerX <= XMin || MarkerX >= XMax) return;
        var sx = ToScreenX(MarkerX);
        var line = new Line
        {
            X1 = sx,
            Y1 = TopPad,
            X2 = sx,
            Y2 = TopPad + PlotHeight,
            StrokeThickness = 1.6,
            StrokeDashArray = new DoubleCollection(new[] { 4.0, 3.0 }),
            IsHitTestVisible = false
        };
        line.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        Surface.Children.Add(line);
        if (string.IsNullOrWhiteSpace(MarkerLabel)) return;

        var text = CreateGuideText();
        text.Text = MarkerLabel;
        text.FontSize = 11;
        var badge = CreateGuideBadge(text);
        badge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var width = Math.Max(40, badge.DesiredSize.Width);
        Canvas.SetLeft(badge, Math.Clamp(sx - width / 2, LeftPad, Math.Max(LeftPad, LeftPad + PlotWidth - width)));
        Canvas.SetTop(badge, TopPad + 4);
        Surface.Children.Add(badge);
    }

    private void DrawArea()
    {
        var points = CurveLinePoints();
        var areaKey = IsAutomatic ? "CurveIdleAreaBrush" : "CurveAreaBrush";
        var polygon = new Polygon
        {
            Fill = ResourceBrush(areaKey),
            IsHitTestVisible = false
        };
        polygon.SetResourceReference(Polygon.FillProperty, areaKey);
        foreach (var p in points)
            polygon.Points.Add(new Point(ToScreenX(p.X), ToScreenY(p.Y)));
        polygon.Points.Add(new Point(ToScreenX(points[^1].X), ToScreenY(YMin)));
        polygon.Points.Add(new Point(ToScreenX(points[0].X), ToScreenY(YMin)));
        Surface.Children.Add(polygon);
        _areaShape = polygon;
    }

    /// <summary>
    /// Puntos del trazo principal. Si hay una curva de vista previa se usa esa (la que se
    /// aplicará realmente); durante un arrastre se usan los tiradores para que la línea
    /// siga al puntero sin parpadeos.
    /// </summary>
    private List<GraphPoint> CurveLinePoints()
    {
        if (_dragIndex < 0 && _preview.Count > 1) return _preview;
        return DrawablePoints();
    }

    /// <summary>
    /// Puntos dibujados. Con ExtendEndsToEdges se añaden dos puntos virtuales en los bordes
    /// con la Y de los extremos; los puntos editables conservan sus coordenadas reales.
    /// </summary>
    private List<GraphPoint> DrawablePoints()
    {
        if (!ExtendEndsToEdges || _points.Count == 0) return _points;

        var points = new List<GraphPoint>(_points.Count + 2);
        var first = _points[0];
        var last = _points[^1];
        if (first.X > XMin) points.Add(new GraphPoint(XMin, first.Y, first.Tag));
        points.AddRange(_points);
        if (last.X < XMax) points.Add(new GraphPoint(XMax, last.Y, last.Tag));
        return points;
    }

    private void DrawPolyline(IReadOnlyList<GraphPoint> points, string brushKey, double thickness, bool dashed)
    {
        var polyline = new Polyline
        {
            StrokeThickness = thickness,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false
        };
        polyline.SetResourceReference(Shape.StrokeProperty, brushKey);
        if (dashed) polyline.StrokeDashArray = new DoubleCollection(new[] { 5.0, 4.0 });
        foreach (var p in points)
            polyline.Points.Add(new Point(ToScreenX(p.X), ToScreenY(p.Y)));
        Surface.Children.Add(polyline);
        if (brushKey == "CurveLineBrush") _curveLine = polyline;
    }

    private string FormatPoint(GraphPoint p)
        => PointToolTipFormatter?.Invoke(p) ?? $"X {p.X:0}  ·  Y {p.Y:0}";

    private void DrawHandles()
    {
        for (var i = 0; i < _points.Count; i++)
        {
            var p = _points[i];
            var selected = i == _selectedIndex;
            var handleKey = IsAutomatic
                ? (selected ? "CurveHandleSelectedBrush" : "CurveIdleHandleBrush")
                : (selected ? "CurveHandleSelectedBrush" : "CurveHandleBrush");
            var ellipse = new Ellipse
            {
                Width = (selected ? HandleRadius + 2 : HandleRadius) * 2,
                Height = (selected ? HandleRadius + 2 : HandleRadius) * 2,
                Fill = ResourceBrush(handleKey),
                Stroke = ResourceBrush("CurveHandleStrokeBrush"),
                StrokeThickness = selected ? 3 : 2,
                Opacity = !selected && IsPointDimmed?.Invoke(p) == true ? 0.38 : 1.0,
                Tag = i,
                ToolTip = FormatPoint(p)
            };
            ellipse.SetResourceReference(Shape.FillProperty, handleKey);
            ellipse.SetResourceReference(Shape.StrokeProperty, "CurveHandleStrokeBrush");
            Canvas.SetLeft(ellipse, ToScreenX(p.X) - ellipse.Width / 2);
            Canvas.SetTop(ellipse, ToScreenY(p.Y) - ellipse.Height / 2);
            Surface.Children.Add(ellipse);
            _handles.Add(ellipse);
        }
    }

    /// <summary>
    /// Dos guías perpendiculares desde el punto seleccionado hasta los bordes del área de dibujo:
    /// una horizontal hacia la izquierda (valor del eje Y) y otra vertical hacia abajo (valor del eje X).
    /// Los valores se muestran en etiquetas sobre los bordes para leerlos sin tablas superiores.
    /// </summary>
    private void DrawPointGuides()
    {
        _guideHorizontal = new Line
        {
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection(new[] { 3.0, 3.0 }),
            IsHitTestVisible = false
        };
        _guideHorizontal.SetResourceReference(Shape.StrokeProperty, "CurveGuideBrush");

        _guideVertical = new Line
        {
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection(new[] { 3.0, 3.0 }),
            IsHitTestVisible = false
        };
        _guideVertical.SetResourceReference(Shape.StrokeProperty, "CurveGuideBrush");

        _guideXText = CreateGuideText();
        _guideYText = CreateGuideText();
        _guideXBadge = CreateGuideBadge(_guideXText);
        _guideYBadge = CreateGuideBadge(_guideYText);

        Surface.Children.Add(_guideHorizontal);
        Surface.Children.Add(_guideVertical);
        Surface.Children.Add(_guideXBadge);
        Surface.Children.Add(_guideYBadge);
        UpdatePointGuides();
    }

    private static TextBlock CreateGuideText()
    {
        var text = new TextBlock
        {
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center,
            IsHitTestVisible = false
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "CurveTextBrush");
        return text;
    }

    private static Border CreateGuideBadge(TextBlock text)
    {
        var badge = new Border
        {
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(6, 2, 6, 2),
            IsHitTestVisible = false,
            Child = text
        };
        badge.SetResourceReference(Border.BackgroundProperty, "CurveGuideLabelBackgroundBrush");
        badge.SetResourceReference(Border.BorderBrushProperty, "CurveGuideBrush");
        badge.BorderThickness = new Thickness(1);
        return badge;
    }

    /// <summary>Actualiza la geometría y las etiquetas de las guías del punto seleccionado.</summary>
    private void UpdatePointGuides()
    {
        if (_guideHorizontal is null || _guideVertical is null || _guideXBadge is null || _guideYBadge is null
            || _guideXText is null || _guideYText is null) return;

        var visible = !IsAutomatic && _selectedIndex >= 0 && _selectedIndex < _points.Count;
        var state = visible ? Visibility.Visible : Visibility.Collapsed;
        _guideHorizontal.Visibility = state;
        _guideVertical.Visibility = state;
        _guideXBadge.Visibility = state;
        _guideYBadge.Visibility = state;
        if (!visible) return;

        var point = _points[_selectedIndex];
        var px = ToScreenX(point.X);
        var py = ToScreenY(point.Y);
        var bottom = TopPad + PlotHeight;
        var right = LeftPad + PlotWidth;

        _guideHorizontal.X1 = LeftPad;
        _guideHorizontal.Y1 = py;
        _guideHorizontal.X2 = px;
        _guideHorizontal.Y2 = py;
        _guideVertical.X1 = px;
        _guideVertical.Y1 = py;
        _guideVertical.X2 = px;
        _guideVertical.Y2 = bottom;

        _guideYText.Text = YAxisFormatter?.Invoke(point.Y) ?? $"{point.Y:0} {YTitle}";
        _guideXText.Text = XAxisFormatter?.Invoke(point.X) ?? $"{point.X:0} {XTitle}";

        // La etiqueta X se centra bajo el punto, dentro del área de dibujo.
        _guideXBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var xWidth = Math.Max(40, _guideXBadge.DesiredSize.Width);
        Canvas.SetLeft(_guideXBadge, Math.Clamp(px - xWidth / 2, 2, Math.Max(2, right - xWidth - 2)));
        Canvas.SetTop(_guideXBadge, bottom - 24);

        // La etiqueta Y queda junto al borde izquierdo, alineada con el punto.
        _guideYBadge.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var yHeight = Math.Max(20, _guideYBadge.DesiredSize.Height);
        Canvas.SetLeft(_guideYBadge, LeftPad + 4);
        Canvas.SetTop(_guideYBadge, Math.Clamp(py - yHeight / 2, TopPad, Math.Max(TopPad, bottom - yHeight)));
    }

    /// <summary>
    /// Durante un arrastre se actualizan solo geometría y tiradores. No se reasignan tooltips:
    /// hacerlo en cada MouseMove hacía que WPF reabriera el ToolTip y podía dejar el ratón capturado.
    /// </summary>
    private void UpdateCurveGeometry()
    {
        if (_curveLine is null)
        {
            Redraw();
            return;
        }

        var drawable = CurveLinePoints();
        _curveLine.Points.Clear();
        foreach (var p in drawable)
            _curveLine.Points.Add(new Point(ToScreenX(p.X), ToScreenY(p.Y)));

        if (_areaShape is not null)
        {
            _areaShape.Points.Clear();
            foreach (var p in drawable)
                _areaShape.Points.Add(new Point(ToScreenX(p.X), ToScreenY(p.Y)));
            _areaShape.Points.Add(new Point(ToScreenX(drawable[^1].X), ToScreenY(YMin)));
            _areaShape.Points.Add(new Point(ToScreenX(drawable[0].X), ToScreenY(YMin)));
        }

        for (var i = 0; i < _handles.Count && i < _points.Count; i++)
        {
            var p = _points[i];
            Canvas.SetLeft(_handles[i], ToScreenX(p.X) - _handles[i].Width / 2);
            Canvas.SetTop(_handles[i], ToScreenY(p.Y) - _handles[i].Height / 2);
        }

        UpdatePointGuides();
    }

    private static Brush ResourceBrush(string key)
        => Application.Current?.TryFindResource(key) as Brush ?? Brushes.Gray;

    private void AddLine(double x1, double y1, double x2, double y2, string brushKey, double thickness)
    {
        var line = new Line
        {
            X1 = x1, Y1 = y1, X2 = x2, Y2 = y2,
            StrokeThickness = thickness,
            IsHitTestVisible = false
        };
        line.SetResourceReference(Shape.StrokeProperty, brushKey);
        Surface.Children.Add(line);
    }

    private void AddText(string text, double x, double y, double size, string brushKey, double width = 36)
    {
        var block = new TextBlock
        {
            Text = text,
            FontSize = size,
            Width = width,
            TextAlignment = TextAlignment.Center,
            IsHitTestVisible = false
        };
        block.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        Canvas.SetLeft(block, x);
        Canvas.SetTop(block, y);
        Surface.Children.Add(block);
    }

    private int FindHandle(Point mouse)
    {
        for (var i = 0; i < _points.Count; i++)
        {
            var dx = ToScreenX(_points[i].X) - mouse.X;
            var dy = ToScreenY(_points[i].Y) - mouse.Y;
            if (dx * dx + dy * dy <= 144) return i;
        }
        return -1;
    }

    private void Surface_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsEditable) return;

        // Un arrastre olvidado se cierra antes de empezar otro. Así un doble clic o un cambio
        // de pestaña nunca deja un punto "pegado" al cursor.
        if (_dragIndex >= 0) FinishDrag();

        if (e.ClickCount == 2 && AllowAddRemove)
        {
            AddPointAt(e.GetPosition(Surface));
            e.Handled = true;
            return;
        }

        var index = FindHandle(e.GetPosition(Surface));
        if (index < 0)
        {
            SelectPoint(-1);
            return;
        }

        _dragIndex = index;
        SelectPoint(index);
        Surface.CaptureMouse();
        e.Handled = true;
    }

    private void Surface_MouseMove(object sender, MouseEventArgs e)
    {
        if (_dragIndex < 0 || _dragIndex >= _points.Count) return;

        // Defensa final: si el botón ya no está pulsado o la captura se perdió sin evento,
        // se termina el arrastre en lugar de seguir moviendo el punto con el cursor.
        if (e.LeftButton != MouseButtonState.Pressed || !Surface.IsMouseCaptured)
        {
            FinishDrag();
            return;
        }

        var mouse = e.GetPosition(Surface);
        var x = Math.Clamp(ToDataX(mouse.X), XMin, XMax);
        var y = Math.Clamp(ToDataY(mouse.Y), YMin, YMax);

        if (LockX)
        {
            x = _points[_dragIndex].X;
        }
        else
        {
            var lower = _dragIndex > 0 ? _points[_dragIndex - 1].X + 1 : XMin;
            var upper = _dragIndex < _points.Count - 1 ? _points[_dragIndex + 1].X - 1 : XMax;
            if (upper <= lower) upper = lower;
            x = Math.Clamp(x, lower, upper);
        }

        var point = _points[_dragIndex];
        point.X = x;
        point.Y = y;
        UpdateCurveGeometry();
    }

    private void Surface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        FinishDrag();
        e.Handled = true;
    }

    private void Root_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        // El evento de tunnelling llega incluso si la captura se perdió al cambiar de ventana.
        if (_dragIndex >= 0) FinishDrag();
    }

    private void Surface_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_dragIndex >= 0 && e.LeftButton != MouseButtonState.Pressed) FinishDrag();
    }

    private void Surface_LostMouseCapture(object sender, MouseEventArgs e) => FinishDrag();

    private void CurveGraph_Unloaded(object sender, RoutedEventArgs e) => FinishDrag(notify: false);

    private void CurveGraph_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible) FinishDrag();
    }

    /// <summary>Termina el arrastre de forma idempotente y libera siempre la captura.</summary>
    private void FinishDrag(bool notify = true)
    {
        if (_dragIndex < 0)
        {
            if (Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();
            return;
        }

        // Se limpia el índice antes de liberar: LostMouseCapture puede reentrar aquí.
        _dragIndex = -1;
        if (Surface.IsMouseCaptured) Surface.ReleaseMouseCapture();

        var selected = _points.Count > 0 && _selectedIndex >= 0 && _selectedIndex < _points.Count
            ? _points[_selectedIndex]
            : null;
        if (!LockX) _points.Sort((a, b) => a.X.CompareTo(b.X));
        if (selected is not null)
        {
            var newIndex = _points.IndexOf(selected);
            if (newIndex >= 0) _selectedIndex = newIndex;
        }

        Redraw();
        if (notify) PointsChanged?.Invoke(this, EventArgs.Empty);
        SelectedPointChanged?.Invoke(this, SelectedPoint);
    }

    private void Surface_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!IsEditable || !AllowAddRemove || _points.Count <= 2) return;
        var index = FindHandle(e.GetPosition(Surface));
        if (index < 0) return;
        if (_dragIndex >= 0) FinishDrag(notify: false);
        _points.RemoveAt(index);
        if (_selectedIndex >= _points.Count) _selectedIndex = _points.Count - 1;
        e.Handled = true;
        Redraw();
        PointsChanged?.Invoke(this, EventArgs.Empty);
        SelectedPointChanged?.Invoke(this, SelectedPoint);
    }

    private void AddPointAt(Point mouse)
    {
        if (mouse.X < LeftPad || mouse.X > LeftPad + PlotWidth
            || mouse.Y < TopPad || mouse.Y > TopPad + PlotHeight) return;
        if (FindHandle(mouse) >= 0) return;
        if (MaxPoints > 0 && _points.Count >= MaxPoints) return;

        var point = new GraphPoint(
            Math.Clamp(Math.Round(ToDataX(mouse.X)), XMin, XMax),
            Math.Clamp(Math.Round(ToDataY(mouse.Y)), YMin, YMax));
        _points.Add(point);
        if (!LockX) _points.Sort((a, b) => a.X.CompareTo(b.X));
        _selectedIndex = _points.IndexOf(point);
        Redraw();
        PointsChanged?.Invoke(this, EventArgs.Empty);
        SelectedPointChanged?.Invoke(this, SelectedPoint);
    }
}
