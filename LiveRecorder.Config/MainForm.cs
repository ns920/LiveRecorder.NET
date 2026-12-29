using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace LiveRecorder.Config;

internal sealed partial class MainForm : Form
{
    private static class Glyphs
    {
        public const string Add = "\uE710";
        public const string Save = "\uE74E";
        public const string Refresh = "\uE72C";
        public const string Settings = "\uE713";
        public const string Folder = "\uE838";
        public const string OpenFile = "\uE8E5";
        public const string Copy = "\uE8C8";
        public const string Delete = "\uE74D";
        public const string Search = "\uE721";
        public const string Play = "\uE768";
        public const string Bell = "\uEA8F";
        public const string Document = "\uE8A5";
    }

    private static readonly (string Display, string Value)[] PlatformChoices =
    {
        ("Twitcasting", "twitcasting"),
        ("AcFun", "acfun"),
        ("AcFun 主站", "acfunmain"),
    };

    private readonly string _configPath;
    private readonly string _configDirectory;

    private AppSettingsDocument _config = new();
    private StreamerOptions? _selectedStreamer;
    private bool _loading;
    private bool _dirty;
    private bool _loaded;
    private bool _suppressCardClick;
    private Point _dragStartPoint;
    private bool _dragging;

    private readonly TableLayoutPanel _root = new();
    private readonly TableLayoutPanel _topBar = new();
    private readonly TableLayoutPanel _bodyLayout = new();
    private readonly RoundedPanel _sidebar = new();
    private readonly TableLayoutPanel _sidebarLayout = new();
    private readonly Panel _contentHost = new();
    private readonly FlowLayoutPanel _detailFlow = new();
    private readonly FlowLayoutPanel _globalFlow = new();
    private readonly Panel _emptyPage = new();

    private readonly StatusPill _statusPill = new();
    private readonly ModernButton _saveButton = new();
    private readonly ModernButton _reloadButton = new();
    private RoundedPanel _logo = null!;
    private readonly Label _brandTitle = new();
    private readonly Label _brandSubtitle = new();

    private readonly Label _streamerTitle = new();
    private readonly Label _streamerCount = new();
    private readonly ModernButton _addButton = new();
    private readonly ModernTextField _searchField = new();
    private readonly FlowLayoutPanel _streamerFlow = new();
    private readonly Label _sidebarEmptyLabel = new();
    private readonly ModernButton _globalNavButton = new();
    private readonly ModernButton _openFolderButton = new();

    private readonly HeroBanner _hero = new();
    private readonly TableLayoutPanel _toggleRow = new();
    private readonly ToggleCard _recordToggle = new();
    private readonly ToggleCard _notifyToggle = new();
    private readonly TableLayoutPanel _cardsRow = new();
    private RoundedPanel _basicCard = null!;
    private RoundedPanel _accountCard = null!;
    private RoundedPanel _headerCard = null!;
    private RoundedPanel _runtimeCard = null!;

    private readonly ModernSelect _typeSelect = new();
    private readonly ModernTextField _nameField = new();
    private readonly ModernTextField _channelField = new();
    private readonly TableLayoutPanel _qualityHost = new();
    private readonly SegmentedControl _qualitySegment = new();
    private readonly ModernTextField _userNameField = new();
    private readonly ModernTextField _passwordField = new();
    private readonly ModernTextField _tokenField = new();
    private readonly ModernTextField _livePasswordField = new();
    private readonly ModernSelect _statusSelect = new();
    private readonly TableLayoutPanel _messageSendHost = new();
    private readonly ToggleSwitch _messageSendSwitch = new();
    private readonly HeaderEditor _headerEditor = new();
    private readonly Label _basicNote = new();
    private readonly Label _accountNote = new();

    private readonly TableLayoutPanel _globalHeader = new();
    private RoundedPanel _runCard = null!;
    private RoundedPanel _globalAccountsCard = null!;
    private RoundedPanel _configFileCard = null!;
    private readonly ModernTextField _intervalField = new();
    private readonly ModernTextField _proxyField = new();
    private readonly ModernTextField _twitcastingUserField = new();
    private readonly ModernTextField _twitcastingTokenField = new();
    private readonly ModernTextField _discordTokenField = new();
    private readonly ModernTextField _discordUserIdField = new();
    private readonly ModernButton _openConfigButton = new();
    private readonly ModernButton _openFolderGlobalButton = new();
    private readonly Label _configPathValue = new();

    private RoundedPanel _emptyCard = null!;
    private ModernButton _emptyAddButton = null!;

