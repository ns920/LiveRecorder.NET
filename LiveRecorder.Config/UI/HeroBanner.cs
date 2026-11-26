using System.Drawing.Drawing2D;

namespace LiveRecorder.Config;

internal sealed class HeroBanner : Control
{
    private readonly Font _nameFont = Theme.CreateFont(18F, FontStyle.Bold);
    private readonly Font _channelFont = Theme.CreateFont(9.5F);
    private readonly Font _avatarFont = Theme.CreateFont(20F, FontStyle.Bold);
    private readonly Font _pillFont = Theme.CreateFont(8F, FontStyle.Bold);
    private readonly Font _chipFont = Theme.CreateFont(8.5F, FontStyle.Bold);
    private readonly Font _actionFont = Theme.CreateFont(8.5F, FontStyle.Bold);
    private StreamerOptions? _streamer;
    private RectangleF _duplicateActionRect;
    private RectangleF _deleteActionRect;
    private bool _duplicateHover;
    private bool _deleteHover;
    private bool _duplicatePressed;
    private bool _deletePressed;

    public event EventHandler? DuplicateClicked;
    public event EventHandler? DeleteClicked;

    private bool _showActions;
    public bool ShowActions
    {
        get => _showActions;
        set
        {
            _showActions = value;
            Invalidate();
        }
    }

