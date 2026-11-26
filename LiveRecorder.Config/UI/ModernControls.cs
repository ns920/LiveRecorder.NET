using System.Drawing.Drawing2D;

namespace LiveRecorder.Config;

internal enum ButtonVariant
{
    Primary,
    Secondary,
    Ghost,
    Danger,
    Sidebar,
    SidebarSelected,
    Glass,
    GlassDanger,
}

internal sealed class RoundedPanel : Panel
{
    public int CornerRadius { get; set; } = 16;
    public Color FillColor { get; set; } = Theme.Surface;
    public Color? BorderColor { get; set; } = Theme.Border;
    public bool UseGradient { get; set; }
    public Color GradientStart { get; set; } = Theme.Accent;
    public Color GradientEnd { get; set; } = Theme.AccentEnd;
    public float GradientAngle { get; set; }

    public RoundedPanel()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        var rect = new RectangleF(0.5F, 0.5F, ClientSize.Width - 1F, ClientSize.Height - 1F);
        var radius = Theme.DpiF(this, CornerRadius);

        if (UseGradient)
        {
            Theme.FillRoundedGradient(e.Graphics, rect, radius, GradientStart, GradientEnd, GradientAngle);
        }
        else
        {
            Theme.FillRounded(e.Graphics, FillColor, rect, radius);
        }

        if (BorderColor is { } border && border.A > 0)
        {
            Theme.DrawRounded(e.Graphics, border, 1F, rect, radius);
        }

        base.OnPaint(e);
    }
}

internal sealed class ModernButton : Control
{
    private bool _hover;
    private bool _pressed;

    public ButtonVariant Variant { get; set; } = ButtonVariant.Primary;
    public string IconGlyph { get; set; } = string.Empty;
    public bool IconOnly { get; set; }
    public int CornerRadius { get; set; } = 10;
    public bool Selected { get; set; }
    public ContentAlignment TextAlign { get; set; } = ContentAlignment.MiddleCenter;