    private readonly ToolTip _toolTip = new();

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hWnd, string? pszSubAppName, string? pszSubIdList);

    public MainForm(string configPath)
    {
        _configPath = Path.GetFullPath(configPath);
        _configDirectory = Path.GetDirectoryName(_configPath) ?? AppContext.BaseDirectory;

        InitializeUi();

        try
        {
            var appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (appIcon is not null)
            {
                Icon = appIcon;
            }
        }
        catch
        {
            // 某些运行方式下无法读取 exe 图标，保留系统默认图标即可。
        }

        KeyPreview = true;
        KeyDown += MainForm_KeyDown;
        FormClosing += MainForm_FormClosing;
    }

    private bool HasUnsavedChanges => _dirty;

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        FitToWorkingArea();
        ApplyDpiLayout();
        LoadConfig();
    }

    private void InitializeUi()
    {
        Text = "LiveRecorder 配置中心";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1240, 820);
        MinimumSize = new Size(1000, 700);
        BackColor = Theme.Background;
        Font = Theme.Body;
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        DoubleBuffered = true;

        _root.Dock = DockStyle.Fill;
        _root.ColumnCount = 1;
        _root.RowCount = 2;
        _root.BackColor = Theme.Background;
        _root.Margin = Padding.Empty;
        _root.Padding = Padding.Empty;
        _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        InitializeOneTimeModule();
        BuildTopBar();
        BuildSidebar();
        BuildContentPages();

        _bodyLayout.Dock = DockStyle.Fill;
        _bodyLayout.ColumnCount = 2;
        _bodyLayout.RowCount = 1;
        _bodyLayout.BackColor = Theme.Background;
        _bodyLayout.Margin = Padding.Empty;
        _bodyLayout.Padding = Padding.Empty;
        _bodyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 356));
        _bodyLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _bodyLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _bodyLayout.Controls.Add(_sidebar, 0, 0);
        _bodyLayout.Controls.Add(_contentHost, 1, 0);

        _root.Controls.Add(_topBar, 0, 0);
        _root.Controls.Add(_bodyLayout, 0, 1);
        Controls.Add(_root);

        _toolTip.SetToolTip(_configPathValue, _configPath);
        _toolTip.SetToolTip(_saveButton, "保存配置（Ctrl+S）");
        _toolTip.SetToolTip(_reloadButton, "重新读取 appsettings.json（F5）");
        _toolTip.SetToolTip(_openFolderButton, "打开配置目录");
        _toolTip.SetToolTip(_globalNavButton, "编辑全局参数与平台账号");

        _statusPill.SetState("已保存", StatusTone.Success);
        UpdateDirtyState();
    }

    private void BuildTopBar()
    {
        _topBar.Dock = DockStyle.Fill;
        _topBar.ColumnCount = 2;
        _topBar.RowCount = 1;
        _topBar.BackColor = Theme.Background;
        _topBar.Margin = Padding.Empty;
        _topBar.Padding = Padding.Empty;
        _topBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _topBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _topBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _logo = new RoundedPanel
        {
            UseGradient = true,
            GradientStart = Theme.Accent,
            GradientEnd = Theme.AccentEnd,
            FillColor = Theme.Accent,
            BorderColor = null,
            CornerRadius = 14,
            BackColor = Theme.Background,
            Size = new Size(46, 46),
            Margin = new Padding(0, 0, 14, 0),
        };
        _logo.Paint += (_, e) =>
        {
            TextRenderer.DrawText(
                e.Graphics,
                Glyphs.Play,
                Theme.IconLarge,
                _logo.ClientRectangle,
                Color.White,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        };

        _brandTitle.Text = "LiveRecorder";
        _brandTitle.Font = Theme.BrandTitle;
        _brandTitle.ForeColor = Theme.TextPrimary;
        _brandTitle.BackColor = Theme.Background;
        _brandTitle.AutoSize = true;
        _brandTitle.Margin = Padding.Empty;

        _brandSubtitle.Text = "配置中心 · Config Studio";
        _brandSubtitle.Font = Theme.Small;
        _brandSubtitle.ForeColor = Theme.TextSecondary;
        _brandSubtitle.BackColor = Theme.Background;
        _brandSubtitle.AutoSize = true;
        _brandSubtitle.Margin = new Padding(0, 1, 0, 0);

        var brandText = new TableLayoutPanel
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.Background,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        brandText.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        brandText.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        brandText.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        brandText.Controls.Add(_brandTitle, 0, 0);
        brandText.Controls.Add(_brandSubtitle, 0, 1);

        var brand = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Background,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        brand.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        brand.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        brand.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _logo.Anchor = AnchorStyles.Left;
        brandText.Anchor = AnchorStyles.Left;
        brand.Controls.Add(_logo, 0, 0);
        brand.Controls.Add(brandText, 1, 0);

        _statusPill.BackColor = Theme.Background;
        _statusPill.Margin = new Padding(0, 7, 14, 0);

        _reloadButton.Text = "重新加载";
        _reloadButton.IconGlyph = Glyphs.Refresh;
        _reloadButton.Variant = ButtonVariant.Secondary;
        _reloadButton.BackColor = Theme.Background;
        _reloadButton.AutoSize = false;
        _reloadButton.Margin = new Padding(0, 0, 10, 0);
        _reloadButton.Click += (_, _) => ReloadConfig();

        _saveButton.Text = "保存";
        _saveButton.IconGlyph = Glyphs.Save;
        _saveButton.Variant = ButtonVariant.Primary;
        _saveButton.BackColor = Theme.Background;
        _saveButton.AutoSize = false;
        _saveButton.Click += (_, _) => SaveConfig();

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            Anchor = AnchorStyles.Right,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Background,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        actions.Controls.Add(_statusPill);
        actions.Controls.Add(_reloadButton);
        actions.Controls.Add(_saveButton);

        _topBar.Controls.Add(brand, 0, 0);
        _topBar.Controls.Add(actions, 1, 0);
    }

    private void BuildSidebar()
    {
        _sidebar.Dock = DockStyle.Fill;
        _sidebar.FillColor = Theme.Sidebar;
        _sidebar.BorderColor = Theme.SidebarBorder;
        _sidebar.CornerRadius = 24;
        _sidebar.BackColor = Theme.Background;
        _sidebar.Margin = Padding.Empty;
        _sidebar.Padding = new Padding(20, 20, 20, 16);

        _sidebarLayout.Dock = DockStyle.Fill;
        _sidebarLayout.ColumnCount = 1;
        _sidebarLayout.RowCount = 5;
        _sidebarLayout.BackColor = Theme.Sidebar;
        _sidebarLayout.Margin = Padding.Empty;
        _sidebarLayout.Padding = Padding.Empty;
        _sidebarLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _sidebarLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _sidebarLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _sidebarLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _sidebarLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _sidebarLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _streamerTitle.Text = "长期监视";
        _streamerTitle.Font = Theme.CreateFont(13F, FontStyle.Bold);
        _streamerTitle.ForeColor = Color.White;
        _streamerTitle.BackColor = Theme.Sidebar;
        _streamerTitle.AutoSize = true;
        _streamerTitle.Margin = Padding.Empty;

        _streamerCount.Text = "0 位主播";
        _streamerCount.Font = Theme.Small;
        _streamerCount.ForeColor = Theme.SidebarMuted;
        _streamerCount.BackColor = Theme.Sidebar;
        _streamerCount.AutoSize = true;
        _streamerCount.Margin = new Padding(0, 2, 0, 0);

        var titleStack = new TableLayoutPanel
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.Sidebar,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        titleStack.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        titleStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        titleStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        titleStack.Controls.Add(_streamerTitle, 0, 0);
        titleStack.Controls.Add(_streamerCount, 0, 1);

        _addButton.Text = "添加";
        _addButton.IconGlyph = Glyphs.Add;
        _addButton.Variant = ButtonVariant.Primary;
        _addButton.BackColor = Theme.Sidebar;
        _addButton.AutoSize = false;
        _addButton.Anchor = AnchorStyles.Right;
        _addButton.Margin = Padding.Empty;
        _addButton.Click += (_, _) =>
        {
            if (_isOneTimeMode)
            {
                AddOneTimeTask();
            }
            else
            {
                AddStreamer();
            }
        };

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Sidebar,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        header.Controls.Add(titleStack, 0, 0);
        header.Controls.Add(_addButton, 1, 0);

        _searchField.ShowCaption = false;
        _searchField.Caption = "搜索主播";
        _searchField.PlaceholderText = "搜索主播";
        _searchField.BackColor = Theme.Sidebar;
        _searchField.FieldBackColor = Theme.SidebarSurface;
        _searchField.FieldBorderColor = Theme.SidebarBorder;
        _searchField.FocusBorderColor = Theme.AccentSoftBorder;
        _searchField.TextForeColor = Color.White;
        _searchField.CaptionColor = Theme.SidebarMuted;
        _searchField.Margin = new Padding(0, 14, 0, 12);
        _searchField.ValueChanged += (_, _) =>
        {
            if (_isOneTimeMode)
            {
                ApplyOneTimeSearchFilter();
            }
            else
            {
                ApplySearchFilter();
            }
        };

        var listHost = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Theme.Sidebar,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        _streamerFlow.Dock = DockStyle.Fill;
        _streamerFlow.AutoScroll = true;
        _streamerFlow.FlowDirection = FlowDirection.TopDown;
        _streamerFlow.WrapContents = false;
        _streamerFlow.BackColor = Theme.Sidebar;
        _streamerFlow.Padding = new Padding(0, 2, 4, 2);
        _streamerFlow.Margin = Padding.Empty;
        _streamerFlow.Resize += (_, _) => ResizeStreamerCards();
        _streamerFlow.HandleCreated += (_, _) => SetWindowTheme(_streamerFlow.Handle, "DarkMode_Explorer", null);

        _sidebarEmptyLabel.Dock = DockStyle.Fill;
        _sidebarEmptyLabel.TextAlign = ContentAlignment.MiddleCenter;
        _sidebarEmptyLabel.Font = Theme.Body;
        _sidebarEmptyLabel.ForeColor = Theme.SidebarMuted;
        _sidebarEmptyLabel.BackColor = Theme.Sidebar;
        _sidebarEmptyLabel.Text = "还没有主播\r\n点击上方「添加」开始";

        listHost.Controls.Add(_streamerFlow);
        listHost.Controls.Add(_oneTimeFlow);
        listHost.Controls.Add(_sidebarEmptyLabel);
        _sidebarEmptyLabel.BringToFront();

        var footer = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Theme.Sidebar,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        footer.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var separator = new Panel
        {
            Dock = DockStyle.Fill,
            Height = 1,
            BackColor = Theme.SidebarBorder,
            Margin = new Padding(0, 12, 0, 12),
        };

        _globalNavButton.Text = "全局设置";
        _globalNavButton.IconGlyph = Glyphs.Settings;
        _globalNavButton.Variant = ButtonVariant.Sidebar;
        _globalNavButton.TextAlign = ContentAlignment.MiddleLeft;
        _globalNavButton.BackColor = Theme.Sidebar;
        _globalNavButton.AutoSize = false;
        _globalNavButton.Dock = DockStyle.Fill;
        _globalNavButton.Margin = new Padding(0, 0, 0, 6);
        _globalNavButton.Click += (_, _) => ShowGlobalPage();

        var bottomRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Sidebar,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        bottomRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bottomRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bottomRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var dragHint = new Label
        {
            Text = "拖动卡片可调整顺序",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Font = Theme.Small,
            ForeColor = Theme.SidebarMuted,
            BackColor = Theme.Sidebar,
            Margin = Padding.Empty,
        };

        _openFolderButton.IconGlyph = Glyphs.Folder;
        _openFolderButton.IconOnly = true;
        _openFolderButton.Variant = ButtonVariant.Sidebar;
        _openFolderButton.BackColor = Theme.Sidebar;
        _openFolderButton.AutoSize = false;
        _openFolderButton.Anchor = AnchorStyles.Right;
        _openFolderButton.Margin = Padding.Empty;
        _openFolderButton.AccessibleName = "打开配置目录";
        _openFolderButton.Click += (_, _) => OpenConfigFolder();

        bottomRow.Controls.Add(dragHint, 0, 0);
        bottomRow.Controls.Add(_openFolderButton, 1, 0);

        footer.Controls.Add(separator, 0, 0);
        footer.Controls.Add(_globalNavButton, 0, 1);
        footer.Controls.Add(bottomRow, 0, 2);

        _sidebarLayout.Controls.Add(_moduleSwitch, 0, 0);
        _sidebarLayout.Controls.Add(header, 0, 1);
        _sidebarLayout.Controls.Add(_searchField, 0, 2);
        _sidebarLayout.Controls.Add(listHost, 0, 3);
        _sidebarLayout.Controls.Add(footer, 0, 4);
        _sidebar.Controls.Add(_sidebarLayout);
    }

    private void BuildContentPages()
    {
        _contentHost.Dock = DockStyle.Fill;
        _contentHost.BackColor = Theme.Background;
        _contentHost.Margin = Padding.Empty;
        _contentHost.Padding = Padding.Empty;

        BuildDetailPage();
        BuildGlobalPage();
        BuildEmptyPage();

        _detailFlow.Visible = false;
        _globalFlow.Visible = false;
        _emptyPage.Visible = false;

        _contentHost.Controls.Add(_detailFlow);
        _contentHost.Controls.Add(_oneTimeDetailFlow);
        _contentHost.Controls.Add(_oneTimeEmptyPage);
        _contentHost.Controls.Add(_globalFlow);
        _contentHost.Controls.Add(_emptyPage);
    }

    private void BuildDetailPage()
    {
        _detailFlow.Dock = DockStyle.Fill;
        _detailFlow.AutoScroll = true;
        _detailFlow.FlowDirection = FlowDirection.TopDown;
        _detailFlow.WrapContents = false;
        _detailFlow.BackColor = Theme.Background;
        _detailFlow.Margin = Padding.Empty;
        _detailFlow.Padding = Padding.Empty;
        _detailFlow.Resize += (_, _) => ResizeDetailLayout();

        _hero.BackColor = Theme.Background;
        _hero.ShowActions = false;
        _hero.Margin = new Padding(0, 0, 0, 16);
        _hero.DuplicateClicked += (_, _) => DuplicateStreamer();
        _hero.DeleteClicked += (_, _) => DeleteStreamer();

        _recordToggle.Title = "自动录制";
        _recordToggle.Description = "开播后自动开始录制直播流";
        _recordToggle.IconGlyph = Glyphs.Play;
        _recordToggle.AccentColor = Theme.Success;
        _recordToggle.BackColor = Theme.Background;
        _recordToggle.Margin = new Padding(0, 0, 8, 0);
        _recordToggle.CheckedChanged += (_, _) => RecordToggleChanged();

        _notifyToggle.Title = "开播通知";
        _notifyToggle.Description = "开播时发送 Discord 私信通知";
        _notifyToggle.IconGlyph = Glyphs.Bell;
        _notifyToggle.AccentColor = Theme.Info;
        _notifyToggle.BackColor = Theme.Background;
        _notifyToggle.Margin = new Padding(8, 0, 0, 0);
        _notifyToggle.CheckedChanged += (_, _) => NotifyToggleChanged();

        _toggleRow.Dock = DockStyle.Top;
        _toggleRow.ColumnCount = 2;
        _toggleRow.RowCount = 1;
        _toggleRow.BackColor = Theme.Background;
        _toggleRow.Margin = new Padding(0, 0, 0, 16);
        _toggleRow.Padding = Padding.Empty;
        _toggleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _toggleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _toggleRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _recordToggle.Dock = DockStyle.Fill;
        _notifyToggle.Dock = DockStyle.Fill;
        _toggleRow.Controls.Add(_recordToggle, 0, 0);
        _toggleRow.Controls.Add(_notifyToggle, 1, 0);

        _cardsRow.Dock = DockStyle.Top;
        _cardsRow.ColumnCount = 2;
        _cardsRow.RowCount = 1;
        _cardsRow.BackColor = Theme.Background;
        _cardsRow.Margin = new Padding(0, 0, 0, 16);
        _cardsRow.Padding = Padding.Empty;
        _cardsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _cardsRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _cardsRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        _basicCard = BuildBasicCard();
        _accountCard = BuildAccountCard();
        _basicCard.Dock = DockStyle.Fill;
        _accountCard.Dock = DockStyle.Fill;
        _basicCard.Margin = new Padding(0, 0, 8, 0);
        _accountCard.Margin = new Padding(8, 0, 0, 0);
        _cardsRow.Controls.Add(_basicCard, 0, 0);
        _cardsRow.Controls.Add(_accountCard, 1, 0);

        _headerCard = BuildHeaderCard();
        _headerCard.Margin = new Padding(0, 0, 0, 16);

        _runtimeCard = BuildRuntimeCard();

        _detailFlow.Controls.Add(_hero);
        _detailFlow.Controls.Add(_toggleRow);
        _detailFlow.Controls.Add(_cardsRow);
        _detailFlow.Controls.Add(_headerCard);
        _detailFlow.Controls.Add(_runtimeCard);
    }

    private RoundedPanel BuildBasicCard()
    {
        var content = CreateFieldGrid(2, 3);
        content.RowStyles[0] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[1] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[2] = new RowStyle(SizeType.Percent, 100);

        _typeSelect.Caption = "平台";
        _typeSelect.ShowCaption = true;
        _typeSelect.BackColor = Theme.Surface;
        _typeSelect.Dock = DockStyle.Top;
        _typeSelect.Margin = new Padding(0, 0, 12, 14);
        _typeSelect.SetItems(PlatformChoices.Select(choice => choice.Display).ToArray());
        _typeSelect.SelectedIndexChanged += StreamerFieldChanged;

        _qualitySegment.SetItems("高", "中", "低");
        _qualitySegment.BackColor = Theme.Surface;
        _qualitySegment.Dock = DockStyle.Top;
        _qualitySegment.Margin = new Padding(0, 0, 0, 0);
        _qualitySegment.SelectedIndexChanged += StreamerFieldChanged;

        _qualityHost.ColumnCount = 1;
        _qualityHost.RowCount = 3;
        _qualityHost.Dock = DockStyle.Top;
        _qualityHost.BackColor = Theme.Surface;
        _qualityHost.Margin = new Padding(0, 0, 0, 14);
        _qualityHost.Padding = Padding.Empty;
        _qualityHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _qualityHost.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _qualityHost.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _qualityHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var qualityCaption = new Label
        {
            Text = "画质",
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.TextSecondary,
            BackColor = Theme.Surface,
            Margin = new Padding(2, 0, 0, 4),
        };
        _qualityHost.Controls.Add(qualityCaption, 0, 0);
        _qualityHost.Controls.Add(_qualitySegment, 0, 1);

        _nameField.Caption = "显示名称";
        _nameField.PlaceholderText = "可留空，保存时使用频道名";
        _nameField.BackColor = Theme.Surface;
        _nameField.Dock = DockStyle.Top;
        _nameField.Margin = new Padding(0, 0, 12, 14);
        _nameField.ValueChanged += StreamerFieldChanged;

        _channelField.Caption = "频道";
        _channelField.PlaceholderText = "频道 ID / 用户名";
        _channelField.BackColor = Theme.Surface;
        _channelField.Dock = DockStyle.Top;
        _channelField.Margin = new Padding(0, 0, 0, 14);
        _channelField.ValueChanged += StreamerFieldChanged;

        _basicNote.Text = "同一平台下频道不能重复；保存后主程序会自动重新加载。";
        _basicNote.Dock = DockStyle.Fill;
        _basicNote.TextAlign = ContentAlignment.MiddleLeft;
        _basicNote.Font = Theme.Small;
        _basicNote.ForeColor = Theme.TextMuted;
        _basicNote.BackColor = Theme.Surface;
        _basicNote.Margin = new Padding(2, 0, 0, 0);

        content.Controls.Add(_typeSelect, 0, 0);
        content.Controls.Add(_qualityHost, 1, 0);
        content.Controls.Add(_nameField, 0, 1);
        content.Controls.Add(_channelField, 1, 1);
        content.Controls.Add(_basicNote, 0, 2);
        content.SetColumnSpan(_basicNote, 2);

        return BuildSectionCard("基本信息", "平台、名称与频道", content);
    }

    private RoundedPanel BuildAccountCard()
    {
        var content = CreateFieldGrid(2, 3);
        content.RowStyles[0] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[1] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[2] = new RowStyle(SizeType.Percent, 100);

        _userNameField.Caption = "用户名";
        _userNameField.PlaceholderText = "可选";
        _userNameField.BackColor = Theme.Surface;
        _userNameField.Dock = DockStyle.Top;
        _userNameField.Margin = new Padding(0, 0, 12, 14);
        _userNameField.ValueChanged += StreamerFieldChanged;

        _passwordField.Caption = "密码";
        _passwordField.PlaceholderText = "可选";
        _passwordField.BackColor = Theme.Surface;
        _passwordField.Dock = DockStyle.Top;
        _passwordField.Margin = new Padding(0, 0, 0, 14);
        _passwordField.ValueChanged += StreamerFieldChanged;

        _tokenField.Caption = "Token";
        _tokenField.PlaceholderText = "可选";
        _tokenField.BackColor = Theme.Surface;
        _tokenField.Dock = DockStyle.Top;
        _tokenField.Margin = new Padding(0, 0, 12, 14);
        _tokenField.ValueChanged += StreamerFieldChanged;

        _livePasswordField.Caption = "直播密码";
        _livePasswordField.PlaceholderText = "合言葉（可选）";
        _livePasswordField.BackColor = Theme.Surface;
        _livePasswordField.Dock = DockStyle.Top;
        _livePasswordField.Margin = new Padding(0, 0, 0, 14);
        _livePasswordField.ValueChanged += StreamerFieldChanged;

        _accountNote.Text = "所有字段都会明文显示；不需要的项留空即可。";
        _accountNote.Dock = DockStyle.Fill;
        _accountNote.TextAlign = ContentAlignment.MiddleLeft;
        _accountNote.Font = Theme.Small;
        _accountNote.ForeColor = Theme.TextMuted;
        _accountNote.BackColor = Theme.Surface;
        _accountNote.Margin = new Padding(2, 0, 0, 0);

        content.Controls.Add(_userNameField, 0, 0);
        content.Controls.Add(_passwordField, 1, 0);
        content.Controls.Add(_tokenField, 0, 1);
        content.Controls.Add(_livePasswordField, 1, 1);
        content.Controls.Add(_accountNote, 0, 2);
        content.SetColumnSpan(_accountNote, 2);

        return BuildSectionCard("账号与密钥", "按平台需要填写，不使用的字段留空。", content);
    }

    private RoundedPanel BuildHeaderCard()
    {
        _headerEditor.Dock = DockStyle.Fill;
        _headerEditor.BackColor = Theme.Surface;
        _headerEditor.Changed += (_, _) => HeaderEditorChanged();
        return BuildSectionCard(
            "自定义 Header",
            "请求直播平台时附加的 HTTP Header，可选。",
            _headerEditor);
    }

    private RoundedPanel BuildRuntimeCard()
    {
        var content = CreateFieldGrid(2, 2);
        content.RowStyles[0] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[1] = new RowStyle(SizeType.Percent, 100);

        _statusSelect.Caption = "当前状态";
        _statusSelect.ShowCaption = true;
        _statusSelect.BackColor = Theme.Surface;
        _statusSelect.Dock = DockStyle.Top;
        _statusSelect.Margin = new Padding(0, 0, 12, 14);
        _statusSelect.SetItems("离线", "录制中", "检查中", "直播中");
        _statusSelect.SelectedIndexChanged += StreamerFieldChanged;

        _messageSendHost.ColumnCount = 1;
        _messageSendHost.RowCount = 2;
        _messageSendHost.Dock = DockStyle.Top;
        _messageSendHost.BackColor = Theme.Surface;
        _messageSendHost.Margin = new Padding(0, 0, 0, 14);
        _messageSendHost.Padding = Padding.Empty;
        _messageSendHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _messageSendHost.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _messageSendHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var messageCaption = new Label
        {
            Text = "通知发送状态",
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.TextSecondary,
            BackColor = Theme.Surface,
            Margin = new Padding(2, 0, 0, 4),
        };

        var messageRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        messageRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        messageRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        messageRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var messageText = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        messageText.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        messageText.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        messageText.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var messageTitle = new Label
        {
            Text = "已发送开播通知",
            AutoSize = true,
            Font = Theme.BodyBold,
            ForeColor = Theme.TextPrimary,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
        };
        var messageDescription = new Label
        {
            Text = "messageSend · 通常无需修改",
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.TextMuted,
            BackColor = Theme.Surface,
            Margin = new Padding(0, 2, 0, 0),
        };
        messageText.Controls.Add(messageTitle, 0, 0);
        messageText.Controls.Add(messageDescription, 0, 1);

        _messageSendSwitch.BackColor = Theme.Surface;
        _messageSendSwitch.Anchor = AnchorStyles.Right;
        _messageSendSwitch.AccessibleName = "已发送开播通知";
        _messageSendSwitch.Margin = new Padding(10, 0, 0, 0);
        _messageSendSwitch.CheckedChanged += MessageSendChanged;

        messageRow.Controls.Add(messageText, 0, 0);
        messageRow.Controls.Add(_messageSendSwitch, 1, 0);

        _messageSendHost.Controls.Add(messageCaption, 0, 0);
        _messageSendHost.Controls.Add(messageRow, 0, 1);

        var note = new Label
        {
            Text = "status 与 messageSend 由程序运行时维护，一般保持默认。",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = Theme.Small,
            ForeColor = Theme.TextMuted,
            BackColor = Theme.Surface,
            Margin = new Padding(2, 0, 0, 0),
        };

        content.Controls.Add(_statusSelect, 0, 0);
        content.Controls.Add(_messageSendHost, 1, 0);
        content.Controls.Add(note, 0, 1);
        content.SetColumnSpan(note, 2);

        return BuildSectionCard("运行状态", "这些选项由程序维护，通常保持默认。", content);
    }

    private void BuildGlobalPage()
    {
        _globalFlow.Dock = DockStyle.Fill;
        _globalFlow.AutoScroll = true;
        _globalFlow.FlowDirection = FlowDirection.TopDown;
        _globalFlow.WrapContents = false;
        _globalFlow.BackColor = Theme.Background;
        _globalFlow.Margin = Padding.Empty;
        _globalFlow.Padding = Padding.Empty;
        _globalFlow.Resize += (_, _) => ResizeGlobalLayout();

        _globalHeader.Dock = DockStyle.Top;
        _globalHeader.ColumnCount = 2;
        _globalHeader.RowCount = 1;
        _globalHeader.BackColor = Theme.Background;
        _globalHeader.Margin = new Padding(0, 0, 0, 16);
        _globalHeader.Padding = Padding.Empty;
        _globalHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _globalHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _globalHeader.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var titleStack = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.Background,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        titleStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        titleStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        titleStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var title = new Label
        {
            Text = "全局设置",
            AutoSize = true,
            Font = Theme.PageTitle,
            ForeColor = Theme.TextPrimary,
            BackColor = Theme.Background,
            Margin = Padding.Empty,
        };
        var subtitle = new Label
        {
            Text = "轮询、网络代理与平台账号",
            AutoSize = true,
            Font = Theme.Body,
            ForeColor = Theme.TextSecondary,
            BackColor = Theme.Background,
            Margin = new Padding(0, 3, 0, 0),
        };
        titleStack.Controls.Add(title, 0, 0);
        titleStack.Controls.Add(subtitle, 0, 1);

        _openConfigButton.Text = "打开配置文件";
        _openConfigButton.IconGlyph = Glyphs.OpenFile;
        _openConfigButton.Variant = ButtonVariant.Secondary;
        _openConfigButton.BackColor = Theme.Background;
        _openConfigButton.AutoSize = false;
        _openConfigButton.Anchor = AnchorStyles.Right;
        _openConfigButton.Margin = Padding.Empty;
        _openConfigButton.Click += (_, _) => OpenConfigFile();

        _globalHeader.Controls.Add(titleStack, 0, 0);
        _globalHeader.Controls.Add(_openConfigButton, 1, 0);

        _runCard = BuildRunCard();
        _globalAccountsCard = BuildGlobalAccountsCard();
        _configFileCard = BuildConfigFileCard();

        _globalFlow.Controls.Add(_globalHeader);
        _globalFlow.Controls.Add(_runCard);
        _globalFlow.Controls.Add(_globalAccountsCard);
        _globalFlow.Controls.Add(_globalZaikoCard);
        _globalFlow.Controls.Add(_configFileCard);
    }

    private RoundedPanel BuildRunCard()
    {
        var content = CreateFieldGrid(2, 2);
        content.ColumnStyles[0] = new ColumnStyle(SizeType.Percent, 36);
        content.ColumnStyles[1] = new ColumnStyle(SizeType.Percent, 64);
        content.RowStyles[0] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[1] = new RowStyle(SizeType.Percent, 100);

        _intervalField.Caption = "轮询间隔（毫秒）";
        _intervalField.PlaceholderText = "10000";
        _intervalField.NumericOnly = true;
        _intervalField.BackColor = Theme.Surface;
        _intervalField.Dock = DockStyle.Top;
        _intervalField.Margin = new Padding(0, 0, 12, 14);
        _intervalField.ValueChanged += GlobalFieldChanged;

        _proxyField.Caption = "代理地址";
        _proxyField.PlaceholderText = "http://127.0.0.1:7890，留空表示直连";
        _proxyField.BackColor = Theme.Surface;
        _proxyField.Dock = DockStyle.Top;
        _proxyField.Margin = new Padding(0, 0, 0, 14);
        _proxyField.ValueChanged += GlobalFieldChanged;

        var note = new Label
        {
            Text = "默认 10000 毫秒（10 秒）；修改后主程序会在下一轮检查时生效。",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = Theme.Small,
            ForeColor = Theme.TextMuted,
            BackColor = Theme.Surface,
            Margin = new Padding(2, 0, 0, 0),
        };

        content.Controls.Add(_intervalField, 0, 0);
        content.Controls.Add(_proxyField, 1, 0);
        content.Controls.Add(note, 0, 1);
        content.SetColumnSpan(note, 2);

        return BuildSectionCard("运行参数", "检查直播状态的频率与网络出口", content);
    }

    private RoundedPanel BuildGlobalAccountsCard()
    {
        var content = CreateFieldGrid(2, 3);
        content.RowStyles[0] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[1] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[2] = new RowStyle(SizeType.Percent, 100);

        _twitcastingUserField.Caption = "Twitcasting 用户名";
        _twitcastingUserField.PlaceholderText = "可选";
        _twitcastingUserField.BackColor = Theme.Surface;
        _twitcastingUserField.Dock = DockStyle.Top;
        _twitcastingUserField.Margin = new Padding(0, 0, 12, 14);
        _twitcastingUserField.ValueChanged += GlobalFieldChanged;

        _twitcastingTokenField.Caption = "Twitcasting Token";
        _twitcastingTokenField.PlaceholderText = "可选";
        _twitcastingTokenField.BackColor = Theme.Surface;
        _twitcastingTokenField.Dock = DockStyle.Top;
        _twitcastingTokenField.Margin = new Padding(0, 0, 0, 14);
        _twitcastingTokenField.ValueChanged += GlobalFieldChanged;

        _discordTokenField.Caption = "Discord Bot Token";
        _discordTokenField.PlaceholderText = "可选";
        _discordTokenField.BackColor = Theme.Surface;
        _discordTokenField.Dock = DockStyle.Top;
        _discordTokenField.Margin = new Padding(0, 0, 12, 14);
        _discordTokenField.ValueChanged += GlobalFieldChanged;

        _discordUserIdField.Caption = "Discord 用户 ID";
        _discordUserIdField.PlaceholderText = "17-20 位数字";
        _discordUserIdField.NumericOnly = true;
        _discordUserIdField.BackColor = Theme.Surface;
        _discordUserIdField.Dock = DockStyle.Top;
        _discordUserIdField.Margin = new Padding(0, 0, 0, 14);
        _discordUserIdField.ValueChanged += GlobalFieldChanged;

        var note = new Label
        {
            Text = "Discord 用户 ID 填数字 snowflake（不是用户名）；Token 会明文显示。",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = Theme.Small,
            ForeColor = Theme.TextMuted,
            BackColor = Theme.Surface,
            Margin = new Padding(2, 0, 0, 0),
        };

        content.Controls.Add(_twitcastingUserField, 0, 0);
        content.Controls.Add(_twitcastingTokenField, 1, 0);
        content.Controls.Add(_discordTokenField, 0, 1);
        content.Controls.Add(_discordUserIdField, 1, 1);
        content.Controls.Add(note, 0, 2);
        content.SetColumnSpan(note, 2);

        return BuildSectionCard("平台账号", "Twitcasting 与 Discord 的全局账号", content);
    }

    private RoundedPanel BuildConfigFileCard()
    {
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var note = new Label
        {
            Text = "Serilog 日志和未在界面中列出的配置项会原样保留。保存时旧文件会自动备份为 appsettings.json.bak。",
            AutoSize = false,
            Dock = DockStyle.Top,
            Height = 42,
            Font = Theme.Small,
            ForeColor = Theme.TextSecondary,
            BackColor = Theme.Surface,
            Margin = new Padding(2, 0, 0, 10),
        };

        var pathPanel = new RoundedPanel
        {
            Dock = DockStyle.Top,
            Height = 44,
            FillColor = Theme.SurfaceAlt,
            BorderColor = Theme.Border,
            CornerRadius = 10,
            BackColor = Theme.Surface,
            Padding = new Padding(12, 0, 12, 0),
            Margin = new Padding(0, 0, 0, 12),
        };
        _configPathValue.Dock = DockStyle.Fill;
        _configPathValue.TextAlign = ContentAlignment.MiddleLeft;
        _configPathValue.AutoEllipsis = true;
        _configPathValue.Font = Theme.Body;
        _configPathValue.ForeColor = Theme.TextSecondary;
        _configPathValue.BackColor = Theme.SurfaceAlt;
        _configPathValue.Text = _configPath;
        pathPanel.Controls.Add(_configPathValue);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        _openFolderGlobalButton.Text = "打开配置目录";
        _openFolderGlobalButton.IconGlyph = Glyphs.Folder;
        _openFolderGlobalButton.Variant = ButtonVariant.Ghost;
        _openFolderGlobalButton.BackColor = Theme.Surface;
        _openFolderGlobalButton.AutoSize = false;
        _openFolderGlobalButton.Margin = Padding.Empty;
        _openFolderGlobalButton.Click += (_, _) => OpenConfigFolder();
        buttons.Controls.Add(_openFolderGlobalButton);

        content.Controls.Add(note, 0, 0);
        content.Controls.Add(pathPanel, 0, 1);
        content.Controls.Add(buttons, 0, 2);

        return BuildSectionCard("配置文件", "配置始终以同目录的 appsettings.json 为准", content);
    }

    private void BuildEmptyPage()
    {
        _emptyPage.Dock = DockStyle.Fill;
        _emptyPage.BackColor = Theme.Background;
        _emptyPage.Margin = Padding.Empty;
        _emptyPage.Padding = Padding.Empty;
        _emptyPage.Resize += (_, _) => CenterEmptyCard();

        _emptyCard = new RoundedPanel
        {
            FillColor = Theme.Surface,
            BorderColor = Theme.Border,
            CornerRadius = 24,
            BackColor = Theme.Background,
            Padding = new Padding(34, 30, 34, 30),
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 6,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

        var icon = new RoundedPanel
        {
            Size = new Size(78, 78),
            Anchor = AnchorStyles.None,
            FillColor = Theme.AccentSoft,
            BorderColor = Theme.AccentSoftBorder,
            CornerRadius = 39,
            BackColor = Theme.Surface,
            Margin = new Padding(0, 0, 0, 14),
        };
        icon.Paint += (_, e) =>
        {
            TextRenderer.DrawText(
                e.Graphics,
                Glyphs.Add,
                Theme.IconHuge,
                icon.ClientRectangle,
                Theme.Accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
        };

        var title = new Label
        {
            Text = "还没有主播",
            Dock = DockStyle.Fill,
            Height = 42,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.PageTitle,
            ForeColor = Theme.TextPrimary,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
        };
        var description = new Label
        {
            Text = "添加一个主播后，就可以在这里配置自动录制、开播通知和平台账号。",
            Dock = DockStyle.Fill,
            Height = 44,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.Body,
            ForeColor = Theme.TextSecondary,
            BackColor = Theme.Surface,
            Margin = new Padding(0, 4, 0, 10),
        };

        _emptyAddButton = new ModernButton
        {
            Text = "添加主播",
            IconGlyph = Glyphs.Add,
            Variant = ButtonVariant.Primary,
            BackColor = Theme.Surface,
            AutoSize = false,
            Anchor = AnchorStyles.None,
            Margin = Padding.Empty,
        };
        _emptyAddButton.Click += (_, _) => AddStreamer();

        layout.Controls.Add(icon, 0, 1);
        layout.Controls.Add(title, 0, 2);
        layout.Controls.Add(description, 0, 3);
        layout.Controls.Add(_emptyAddButton, 0, 4);
        _emptyCard.Controls.Add(layout);
        _emptyPage.Controls.Add(_emptyCard);
    }

    private static TableLayoutPanel CreateFieldGrid(int columns, int rows)
    {
        var table = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = columns,
            RowCount = rows,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        for (var i = 0; i < columns; i++)
        {
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / columns));
        }

        for (var i = 0; i < rows; i++)
        {
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        }

        return table;
    }

    private static RoundedPanel BuildSectionCard(string title, string subtitle, Control content)
    {
        var card = new RoundedPanel
        {
            FillColor = Theme.Surface,
            BorderColor = Theme.Border,
            CornerRadius = 18,
            BackColor = Theme.Background,
            Padding = new Padding(20, 18, 20, 18),
        };

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var header = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.Surface,
            Margin = new Padding(0, 0, 0, 12),
            Padding = Padding.Empty,
        };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        var titleLabel = new Label
        {
            Text = title,
            AutoSize = true,
            Font = Theme.CardTitle,
            ForeColor = Theme.TextPrimary,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
        };
        var subtitleLabel = new Label
        {
            Text = subtitle,
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.TextSecondary,
            BackColor = Theme.Surface,
            Margin = new Padding(0, 2, 0, 0),
        };
        header.Controls.Add(titleLabel, 0, 0);
        header.Controls.Add(subtitleLabel, 0, 1);

        content.Dock = DockStyle.Fill;
        content.BackColor = Theme.Surface;
        layout.Controls.Add(header, 0, 0);
        layout.Controls.Add(content, 0, 1);

        card.Controls.Add(layout);
        return card;
    }

    private void ApplySearchFilter()
    {
        var query = _searchField.Value.Trim();
        var anyVisible = false;
        foreach (var card in _streamerFlow.Controls.OfType<StreamerCard>())
        {
            var matches = query.Length == 0 ||
                (card.Streamer?.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (card.Streamer?.Channel?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (card.Streamer?.Type?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                Theme.PlatformLabel(card.Streamer?.Type).Contains(query, StringComparison.OrdinalIgnoreCase);
            card.Visible = matches;
            anyVisible |= matches;
        }

        _sidebarEmptyLabel.Visible = !anyVisible;
        _sidebarEmptyLabel.Text = _streamerFlow.Controls.Count == 0
            ? "还没有主播\r\n点击上方「添加」开始"
            : "没有匹配的主播";
        if (!anyVisible)
        {
            _sidebarEmptyLabel.BringToFront();
        }
    }

    private void RefreshStreamerCards(StreamerOptions? select = null, bool preservePage = false)
    {
        var wasGlobal = _globalFlow.Visible;
        var previous = select ?? _selectedStreamer;
        _streamerFlow.SuspendLayout();
        try
        {
            foreach (var child in _streamerFlow.Controls.Cast<Control>().ToList())
            {
                _streamerFlow.Controls.Remove(child);
                child.Dispose();
            }

            foreach (var streamer in _config.Streamers)
            {
                var card = new StreamerCard
                {
                    Streamer = streamer,
                    Width = Math.Max(180, _streamerFlow.ClientSize.Width - 40),
                    Height = Theme.Dpi(_streamerFlow, 112),
                    Margin = new Padding(0, 0, 0, Theme.Dpi(_streamerFlow, 10)),
                    BackColor = Theme.Sidebar,
                };
                card.Click += (_, _) =>
                {
                    if (!_suppressCardClick)
                    {
                        SelectStreamer(card.Streamer);
                    }
                };
                AttachCardDragHandlers(card);
                _streamerFlow.Controls.Add(card);
            }
        }
        finally
        {
            _streamerFlow.ResumeLayout();
        }

        if (!_isOneTimeMode)
        {
            _streamerCount.Text = $"{_config.Streamers.Count} 位主播";
            ApplySearchFilter();
        }
        ResizeStreamerCards();

        if (!_isOneTimeMode)
        {
            if (previous is not null && _config.Streamers.Contains(previous))
            {
                SelectStreamer(previous);
            }
            else if (_config.Streamers.Count > 0)
            {
                SelectStreamer(_config.Streamers[0]);
            }
            else
            {
                SelectStreamer(null);
            }

            if (preservePage && wasGlobal)
            {
                ShowGlobalPage();
            }
        }
    }

    private void ResizeStreamerCards()
    {
        var width = Math.Max(
            180,
            _streamerFlow.ClientSize.Width - _streamerFlow.Padding.Horizontal - 2);
        foreach (var card in _streamerFlow.Controls.OfType<StreamerCard>())
        {
            card.Width = width;
            card.Height = Theme.Dpi(_streamerFlow, 112);
            card.Margin = new Padding(0, 0, 0, Theme.Dpi(_streamerFlow, 10));
        }
    }

    private void ResizeDetailLayout()
    {
        var width = Math.Max(
            320,
            _detailFlow.ClientSize.Width - _detailFlow.Padding.Horizontal - 2);
        _hero.Width = width;
        _toggleRow.Width = width;
        _cardsRow.Width = width;
        _headerCard.Width = width;
        _runtimeCard.Width = width;
    }

    private void ResizeGlobalLayout()
    {
        var width = Math.Max(
            320,
            _globalFlow.ClientSize.Width - _globalFlow.Padding.Horizontal - 2);
        _globalHeader.Width = width;
        _runCard.Width = width;
        _globalAccountsCard.Width = width;
        _globalZaikoCard.Width = width;
        _configFileCard.Width = width;
    }

    private void SelectStreamer(StreamerOptions? streamer)
    {
        var previous = _selectedStreamer;
        _selectedStreamer = streamer;
        BindSelectedStreamer(streamer);

        if (streamer is null)
        {
            ShowEmptyPage();
            return;
        }

        ShowDetailPage();
        if (!ReferenceEquals(previous, streamer))
        {
            _detailFlow.AutoScrollPosition = Point.Empty;
        }

        var card = _streamerFlow.Controls.OfType<StreamerCard>()
            .FirstOrDefault(candidate => ReferenceEquals(candidate.Streamer, streamer));
        if (card is not null)
        {
            _streamerFlow.ScrollControlIntoView(card);
        }
    }

    private void ShowDetailPage()
    {
        ShowPage(_detailFlow);
        _globalNavButton.Selected = false;
        _globalNavButton.Invalidate();
        UpdateCardSelection();
    }

    private void ShowGlobalPage()
    {
        ShowPage(_globalFlow);
        _globalNavButton.Selected = true;
        _globalNavButton.Invalidate();
        UpdateCardSelection();
    }

    private void ShowEmptyPage()
    {
        ShowPage(_emptyPage);
        _globalNavButton.Selected = false;
        _globalNavButton.Invalidate();
        UpdateCardSelection();
    }

    private void ShowPage(Control page)
    {
        _detailFlow.Visible = ReferenceEquals(page, _detailFlow);
        _oneTimeDetailFlow.Visible = ReferenceEquals(page, _oneTimeDetailFlow);
        _oneTimeEmptyPage.Visible = ReferenceEquals(page, _oneTimeEmptyPage);
        _globalFlow.Visible = ReferenceEquals(page, _globalFlow);
        _emptyPage.Visible = ReferenceEquals(page, _emptyPage);
        if (ReferenceEquals(page, _emptyPage))
        {
            CenterEmptyCard();
        }
        else if (ReferenceEquals(page, _oneTimeEmptyPage))
        {
            CenterOneTimeEmptyCard();
        }
    }

    private void UpdateCardSelection()
    {
        var detailVisible = _detailFlow.Visible;
        foreach (var card in _streamerFlow.Controls.OfType<StreamerCard>())
        {
            card.Selected = detailVisible && ReferenceEquals(card.Streamer, _selectedStreamer);
        }

        var oneTimeVisible = _oneTimeDetailFlow.Visible;
        foreach (var card in _oneTimeFlow.Controls.OfType<OneTimeTaskCard>())
        {
            card.Selected = oneTimeVisible && ReferenceEquals(card.TaskItem, _selectedOneTimeTask);
        }
    }

    private void CenterEmptyCard()
    {
        if (_emptyCard is null)
        {
            return;
        }

        _emptyCard.Location = new Point(
            Math.Max(0, (_emptyPage.ClientSize.Width - _emptyCard.Width) / 2),
            Math.Max(0, (_emptyPage.ClientSize.Height - _emptyCard.Height) / 2));
    }

    private void BindSelectedStreamer(StreamerOptions? streamer)
    {
        var previousLoading = _loading;
        _loading = true;
        try
        {
            _hero.Bind(streamer);
            _hero.ShowActions = streamer is not null;

            if (streamer is null)
            {
                _nameField.Value = string.Empty;
                _channelField.Value = string.Empty;
                _userNameField.Value = string.Empty;
                _passwordField.Value = string.Empty;
                _tokenField.Value = string.Empty;
                _livePasswordField.Value = string.Empty;
                _typeSelect.SelectedIndex = -1;
                _qualitySegment.SelectedIndex = -1;
                _statusSelect.SelectedIndex = -1;
                _recordToggle.Checked = false;
                _notifyToggle.Checked = false;
                _messageSendSwitch.Checked = false;
                _headerEditor.SetHeaders(null);
                return;
            }

            var displays = PlatformChoices.Select(choice => choice.Display).ToList();
            if (!string.IsNullOrWhiteSpace(streamer.Type) &&
                !PlatformChoices.Any(choice => string.Equals(choice.Value, streamer.Type, StringComparison.OrdinalIgnoreCase)))
            {
                displays.Add(streamer.Type.Trim());
            }

            _typeSelect.SetItems(displays.ToArray());
            _typeSelect.SelectedIndex = displays.FindIndex(
                display => string.Equals(PlatformValue(display), streamer.Type, StringComparison.OrdinalIgnoreCase));
            _nameField.Value = streamer.Name ?? string.Empty;
            _channelField.Value = streamer.Channel ?? string.Empty;
            _userNameField.Value = streamer.UserName ?? string.Empty;
            _passwordField.Value = streamer.Password ?? string.Empty;
            _tokenField.Value = streamer.Token ?? string.Empty;
            _livePasswordField.Value = streamer.LivePassword ?? string.Empty;

            _qualitySegment.SelectedIndex = NormalizeQuality(streamer.Quality) switch
            {
                "medium" => 1,
                "low" => 2,
                _ => 0,
            };
            _statusSelect.SelectedIndex = Math.Clamp(streamer.Status, 0, 3);
            _recordToggle.Checked = streamer.IsRecord;
            _notifyToggle.Checked = streamer.IsNotify;
            _messageSendSwitch.Checked = streamer.MessageSend;
            _headerEditor.SetHeaders(streamer.CustomHeader);
        }
        finally
        {
            _loading = previousLoading;
        }
    }

    private void StreamerFieldChanged(object? sender, EventArgs e)
    {
        if (_loading || _selectedStreamer is null)
        {
            return;
        }

        _selectedStreamer.Type = PlatformValue(_typeSelect.SelectedItem);
        _selectedStreamer.Name = _nameField.Value.Trim();
        _selectedStreamer.Channel = _channelField.Value.Trim();
        _selectedStreamer.Quality = QualityFromIndex(_qualitySegment.SelectedIndex);
        _selectedStreamer.Status = Math.Clamp(_statusSelect.SelectedIndex, 0, 3);
        _selectedStreamer.UserName = ConfigValidator.TrimToNull(_userNameField.Value);
        _selectedStreamer.Password = ConfigValidator.EmptyToNull(_passwordField.Value);
        _selectedStreamer.Token = ConfigValidator.EmptyToNull(_tokenField.Value);
        _selectedStreamer.LivePassword = ConfigValidator.EmptyToNull(_livePasswordField.Value);

        UpdateStreamerVisuals();
        MarkDirty();
    }

    private void RecordToggleChanged()
    {
        if (_loading || _selectedStreamer is null)
        {
            return;
        }

        _selectedStreamer.IsRecord = _recordToggle.Checked;
        UpdateStreamerVisuals();
        MarkDirty();
    }

    private void NotifyToggleChanged()
    {
        if (_loading || _selectedStreamer is null)
        {
            return;
        }

        _selectedStreamer.IsNotify = _notifyToggle.Checked;
        UpdateStreamerVisuals();
        MarkDirty();
    }

    private void MessageSendChanged(object? sender, EventArgs e)
    {
        if (_loading || _selectedStreamer is null)
        {
            return;
        }

        _selectedStreamer.MessageSend = _messageSendSwitch.Checked;
        UpdateStreamerVisuals();
        MarkDirty();
    }

    private void HeaderEditorChanged()
    {
        if (_loading || _selectedStreamer is null)
        {
            return;
        }

        var headers = ConfigValidator.NormalizeHeaders(_headerEditor.GetHeaders());
        if (HeadersEqual(_selectedStreamer.CustomHeader, headers))
        {
            return;
        }

        _selectedStreamer.CustomHeader = headers;
        UpdateStreamerVisuals();
        MarkDirty();
    }

    private void UpdateStreamerVisuals()
    {
        if (_selectedStreamer is null)
        {
            return;
        }

        _hero.Bind(_selectedStreamer);
        foreach (var card in _streamerFlow.Controls.OfType<StreamerCard>())
        {
            if (ReferenceEquals(card.Streamer, _selectedStreamer))
            {
                card.Invalidate();
            }
        }
    }

    private void AddStreamer()
    {
        _searchField.Value = string.Empty;
        var streamer = new StreamerOptions
        {
            Type = "twitcasting",
            Name = string.Empty,
            Channel = string.Empty,
            Quality = "high",
            IsRecord = true,
            IsNotify = true,
        };
        _config.Streamers.Add(streamer);
        RefreshStreamerCards(streamer);
        MarkDirty();
        ShowDetailPage();
        _channelField.FocusInput();
    }

    private void DuplicateStreamer()
    {
        if (_selectedStreamer is null)
        {
            return;
        }

        _searchField.Value = string.Empty;
        var clone = _selectedStreamer.Clone();
        clone.Name = string.IsNullOrWhiteSpace(clone.Name)
            ? "未命名主播 - 副本"
            : clone.Name + " - 副本";
        clone.Channel = string.Empty;
        clone.Status = 0;
        clone.MessageSend = false;

        var index = _config.Streamers.IndexOf(_selectedStreamer);
        _config.Streamers.Insert(index + 1, clone);
        RefreshStreamerCards(clone);
        MarkDirty();
        ShowDetailPage();
        _channelField.FocusInput();
    }

    private void DeleteStreamer()
    {
        if (_selectedStreamer is null)
        {
            return;
        }

        var displayName = string.IsNullOrWhiteSpace(_selectedStreamer.Name)
            ? _selectedStreamer.Channel
            : _selectedStreamer.Name;
        if (MessageBox.Show(
                this,
                $"确定删除主播“{displayName}”吗？保存前不会修改配置文件。",
                "删除主播",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        var index = _config.Streamers.IndexOf(_selectedStreamer);
        _config.Streamers.RemoveAt(index);
        var next = _config.Streamers.Count == 0
            ? null
            : _config.Streamers[Math.Clamp(index, 0, _config.Streamers.Count - 1)];
        RefreshStreamerCards(next);
        MarkDirty();
    }

    private void AttachCardDragHandlers(StreamerCard card)
    {
        card.MouseDown += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
            {
                _dragStartPoint = e.Location;
                _dragging = false;
                _suppressCardClick = false;
            }
        };

        card.MouseMove += (_, e) =>
        {
            if (e.Button != MouseButtons.Left ||
                _dragging ||
                !string.IsNullOrEmpty(_searchField.Value.Trim()))
            {
                return;
            }

            var dx = Math.Abs(e.X - _dragStartPoint.X);
            var dy = Math.Abs(e.Y - _dragStartPoint.Y);
            if (dx < Theme.Dpi(card, 6) && dy < Theme.Dpi(card, 6))
            {
                return;
            }

            _dragging = true;
            _suppressCardClick = true;
            card.DoDragDrop(card, DragDropEffects.Move);
            _dragging = false;
            BeginInvoke(() => _suppressCardClick = false);
        };

        card.AllowDrop = true;
        card.DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(typeof(StreamerCard)) == true &&
                string.IsNullOrEmpty(_searchField.Value.Trim()))
            {
                e.Effect = DragDropEffects.Move;
            }
        };
        card.DragOver += (_, e) =>
        {
            if (e.Data?.GetDataPresent(typeof(StreamerCard)) == true &&
                string.IsNullOrEmpty(_searchField.Value.Trim()))
            {
                e.Effect = DragDropEffects.Move;
            }
        };
        card.DragDrop += (_, e) => HandleCardDrop(card, e);
    }

    private void HandleCardDrop(StreamerCard targetCard, DragEventArgs e)
    {
        if (e.Data?.GetData(typeof(StreamerCard)) is not StreamerCard sourceCard ||
            sourceCard.Streamer is null ||
            targetCard.Streamer is null ||
            ReferenceEquals(sourceCard, targetCard))
        {
            return;
        }

        var sourceIndex = _config.Streamers.IndexOf(sourceCard.Streamer);
        var targetIndex = _config.Streamers.IndexOf(targetCard.Streamer);
        if (sourceIndex < 0 || targetIndex < 0)
        {
            return;
        }

        var insertAfter = e.Y > targetCard.Height / 2;
        var insertIndex = insertAfter ? targetIndex + 1 : targetIndex;
        _config.Streamers.RemoveAt(sourceIndex);
        if (sourceIndex < insertIndex)
        {
            insertIndex--;
        }

        insertIndex = Math.Clamp(insertIndex, 0, _config.Streamers.Count);
        if (insertIndex == sourceIndex)
        {
            _config.Streamers.Insert(sourceIndex, sourceCard.Streamer);
            return;
        }

        _config.Streamers.Insert(insertIndex, sourceCard.Streamer);
        RefreshStreamerCards(sourceCard.Streamer);
        MarkDirty();
        var newCard = _streamerFlow.Controls.OfType<StreamerCard>()
            .FirstOrDefault(card => ReferenceEquals(card.Streamer, sourceCard.Streamer));
        if (newCard is not null)
        {
            _streamerFlow.ScrollControlIntoView(newCard);
        }
    }

    private void GlobalFieldChanged(object? sender, EventArgs e)
    {
        if (_loading)
        {
            return;
        }

        if (int.TryParse(_intervalField.Value.Trim(), out var interval) && interval > 0)
        {
            _config.Interval = interval;
        }

        _config.Proxy = ConfigValidator.TrimToNull(_proxyField.Value);
        _config.Accounts ??= new AccountsSettings();
        _config.Accounts.TwitcastingUsername = ConfigValidator.TrimToNull(_twitcastingUserField.Value);
        _config.Accounts.TwitcastingToken = ConfigValidator.EmptyToNull(_twitcastingTokenField.Value);
        _config.Accounts.DiscordToken = ConfigValidator.EmptyToNull(_discordTokenField.Value);
        _config.Accounts.DiscordUserId = ConfigValidator.TrimToNull(_discordUserIdField.Value);
        SyncOneTimeGlobalsFromFields();
        MarkDirty();
    }

    private void BindGlobals()
    {
        var previousLoading = _loading;
        _loading = true;
        try
        {
            _intervalField.Value = _config.Interval.ToString();
            _proxyField.Value = _config.Proxy ?? string.Empty;
            var accounts = _config.Accounts ??= new AccountsSettings();
            _twitcastingUserField.Value = accounts.TwitcastingUsername ?? string.Empty;
            _twitcastingTokenField.Value = accounts.TwitcastingToken ?? string.Empty;
            _discordTokenField.Value = accounts.DiscordToken ?? string.Empty;
            _discordUserIdField.Value = accounts.DiscordUserId ?? string.Empty;
            BindOneTimeGlobals();
            _configPathValue.Text = _configPath;
        }
        finally
        {
            _loading = previousLoading;
        }
    }

    private void ApplyDpiLayout()
    {
        var d = DeviceDpi / 96F;

        int S(int value) => (int)Math.Round(value * d);

        _root.Padding = new Padding(S(22), S(8), S(22), S(18));
        _topBar.Height = S(88);
        _topBar.Padding = new Padding(0, S(6), 0, S(6));
        _bodyLayout.ColumnStyles[0].Width = S(372);
        _sidebar.Margin = new Padding(0, 0, S(16), 0);
        _sidebar.Padding = new Padding(S(20), S(20), S(20), S(16));

        _logo.Size = new Size(S(46), S(46));
        _logo.Margin = new Padding(0, 0, S(14), 0);
        _saveButton.Size = new Size(S(116), S(44));
        _reloadButton.Size = new Size(S(128), S(44));
        _statusPill.Height = S(32);
        _statusPill.Margin = new Padding(0, S(7), S(14), 0);

        _addButton.Size = new Size(S(86), S(38));
        _searchField.Height = S(46);
        _searchField.Margin = new Padding(0, S(14), 0, S(12));
        _openFolderButton.Size = new Size(S(34), S(34));
        _globalNavButton.Height = S(46);

        _streamerFlow.Padding = new Padding(0, S(2), S(4), S(2));
        _detailFlow.Padding = new Padding(0, S(2), S(8), S(20));
        _globalFlow.Padding = new Padding(0, S(2), S(8), S(20));

        _hero.Height = S(176);
        _hero.Margin = new Padding(0, 0, 0, S(16));
        _toggleRow.Height = S(112);
        _toggleRow.Margin = new Padding(0, 0, 0, S(16));
        _recordToggle.Margin = new Padding(0, 0, S(8), 0);
        _notifyToggle.Margin = new Padding(S(8), 0, 0, 0);

        _cardsRow.Height = S(284);
        _cardsRow.Margin = new Padding(0, 0, 0, S(16));
        _basicCard.Margin = new Padding(0, 0, S(8), 0);
        _accountCard.Margin = new Padding(S(8), 0, 0, 0);
        _headerCard.Height = S(236);
        _headerCard.Margin = new Padding(0, 0, 0, S(16));
        _runtimeCard.Height = S(164);

        _typeSelect.Height = S(68);
        _nameField.Height = S(68);
        _channelField.Height = S(68);
        _qualityHost.Height = S(68);
        _qualitySegment.Height = S(42);
        _userNameField.Height = S(68);
        _passwordField.Height = S(68);
        _tokenField.Height = S(68);
        _livePasswordField.Height = S(68);
        _statusSelect.Height = S(68);
        _messageSendHost.Height = S(68);
        _messageSendSwitch.Size = new Size(S(56), S(30));

        _globalHeader.Height = S(86);
        _globalHeader.Margin = new Padding(0, 0, 0, S(16));
        _openConfigButton.Size = new Size(S(160), S(42));
        _runCard.Height = S(226);
        _runCard.Margin = new Padding(0, 0, 0, S(16));
        _intervalField.Height = S(68);
        _proxyField.Height = S(68);
        _globalAccountsCard.Height = S(252);
        _globalAccountsCard.Margin = new Padding(0, 0, 0, S(16));
        _twitcastingUserField.Height = S(68);
        _twitcastingTokenField.Height = S(68);
        _discordTokenField.Height = S(68);
        _discordUserIdField.Height = S(68);
        _configFileCard.Height = S(196);
        _openFolderGlobalButton.Size = new Size(S(144), S(42));

        _emptyCard.Size = new Size(S(560), S(300));
        _emptyCard.Padding = new Padding(S(34), S(30), S(34), S(30));
        _emptyAddButton.Size = new Size(S(160), S(46));

        ApplyOneTimeDpiLayout(S);
        ResizeStreamerCards();
        ResizeDetailLayout();
        ResizeGlobalLayout();
        CenterEmptyCard();
    }

    private void LoadConfig()
    {
        var exists = File.Exists(_configPath);
        var raw = string.Empty;

        try
        {
            if (exists)
            {
                raw = File.ReadAllText(_configPath);
            }
            else
            {
                var templatePath = Path.Combine(_configDirectory, "appsettings.template.json");
                raw = File.Exists(templatePath)
                    ? File.ReadAllText(templatePath)
                    : AppSettingsFile.LoadEmbeddedTemplate() ?? DefaultConfigJson();
            }
        }
        catch (Exception ex)
        {
            ShowModernError("读取配置失败", $"无法读取配置文件：\n{ex.Message}");
            _config = new AppSettingsDocument();
            ConfigValidator.Normalize(_config);
            _dirty = false;
            RefreshStreamerCards(preservePage: true);
            RefreshOneTimeCards(preservePage: true);
            BindGlobals();
            UpdateDirtyState("读取失败", StatusTone.Danger);
            return;
        }

        try
        {
            var config = AppSettingsFile.Deserialize(raw);
            ConfigValidator.Normalize(config);
            _config = config;
            _dirty = !exists;
            RefreshStreamerCards(preservePage: true);
            RefreshOneTimeCards(preservePage: true);
            BindGlobals();
            UpdateDirtyState(
                exists ? "已保存" : "未保存",
                exists ? StatusTone.Success : StatusTone.Warning);

            if (!exists)
            {
                ShowDetailPageIfPossible();
            }
        }
        catch (JsonException ex)
        {
            _config = new AppSettingsDocument();
            ConfigValidator.Normalize(_config);
            _dirty = false;
            RefreshStreamerCards(preservePage: true);
            RefreshOneTimeCards(preservePage: true);
            BindGlobals();
            UpdateDirtyState("配置错误", StatusTone.Danger);
            ShowJsonError(ex);
        }
        catch (Exception ex)
        {
            _config = new AppSettingsDocument();
            ConfigValidator.Normalize(_config);
            _dirty = false;
            RefreshStreamerCards(preservePage: true);
            RefreshOneTimeCards(preservePage: true);
            BindGlobals();
            UpdateDirtyState("加载失败", StatusTone.Danger);
            ShowModernError("加载配置失败", ex.Message);
        }
    }

    private void ShowDetailPageIfPossible()
    {
        if (_selectedStreamer is not null)
        {
            ShowDetailPage();
        }
        else
        {
            ShowEmptyPage();
        }
    }

    private void ShowJsonError(JsonException ex)
    {
        var location = ex.LineNumber is { } line
            ? $"\n行：{line + 1}，位置：{(ex.BytePositionInLine ?? 0) + 1}"
            : string.Empty;
        var result = MessageBox.Show(
            this,
            $"appsettings.json 无法解析：\n\n{ex.Message}{location}\n\n是否用默认编辑器打开此文件？",
            "配置文件格式错误",
            MessageBoxButtons.YesNo,
            MessageBoxIcon.Error);
        if (result == DialogResult.Yes)
        {
            OpenConfigFile();
        }
    }

    private void ShowModernError(string title, string message)
    {
        MessageBox.Show(this, message, title, MessageBoxButtons.OK, MessageBoxIcon.Error);
    }

    private bool PrepareForSave()
    {
        if (!int.TryParse(_intervalField.Value.Trim(), out var interval) || interval <= 0)
        {
            _intervalField.FocusInput();
            ShowModernError("无法保存", "轮询间隔必须是大于 0 的整数（毫秒）。");
            return false;
        }

        _config.Interval = interval;
        _config.Proxy = ConfigValidator.TrimToNull(_proxyField.Value);
        _config.Accounts ??= new AccountsSettings();
        _config.Accounts.TwitcastingUsername = ConfigValidator.TrimToNull(_twitcastingUserField.Value);
        _config.Accounts.TwitcastingToken = ConfigValidator.EmptyToNull(_twitcastingTokenField.Value);
        _config.Accounts.DiscordToken = ConfigValidator.EmptyToNull(_discordTokenField.Value);
        _config.Accounts.DiscordUserId = ConfigValidator.TrimToNull(_discordUserIdField.Value);
        SyncOneTimeGlobalsFromFields();

        if (_selectedStreamer is not null)
        {
            _selectedStreamer.CustomHeader = ConfigValidator.NormalizeHeaders(_headerEditor.GetHeaders());
        }

        ConfigValidator.Normalize(_config);
        var errors = ConfigValidator.Validate(_config);
        if (errors.Count > 0)
        {
            ShowModernError("无法保存", "以下配置需要修正：\n\n" + string.Join("\n", errors));
            return false;
        }

        ConfigValidator.CleanForSerialization(_config);
        return true;
    }

    private bool SaveConfig()
    {
        if (!_dirty)
        {
            return true;
        }

        if (!PrepareForSave())
        {
            return false;
        }

        var hadExistingFile = File.Exists(_configPath);
        try
        {
            var json = AppSettingsFile.Serialize(_config);
            WriteConfigFile(json);
            _dirty = false;
            BindGlobals();
            var selected = _selectedStreamer;
            var selectedOneTime = _selectedOneTimeTask;
            RefreshStreamerCards(selected, preservePage: true);
            RefreshOneTimeCards(selectedOneTime, preservePage: true);
            UpdateDirtyState("已保存", StatusTone.Success);
            return true;
        }
        catch (Exception ex)
        {
            ShowModernError("保存失败", $"无法写入配置文件：\n{ex.Message}");
            return false;
        }
    }

    private void WriteConfigFile(string json)
    {
        Directory.CreateDirectory(_configDirectory);
        if (File.Exists(_configPath))
        {
            File.Copy(_configPath, _configPath + ".bak", overwrite: true);
        }

        var tempPath = _configPath + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, _configPath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
            catch
            {
                // 忽略清理临时文件时的异常。
            }

            throw;
        }
    }

    private void ReloadConfig()
    {
        if (_dirty &&
            MessageBox.Show(
                this,
                "重新加载会丢弃未保存的修改。继续吗？",
                "重新加载",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        LoadConfig();
    }

    private void OpenConfigFile()
    {
        if (_dirty)
        {
            var result = MessageBox.Show(
                this,
                "有尚未保存的修改。\n\n是：先保存再打开配置文件\n否：直接打开磁盘上的旧文件\n取消：不打开",
                "打开配置文件",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);
            if (result == DialogResult.Cancel)
            {
                return;
            }

            if (result == DialogResult.Yes && !SaveConfig())
            {
                return;
            }
        }

        if (!File.Exists(_configPath))
        {
            if (MessageBox.Show(
                    this,
                    "配置文件还没有创建，是否先保存？",
                    "打开配置文件",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            _dirty = true;
            if (!SaveConfig())
            {
                return;
            }
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _configPath,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowModernError("打开失败", ex.Message);
        }
    }

    private void OpenConfigFolder()
    {
        try
        {
            Directory.CreateDirectory(_configDirectory);
            Process.Start(new ProcessStartInfo
            {
                FileName = _configDirectory,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowModernError("打开失败", ex.Message);
        }
    }

    private void MarkDirty()
    {
        if (_dirty)
        {
            return;
        }

        _dirty = true;
        UpdateDirtyState("未保存", StatusTone.Warning);
    }

    private void UpdateDirtyState(string statusText, StatusTone tone)
    {
        _saveButton.Enabled = _dirty;
        _statusPill.SetState(statusText, tone);
        Text = $"LiveRecorder 配置中心 - {Path.GetFileName(_configPath)}{(_dirty ? " *" : string.Empty)}";
    }

    private void UpdateDirtyState()
    {
        UpdateDirtyState(_dirty ? "未保存" : "已保存", _dirty ? StatusTone.Warning : StatusTone.Success);
    }

    private void FitToWorkingArea()
    {
        var area = Screen.FromControl(this).WorkingArea;
        var maxWidth = Math.Max(900, area.Width - 40);
        var maxHeight = Math.Max(640, area.Height - 40);
        var minWidth = Math.Min(MinimumSize.Width, maxWidth);
        var minHeight = Math.Min(MinimumSize.Height, maxHeight);
        MinimumSize = new Size(minWidth, minHeight);

        var width = Math.Min(Width, maxWidth);
        var height = Math.Min(Height, maxHeight);
        if (width == Width && height == Height)
        {
            return;
        }

        Size = new Size(width, height);
        Location = new Point(
            area.Left + Math.Max(0, (area.Width - width) / 2),
            area.Top + Math.Max(0, (area.Height - height) / 2));
    }

    private void MainForm_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Control && e.KeyCode == Keys.S)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            SaveConfig();
        }
        else if (e.KeyCode == Keys.F5)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            ReloadConfig();
        }
    }

    private void MainForm_FormClosing(object? sender, FormClosingEventArgs e)
    {
        if (!_dirty)
        {
            return;
        }

        var result = MessageBox.Show(
            this,
            "配置有未保存的修改，是否保存？",
            "退出",
            MessageBoxButtons.YesNoCancel,
            MessageBoxIcon.Question);
        if (result == DialogResult.Cancel)
        {
            e.Cancel = true;
        }
        else if (result == DialogResult.Yes && !SaveConfig())
        {
            e.Cancel = true;
        }
    }

    private static string PlatformValue(string? display)
    {
        if (string.IsNullOrWhiteSpace(display))
        {
            return string.Empty;
        }

        foreach (var (itemDisplay, value) in PlatformChoices)
        {
            if (string.Equals(itemDisplay, display, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return display.Trim();
    }

    private static string NormalizeQuality(string? quality)
    {
        return ConfigValidator.NormalizeQuality(quality);
    }

    private static string QualityFromIndex(int index)
    {
        return index switch
        {
            1 => "medium",
            2 => "low",
            _ => "high",
        };
    }

    private static bool HeadersEqual(Dictionary<string, string>? left, Dictionary<string, string>? right)
    {
        if (left is null || left.Count == 0)
        {
            return right is null || right.Count == 0;
        }

        if (right is null || left.Count != right.Count)
        {
            return false;
        }

        foreach (var (key, value) in right)
        {
            if (!left.TryGetValue(key, out var existing) ||
                !string.Equals(existing, value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static string DefaultConfigJson()
    {
        return """
            {
              "interval": 10000,
              "accounts": {},
              "streamers": [],
              "proxy": ""
            }
            """;
    }
}

