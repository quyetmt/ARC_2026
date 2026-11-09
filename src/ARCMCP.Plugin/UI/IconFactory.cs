using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ARCMCP.Plugin.UI;

/// <summary>
/// Generates ribbon icons programmatically with vector symbols.
/// ARC MCP: the ribbon icons follow the ARC Ho Chi Minh brand guidelines
/// (Visual Identity 11/2026): the ARC symbol is a square (7.4X x 8.7X) and a
/// circle (diameter 8.7X) overlapping by 0.6X, in BIM Blue #005BAC, with the
/// white "ARC" letters. Secondary colours: Canvas White, Concrete Light Grey
/// #F6F6F6, Monolith Black.
/// </summary>
public static class IconFactory
{
    private static readonly Color BimBlue = Color.FromRgb(0, 91, 172);        // #005BAC (ARC primary)
    private static readonly Color ArcStoppedGray = Color.FromRgb(158, 158, 158);
    private static readonly Color StatusGreen = Color.FromRgb(46, 160, 67);
    private static readonly Color TealPrimary = Color.FromRgb(0, 131, 143);   // #00838F
    private static readonly Color TealDark = Color.FromRgb(0, 96, 100);       // #006064
    private static readonly Color IndigoAccent = Color.FromRgb(92, 107, 192); // #5C6BC0
    private static readonly Color ActiveGreen = Color.FromRgb(46, 125, 50);   // #2E7D32
    private static readonly Color InactiveGray = Color.FromRgb(97, 97, 97);   // #616161

    /// <summary>
    /// MCP Switch icon: the ARC symbol. BIM Blue with a green status dot when the
    /// active file's server runs; grey with a grey dot when it is stopped.
    /// </summary>
    public static BitmapSource CreateConnectionIcon(int size, bool isActive = false)
    {
        return CreateTransparentIcon(size, (dc, s) =>
        {
            var symbol = ArcSymbolBounds(s, topInset: s * 0.12);
            DrawArcSymbol(dc, symbol, isActive ? BimBlue : ArcStoppedGray, letters: s >= 24);

            double r = s * 0.17;
            var center = new Point(s - r - s * 0.02, s - r - s * 0.02);
            dc.DrawEllipse(Brushes.White, null, center, r, r);
            var dot = new SolidColorBrush(isActive ? StatusGreen : ArcStoppedGray);
            dot.Freeze();
            dc.DrawEllipse(dot, null, center, r * 0.72, r * 0.72);
        });
    }

    /// <summary>The ARC symbol (square + circle) scaled into a box of the given width.</summary>
    private static Rect ArcSymbolBounds(double s, double topInset)
    {
        // Proportions from the brand grid: width 7.4X + 8.7X - 0.6X = 15.5X, height 8.7X.
        double width = s;
        double height = width * 8.7 / 15.5;
        return new Rect(0, topInset, width, height);
    }

    private static void DrawArcSymbol(DrawingContext dc, Rect box, Color color, bool letters)
    {
        double x = box.Width / 15.5;
        var brush = new SolidColorBrush(color);
        brush.Freeze();

        // Square block 7.4X x 8.7X, circle block diameter 8.7X overlapping it by 0.6X.
        dc.DrawRectangle(brush, null, new Rect(box.Left, box.Top, 7.4 * x, 8.7 * x));
        double r = 8.7 * x / 2;
        dc.DrawEllipse(brush, null, new Point(box.Left + 6.8 * x + r, box.Top + r), r, r);

        if (!letters) return;

        // White "ARC" letters, 4.6X cap height, starting 1.8X below the top.
        var typeface = new Typeface(new FontFamily("Arial Black"), FontStyles.Normal,
            FontWeights.Black, FontStretches.Normal);
        const double capRatio = 0.716; // Arial Black cap height / em
        double fontSize = 4.6 * x / capRatio;
        var text = new FormattedText("ARC", CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, fontSize, Brushes.White, 1.0);
        double maxWidth = box.Width * 0.92;
        if (text.Width > maxWidth)
        {
            fontSize *= maxWidth / text.Width;
            text.SetFontSize(fontSize);
        }
        // Centre the capitals on the symbol's mid-height.
        double baselineY = box.Top + 4.35 * x + fontSize * capRatio / 2;
        double left = box.Left + (box.Width - text.Width) / 2;
        dc.DrawText(text, new Point(left, baselineY - text.Baseline));
    }

