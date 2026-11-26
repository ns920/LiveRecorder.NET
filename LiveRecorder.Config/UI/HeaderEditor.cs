namespace LiveRecorder.Config;

internal sealed class HeaderEditor : UserControl
{
    private readonly Panel _rowsHost;
    private readonly FlowLayoutPanel _rowsPanel;
    private readonly Label _emptyLabel;
    private readonly ModernButton _addButton;
    private readonly Font _emptyFont = Theme.CreateFont(9F);
    private bool _loading;

    public event EventHandler? Changed;

    public HeaderEditor()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = Theme.Surface;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _rowsHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
        };
        _rowsPanel = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            BackColor = Theme.Surface,
            Padding = Padding.Empty,
        };
        _rowsPanel.Resize += (_, _) => ResizeRows();
        _rowsHost.Controls.Add(_rowsPanel);

        _emptyLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "还没有自定义 Header。\r\n添加后会在请求直播平台时附带，例如 Cookie、User-Agent。",
            TextAlign = ContentAlignment.MiddleCenter,
            ForeColor = Theme.TextMuted,
            Font = _emptyFont,
            BackColor = Theme.Surface,
        };
        _rowsHost.Controls.Add(_emptyLabel);
        _emptyLabel.BringToFront();

        _addButton = new ModernButton
        {
            Text = "添加 Header",
            IconGlyph = "\uE710",
            Variant = ButtonVariant.Secondary,
            AutoSize = true,
            BackColor = Theme.Surface,
            Margin = new Padding(0, Theme.Dpi(this, 10), 0, 0),
        };
        _addButton.Click += (_, _) => AddRow(string.Empty, string.Empty);

        var buttonHost = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
        };
        buttonHost.Controls.Add(_addButton);

        layout.Controls.Add(_rowsHost, 0, 0);
        layout.Controls.Add(buttonHost, 0, 1);
        Controls.Add(layout);
    }

    public void SetHeaders(Dictionary<string, string>? headers)
    {
        _loading = true;
        try
        {
            ClearRows();
            if (headers is not null)
            {
                foreach (var (key, value) in headers)
                {
                    AddRowCore(key, value);
                }
            }
        }
        finally
        {
            _loading = false;
        }

        UpdateEmptyState();
        ResizeRows();
        ScrollToTop();
    }

    private void ScrollToTop()
    {
        if (_rowsPanel.Controls.Count == 0)
        {
            return;
        }

        void Reset()
        {
            if (!IsDisposed && _rowsPanel.Controls.Count > 0)
            {
                _rowsPanel.ScrollControlIntoView(_rowsPanel.Controls[0]);
                _rowsPanel.AutoScrollPosition = Point.Empty;
            }
        }

        if (IsHandleCreated)
        {
            BeginInvoke(Reset);
        }
        else
        {
            Reset();
        }
    }

    public Dictionary<string, string> GetHeaders()
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in _rowsPanel.Controls.OfType<HeaderRow>())
        {
            var key = row.KeyText.Trim();
            if (key.Length == 0)
            {
                continue;
            }

            result[key] = row.ValueText;
        }

        return result;
    }

    private void AddRow(string key, string value)
    {
        AddRowCore(key, value);
        UpdateEmptyState();
        _rowsPanel.ScrollControlIntoView(_rowsPanel.Controls[^1]);
        if (_rowsPanel.Controls[^1] is HeaderRow newRow)
        {
            newRow.FocusKey();
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private HeaderRow AddRowCore(string key, string value)
    {
        var row = new HeaderRow
        {
            Width = Math.Max(100, _rowsPanel.ClientSize.Width - Theme.Dpi(this, 2)),
            Margin = new Padding(0, 0, 0, Theme.Dpi(this, 8)),
            BackColor = Theme.Surface,
        };
        row.KeyText = key;
        row.ValueText = value;
        row.Changed += (_, _) =>
        {
            if (!_loading)
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
        };
        row.RemoveRequested += (_, _) =>
        {
            _rowsPanel.Controls.Remove(row);
            row.Dispose();
            UpdateEmptyState();
            ResizeRows();
            Changed?.Invoke(this, EventArgs.Empty);
        };
        _rowsPanel.Controls.Add(row);
        row.Height = Theme.Dpi(this, 46);
        return row;
    }

    private void ClearRows()
    {
        foreach (var row in _rowsPanel.Controls.OfType<HeaderRow>().ToList())
        {
            _rowsPanel.Controls.Remove(row);
            row.Dispose();
        }
    }

    private void UpdateEmptyState()
    {
        var hasRows = _rowsPanel.Controls.OfType<HeaderRow>().Any();
        _emptyLabel.Visible = !hasRows;
        _rowsPanel.Visible = hasRows;
    }

    private void ResizeRows()
    {
        var width = Math.Max(100, _rowsPanel.ClientSize.Width - Theme.Dpi(this, 2));
        foreach (var row in _rowsPanel.Controls.OfType<HeaderRow>())
        {
            row.Width = width;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _emptyFont.Dispose();
        }

        base.Dispose(disposing);
    }
}

internal sealed class HeaderRow : Control
{
    private readonly TextBox _keyBox;
    private readonly TextBox _valueBox;
    private bool _trashHover;
    private RectangleF _trashRect;

    public event EventHandler? Changed;
    public event EventHandler? RemoveRequested;

    public string KeyText
    {
        get => _keyBox.Text;
        set => _keyBox.Text = value;
    }

    public string ValueText
    {
        get => _valueBox.Text;
        set => _valueBox.Text = value;
    }

    public void FocusKey()
    {
        _keyBox.Focus();
        _keyBox.SelectAll();
    }

    public HeaderRow()
    {
        SetStyle(
            ControlStyles.UserPaint |
            ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer |
            ControlStyles.ResizeRedraw,
            true);
        BackColor = Theme.Surface;

        _keyBox = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Font = Theme.Body,
            BackColor = Theme.SurfaceAlt,
            ForeColor = Theme.TextPrimary,
            PlaceholderText = "Header 名称",
        };
        _valueBox = new TextBox
        {
            BorderStyle = BorderStyle.None,
            Font = Theme.Body,
            BackColor = Theme.SurfaceAlt,
            ForeColor = Theme.TextPrimary,
            PlaceholderText = "Header 值",
        };
        _keyBox.TextChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        _valueBox.TextChanged += (_, _) => Changed?.Invoke(this, EventArgs.Empty);
        _keyBox.Enter += (_, _) => Invalidate();
        _valueBox.Enter += (_, _) => Invalidate();
        _keyBox.Leave += (_, _) => Invalidate();
        _valueBox.Leave += (_, _) => Invalidate();
        Controls.Add(_keyBox);
        Controls.Add(_valueBox);
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        var padding = Theme.Dpi(this, 13);
        var trashWidth = Theme.Dpi(this, 36);
        var gap = Theme.Dpi(this, 12);
        var totalWidth = Math.Max(0, ClientSize.Width - padding * 2 - trashWidth - gap * 2);
        var keyWidth = (int)(totalWidth * 0.38F);
        var valueWidth = totalWidth - keyWidth;
        var textHeight = _keyBox.PreferredHeight;
        var y = Math.Max(0, (ClientSize.Height - textHeight) / 2);
        _keyBox.SetBounds(padding, y, keyWidth, textHeight);
        _valueBox.SetBounds(padding + keyWidth + gap, y, valueWidth, textHeight);
        _trashRect = new RectangleF(
            ClientSize.Width - padding - trashWidth,
            (ClientSize.Height - Theme.Dpi(this, 30)) / 2F,
            trashWidth,
            Theme.Dpi(this, 30));
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Theme.Prepare(e.Graphics);
        var rect = new RectangleF(0.5F, 0.5F, ClientSize.Width - 1F, ClientSize.Height - 1F);
        var radius = Theme.DpiF(this, 10);
        Theme.FillRounded(e.Graphics, Theme.SurfaceAlt, rect, radius);
        var focused = _keyBox.Focused || _valueBox.Focused;
        Theme.DrawRounded(e.Graphics, focused ? Theme.AccentSoftBorder : Theme.Border, 1F, rect, radius);

        var dividerX = _valueBox.Left - Theme.Dpi(this, 6);
        using (var pen = new Pen(Theme.Border, 1F))
        {
            e.Graphics.DrawLine(pen, dividerX, Theme.Dpi(this, 12), dividerX, ClientSize.Height - Theme.Dpi(this, 12));
        }

        var iconColor = _trashHover ? Theme.Danger : Theme.TextMuted;
        TextRenderer.DrawText(
            e.Graphics,
            "\uE74D",
            Theme.IconSmall,
            Rectangle.Round(_trashRect),
            iconColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var hover = _trashRect.Contains(e.Location);
        if (hover != _trashHover)
        {
            _trashHover = hover;
            Cursor = hover ? Cursors.Hand : Cursors.Default;
            Invalidate();
        }

        base.OnMouseMove(e);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        _trashHover = false;
        Cursor = Cursors.Default;
        Invalidate();
        base.OnMouseLeave(e);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left && _trashRect.Contains(e.Location))
        {
            RemoveRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        base.OnMouseDown(e);
    }

}
