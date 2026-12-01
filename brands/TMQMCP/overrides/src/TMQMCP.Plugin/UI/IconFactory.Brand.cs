using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TMQMCP.Plugin.UI;

/// <summary>
/// Edition-specific ribbon icons (MCP Switch, Settings, Power BI) of TMQ MCP:
/// a rounded teal badge. The MCP Switch badge carries the letters "TMQ" (a single
/// "T" at 16 px) and a status dot; it turns grey while the server is stopped.
/// </summary>
public static partial class IconFactory
{
    private static readonly Color BadgeTeal = Color.FromRgb(15, 118, 110); // #0F766E

    /// <summary>MCP Switch icon: teal badge with a green dot when the active file's server runs, grey when stopped.</summary>
    public static BitmapSource CreateConnectionIcon(int size, bool isActive = false)
    {
        return CreateTransparentIcon(size, (dc, s) =>
        {
            var badge = BadgeBounds(s);
            DrawBadge(dc, badge, isActive ? BadgeTeal : StoppedGray);
            DrawLetters(dc, badge, s >= 24 ? "TMQ" : "T");
            DrawStatusDot(dc, s, isActive);
        });
    }

    /// <summary>Settings icon: teal badge with a white gear.</summary>
    public static BitmapSource CreateSettingsIcon(int size)
    {
        return CreateTransparentIcon(size, (dc, s) =>
        {
            var badge = BadgeBounds(s);
            DrawBadge(dc, badge, BadgeTeal);
            var center = new Point(badge.Left + badge.Width / 2, badge.Top + badge.Height / 2);
            DrawGear(dc, center, outerR: badge.Height * 0.36, innerR: badge.Height * 0.22,
                penThickness: s * 0.06, hubR: s * 0.07);
        });
    }

    /// <summary>Power BI icon: teal badge with white rising bars.</summary>
    public static BitmapSource CreatePowerBiIcon(int size)
    {
        return CreateTransparentIcon(size, (dc, s) =>
        {
            var badge = BadgeBounds(s);
            DrawBadge(dc, badge, BadgeTeal);
            double inner = badge.Width * 0.64;
            double barW = inner / 4 * 0.62;
            double gap = (inner - 4 * barW) / 3;
            double left0 = badge.Left + (badge.Width - inner) / 2;
            double baseY = badge.Bottom - badge.Height * 0.2;
            for (int i = 0; i < 4; i++)
            {
                double h = badge.Height * (0.18 + 0.14 * i);
                dc.DrawRectangle(Brushes.White, null, new Rect(left0 + i * (barW + gap), baseY - h, barW, h));
            }
        });
    }

    /// <summary>The badge: full width, a little shorter than the icon so it sits like a label.</summary>
    private static Rect BadgeBounds(double s)
    {
        double height = s * 0.74;
        return new Rect(0, (s - height) / 2, s, height);
    }

    private static void DrawBadge(DrawingContext dc, Rect badge, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        double radius = badge.Height * 0.24;
        dc.DrawRoundedRectangle(brush, null, badge, radius, radius);
    }

    private static void DrawLetters(DrawingContext dc, Rect badge, string letters)
    {
        var typeface = new Typeface(new FontFamily("Arial Black"), FontStyles.Normal,
            FontWeights.Black, FontStretches.Normal);
        const double capRatio = 0.716; // Arial Black cap height / em
        double fontSize = badge.Height * 0.52 / capRatio;
        var text = new FormattedText(letters, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            typeface, fontSize, Brushes.White, 1.0);
        double maxWidth = badge.Width * 0.86;
        if (text.Width > maxWidth)
        {
            fontSize *= maxWidth / text.Width;
            text.SetFontSize(fontSize);
        }
        // Centre the capitals on the badge.
        double baselineY = badge.Top + badge.Height / 2 + fontSize * capRatio / 2;
        double left = badge.Left + (badge.Width - text.Width) / 2;
        dc.DrawText(text, new Point(left, baselineY - text.Baseline));
    }
}
