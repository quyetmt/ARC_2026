using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace ARCMCP.Plugin.UI;

/// <summary>
/// Edition-specific ribbon icons (MCP Switch, Settings, Power BI).
/// ARC MCP Revit: the icons follow the ARC Ho Chi Minh brand guidelines (Visual
/// Identity 11/2026): the ARC symbol is a square (7.4X x 8.7X) and a circle
/// (diameter 8.7X) overlapping by 0.6X, in BIM Blue #005BAC, with the white
/// "ARC" letters.
/// Another edition replaces this whole file (see brands/&lt;edition&gt;/overrides).
/// </summary>
public static partial class IconFactory
{
    private static readonly Color BimBlue = Color.FromRgb(0, 91, 172); // #005BAC (ARC primary)

    /// <summary>
    /// MCP Switch icon: the ARC symbol. BIM Blue with a green status dot when the
    /// active file's server runs; grey with a grey dot when it is stopped.
    /// </summary>
    public static BitmapSource CreateConnectionIcon(int size, bool isActive = false)
    {
        return CreateTransparentIcon(size, (dc, s) =>
        {
            var symbol = SymbolBounds(s, topInset: s * 0.12);
            DrawSymbol(dc, symbol, isActive ? BimBlue : StoppedGray, letters: s >= 24);
            DrawStatusDot(dc, s, isActive);
        });
    }

    /// <summary>Settings icon: the ARC symbol in BIM Blue with a white gear in its circle.</summary>
    public static BitmapSource CreateSettingsIcon(int size)
    {
        return CreateTransparentIcon(size, (dc, s) =>
        {
            var box = SymbolBounds(s, topInset: (s - s * 8.7 / 15.5) / 2);
            DrawSymbol(dc, box, BimBlue, letters: false);
            double x = box.Width / 15.5;
            var center = new Point(box.Left + 6.8 * x + 4.35 * x, box.Top + 4.35 * x);
            DrawGear(dc, center, outerR: 3.3 * x, innerR: 2.0 * x, penThickness: s * 0.06, hubR: s * 0.08);
        });
    }

    /// <summary>Power BI icon: the ARC symbol in BIM Blue with white rising bars across it.</summary>
    public static BitmapSource CreatePowerBiIcon(int size)
    {
        return CreateTransparentIcon(size, (dc, s) =>
        {
            var box = SymbolBounds(s, topInset: (s - s * 8.7 / 15.5) / 2);
            DrawSymbol(dc, box, BimBlue, letters: false);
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

    /// <summary>The ARC symbol (square + circle) scaled into a box of the given width.</summary>
    private static Rect SymbolBounds(double s, double topInset)
    {
        // Proportions from the brand grid: width 7.4X + 8.7X - 0.6X = 15.5X, height 8.7X.
        double width = s;
        double height = width * 8.7 / 15.5;
        return new Rect(0, topInset, width, height);
    }

    private static void DrawSymbol(DrawingContext dc, Rect box, Color color, bool letters)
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
}