    public ModernButton()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor |
            ControlStyles.Selectable,
            true);
        BackColor = Color.Transparent;
        Font = Theme.ButtonFont;
        Cursor = Cursors.Hand;
        TabStop = true;
        AccessibleRole = AccessibleRole.PushButton;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        var colors = ResolveColors();
        var rect = new RectangleF(0.5F, 0.5F, ClientSize.Width - 1F, ClientSize.Height - 1F);
        var radius = Theme.DpiF(this, CornerRadius);

        if (colors.FillStart.HasValue)
        {
            if (colors.FillEnd.HasValue && colors.FillEnd.Value != colors.FillStart.Value)
            {
                Theme.FillRoundedGradient(e.Graphics, rect, radius, colors.FillStart.Value, colors.FillEnd.Value);
            }
            else
            {
                Theme.FillRounded(e.Graphics, colors.FillStart.Value, rect, radius);
            }
        }

        if (colors.Border.HasValue && colors.Border.Value.A > 0)
        {
            Theme.DrawRounded(e.Graphics, colors.Border.Value, 1F, rect, radius);
        }

        var flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis;
        if (IconOnly)
        {
            TextRenderer.DrawText(
                e.Graphics,
                IconGlyph,
                Theme.Icon,
                ClientRectangle,
                colors.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
            return;
        }

        var textSize = TextRenderer.MeasureText(e.Graphics, Text, Font, Size.Empty, TextFormatFlags.SingleLine);
        var iconWidth = string.IsNullOrEmpty(IconGlyph)
            ? 0
            : TextRenderer.MeasureText(e.Graphics, IconGlyph, Theme.Icon, Size.Empty, TextFormatFlags.SingleLine).Width;
        var gap = iconWidth > 0 && !string.IsNullOrEmpty(Text) ? Theme.Dpi(this, 8) : 0;
        var contentWidth = iconWidth + gap + textSize.Width;
        var startX = TextAlign == ContentAlignment.MiddleLeft
            ? Theme.Dpi(this, 16)
            : Math.Max(Theme.Dpi(this, 10), (ClientSize.Width - contentWidth) / 2);
        var iconRect = new Rectangle(startX, 0, iconWidth + 4, ClientSize.Height);

        if (iconWidth > 0)
        {
            TextRenderer.DrawText(
                e.Graphics,
                IconGlyph,
                Theme.Icon,
                iconRect,
                colors.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }

        var textRect = new Rectangle(
            startX + iconWidth + gap,
            0,
            Math.Max(0, ClientSize.Width - startX - iconWidth - gap - Theme.Dpi(this, 12)),
            ClientSize.Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, textRect, colors.Text, flags);
    }

    private (Color? FillStart, Color? FillEnd, Color? Border, Color Text) ResolveColors()
    {
        if (!Enabled)
        {
            return (Theme.SurfaceSunken, null, Theme.Border, Theme.TextMuted);
        }

        var hoverAmount = _pressed ? 0.16F : _hover ? 0.08F : 0F;
        return Variant switch
        {
            ButtonVariant.Primary => (
                Theme.Blend(Theme.Accent, Color.White, hoverAmount),
                Theme.Blend(Theme.AccentEnd, Color.White, hoverAmount),
                null,
                Color.White),
            ButtonVariant.Secondary => (
                _pressed ? Theme.SurfaceSunken : _hover ? Theme.SurfaceAlt : Theme.Surface,
                null,
                _hover ? Theme.AccentSoftBorder : Theme.Border,
                Theme.TextPrimary),
            ButtonVariant.Ghost => (
                _pressed ? Theme.AccentSoft : _hover ? Theme.AccentSoft : null,
                null,
                null,
                _hover ? Theme.Accent : Theme.TextSecondary),
            ButtonVariant.Danger => (
                _pressed ? Theme.ColorFromHex("#FEE2E2") : _hover ? Theme.DangerSoft : Theme.Surface,
                null,
                _hover ? Theme.ColorFromHex("#FECACA") : Theme.Border,
                Theme.Danger),
            ButtonVariant.Sidebar => (
                Selected
                    ? Theme.Accent
                    : _pressed
                        ? Theme.SidebarHover
                        : _hover
                            ? Theme.SidebarHover
                            : null,
                Selected ? Theme.AccentEnd : null,
                null,
                Selected || _hover ? Color.White : Theme.SidebarMuted),
            ButtonVariant.SidebarSelected => (
                Theme.Accent,
                Theme.AccentEnd,
                null,
                Color.White),
            ButtonVariant.Glass => (
                Theme.WithAlpha(Color.White, _pressed ? 58 : _hover ? 42 : 24),
                null,
                Theme.WithAlpha(Color.White, _hover ? 88 : 58),
                Color.White),
            ButtonVariant.GlassDanger => (
                _pressed
                    ? Theme.WithAlpha(Theme.Danger, 150)
                    : _hover
                        ? Theme.WithAlpha(Theme.Danger, 120)
                        : Theme.WithAlpha(Theme.Danger, 84),
                null,
                Theme.WithAlpha(Color.White, 66),
                Color.White),
            _ => (Theme.Surface, null, Theme.Border, Theme.TextPrimary),
        };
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
        _pressed = false;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            _pressed = true;
            Focus();
            Invalidate();
        }

        base.OnMouseDown(e);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        _pressed = false;
        Invalidate();
        base.OnMouseUp(e);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        Cursor = Enabled ? Cursors.Hand : Cursors.Default;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    protected override void OnGotFocus(EventArgs e)
    {
        Invalidate();
        base.OnGotFocus(e);
    }

    protected override void OnLostFocus(EventArgs e)
    {
        Invalidate();
        base.OnLostFocus(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            OnClick(EventArgs.Empty);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        base.OnKeyDown(e);
    }

    protected override void OnTextChanged(EventArgs e)
    {
        AccessibleName = Text;
        Invalidate();
        base.OnTextChanged(e);
    }

    public override Size GetPreferredSize(Size proposedSize)
    {
        var textSize = TextRenderer.MeasureText(Text, Font, Size.Empty, TextFormatFlags.SingleLine);
        var iconWidth = string.IsNullOrEmpty(IconGlyph)
            ? 0
            : TextRenderer.MeasureText(IconGlyph, Theme.Icon, Size.Empty, TextFormatFlags.SingleLine).Width;
        var gap = iconWidth > 0 && !string.IsNullOrEmpty(Text) ? Theme.Dpi(this, 8) : 0;
        var height = Math.Max(Theme.Dpi(this, 38), textSize.Height + Theme.Dpi(this, 14));
        var width = IconOnly
            ? height
            : textSize.Width + iconWidth + gap + Theme.Dpi(this, 32);
        return new Size(width, height);
    }
}

internal sealed class ToggleSwitch : Control
{
    private readonly System.Windows.Forms.Timer _animationTimer;
    private bool _checked;
    private float _position;
    private bool _hover;

    public event EventHandler? CheckedChanged;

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
            StartAnimation();
            CheckedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public Color TrackOnColor { get; set; } = Theme.Success;
    public Color TrackOffColor { get; set; } = Theme.ColorFromHex("#CBD5E1");
    public Color KnobColor { get; set; } = Color.White;

    public ToggleSwitch()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor |
            ControlStyles.Selectable,
            true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = true;
        Size = new Size(56, 30);
        AccessibleRole = AccessibleRole.CheckButton;
        _animationTimer = new System.Windows.Forms.Timer { Interval = 15 };
        _animationTimer.Tick += (_, _) =>
        {
            var target = _checked ? 1F : 0F;
            if (Math.Abs(target - _position) < 0.04F)
            {
                _position = target;
                _animationTimer.Stop();
            }
            else
            {
                _position += (target - _position) * 0.35F;
            }

            Invalidate();
        };
    }

    private void StartAnimation()
    {
        if (!IsHandleCreated || !Visible)
        {
            _position = _checked ? 1F : 0F;
            Invalidate();
            return;
        }

        _animationTimer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        var trackRect = new RectangleF(0, 1, ClientSize.Width - 1, ClientSize.Height - 2);
        var radius = trackRect.Height / 2F;
        var trackColor = Enabled
            ? Theme.Blend(TrackOffColor, TrackOnColor, _checked ? 1F : 0F)
            : Theme.ColorFromHex("#E2E8F0");

        if (_hover && Enabled)
        {
            trackColor = Theme.Blend(trackColor, Color.White, 0.08F);
        }

        Theme.FillRounded(e.Graphics, trackColor, trackRect, radius);
        var knobSize = trackRect.Height - Theme.Dpi(this, 6);
        var left = trackRect.X + Theme.Dpi(this, 3);
        var right = trackRect.Right - knobSize - Theme.Dpi(this, 3);
        var knobX = left + (right - left) * Math.Clamp(_position, 0F, 1F);
        var knobY = trackRect.Y + (trackRect.Height - knobSize) / 2F;

        using (var shadowBrush = new SolidBrush(Color.FromArgb(38, 15, 23, 42)))
        {
            e.Graphics.FillEllipse(shadowBrush, knobX, knobY + Theme.DpiF(this, 1), knobSize, knobSize);
        }

        using (var knobBrush = new SolidBrush(KnobColor))
        {
            e.Graphics.FillEllipse(knobBrush, knobX, knobY, knobSize, knobSize);
        }

        if (Focused)
        {
            Theme.DrawRounded(e.Graphics, Theme.WithAlpha(Theme.Accent, 110), 1F, trackRect, radius);
        }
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

    protected override void OnClick(EventArgs e)
    {
        if (Enabled)
        {
            Checked = !Checked;
        }

        base.OnClick(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            Checked = !Checked;
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        base.OnKeyDown(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _animationTimer.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class ModernTextField : UserControl
{
    private readonly TextBox _textBox;
    private readonly Font _captionFont = Theme.Small;
    private bool _focused;

    private string _caption = string.Empty;
    public string Caption
    {
        get => _caption;
        set
        {
            _caption = value;
            AccessibleName = value;
            _textBox.AccessibleName = value;
        }
    }

    public string PlaceholderText
    {
        get => _textBox.PlaceholderText;
        set => _textBox.PlaceholderText = value;
    }

    public string Value
    {
        get => _textBox.Text;
        set => _textBox.Text = value ?? string.Empty;
    }

    public event EventHandler? ValueChanged;

    public bool ShowCaption { get; set; } = true;
    public bool NumericOnly { get; set; }
    public Color CaptionColor { get; set; } = Theme.TextSecondary;
    public Color FieldBackColor { get; set; } = Theme.SurfaceAlt;
    public Color FieldBorderColor { get; set; } = Theme.Border;
    public Color FocusBorderColor { get; set; } = Theme.Accent;
    public Color TextForeColor { get; set; } = Theme.TextPrimary;

    public ModernTextField()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;

        _textBox = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Font = Theme.BodyMedium,
            BackColor = FieldBackColor,
            ForeColor = TextForeColor,
        };
        _textBox.TextChanged += (_, _) => ValueChanged?.Invoke(this, EventArgs.Empty);
        _textBox.Enter += (_, _) =>
        {
            _focused = true;
            Invalidate();
        };
        _textBox.Leave += (_, _) =>
        {
            _focused = false;
            Invalidate();
        };
        _textBox.KeyPress += (_, e) =>
        {
            if (NumericOnly && !char.IsControl(e.KeyChar) && !char.IsDigit(e.KeyChar))
            {
                e.Handled = true;
            }
        };
        Controls.Add(_textBox);
    }

    public void FocusInput()
    {
        _textBox.Focus();
        _textBox.SelectAll();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutTextBox();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        var captionHeight = ShowCaption ? Theme.Dpi(this, 20) : 0;
        if (ShowCaption && !string.IsNullOrEmpty(Caption))
        {
            var captionRect = new Rectangle(Theme.Dpi(this, 2), 0, Width, captionHeight);
            TextRenderer.DrawText(
                e.Graphics,
                Caption,
                _captionFont,
                captionRect,
                CaptionColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }

        var fieldRect = new RectangleF(
            0.5F,
            captionHeight + 0.5F,
            ClientSize.Width - 1F,
            Math.Max(1, ClientSize.Height - captionHeight - 1F));
        var radius = Theme.DpiF(this, 10);
        Theme.FillRounded(e.Graphics, FieldBackColor, fieldRect, radius);
        Theme.DrawRounded(
            e.Graphics,
            _focused && Enabled ? FocusBorderColor : FieldBorderColor,
            _focused && Enabled ? 1.5F : 1F,
            fieldRect,
            radius);
    }

    protected override void OnEnabledChanged(EventArgs e)
    {
        _textBox.Enabled = Enabled;
        Invalidate();
        base.OnEnabledChanged(e);
    }

    private void LayoutTextBox()
    {
        var captionHeight = ShowCaption ? Theme.Dpi(this, 20) : 0;
        var fieldHeight = ClientSize.Height - captionHeight;
        var preferred = _textBox.PreferredHeight;
        var x = Theme.Dpi(this, 13);
        var y = captionHeight + Math.Max(0, (fieldHeight - preferred) / 2);
        _textBox.SetBounds(x, y, Math.Max(0, ClientSize.Width - Theme.Dpi(this, 26)), preferred);
        _textBox.BackColor = FieldBackColor;
        _textBox.ForeColor = TextForeColor;
    }
}

internal sealed class SegmentedControl : Control
{
    private string[] _items = Array.Empty<string>();
    private int _selectedIndex = -1;
    private int _hoverIndex = -1;

    public event EventHandler? SelectedIndexChanged;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var clamped = _items.Length == 0 ? -1 : Math.Clamp(value, -1, _items.Length - 1);
            if (_selectedIndex == clamped)
            {
                return;
            }

            _selectedIndex = clamped;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public int SelectedValueIndex => _selectedIndex;

    public Color TrackColor { get; set; } = Theme.ColorFromHex("#F1F5F9");
    public Color SelectedColor { get; set; } = Theme.Surface;
    public Color AccentColor { get; set; } = Theme.Accent;

    public SegmentedControl()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor |
            ControlStyles.Selectable,
            true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = true;
        Height = Theme.Dpi(this, 42);
    }

    public void SetItems(params string[] items)
    {
        _items = items ?? Array.Empty<string>();
        _selectedIndex = _items.Length == 0 ? -1 : Math.Clamp(_selectedIndex, 0, _items.Length - 1);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        var outer = new RectangleF(0.5F, 0.5F, ClientSize.Width - 1F, ClientSize.Height - 1F);
        var radius = Theme.DpiF(this, 11);
        Theme.FillRounded(e.Graphics, TrackColor, outer, radius);
        Theme.DrawRounded(e.Graphics, Theme.Border, 1F, outer, radius);

        if (_items.Length == 0)
        {
            return;
        }

        var padding = Theme.Dpi(this, 3);
        var gap = Theme.Dpi(this, 3);
        var available = ClientSize.Width - padding * 2 - gap * (_items.Length - 1);
        var segmentWidth = available / (float)_items.Length;
        for (var i = 0; i < _items.Length; i++)
        {
            var rect = new RectangleF(
                padding + i * (segmentWidth + gap),
                padding,
                segmentWidth,
                ClientSize.Height - padding * 2);
            var selected = i == _selectedIndex;
            if (selected)
            {
                Theme.FillRounded(e.Graphics, SelectedColor, rect, Theme.DpiF(this, 8));
                Theme.DrawRounded(e.Graphics, Theme.Border, 1F, rect, Theme.DpiF(this, 8));
            }
            else if (i == _hoverIndex && Enabled)
            {
                Theme.FillRounded(e.Graphics, Theme.WithAlpha(Theme.Surface, 150), rect, Theme.DpiF(this, 8));
            }

            var color = selected ? Theme.TextPrimary : Theme.TextSecondary;
            TextRenderer.DrawText(
                e.Graphics,
                _items[i],
                selected ? Theme.BodyBold : Theme.Body,
                Rectangle.Round(rect),
                color,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var index = HitTest(e.Location);
        if (index != _hoverIndex)
        {
            _hoverIndex = index;
            Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _hoverIndex = -1;
        Cursor = Cursors.Default;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left)
        {
            var index = HitTest(e.Location);
            if (index >= 0)
            {
                SelectedIndex = index;
                Focus();
            }
        }

        base.OnMouseDown(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_items.Length > 0 && e.KeyCode is Keys.Left or Keys.Right)
        {
            var next = e.KeyCode == Keys.Right ? _selectedIndex + 1 : _selectedIndex - 1;
            SelectedIndex = Math.Clamp(next, 0, _items.Length - 1);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        base.OnKeyDown(e);
    }

    private int HitTest(Point point)
    {
        if (_items.Length == 0)
        {
            return -1;
        }

        var padding = Theme.Dpi(this, 3);
        var gap = Theme.Dpi(this, 3);
        var available = ClientSize.Width - padding * 2 - gap * (_items.Length - 1);
        var segmentWidth = available / (float)_items.Length;
        if (point.Y < 0 || point.Y > ClientSize.Height)
        {
            return -1;
        }

        for (var i = 0; i < _items.Length; i++)
        {
            var left = padding + i * (segmentWidth + gap);
            if (point.X >= left && point.X <= left + segmentWidth)
            {
                return i;
            }
        }

        return -1;
    }
}

internal sealed class ModernSelect : Control
{
    private readonly ContextMenuStrip _menu;
    private readonly Font _captionFont = Theme.Small;
    private readonly List<string> _items = new();
    private int _selectedIndex = -1;
    private bool _hover;
    private bool _isOpen;

    public event EventHandler? SelectedIndexChanged;

    private string _caption = string.Empty;
    public string Caption
    {
        get => _caption;
        set
        {
            _caption = value;
            AccessibleName = value;
        }
    }

    public string PlaceholderText { get; set; } = "请选择";
    public bool ShowCaption { get; set; } = true;
    public Color CaptionColor { get; set; } = Theme.TextSecondary;
    public Color FieldBackColor { get; set; } = Theme.SurfaceAlt;
    public Color FieldBorderColor { get; set; } = Theme.Border;
    public Color FocusBorderColor { get; set; } = Theme.Accent;
    public Color TextForeColor { get; set; } = Theme.TextPrimary;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            var clamped = _items.Count == 0 ? -1 : Math.Clamp(value, -1, _items.Count - 1);
            if (_selectedIndex == clamped)
            {
                return;
            }

            _selectedIndex = clamped;
            Invalidate();
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public string? SelectedItem => _selectedIndex >= 0 && _selectedIndex < _items.Count
        ? _items[_selectedIndex]
        : null;

    public ModernSelect()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor |
            ControlStyles.Selectable,
            true);
        BackColor = Color.Transparent;
        Cursor = Cursors.Hand;
        TabStop = true;
        Font = Theme.BodyMedium;
        AccessibleRole = AccessibleRole.ComboBox;

        _menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            ShowCheckMargin = false,
            DropShadowEnabled = true,
            BackColor = Theme.Surface,
            Font = Theme.BodyMedium,
            Renderer = new ToolStripProfessionalRenderer(new ModernMenuColorTable()),
        };
        _menu.Closed += (_, _) =>
        {
            _isOpen = false;
            Invalidate();
        };
    }

    public void SetItems(params string[] items)
    {
        _items.Clear();
        _items.AddRange(items ?? Array.Empty<string>());
        _selectedIndex = _items.Count == 0 ? -1 : Math.Clamp(_selectedIndex, -1, _items.Count - 1);
        Invalidate();
    }

    public void SetSelectedItem(string? value)
    {
        SelectedIndex = value is null ? -1 : _items.FindIndex(item => string.Equals(item, value, StringComparison.OrdinalIgnoreCase));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        var captionHeight = ShowCaption ? Theme.Dpi(this, 20) : 0;
        if (ShowCaption && !string.IsNullOrEmpty(Caption))
        {
            TextRenderer.DrawText(
                e.Graphics,
                Caption,
                _captionFont,
                new Rectangle(Theme.Dpi(this, 2), 0, Width, captionHeight),
                CaptionColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }

        var fieldRect = new RectangleF(
            0.5F,
            captionHeight + 0.5F,
            ClientSize.Width - 1F,
            Math.Max(1, ClientSize.Height - captionHeight - 1F));
        var radius = Theme.DpiF(this, 10);
        Theme.FillRounded(e.Graphics, FieldBackColor, fieldRect, radius);
        Theme.DrawRounded(
            e.Graphics,
            _hover || _isOpen ? FocusBorderColor : FieldBorderColor,
            _hover || _isOpen ? 1.5F : 1F,
            fieldRect,
            radius);

        var text = SelectedItem ?? PlaceholderText;
        var color = SelectedItem is null ? Theme.TextMuted : TextForeColor;
        var textRect = new Rectangle(
            Theme.Dpi(this, 13),
            (int)fieldRect.Y,
            Math.Max(0, ClientSize.Width - Theme.Dpi(this, 48)),
            Math.Max(1, (int)fieldRect.Height));
        TextRenderer.DrawText(
            e.Graphics,
            text,
            Font,
            textRect,
            color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

        var iconRect = new Rectangle(
            ClientSize.Width - Theme.Dpi(this, 36),
            (int)fieldRect.Y,
            Theme.Dpi(this, 24),
            Math.Max(1, (int)fieldRect.Height));
        TextRenderer.DrawText(
            e.Graphics,
            "\uE70D",
            Theme.IconSmall,
            iconRect,
            Theme.TextSecondary,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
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
        if (e.Button == MouseButtons.Left && Enabled)
        {
            OpenMenu();
        }

        base.OnMouseDown(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!Enabled)
        {
            base.OnKeyDown(e);
            return;
        }

        if (e.KeyCode is Keys.Space or Keys.Enter)
        {
            OpenMenu();
            e.Handled = true;
            e.SuppressKeyPress = true;
        }
        else if (e.KeyCode is Keys.Up or Keys.Down && _items.Count > 0)
        {
            var next = e.KeyCode == Keys.Down ? _selectedIndex + 1 : _selectedIndex - 1;
            SelectedIndex = Math.Clamp(next, 0, _items.Count - 1);
            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        base.OnKeyDown(e);
    }

    private void OpenMenu()
    {
        if (_items.Count == 0)
        {
            return;
        }

        _menu.Items.Clear();
        var width = Math.Max(Width, Theme.Dpi(this, 220));
        foreach (var itemText in _items)
        {
            var item = new ToolStripMenuItem(itemText)
            {
                AutoSize = false,
                Height = Theme.Dpi(this, 38),
                Width = width,
                ForeColor = Theme.TextPrimary,
                Font = Theme.BodyMedium,
                Padding = new Padding(Theme.Dpi(this, 8), 0, Theme.Dpi(this, 8), 0),
            };
            var capturedIndex = _items.IndexOf(itemText);
            var isSelected = capturedIndex == _selectedIndex;
            item.BackColor = isSelected ? Theme.AccentSoft : Theme.Surface;
            item.Click += (_, _) => SelectedIndex = capturedIndex;
            _menu.Items.Add(item);
        }

        _menu.MinimumSize = new Size(width, 0);
        _isOpen = true;
        Invalidate();
        _menu.Show(this, new Point(0, Height + Theme.Dpi(this, 2)));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _menu.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class ModernMenuColorTable : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => Theme.Surface;
    public override Color ImageMarginGradientBegin => Theme.Surface;
    public override Color ImageMarginGradientMiddle => Theme.Surface;
    public override Color ImageMarginGradientEnd => Theme.Surface;
    public override Color MenuBorder => Theme.Border;
    public override Color MenuItemBorder => Color.Transparent;
    public override Color MenuItemSelected => Theme.AccentSoft;
    public override Color MenuItemSelectedGradientBegin => Theme.AccentSoft;
    public override Color MenuItemSelectedGradientEnd => Theme.AccentSoft;
    public override Color SeparatorDark => Theme.Border;
    public override Color SeparatorLight => Theme.Border;
    public override Color CheckBackground => Theme.AccentSoft;
    public override Color CheckSelectedBackground => Theme.AccentSoft;
}

internal sealed class StatusPill : Control
{
    private string _text = "已保存";
    private StatusTone _tone = StatusTone.Success;

    public StatusPill()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw |
            ControlStyles.SupportsTransparentBackColor,
            true);
        BackColor = Color.Transparent;
        Height = Theme.Dpi(this, 32);
        Width = Theme.Dpi(this, 108);
        Font = Theme.Small;
    }

    public void SetState(string text, StatusTone tone)
    {
        _text = text;
        _tone = tone;
        var textWidth = TextRenderer.MeasureText(_text, Font, Size.Empty, TextFormatFlags.SingleLine).Width;
        Width = textWidth + Theme.Dpi(this, 48);
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        var (background, dot, foreground) = _tone switch
        {
            StatusTone.Success => (Theme.SuccessSoft, Theme.Success, Theme.ColorFromHex("#047857")),
            StatusTone.Warning => (Theme.WarningSoft, Theme.Warning, Theme.ColorFromHex("#B45309")),
            StatusTone.Danger => (Theme.DangerSoft, Theme.Danger, Theme.ColorFromHex("#B91C1C")),
            _ => (Theme.SurfaceSunken, Theme.TextMuted, Theme.TextSecondary),
        };

        var rect = new RectangleF(0.5F, 0.5F, ClientSize.Width - 1F, ClientSize.Height - 1F);
        Theme.FillRounded(e.Graphics, background, rect, ClientSize.Height / 2F);
        var dotSize = Theme.Dpi(this, 7);
        using (var brush = new SolidBrush(dot))
        {
            e.Graphics.FillEllipse(
                brush,
                Theme.Dpi(this, 13),
                (ClientSize.Height - dotSize) / 2F,
                dotSize,
                dotSize);
        }

        TextRenderer.DrawText(
            e.Graphics,
            _text,
            Font,
            new Rectangle(Theme.Dpi(this, 27), 0, ClientSize.Width - Theme.Dpi(this, 34), ClientSize.Height),
            foreground,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
    }
}

internal enum StatusTone
{
    Neutral,
    Success,
    Warning,
    Danger,
}
