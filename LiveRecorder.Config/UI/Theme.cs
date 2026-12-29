using System.Drawing.Drawing2D;

namespace LiveRecorder.Config;

internal static class Theme
{
    public static readonly Color Background = ColorFromHex("#F3F5FA");
    public static readonly Color Surface = ColorFromHex("#FFFFFF");
    public static readonly Color SurfaceAlt = ColorFromHex("#F8FAFC");
    public static readonly Color SurfaceSunken = ColorFromHex("#EEF2F8");
    public static readonly Color TextPrimary = ColorFromHex("#0F172A");
    public static readonly Color TextSecondary = ColorFromHex("#64748B");
    public static readonly Color TextMuted = ColorFromHex("#94A3B8");
    public static readonly Color Border = ColorFromHex("#E2E8F0");
    public static readonly Color BorderStrong = ColorFromHex("#CBD5E1");

    public static readonly Color Accent = ColorFromHex("#4F46E5");
    public static readonly Color AccentEnd = ColorFromHex("#7C3AED");
    public static readonly Color AccentSoft = ColorFromHex("#EEF2FF");
    public static readonly Color AccentSoftBorder = ColorFromHex("#C7D2FE");

    public static readonly Color Success = ColorFromHex("#10B981");
    public static readonly Color SuccessSoft = ColorFromHex("#ECFDF5");
    public static readonly Color Info = ColorFromHex("#2563EB");
    public static readonly Color InfoSoft = ColorFromHex("#EFF6FF");
    public static readonly Color Warning = ColorFromHex("#D97706");
    public static readonly Color WarningSoft = ColorFromHex("#FFF7ED");
    public static readonly Color Danger = ColorFromHex("#DC2626");
    public static readonly Color DangerSoft = ColorFromHex("#FEF2F2");

    public static readonly Color Sidebar = ColorFromHex("#0B1220");
    public static readonly Color SidebarSurface = ColorFromHex("#121D33");
    public static readonly Color SidebarHover = ColorFromHex("#192641");
    public static readonly Color SidebarBorder = ColorFromHex("#22304D");
    public static readonly Color SidebarText = ColorFromHex("#E2E8F0");
    public static readonly Color SidebarMuted = ColorFromHex("#8FA0BC");

    public static readonly string FontFamily = "Microsoft YaHei UI";
    public static readonly string IconFamily = "Segoe MDL2 Assets";

    public static readonly Font Small = CreateFont(8.5F);
    public static readonly Font Body = CreateFont(9.5F);
    public static readonly Font BodyMedium = CreateFont(10F);
    public static readonly Font BodyBold = CreateFont(9.5F, FontStyle.Bold);
    public static readonly Font CardTitle = CreateFont(11.5F, FontStyle.Bold);
    public static readonly Font PageTitle = CreateFont(18F, FontStyle.Bold);
    public static readonly Font HeroTitle = CreateFont(17F, FontStyle.Bold);
    public static readonly Font BrandTitle = CreateFont(16F, FontStyle.Bold);
    public static readonly Font ButtonFont = CreateFont(9.5F, FontStyle.Bold);
    public static readonly Font Icon = CreateIconFont(11F);
    public static readonly Font IconSmall = CreateIconFont(9F);
    public static readonly Font IconLarge = CreateIconFont(14F);
    public static readonly Font IconHuge = CreateIconFont(22F);

    public static Font CreateFont(float size, FontStyle style = FontStyle.Regular)
    {
        return new Font(FontFamily, size, style, GraphicsUnit.Point);
    }

    public static Font CreateIconFont(float size)
    {
        return new Font(IconFamily, size, FontStyle.Regular, GraphicsUnit.Point);
    }

    public static int Dpi(Control control, int value)
    {
        return (int)Math.Round(value * control.DeviceDpi / 96.0);
    }

    public static float DpiF(Control control, float value)
    {
        return (float)(value * control.DeviceDpi / 96.0);
    }

    public static Color ColorFromHex(string hex)
    {
        return ColorTranslator.FromHtml(hex);
    }

    public static Color WithAlpha(Color color, int alpha)
    {
        return Color.FromArgb(Math.Clamp(alpha, 0, 255), color);
    }

    public static Color Blend(Color from, Color to, float amount)
    {
        amount = Math.Clamp(amount, 0F, 1F);
        return Color.FromArgb(
            (int)(from.R + (to.R - from.R) * amount),
            (int)(from.G + (to.G - from.G) * amount),
            (int)(from.B + (to.B - from.B) * amount));
    }

    public static GraphicsPath RoundedRect(RectangleF rect, float radius)
    {
        var path = new GraphicsPath();
        if (rect.Width <= 0 || rect.Height <= 0)
        {
            return path;
        }

        radius = Math.Max(0, Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2F));
        if (radius <= 0.5F)
        {
            path.AddRectangle(rect);
            return path;
        }

        var diameter = radius * 2F;
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void FillRounded(Graphics graphics, Color color, RectangleF rect, float radius)
    {
        using var path = RoundedRect(rect, radius);
        using var brush = new SolidBrush(color);
        graphics.FillPath(brush, path);
    }

    public static void FillRoundedGradient(
        Graphics graphics,
        RectangleF rect,
        float radius,
        Color start,
        Color end,
        float angle = 0F)
    {
        using var path = RoundedRect(rect, radius);
        using var brush = new LinearGradientBrush(rect, start, end, angle);
        graphics.FillPath(brush, path);
    }

    public static void DrawRounded(Graphics graphics, Color color, float width, RectangleF rect, float radius)
    {
        using var path = RoundedRect(rect, radius);
        using var pen = new Pen(color, width);
        graphics.DrawPath(pen, path);
    }

    public static (Color Start, Color End) PlatformGradient(string? platform)
    {
        return platform?.Trim().ToLowerInvariant() switch
        {
            "twitcasting" => (ColorFromHex("#0EA5E9"), ColorFromHex("#2563EB")),
            "twitcasting_premier" => (ColorFromHex("#0284C7"), ColorFromHex("#4F46E5")),
            "zaiko" => (ColorFromHex("#EC4899"), ColorFromHex("#8B5CF6")),
            "acfun" => (ColorFromHex("#F59E0B"), ColorFromHex("#EA580C")),
            "acfunmain" => (ColorFromHex("#8B5CF6"), ColorFromHex("#6D28D9")),
            _ => (Accent, AccentEnd),
        };
    }

    public static string PlatformLabel(string? platform)
    {
        return platform?.Trim().ToLowerInvariant() switch
        {
            "twitcasting" => "Twitcasting",
            "twitcasting_premier" => "TC Premier",
            "zaiko" => "Zaiko",
            "acfun" => "AcFun",
            "acfunmain" => "AcFun 主站",
            _ => string.IsNullOrWhiteSpace(platform) ? "未设置平台" : platform!.Trim(),
        };
    }

    public static string Initials(string? name, string? fallback)
    {
        var text = string.IsNullOrWhiteSpace(name) ? fallback : name;
        if (string.IsNullOrWhiteSpace(text))
        {
            return "?";
        }

        text = text.Trim();
        return text.Length == 1 ? text : text[..1].ToUpperInvariant();
    }

    public static string Ellipsis(string? text, int max)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max)
        {
            return text ?? string.Empty;
        }

        return max <= 1 ? text[..1] : text[..(max - 1)] + "…";
    }

    public static void Prepare(Graphics graphics)
    {
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
        graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
    }
}
