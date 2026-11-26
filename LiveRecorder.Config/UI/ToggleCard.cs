namespace LiveRecorder.Config;

internal sealed class ToggleCard : Control
{
    private readonly ToggleSwitch _switch;
    private readonly Font _titleFont = Theme.CreateFont(11.5F, FontStyle.Bold);
    private readonly Font _descriptionFont = Theme.CreateFont(8.8F);
    private bool _checked;
    private bool _syncing;

    public event EventHandler? CheckedChanged;

    private string _title = string.Empty;
    public string Title
    {
        get => _title;
        set
        {
            _title = value;
            AccessibleName = value;
            _switch.AccessibleName = value;
        }
    }

    public string Description { get; set; } = string.Empty;
    public string IconGlyph { get; set; } = string.Empty;
    public Color AccentColor { get; set; } = Theme.Success;
    public int CornerRadius { get; set; } = 16;

    public bool Checked
    {
        get => _checked;
        set
        {
            if (_checked == value)
            {
                return;
            }

            _checked = value;
            _syncing = true;
            _switch.Checked = value;
            _syncing = false;
            UpdateSwitchColors();
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public ToggleCard()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = Theme.Background;
        Cursor = Cursors.Hand;
        AccessibleRole = AccessibleRole.Grouping;

        _switch = new ToggleSwitch { TabStop = true, BackColor = Theme.Surface };
        _switch.CheckedChanged += (_, _) =>
        {
            if (_syncing)
            {
                return;
            }

            _checked = _switch.Checked;
            UpdateSwitchColors();
            Invalidate();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        };
        Controls.Add(_switch);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        var switchWidth = Theme.Dpi(this, 62);
        var switchHeight = Theme.Dpi(this, 32);
        _switch.Size = new Size(switchWidth, switchHeight);
        _switch.Location = new Point(
            ClientSize.Width - switchWidth - Theme.Dpi(this, 22),
            (ClientSize.Height - switchHeight) / 2);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        var rect = new RectangleF(0.5F, 0.5F, ClientSize.Width - 1F, ClientSize.Height - 1F);
        var radius = Theme.DpiF(this, CornerRadius);
        var fill = _checked ? Theme.Blend(AccentColor, Color.White, 0.91F) : Theme.Surface;
        var border = _checked ? Theme.Blend(AccentColor, Color.White, 0.55F) : Theme.Border;
        Theme.FillRounded(e.Graphics, fill, rect, radius);
        Theme.DrawRounded(e.Graphics, border, 1F, rect, radius);

        var iconSize = Theme.Dpi(this, 48);
        var iconRect = new RectangleF(
            Theme.Dpi(this, 20),
            (ClientSize.Height - iconSize) / 2F,
            iconSize,
            iconSize);
        Theme.FillRounded(
            e.Graphics,
            _checked ? Theme.WithAlpha(AccentColor, 28) : Theme.SurfaceSunken,
            iconRect,
            Theme.DpiF(this, 14));
        TextRenderer.DrawText(
            e.Graphics,
            IconGlyph,
            Theme.IconLarge,
            Rectangle.Round(iconRect),
            _checked ? AccentColor : Theme.TextMuted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);

        var textLeft = Theme.Dpi(this, 82);
        var textWidth = Math.Max(
            0,
            _switch.Left - textLeft - Theme.Dpi(this, 12));
        var titleRect = new Rectangle(textLeft, Theme.Dpi(this, 26), textWidth, Theme.Dpi(this, 24));
        TextRenderer.DrawText(
            e.Graphics,
            Title,
            _titleFont,
            titleRect,
            Theme.TextPrimary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

        var descriptionRect = new Rectangle(textLeft, Theme.Dpi(this, 52), textWidth, Theme.Dpi(this, 22));
        TextRenderer.DrawText(
            e.Graphics,
            Description,
            _descriptionFont,
            descriptionRect,
            Theme.TextSecondary,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }

    protected override void OnClick(EventArgs e)
    {
        if (!_switch.Bounds.Contains(PointToClient(Cursor.Position)))
        {
            Checked = !Checked;
        }

        base.OnClick(e);
    }

    protected override void OnMouseEnter(EventArgs e)
    {
        Invalidate();
        base.OnMouseEnter(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        Invalidate();
        base.OnMouseLeave(e);
    }

    private void UpdateSwitchColors()
    {
        _switch.TrackOnColor = AccentColor;
        var fill = _checked ? Theme.Blend(AccentColor, Color.White, 0.91F) : Theme.Surface;
        _switch.BackColor = fill;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _titleFont.Dispose();
            _descriptionFont.Dispose();
        }

        base.Dispose(disposing);
    }
}