    private static BitmapSource CreateTransparentIcon(int size, Action<DrawingContext, double> drawAction)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            drawAction(dc, size);
        }
        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    /// <summary>Panel icon: chat bubble on indigo background</summary>
    public static BitmapSource CreatePanelIcon(int size)
    {
        return CreateIconWithDrawing(size, IndigoAccent, (dc, s) =>
        {
            double m = s * 0.18;
            var pen = new Pen(Brushes.White, s * 0.07) { LineJoin = PenLineJoin.Round };
            pen.Freeze();

            // Rounded chat bubble
            var bubble = new StreamGeometry();
            using (var ctx = bubble.Open())
            {
                double l = m, t = m, r = s - m, b = s * 0.65;
                double cr = s * 0.08;
                ctx.BeginFigure(new Point(l + cr, t), true, true);
                ctx.LineTo(new Point(r - cr, t), true, true);
                ctx.ArcTo(new Point(r, t + cr), new Size(cr, cr), 0, false, SweepDirection.Clockwise, true, true);
                ctx.LineTo(new Point(r, b - cr), true, true);
                ctx.ArcTo(new Point(r - cr, b), new Size(cr, cr), 0, false, SweepDirection.Clockwise, true, true);
                // Tail
                ctx.LineTo(new Point(s * 0.45, b), true, true);
                ctx.LineTo(new Point(s * 0.30, s - m), true, true);
                ctx.LineTo(new Point(s * 0.35, b), true, true);
                ctx.LineTo(new Point(l + cr, b), true, true);
                ctx.ArcTo(new Point(l, b - cr), new Size(cr, cr), 0, false, SweepDirection.Clockwise, true, true);
                ctx.LineTo(new Point(l, t + cr), true, true);
                ctx.ArcTo(new Point(l + cr, t), new Size(cr, cr), 0, false, SweepDirection.Clockwise, true, true);
            }
            bubble.Freeze();
            dc.DrawGeometry(null, pen, bubble);

            // Three dots inside bubble
            double dotY = (m + s * 0.65) / 2;
            double dotR = s * 0.04;
            for (int i = 0; i < 3; i++)
            {
                double dotX = s * 0.35 + i * s * 0.13;
                dc.DrawEllipse(Brushes.White, null, new Point(dotX, dotY), dotR, dotR);
            }
        });
    }

    /// <summary>Settings icon: the ARC symbol in BIM Blue with a white gear in its circle.</summary>
    public static BitmapSource CreateSettingsIcon(int size)
    {
        return CreateTransparentIcon(size, (dc, s) =>
        {
            var box = ArcSymbolBounds(s, topInset: (s - s * 8.7 / 15.5) / 2);
            DrawArcSymbol(dc, box, BimBlue, letters: false);
            double x = box.Width / 15.5;
            var center = new Point(box.Left + 6.8 * x + 4.35 * x, box.Top + 4.35 * x);
            double outerR = 3.3 * x;
            double innerR = 2.0 * x;
            int teeth = 8;
            var pen = new Pen(Brushes.White, s * 0.06);
            pen.Freeze();

            // Gear outline
            var gear = new StreamGeometry();
            using (var ctx = gear.Open())
            {
                bool first = true;
                for (int i = 0; i < teeth; i++)
                {
                    double angle1 = (2 * Math.PI * i / teeth) - Math.PI / 2;
                    double angle2 = angle1 + Math.PI / teeth * 0.5;
                    double angle3 = angle1 + Math.PI / teeth * 0.8;
                    double angle4 = angle1 + Math.PI / teeth;

                    var p1 = PointOnCircle(center, outerR, angle1);
                    var p2 = PointOnCircle(center, outerR, angle2);
                    var p3 = PointOnCircle(center, innerR, angle3);
                    var p4 = PointOnCircle(center, innerR, angle4);

                    if (first) { ctx.BeginFigure(p1, false, true); first = false; }
                    else ctx.LineTo(p1, true, true);
                    ctx.LineTo(p2, true, true);
                    ctx.LineTo(p3, true, true);
                    ctx.LineTo(p4, true, true);
                }
            }
            gear.Freeze();
            dc.DrawGeometry(null, pen, gear);

            // Center circle
            double centerR = s * 0.08;
            dc.DrawEllipse(Brushes.White, null, center, centerR, centerR);
        });
    }

    /// <summary>
    /// Power BI icon: four bars of increasing height (analytics/dashboard motif)
    /// on a yellow-amber background to evoke the Power BI brand without using
    /// the trademarked logo.
    /// </summary>
    public static BitmapSource CreatePowerBiIcon(int size)
    {
        // ARC MCP: the ARC symbol in BIM Blue with white rising bars across it.
        return CreateTransparentIcon(size, (dc, s) =>
        {
            var box = ArcSymbolBounds(s, topInset: (s - s * 8.7 / 15.5) / 2);
            DrawArcSymbol(dc, box, BimBlue, letters: false);
            double x = box.Width / 15.5;
            double baseY = box.Top + 7.4 * x;
            double barW = 1.8 * x, gap = 1.3 * x;
            for (int i = 0; i < 4; i++)
            {
                double h = (i + 2) * 1.2 * x;
                double left = box.Left + 1.6 * x + i * (barW + gap);
                dc.DrawRectangle(Brushes.White, null, new Rect(left, baseY - h, barW, h));
            }
        });
    }

    /// <summary>Support icon: stylized envelope on indigo background.</summary>
    public static BitmapSource CreateSupportIcon(int size)
    {
        return CreateIconWithDrawing(size, IndigoAccent, (dc, s) =>
        {
            // Envelope body (rounded rectangle)
            double mx = s * 0.15;
            double my = s * 0.25;
            double w = s - 2 * mx;
            double h = s - 2 * my;
            var rect = new Rect(mx, my, w, h);
            var pen = new Pen(Brushes.White, s * 0.06) { LineJoin = PenLineJoin.Round };
            pen.Freeze();
            dc.DrawRoundedRectangle(null, pen, rect, s * 0.05, s * 0.05);

            // Envelope flap (triangle apex pointing down to center)
            var flap = new StreamGeometry();
            using (var ctx = flap.Open())
            {
                ctx.BeginFigure(new Point(mx, my), false, false);
                ctx.LineTo(new Point(s / 2.0, my + h * 0.55), true, true);
                ctx.LineTo(new Point(mx + w, my), true, true);
            }
            flap.Freeze();
            dc.DrawGeometry(null, pen, flap);
        });
    }

    /// <summary>
    /// Stop Auto icon: red square (stop symbol) on a dark-red background when active,
    /// gray when inactive.
    /// </summary>
    public static BitmapSource CreateStopAutoIcon(int size, bool isActive = true)
    {
        var bg = isActive
            ? Color.FromRgb(183, 28, 28)   // #B71C1C deep red
            : InactiveGray;
        return CreateIconWithDrawing(size, bg, (dc, s) =>
        {
            double m = s * 0.28;
            dc.DrawRectangle(Brushes.White, null, new Rect(m, m, s - 2 * m, s - 2 * m));
        });
    }

    private static Point PointOnCircle(Point center, double radius, double angle)
    {
        return new Point(
            center.X + radius * Math.Cos(angle),
            center.Y + radius * Math.Sin(angle));
    }

    private static BitmapSource CreateIconWithDrawing(int size, Color background,
        Action<DrawingContext, double> drawAction)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var brush = new SolidColorBrush(background);
            brush.Freeze();

            double radius = size * 0.2;
            dc.DrawRoundedRectangle(brush, null,
                new Rect(0, 0, size, size), radius, radius);

            drawAction(dc, size);
        }

        var rtb = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }
}