    public HeroBanner()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = Theme.Background;
    }

    public void Bind(StreamerOptions? streamer)
    {
        _streamer = streamer;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        var rect = new RectangleF(0.5F, 0.5F, ClientSize.Width - 1F, ClientSize.Height - 1F);
        var radius = Theme.DpiF(this, 22);
        var (start, end) = Theme.PlatformGradient(_streamer?.Type);
        using (var clip = Theme.RoundedRect(rect, radius))
        {
            var state = e.Graphics.Save();
            e.Graphics.SetClip(clip);
            Theme.FillRoundedGradient(e.Graphics, rect, radius, start, end, 0F);
            DrawDecorations(e.Graphics);
            e.Graphics.Restore(state);
        }

        var padding = Theme.Dpi(this, 28);
        var avatarSize = Theme.Dpi(this, 74);
        var avatarRect = new RectangleF(padding, (ClientSize.Height - avatarSize) / 2F - Theme.Dpi(this, 2), avatarSize, avatarSize);
        Theme.FillRounded(e.Graphics, Theme.WithAlpha(Color.White, 26), avatarRect, avatarSize / 2F);
        Theme.DrawRounded(e.Graphics, Theme.WithAlpha(Color.White, 80), 1F, avatarRect, avatarSize / 2F);
        TextRenderer.DrawText(
            e.Graphics,
            Theme.Initials(_streamer?.Name, _streamer?.Channel),
            _avatarFont,
            Rectangle.Round(avatarRect),
            Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        var textLeft = padding + avatarSize + Theme.Dpi(this, 20);
        var rightReserve = Theme.Dpi(this, 230);
        var textWidth = Math.Max(0, ClientSize.Width - textLeft - rightReserve - padding);

        var titleRect = new Rectangle(textLeft, Theme.Dpi(this, 35), textWidth, Theme.Dpi(this, 36));
        TextRenderer.DrawText(
            e.Graphics,
            Theme.Ellipsis(_streamer?.Name, 30),
            _nameFont,
            titleRect,
            Color.White,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

        var channelRect = new Rectangle(textLeft, Theme.Dpi(this, 74), textWidth, Theme.Dpi(this, 22));
        TextRenderer.DrawText(
            e.Graphics,
            string.IsNullOrWhiteSpace(_streamer?.Channel)
                ? "还没有填写频道"
                : "频道  ·  " + _streamer!.Channel,
            _channelFont,
            channelRect,
            Theme.WithAlpha(Color.White, 210),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

        var platformText = Theme.PlatformLabel(_streamer?.Type);
        var platformSize = TextRenderer.MeasureText(e.Graphics, platformText, _pillFont, Size.Empty, TextFormatFlags.SingleLine);
        var platformRect = new RectangleF(
            textLeft,
            Theme.Dpi(this, 102),
            platformSize.Width + Theme.Dpi(this, 22),
            Theme.Dpi(this, 25));
        Theme.FillRounded(e.Graphics, Theme.WithAlpha(Color.White, 25), platformRect, platformRect.Height / 2F);
        Theme.DrawRounded(e.Graphics, Theme.WithAlpha(Color.White, 58), 1F, platformRect, platformRect.Height / 2F);
        TextRenderer.DrawText(
            e.Graphics,
            platformText,
            _pillFont,
            Rectangle.Round(platformRect),
            Color.White,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        var chipLeft = platformRect.Right + Theme.Dpi(this, 9);
        chipLeft += DrawChip(
            e.Graphics,
            (int)chipLeft,
            (int)platformRect.Y,
            _streamer?.IsRecord == true ? "录制已开启" : "录制已关闭",
            _streamer?.IsRecord == true) + Theme.Dpi(this, 8);
        chipLeft += DrawChip(
            e.Graphics,
            (int)chipLeft,
            (int)platformRect.Y,
            _streamer?.IsNotify == true ? "通知已开启" : "通知已关闭",
            _streamer?.IsNotify == true) + Theme.Dpi(this, 8);
        DrawChip(
            e.Graphics,
            (int)chipLeft,
            (int)platformRect.Y,
            "画质 " + QualityLabel(_streamer?.Quality),
            true);

        if (ShowActions && _streamer is not null)
        {
            DrawAction(
                e.Graphics,
                _duplicateActionRect,
                "\uE8C8",
                "复制",
                false,
                _duplicateHover,
                _duplicatePressed);
            DrawAction(
                e.Graphics,
                _deleteActionRect,
                "\uE74D",
                "删除",
                true,
                _deleteHover,
                _deletePressed);
        }

        var footerRect = new Rectangle(
            textLeft,
            ClientSize.Height - Theme.Dpi(this, 30),
            Math.Max(0, ClientSize.Width - textLeft - padding),
            Theme.Dpi(this, 18));
        TextRenderer.DrawText(
            e.Graphics,
            "保存后主程序会自动重载配置。",
            Theme.Small,
            footerRect,
            Theme.WithAlpha(Color.White, 150),
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    private void DrawAction(
        Graphics graphics,
        RectangleF rect,
        string glyph,
        string text,
        bool danger,
        bool hover,
        bool pressed)
    {
        var alpha = pressed ? 70 : hover ? 48 : 24;
        var dangerAlpha = pressed ? 170 : hover ? 138 : 92;
        var fill = danger
            ? Theme.WithAlpha(Theme.Danger, dangerAlpha)
            : Theme.WithAlpha(Color.White, alpha);
        var border = Theme.WithAlpha(Color.White, hover ? 95 : 58);
        Theme.FillRounded(graphics, fill, rect, Theme.DpiF(this, 10));
        Theme.DrawRounded(graphics, border, 1F, rect, Theme.DpiF(this, 10));

        var iconRect = new RectangleF(rect.X + Theme.Dpi(this, 12), rect.Y, Theme.Dpi(this, 18), rect.Height);
        TextRenderer.DrawText(
            graphics,
            glyph,
            Theme.IconSmall,
            Rectangle.Round(iconRect),
            Color.White,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        TextRenderer.DrawText(
            graphics,
            text,
            _actionFont,
            new Rectangle(
                (int)iconRect.Right + Theme.Dpi(this, 5),
                (int)rect.Y,
                (int)rect.Width - Theme.Dpi(this, 40),
                (int)rect.Height),
            Color.White,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }

    private void UpdateActionRects()
    {
        var width = Theme.Dpi(this, 82);
        var height = Theme.Dpi(this, 34);
        var right = ClientSize.Width - Theme.Dpi(this, 24);
        var top = Theme.Dpi(this, 22);
        _deleteActionRect = new RectangleF(right - width, top, width, height);
        _duplicateActionRect = new RectangleF(right - width * 2F - Theme.Dpi(this, 8), top, width, height);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateActionRects();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (ShowActions && _streamer is not null)
        {
            var duplicateHover = _duplicateActionRect.Contains(e.Location);
            var deleteHover = _deleteActionRect.Contains(e.Location);
            if (duplicateHover != _duplicateHover || deleteHover != _deleteHover)
            {
                _duplicateHover = duplicateHover;
                _deleteHover = deleteHover;
                Cursor = duplicateHover || deleteHover ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _duplicateHover = false;
        _deleteHover = false;
        _duplicatePressed = false;
        _deletePressed = false;
        Cursor = Cursors.Default;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (ShowActions && _streamer is not null && e.Button == MouseButtons.Left)
        {
            _duplicatePressed = _duplicateActionRect.Contains(e.Location);
            _deletePressed = _deleteActionRect.Contains(e.Location);
            if (_duplicatePressed || _deletePressed)
            {
                Invalidate();
            }
        }

        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            var duplicate = _duplicatePressed && _duplicateActionRect.Contains(e.Location);
            var delete = _deletePressed && _deleteActionRect.Contains(e.Location);
            _duplicatePressed = false;
            _deletePressed = false;
            Invalidate();
            if (duplicate)
            {
                DuplicateClicked?.Invoke(this, EventArgs.Empty);
            }
            else if (delete)
            {
                DeleteClicked?.Invoke(this, EventArgs.Empty);
            }
        }

        base.OnMouseUp(e);
    }

    private void DrawDecorations(Graphics graphics)
    {
        using var brush1 = new SolidBrush(Color.FromArgb(22, 255, 255, 255));
        using var brush2 = new SolidBrush(Color.FromArgb(16, 255, 255, 255));
        graphics.FillEllipse(brush1, ClientSize.Width - Theme.Dpi(this, 160), -Theme.Dpi(this, 90), Theme.Dpi(this, 300), Theme.Dpi(this, 300));
        graphics.FillEllipse(brush2, ClientSize.Width - Theme.Dpi(this, 330), Theme.Dpi(this, 80), Theme.Dpi(this, 240), Theme.Dpi(this, 240));
        using var linePen = new Pen(Color.FromArgb(20, 255, 255, 255), Theme.DpiF(this, 1));
        graphics.DrawLine(
            linePen,
            Theme.Dpi(this, 20),
            ClientSize.Height - Theme.Dpi(this, 50),
            ClientSize.Width - Theme.Dpi(this, 20),
            ClientSize.Height - Theme.Dpi(this, 50));
    }

    private int DrawChip(Graphics graphics, int x, int y, string text, bool active)
    {
        var height = Theme.Dpi(this, 25);
        var textSize = TextRenderer.MeasureText(graphics, text, _chipFont, Size.Empty, TextFormatFlags.SingleLine);
        var width = textSize.Width + Theme.Dpi(this, 26);
        var rect = new RectangleF(x, y, width, height);
        Theme.FillRounded(
            graphics,
            Theme.WithAlpha(Color.White, active ? 30 : 13),
            rect,
            height / 2F);
        Theme.DrawRounded(
            graphics,
            Theme.WithAlpha(Color.White, active ? 64 : 35),
            1F,
            rect,
            height / 2F);
        TextRenderer.DrawText(
            graphics,
            text,
            _chipFont,
            Rectangle.Round(rect),
            Theme.WithAlpha(Color.White, active ? 255 : 160),
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        return (int)Math.Ceiling((double)width);
    }

    private static string QualityLabel(string? quality)
    {
        return quality?.Trim().ToLowerInvariant() switch
        {
            "medium" => "中",
            "low" => "低",
            _ => "高",
        };
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _nameFont.Dispose();
            _channelFont.Dispose();
            _avatarFont.Dispose();
            _pillFont.Dispose();
            _chipFont.Dispose();
            _actionFont.Dispose();
        }

        base.Dispose(disposing);
    }
}
