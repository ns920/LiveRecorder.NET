using System.Drawing.Drawing2D;

namespace LiveRecorder.Config;

internal sealed class StreamerCard : Control
{
    private readonly Font _nameFont = Theme.CreateFont(10.5F, FontStyle.Bold);
    private readonly Font _subFont = Theme.CreateFont(8.5F);
    private readonly Font _avatarFont = Theme.CreateFont(14F, FontStyle.Bold);
    private readonly Font _pillFont = Theme.CreateFont(7.5F, FontStyle.Bold);
    private readonly Font _chipFont = Theme.CreateFont(8F, FontStyle.Bold);
    private bool _hover;
    private bool _selected;
    private StreamerOptions? _streamer;

    public StreamerOptions? Streamer
    {
        get => _streamer;
        set
        {
            _streamer = value;
            AccessibleName = value?.Name ?? value?.Channel ?? "主播";
            Invalidate();
        }
    }

    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value)
            {
                return;
            }

            _selected = value;
            Invalidate();
        }
    }

    public StreamerCard()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        Cursor = Cursors.Hand;
        BackColor = Theme.Sidebar;
        AccessibleRole = AccessibleRole.ListItem;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        var streamer = _streamer;
        var rect = new RectangleF(0.5F, 0.5F, ClientSize.Width - 1F, ClientSize.Height - 1F);
        var radius = Theme.DpiF(this, 16);

        if (_selected)
        {
            var (start, end) = Theme.PlatformGradient(streamer?.Type);
            Theme.FillRoundedGradient(e.Graphics, rect, radius, start, end);
        }
        else
        {
            var fill = _hover ? Theme.SidebarHover : Theme.SidebarSurface;
            Theme.FillRounded(e.Graphics, fill, rect, radius);
            Theme.DrawRounded(e.Graphics, _hover ? Theme.ColorFromHex("#2B3C5E") : Theme.SidebarBorder, 1F, rect, radius);
        }

        if (_selected)
        {
            DrawDecorations(e.Graphics, rect);
        }

        var padding = Theme.Dpi(this, 15);
        var avatarSize = Theme.Dpi(this, 46);
        var avatarRect = new RectangleF(padding, padding, avatarSize, avatarSize);
        var (platformStart, platformEnd) = Theme.PlatformGradient(streamer?.Type);

        if (_selected)
        {
            Theme.FillRounded(e.Graphics, Theme.WithAlpha(Color.White, 30), avatarRect, avatarSize / 2F);
            Theme.DrawRounded(e.Graphics, Theme.WithAlpha(Color.White, 85), 1F, avatarRect, avatarSize / 2F);
        }
        else
        {
            Theme.FillRoundedGradient(e.Graphics, avatarRect, avatarSize / 2F, platformStart, platformEnd);
        }

        TextRenderer.DrawText(
            e.Graphics,
            Theme.Initials(streamer?.Name, streamer?.Channel),
            _avatarFont,
            Rectangle.Round(avatarRect),
            Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        var platformLabel = Theme.PlatformLabel(streamer?.Type);
        var platformSize = TextRenderer.MeasureText(e.Graphics, platformLabel, _pillFont, Size.Empty, TextFormatFlags.SingleLine);
        var pillWidth = platformSize.Width + Theme.Dpi(this, 18);
        var pillHeight = Theme.Dpi(this, 22);
        var pillRect = new RectangleF(
            ClientSize.Width - padding - pillWidth,
            padding,
            pillWidth,
            pillHeight);
        Theme.FillRounded(
            e.Graphics,
            _selected ? Theme.WithAlpha(Color.White, 32) : Theme.ColorFromHex("#0D172A"),
            pillRect,
            pillHeight / 2F);
        TextRenderer.DrawText(
            e.Graphics,
            platformLabel,
            _pillFont,
            Rectangle.Round(pillRect),
            _selected ? Color.White : Theme.ColorFromHex("#A5B4FC"),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        var textLeft = padding + avatarSize + Theme.Dpi(this, 12);
        var textWidth = Math.Max(0, (int)pillRect.Left - textLeft - Theme.Dpi(this, 8));
        var nameRect = new Rectangle(textLeft, Theme.Dpi(this, 14), textWidth, Theme.Dpi(this, 24));
        TextRenderer.DrawText(
            e.Graphics,
            Theme.Ellipsis(streamer?.Name, 22),
            _nameFont,
            nameRect,
            Color.White,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

        var channelRect = new Rectangle(textLeft, Theme.Dpi(this, 40), textWidth, Theme.Dpi(this, 20));
        TextRenderer.DrawText(
            e.Graphics,
            Theme.Ellipsis(streamer?.Channel, 28),
            _subFont,
            channelRect,
            _selected ? Theme.WithAlpha(Color.White, 195) : Theme.SidebarMuted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

        var chipTop = Theme.Dpi(this, 73);
        var recordWidth = DrawChip(
            e.Graphics,
            textLeft,
            chipTop,
            "录制",
            streamer?.IsRecord == true,
            _selected ? Theme.WithAlpha(Color.White, 36) : Theme.WithAlpha(Theme.Success, 38),
            _selected ? Color.White : Theme.ColorFromHex("#6EE7B7"),
            _selected ? Theme.WithAlpha(Color.White, 15) : Theme.ColorFromHex("#172033"),
            _selected ? Theme.WithAlpha(Color.White, 145) : Theme.ColorFromHex("#63718A"));
        DrawChip(
            e.Graphics,
            textLeft + recordWidth + Theme.Dpi(this, 7),
            chipTop,
            "通知",
            streamer?.IsNotify == true,
            _selected ? Theme.WithAlpha(Color.White, 36) : Theme.WithAlpha(Theme.Info, 44),
            _selected ? Color.White : Theme.ColorFromHex("#93C5FD"),
            _selected ? Theme.WithAlpha(Color.White, 15) : Theme.ColorFromHex("#172033"),
            _selected ? Theme.WithAlpha(Color.White, 145) : Theme.ColorFromHex("#63718A"));
    }

    private static void DrawDecorations(Graphics graphics, RectangleF rect)
    {
        using var path = Theme.RoundedRect(rect, 16);
        using var brush = new LinearGradientBrush(
            new RectangleF(rect.Right - 180, rect.Top - 40, 260, 200),
            Color.FromArgb(34, 255, 255, 255),
            Color.FromArgb(0, 255, 255, 255),
            35F);
        graphics.FillPath(brush, path);
    }

    private int DrawChip(
        Graphics graphics,
        int x,
        int y,
        string text,
        bool active,
        Color activeFill,
        Color activeText,
        Color inactiveFill,
        Color inactiveText)
    {
        var height = Theme.Dpi(this, 23);
        var textSize = TextRenderer.MeasureText(graphics, text, _chipFont, Size.Empty, TextFormatFlags.SingleLine);
        var dotSize = Theme.Dpi(this, 6);
        var width = textSize.Width + Theme.Dpi(this, 30);
        var rect = new RectangleF(x, y, width, height);
        Theme.FillRounded(graphics, active ? activeFill : inactiveFill, rect, height / 2F);

        using (var dotBrush = new SolidBrush(active ? activeText : inactiveText))
        {
            graphics.FillEllipse(
                dotBrush,
                x + Theme.Dpi(this, 10),
                y + (height - dotSize) / 2F,
                dotSize,
                dotSize);
        }

        TextRenderer.DrawText(
            graphics,
            text,
            _chipFont,
            new Rectangle(x + Theme.Dpi(this, 21), y, width - Theme.Dpi(this, 24), height),
            active ? activeText : inactiveText,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        return (int)Math.Ceiling((double)width);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        _hover = true;
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hover = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            Focus();
        }

        base.OnMouseDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _nameFont.Dispose();
            _subFont.Dispose();
            _avatarFont.Dispose();
            _pillFont.Dispose();
            _chipFont.Dispose();
        }

        base.Dispose(disposing);
    }
}
