using System.Diagnostics;

namespace LiveRecorder.Config;

internal sealed partial class MainForm
{
    private static readonly (string Display, string Value)[] OneTimePlatformChoices =
    {
        ("Zaiko", "zaiko"),
        ("TwitCasting Premier", "twitcasting_premier"),
    };

    private bool _isOneTimeMode;
    private OneTimeTaskOptions? _selectedOneTimeTask;
    private OneTimeStatusReader _statusReader = null!;
    private Dictionary<string, OneTimeRuntimeStatus> _oneTimeStatuses = new(StringComparer.OrdinalIgnoreCase);

    // 侧边栏双模块切换 & 一次性任务列表
    private readonly SegmentedControl _moduleSwitch = new();
    private readonly FlowLayoutPanel _oneTimeFlow = new();

    // 一次性录制详情页
    private readonly FlowLayoutPanel _oneTimeDetailFlow = new();
    private readonly Panel _oneTimeEmptyPage = new();
    private RoundedPanel _oneTimeEmptyCard = null!;
    private ModernButton _oneTimeEmptyAddButton = null!;

    private RoundedPanel _otBannerCard = null!;
    private readonly Label _otBannerTitle = new();
    private readonly Label _otBannerSub = new();
    private readonly StatusPill _otStatusPill = new();
    private readonly Label _otDiagnosticLabel = new();
    private readonly ModernButton _otRefreshStatusBtn = new();
    private readonly ModernButton _otOpenOutputBtn = new();
    private readonly ModernButton _otResetStatusBtn = new();
    private readonly ModernButton _otDeleteBtn = new();

    private readonly TableLayoutPanel _otToggleRow = new();
    private readonly ToggleCard _otEnabledToggle = new();
    private readonly ToggleCard _otAllowVodToggle = new();
    private readonly ToggleCard _otNotifyToggle = new();

    private RoundedPanel _otBasicCard = null!;
    private readonly ModernSelect _otPlatformSelect = new();
    private readonly ModernTextField _otNameField = new();
    private readonly ModernTextField _otUrlField = new();
    private readonly TableLayoutPanel _otQualityHost = new();
    private readonly SegmentedControl _otQualitySegment = new();

    private RoundedPanel _otScheduleCard = null!;
    private readonly ModernTextField _otScheduledStartField = new();
    private readonly ModernTextField _otEarlyCheckField = new();
    private readonly ModernTextField _otGracePeriodField = new();
    private readonly ToggleSwitch _otKeepRawSwitch = new();
    private readonly TableLayoutPanel _otKeepRawHost = new();

    // TwitCasting Premier 专属鉴权卡片
    private RoundedPanel _otTcAuthCard = null!;
    private readonly ModernTextField _otTcIdField = new();
    private readonly ModernTextField _otTcSsField = new();
    private readonly ModernTextField _otTcLivePasswordField = new();
    private readonly ModernTextField _otTcExtraCookieField = new();

    // Zaiko 专属鉴权卡片
    private RoundedPanel _otZaikoAuthCard = null!;
    private readonly Label _otZaikoSessionStatus = new();
    private readonly ModernButton _otZaikoLoginBtn = new();
    private readonly ModernButton _otZaikoClearSessionBtn = new();
    private readonly ModernTextField _otZaikoRefreshSecField = new();
    private readonly ModernTextField _otZaikoCookieField = new();
    private readonly ModernTextField _otZaikoCookieFileField = new();
    private readonly ModernButton _otZaikoBrowseCookieBtn = new();

    // 全局设置页新增：Zaiko 全局登录卡片
    private RoundedPanel _globalZaikoCard = null!;
    private readonly Label _globalZaikoStatusLabel = new();
    private readonly ModernButton _globalZaikoLoginBtn = new();
    private readonly ModernButton _globalZaikoClearBtn = new();
    private readonly ModernTextField _globalZaikoCookieField = new();
    private readonly ModernTextField _globalZaikoCookieFileField = new();
    private readonly ModernButton _globalZaikoBrowseCookieBtn = new();

    private void InitializeOneTimeModule()
    {
        _statusReader = new OneTimeStatusReader(_configDirectory);

        _moduleSwitch.SetItems("长期监视", "一次性录制");
        _moduleSwitch.SelectedIndex = 0;
        _moduleSwitch.TrackColor = Theme.SidebarSurface;
        _moduleSwitch.SelectedColor = Theme.Accent;
        _moduleSwitch.BackColor = Theme.Sidebar;
        _moduleSwitch.Dock = DockStyle.Fill;
        _moduleSwitch.Margin = new Padding(0, 0, 0, 14);
        _moduleSwitch.SelectedIndexChanged += (_, _) => OnModuleSwitched();

        _oneTimeFlow.Dock = DockStyle.Fill;
        _oneTimeFlow.AutoScroll = true;
        _oneTimeFlow.FlowDirection = FlowDirection.TopDown;
        _oneTimeFlow.WrapContents = false;
        _oneTimeFlow.BackColor = Theme.Sidebar;
        _oneTimeFlow.Padding = new Padding(0, 2, 4, 2);
        _oneTimeFlow.Margin = Padding.Empty;
        _oneTimeFlow.Visible = false;
        _oneTimeFlow.Resize += (_, _) => ResizeOneTimeCards();
        _oneTimeFlow.HandleCreated += (_, _) => SetWindowTheme(_oneTimeFlow.Handle, "DarkMode_Explorer", null);

        BuildOneTimeDetailPage();
        BuildOneTimeEmptyPage();
        _globalZaikoCard = BuildGlobalZaikoCard();
    }

    private void BuildOneTimeDetailPage()
    {
        _oneTimeDetailFlow.Dock = DockStyle.Fill;
        _oneTimeDetailFlow.AutoScroll = true;
        _oneTimeDetailFlow.FlowDirection = FlowDirection.TopDown;
        _oneTimeDetailFlow.WrapContents = false;
        _oneTimeDetailFlow.BackColor = Theme.Background;
        _oneTimeDetailFlow.Margin = Padding.Empty;
        _oneTimeDetailFlow.Padding = Padding.Empty;
        _oneTimeDetailFlow.Visible = false;
        _oneTimeDetailFlow.Resize += (_, _) => ResizeOneTimeDetailLayout();

        // 1. 顶部状态与快捷操作横幅
        _otBannerCard = new RoundedPanel
        {
            FillColor = Theme.Surface,
            BorderColor = Theme.Border,
            CornerRadius = 20,
            BackColor = Theme.Background,
            Padding = new Padding(22, 18, 22, 18),
            Margin = new Padding(0, 0, 0, 16),
        };

        var bannerLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        bannerLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bannerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        bannerLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        bannerLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var topRow = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var titleCol = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            AutoSize = true,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        _otBannerTitle.Font = Theme.HeroTitle;
        _otBannerTitle.ForeColor = Theme.TextPrimary;
        _otBannerTitle.BackColor = Theme.Surface;
        _otBannerTitle.AutoSize = true;

        _otBannerSub.Font = Theme.Small;
        _otBannerSub.ForeColor = Theme.TextSecondary;
        _otBannerSub.BackColor = Theme.Surface;
        _otBannerSub.AutoSize = true;
        _otBannerSub.Margin = new Padding(0, 3, 0, 0);

        titleCol.Controls.Add(_otBannerTitle, 0, 0);
        titleCol.Controls.Add(_otBannerSub, 0, 1);

        _otStatusPill.BackColor = Theme.Surface;
        _otStatusPill.Anchor = AnchorStyles.Right | AnchorStyles.Top;
        _otStatusPill.Margin = new Padding(10, 4, 0, 0);

        topRow.Controls.Add(titleCol, 0, 0);
        topRow.Controls.Add(_otStatusPill, 1, 0);

        _otDiagnosticLabel.Font = Theme.Small;
        _otDiagnosticLabel.ForeColor = Theme.TextSecondary;
        _otDiagnosticLabel.BackColor = Theme.Surface;
        _otDiagnosticLabel.Dock = DockStyle.Fill;
        _otDiagnosticLabel.Height = 28;
        _otDiagnosticLabel.TextAlign = ContentAlignment.MiddleLeft;
        _otDiagnosticLabel.AutoEllipsis = true;
        _otDiagnosticLabel.Margin = new Padding(0, 8, 0, 10);

        var actionFlow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };

        _otRefreshStatusBtn.Text = "刷新状态";
        _otRefreshStatusBtn.IconGlyph = Glyphs.Refresh;
        _otRefreshStatusBtn.Variant = ButtonVariant.Secondary;
        _otRefreshStatusBtn.BackColor = Theme.Surface;
        _otRefreshStatusBtn.AutoSize = false;
        _otRefreshStatusBtn.Margin = new Padding(0, 0, 8, 0);
        _otRefreshStatusBtn.Click += (_, _) => RefreshOneTimeStatuses();

        _otOpenOutputBtn.Text = "打开成品目录";
        _otOpenOutputBtn.IconGlyph = Glyphs.Folder;
        _otOpenOutputBtn.Variant = ButtonVariant.Secondary;
        _otOpenOutputBtn.BackColor = Theme.Surface;
        _otOpenOutputBtn.AutoSize = false;
        _otOpenOutputBtn.Margin = new Padding(0, 0, 8, 0);
        _otOpenOutputBtn.Click += (_, _) => OpenOneTimeOutputFolder();

        _otResetStatusBtn.Text = "重置状态";
        _otResetStatusBtn.Variant = ButtonVariant.Ghost;
        _otResetStatusBtn.BackColor = Theme.Surface;
        _otResetStatusBtn.AutoSize = false;
        _otResetStatusBtn.Margin = new Padding(0, 0, 8, 0);
        _otResetStatusBtn.Click += (_, _) => ResetSelectedOneTimeTaskStatus();

        _otDeleteBtn.Text = "删除任务";
        _otDeleteBtn.IconGlyph = Glyphs.Delete;
        _otDeleteBtn.Variant = ButtonVariant.Danger;
        _otDeleteBtn.BackColor = Theme.Surface;
        _otDeleteBtn.AutoSize = false;
        _otDeleteBtn.Margin = Padding.Empty;
        _otDeleteBtn.Click += (_, _) => DeleteOneTimeTask();

        actionFlow.Controls.Add(_otRefreshStatusBtn);
        actionFlow.Controls.Add(_otOpenOutputBtn);
        actionFlow.Controls.Add(_otResetStatusBtn);
        actionFlow.Controls.Add(_otDeleteBtn);

        bannerLayout.Controls.Add(topRow, 0, 0);
        bannerLayout.Controls.Add(_otDiagnosticLabel, 0, 1);
        bannerLayout.Controls.Add(actionFlow, 0, 2);
        _otBannerCard.Controls.Add(bannerLayout);

        // 2. 三开关卡片行
        _otEnabledToggle.Title = "启用任务";
        _otEnabledToggle.Description = "开启后主程序自动守候并单次录制";
        _otEnabledToggle.IconGlyph = Glyphs.Play;
        _otEnabledToggle.AccentColor = Theme.Success;
        _otEnabledToggle.BackColor = Theme.Background;
        _otEnabledToggle.Dock = DockStyle.Fill;
        _otEnabledToggle.Margin = new Padding(0, 0, 8, 0);
        _otEnabledToggle.CheckedChanged += (_, _) => OneTimeFieldChanged(null, EventArgs.Empty);

        _otAllowVodToggle.Title = "允许回放补录";
        _otAllowVodToggle.Description = "回放期自动下载（单场仅录一次）";
        _otAllowVodToggle.IconGlyph = Glyphs.Document;
        _otAllowVodToggle.AccentColor = Theme.Accent;
        _otAllowVodToggle.BackColor = Theme.Background;
        _otAllowVodToggle.Dock = DockStyle.Fill;
        _otAllowVodToggle.Margin = new Padding(4, 0, 4, 0);
        _otAllowVodToggle.CheckedChanged += (_, _) => OneTimeFieldChanged(null, EventArgs.Empty);

        _otNotifyToggle.Title = "Discord 通知";
        _otNotifyToggle.Description = "鉴权告警、开播及完成私信提醒";
        _otNotifyToggle.IconGlyph = Glyphs.Bell;
        _otNotifyToggle.AccentColor = Theme.Info;
        _otNotifyToggle.BackColor = Theme.Background;
        _otNotifyToggle.Dock = DockStyle.Fill;
        _otNotifyToggle.Margin = new Padding(8, 0, 0, 0);
        _otNotifyToggle.CheckedChanged += (_, _) => OneTimeFieldChanged(null, EventArgs.Empty);

        _otToggleRow.Dock = DockStyle.Top;
        _otToggleRow.ColumnCount = 3;
        _otToggleRow.RowCount = 1;
        _otToggleRow.BackColor = Theme.Background;
        _otToggleRow.Margin = new Padding(0, 0, 0, 16);
        _otToggleRow.Padding = Padding.Empty;
        _otToggleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
        _otToggleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.34F));
        _otToggleRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33F));
        _otToggleRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _otToggleRow.Controls.Add(_otEnabledToggle, 0, 0);
        _otToggleRow.Controls.Add(_otAllowVodToggle, 1, 0);
        _otToggleRow.Controls.Add(_otNotifyToggle, 2, 0);

        // 3. 基本信息卡片
        _otBasicCard = BuildOneTimeBasicCard();
        _otBasicCard.Margin = new Padding(0, 0, 0, 16);

        // 4. 预约与容错策略卡片
        _otScheduleCard = BuildOneTimeScheduleCard();
        _otScheduleCard.Margin = new Padding(0, 0, 0, 16);

        // 5. 平台专属鉴权卡片（二选一显示）
        _otTcAuthCard = BuildOneTimeTcAuthCard();
        _otTcAuthCard.Margin = new Padding(0, 0, 0, 16);

        _otZaikoAuthCard = BuildOneTimeZaikoAuthCard();
        _otZaikoAuthCard.Margin = new Padding(0, 0, 0, 16);

        _oneTimeDetailFlow.Controls.Add(_otBannerCard);
        _oneTimeDetailFlow.Controls.Add(_otToggleRow);
        _oneTimeDetailFlow.Controls.Add(_otBasicCard);
        _oneTimeDetailFlow.Controls.Add(_otScheduleCard);
        _oneTimeDetailFlow.Controls.Add(_otTcAuthCard);
        _oneTimeDetailFlow.Controls.Add(_otZaikoAuthCard);
    }

    private RoundedPanel BuildOneTimeBasicCard()
    {
        var content = CreateFieldGrid(2, 3);
        content.RowStyles[0] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[1] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[2] = new RowStyle(SizeType.Percent, 100);

        _otPlatformSelect.Caption = "平台类型";
        _otPlatformSelect.ShowCaption = true;
        _otPlatformSelect.BackColor = Theme.Surface;
        _otPlatformSelect.Dock = DockStyle.Top;
        _otPlatformSelect.Margin = new Padding(0, 0, 12, 14);
        _otPlatformSelect.SetItems(OneTimePlatformChoices.Select(c => c.Display).ToArray());
        _otPlatformSelect.SelectedIndexChanged += (_, _) =>
        {
            OneTimeFieldChanged(null, EventArgs.Empty);
            UpdateOneTimeAuthCardVisibility();
        };

        _otQualitySegment.SetItems("高", "中", "低");
        _otQualitySegment.BackColor = Theme.Surface;
        _otQualitySegment.Dock = DockStyle.Top;
        _otQualitySegment.SelectedIndexChanged += OneTimeFieldChanged;

        _otQualityHost.ColumnCount = 1;
        _otQualityHost.RowCount = 2;
        _otQualityHost.Dock = DockStyle.Top;
        _otQualityHost.BackColor = Theme.Surface;
        _otQualityHost.Margin = new Padding(0, 0, 0, 14);
        _otQualityHost.Padding = Padding.Empty;
        _otQualityHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _otQualityHost.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _otQualityHost.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _otQualityHost.Controls.Add(new Label
        {
            Text = "优先画质",
            AutoSize = true,
            Font = Theme.Small,
            ForeColor = Theme.TextSecondary,
            BackColor = Theme.Surface,
            Margin = new Padding(2, 0, 0, 4),
        }, 0, 0);
        _otQualityHost.Controls.Add(_otQualitySegment, 0, 1);

        _otUrlField.Caption = "演出链接 URL（粘贴后自动识别平台）";
        _otUrlField.PlaceholderText = "https://zaiko.io/event/.../stream/... 或 https://twitcasting.tv/.../movie/...";
        _otUrlField.BackColor = Theme.Surface;
        _otUrlField.Dock = DockStyle.Top;
        _otUrlField.Margin = new Padding(0, 0, 0, 14);
        _otUrlField.ValueChanged += OnOneTimeUrlChanged;

        _otNameField.Caption = "演出名称（用于输出目录与 MP4 文件名）";
        _otNameField.PlaceholderText = "例如：2026跨年演唱会_Day1（留空自动生成）";
        _otNameField.BackColor = Theme.Surface;
        _otNameField.Dock = DockStyle.Top;
        _otNameField.Margin = new Padding(0, 0, 0, 0);
        _otNameField.ValueChanged += OneTimeFieldChanged;

        content.Controls.Add(_otPlatformSelect, 0, 0);
        content.Controls.Add(_otQualityHost, 1, 0);
        content.Controls.Add(_otUrlField, 0, 1);
        content.SetColumnSpan(_otUrlField, 2);
        content.Controls.Add(_otNameField, 0, 2);
        content.SetColumnSpan(_otNameField, 2);

        return BuildSectionCard("演出信息", "支持开演前提前配置；同一场无论实时或回放仅产出一个最终 MP4。", content);
    }

    private RoundedPanel BuildOneTimeScheduleCard()
    {
        var content = CreateFieldGrid(2, 3);
        content.RowStyles[0] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[1] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[2] = new RowStyle(SizeType.Percent, 100);

        _otScheduledStartField.Caption = "预约开演时间（可选，ISO-8601 带时区）";
        _otScheduledStartField.PlaceholderText = "例：2026-12-30T18:00:00+09:00（留空则立即开始探测）";
        _otScheduledStartField.BackColor = Theme.Surface;
        _otScheduledStartField.Dock = DockStyle.Top;
        _otScheduledStartField.Margin = new Padding(0, 0, 12, 14);
        _otScheduledStartField.ValueChanged += OneTimeFieldChanged;

        _otEarlyCheckField.Caption = "提前监测窗口（分钟）";
        _otEarlyCheckField.PlaceholderText = "30";
        _otEarlyCheckField.NumericOnly = true;
        _otEarlyCheckField.BackColor = Theme.Surface;
        _otEarlyCheckField.Dock = DockStyle.Top;
        _otEarlyCheckField.Margin = new Padding(0, 0, 0, 14);
        _otEarlyCheckField.ValueChanged += OneTimeFieldChanged;

        _otGracePeriodField.Caption = "断流宽限观察期（秒）";
        _otGracePeriodField.PlaceholderText = "180";
        _otGracePeriodField.NumericOnly = true;
        _otGracePeriodField.BackColor = Theme.Surface;
        _otGracePeriodField.Dock = DockStyle.Top;
        _otGracePeriodField.Margin = new Padding(0, 0, 12, 10);
        _otGracePeriodField.ValueChanged += OneTimeFieldChanged;

        _otKeepRawHost.ColumnCount = 2;
        _otKeepRawHost.RowCount = 1;
        _otKeepRawHost.Dock = DockStyle.Fill;
        _otKeepRawHost.BackColor = Theme.Surface;
        _otKeepRawHost.Margin = new Padding(0, 14, 0, 10);
        _otKeepRawHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _otKeepRawHost.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var keepRawLabel = new Label
        {
            Text = "合并后保留原始分段文件",
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Font = Theme.BodyBold,
            ForeColor = Theme.TextPrimary,
            BackColor = Theme.Surface,
        };
        _otKeepRawSwitch.BackColor = Theme.Surface;
        _otKeepRawSwitch.Anchor = AnchorStyles.Right;
        _otKeepRawSwitch.CheckedChanged += OneTimeFieldChanged;
        _otKeepRawHost.Controls.Add(keepRawLabel, 0, 0);
        _otKeepRawHost.Controls.Add(_otKeepRawSwitch, 1, 0);

        var note = new Label
        {
            Text = "断流宽限期用于防止演出中场休息、网络瞬断或安可返场被误判为结束；确认无新流后自动无损合并并锁定完成态。",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = Theme.Small,
            ForeColor = Theme.TextMuted,
            BackColor = Theme.Surface,
            Margin = new Padding(2, 0, 0, 0),
        };

        content.Controls.Add(_otScheduledStartField, 0, 0);
        content.Controls.Add(_otEarlyCheckField, 1, 0);
        content.Controls.Add(_otGracePeriodField, 0, 1);
        content.Controls.Add(_otKeepRawHost, 1, 1);
        content.Controls.Add(note, 0, 2);
        content.SetColumnSpan(note, 2);

        return BuildSectionCard("预约与录制策略", "控制开演前唤醒窗口与断流容错参数", content);
    }

    private RoundedPanel BuildOneTimeTcAuthCard()
    {
        var content = CreateFieldGrid(2, 3);
        content.RowStyles[0] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[1] = new RowStyle(SizeType.AutoSize);
        content.RowStyles[2] = new RowStyle(SizeType.Percent, 100);

        _otTcIdField.Caption = "单次覆盖 tc_id（留空复用全局）";
        _otTcIdField.PlaceholderText = "可选，换号购票时填写";
        _otTcIdField.BackColor = Theme.Surface;
        _otTcIdField.Dock = DockStyle.Top;
        _otTcIdField.Margin = new Padding(0, 0, 12, 14);
        _otTcIdField.ValueChanged += OneTimeFieldChanged;

        _otTcSsField.Caption = "单次覆盖 tc_ss（留空复用全局）";
        _otTcSsField.PlaceholderText = "可选，换号购票时填写";
        _otTcSsField.BackColor = Theme.Surface;
        _otTcSsField.Dock = DockStyle.Top;
        _otTcSsField.Margin = new Padding(0, 0, 0, 14);
        _otTcSsField.ValueChanged += OneTimeFieldChanged;

        _otTcLivePasswordField.Caption = "直播密码 / 合言葉（可选）";
        _otTcLivePasswordField.PlaceholderText = "无密码场次留空";
        _otTcLivePasswordField.BackColor = Theme.Surface;
        _otTcLivePasswordField.Dock = DockStyle.Top;
        _otTcLivePasswordField.Margin = new Padding(0, 0, 12, 14);
        _otTcLivePasswordField.ValueChanged += OneTimeFieldChanged;

        _otTcExtraCookieField.Caption = "附加 Cookie（一般留空）";
        _otTcExtraCookieField.PlaceholderText = "可选兜底字段";
        _otTcExtraCookieField.BackColor = Theme.Surface;
        _otTcExtraCookieField.Dock = DockStyle.Top;
        _otTcExtraCookieField.Margin = new Padding(0, 0, 0, 14);
        _otTcExtraCookieField.ValueChanged += OneTimeFieldChanged;

        var note = new Label
        {
            Text = "TwitCasting Premier 默认直接复用「全局设置」中的 tc_id 与 tc_ss；仅在使用其他购票账号时填写此处覆盖。",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = Theme.Small,
            ForeColor = Theme.TextMuted,
            BackColor = Theme.Surface,
        };

        content.Controls.Add(_otTcIdField, 0, 0);
        content.Controls.Add(_otTcSsField, 1, 0);
        content.Controls.Add(_otTcLivePasswordField, 0, 1);
        content.Controls.Add(_otTcExtraCookieField, 1, 1);
        content.Controls.Add(note, 0, 2);
        content.SetColumnSpan(note, 2);

        return BuildSectionCard("TwitCasting Premier 鉴权", "复用全局 tc_id / tc_ss 或为本场单独覆盖", content);
    }

    private RoundedPanel BuildOneTimeZaikoAuthCard()
    {
        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 4,
            BackColor = Theme.Surface,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        // 独立登录行
        var sessionRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 46,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Theme.SurfaceAlt,
            Padding = new Padding(12, 4, 10, 4),
            Margin = new Padding(0, 0, 0, 14),
        };
        sessionRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        sessionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        sessionRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _otZaikoSessionStatus.Dock = DockStyle.Fill;
        _otZaikoSessionStatus.TextAlign = ContentAlignment.MiddleLeft;
        _otZaikoSessionStatus.Font = Theme.Body;
        _otZaikoSessionStatus.ForeColor = Theme.TextSecondary;
        _otZaikoSessionStatus.BackColor = Theme.SurfaceAlt;

        _otZaikoLoginBtn.Text = "登录独立 Zaiko 账号";
        _otZaikoLoginBtn.Variant = ButtonVariant.Primary;
        _otZaikoLoginBtn.AutoSize = false;
        _otZaikoLoginBtn.Size = new Size(160, 36);
        _otZaikoLoginBtn.Margin = new Padding(8, 0, 6, 0);
        _otZaikoLoginBtn.Click += (_, _) => LoginTaskZaikoAccount();

        _otZaikoClearSessionBtn.Text = "恢复用全局";
        _otZaikoClearSessionBtn.Variant = ButtonVariant.Secondary;
        _otZaikoClearSessionBtn.AutoSize = false;
        _otZaikoClearSessionBtn.Size = new Size(96, 36);
        _otZaikoClearSessionBtn.Margin = Padding.Empty;
        _otZaikoClearSessionBtn.Click += (_, _) => ClearTaskZaikoSession();

        sessionRow.Controls.Add(_otZaikoSessionStatus, 0, 0);
        sessionRow.Controls.Add(_otZaikoLoginBtn, 1, 0);
        sessionRow.Controls.Add(_otZaikoClearSessionBtn, 2, 0);

        // 刷新周期 + 手动 Cookie 文件
        var row2 = CreateFieldGrid(2, 1);
        _otZaikoRefreshSecField.Caption = "Token 主动刷新周期（秒）";
        _otZaikoRefreshSecField.PlaceholderText = "240";
        _otZaikoRefreshSecField.NumericOnly = true;
        _otZaikoRefreshSecField.BackColor = Theme.Surface;
        _otZaikoRefreshSecField.Dock = DockStyle.Top;
        _otZaikoRefreshSecField.Margin = new Padding(0, 0, 12, 12);
        _otZaikoRefreshSecField.ValueChanged += OneTimeFieldChanged;

        var fileHost = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 68,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Surface,
            Margin = new Padding(0, 0, 0, 12),
            Padding = Padding.Empty,
        };
        fileHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fileHost.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _otZaikoCookieFileField.Caption = "手动 cookies.txt 路径（可选覆盖）";
        _otZaikoCookieFileField.PlaceholderText = "留空则使用登录会话";
        _otZaikoCookieFileField.BackColor = Theme.Surface;
        _otZaikoCookieFileField.Dock = DockStyle.Fill;
        _otZaikoCookieFileField.Margin = new Padding(0, 0, 8, 0);
        _otZaikoCookieFileField.ValueChanged += OneTimeFieldChanged;

        _otZaikoBrowseCookieBtn.Text = "浏览";
        _otZaikoBrowseCookieBtn.Variant = ButtonVariant.Secondary;
        _otZaikoBrowseCookieBtn.AutoSize = false;
        _otZaikoBrowseCookieBtn.Size = new Size(68, 42);
        _otZaikoBrowseCookieBtn.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        _otZaikoBrowseCookieBtn.Margin = new Padding(0, 22, 0, 0);
        _otZaikoBrowseCookieBtn.Click += (_, _) => BrowseCookieFile(_otZaikoCookieFileField);

        fileHost.Controls.Add(_otZaikoCookieFileField, 0, 0);
        fileHost.Controls.Add(_otZaikoBrowseCookieBtn, 1, 0);

        row2.Controls.Add(_otZaikoRefreshSecField, 0, 0);
        row2.Controls.Add(fileHost, 1, 0);

        _otZaikoCookieField.Caption = "手动粘贴 Cookie 字符串（可选覆盖，优先级最高）";
        _otZaikoCookieField.PlaceholderText = "一般无需填写；推荐在全局设置中一键登录 Zaiko";
        _otZaikoCookieField.BackColor = Theme.Surface;
        _otZaikoCookieField.Dock = DockStyle.Top;
        _otZaikoCookieField.Margin = new Padding(0, 0, 0, 8);
        _otZaikoCookieField.ValueChanged += OneTimeFieldChanged;

        var note = new Label
        {
            Text = "主程序运行时会自动解析 Zaiko 签名过期时间并定时热刷新，确保数小时付费演出不断录。",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = Theme.Small,
            ForeColor = Theme.TextMuted,
            BackColor = Theme.Surface,
        };

        content.Controls.Add(sessionRow, 0, 0);
        content.Controls.Add(row2, 0, 1);
        content.Controls.Add(_otZaikoCookieField, 0, 2);
        content.Controls.Add(note, 0, 3);

        return BuildSectionCard("Zaiko 鉴权与 Token 刷新", "默认使用全局 Zaiko 登录态，也可为本场独立登录或手配 Cookie", content);
    }

    private RoundedPanel BuildGlobalZaikoCard()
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

        var loginRow = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 48,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Theme.SurfaceAlt,
            Padding = new Padding(14, 5, 10, 5),
            Margin = new Padding(0, 0, 0, 14),
        };
        loginRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        loginRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        loginRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _globalZaikoStatusLabel.Dock = DockStyle.Fill;
        _globalZaikoStatusLabel.TextAlign = ContentAlignment.MiddleLeft;
        _globalZaikoStatusLabel.Font = Theme.BodyBold;
        _globalZaikoStatusLabel.ForeColor = Theme.TextSecondary;
        _globalZaikoStatusLabel.BackColor = Theme.SurfaceAlt;

        _globalZaikoLoginBtn.Text = "登录 Zaiko";
        _globalZaikoLoginBtn.Variant = ButtonVariant.Primary;
        _globalZaikoLoginBtn.AutoSize = false;
        _globalZaikoLoginBtn.Size = new Size(126, 36);
        _globalZaikoLoginBtn.Margin = new Padding(8, 0, 6, 0);
        _globalZaikoLoginBtn.Click += (_, _) => LoginGlobalZaikoAccount();

        _globalZaikoClearBtn.Text = "清除登录";
        _globalZaikoClearBtn.Variant = ButtonVariant.Secondary;
        _globalZaikoClearBtn.AutoSize = false;
        _globalZaikoClearBtn.Size = new Size(92, 36);
        _globalZaikoClearBtn.Margin = Padding.Empty;
        _globalZaikoClearBtn.Click += (_, _) => ClearGlobalZaikoSession();

        loginRow.Controls.Add(_globalZaikoStatusLabel, 0, 0);
        loginRow.Controls.Add(_globalZaikoLoginBtn, 1, 0);
        loginRow.Controls.Add(_globalZaikoClearBtn, 2, 0);

        var manualGrid = CreateFieldGrid(2, 1);
        _globalZaikoCookieField.Caption = "备选：手动粘贴 Zaiko Cookie（可选）";
        _globalZaikoCookieField.PlaceholderText = "已通过上方按钮登录时请留空";
        _globalZaikoCookieField.BackColor = Theme.Surface;
        _globalZaikoCookieField.Dock = DockStyle.Top;
        _globalZaikoCookieField.Margin = new Padding(0, 0, 12, 10);
        _globalZaikoCookieField.ValueChanged += GlobalFieldChanged;

        var fileHost = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            Height = 68,
            ColumnCount = 2,
            RowCount = 1,
            BackColor = Theme.Surface,
            Margin = new Padding(0, 0, 0, 10),
            Padding = Padding.Empty,
        };
        fileHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        fileHost.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _globalZaikoCookieFileField.Caption = "备选：Netscape cookies.txt 路径（可选）";
        _globalZaikoCookieFileField.PlaceholderText = "已通过上方按钮登录时请留空";
        _globalZaikoCookieFileField.BackColor = Theme.Surface;
        _globalZaikoCookieFileField.Dock = DockStyle.Fill;
        _globalZaikoCookieFileField.Margin = new Padding(0, 0, 8, 0);
        _globalZaikoCookieFileField.ValueChanged += GlobalFieldChanged;

        _globalZaikoBrowseCookieBtn.Text = "浏览";
        _globalZaikoBrowseCookieBtn.Variant = ButtonVariant.Secondary;
        _globalZaikoBrowseCookieBtn.AutoSize = false;
        _globalZaikoBrowseCookieBtn.Size = new Size(68, 42);
        _globalZaikoBrowseCookieBtn.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
        _globalZaikoBrowseCookieBtn.Margin = new Padding(0, 22, 0, 0);
        _globalZaikoBrowseCookieBtn.Click += (_, _) => BrowseCookieFile(_globalZaikoCookieFileField);

        fileHost.Controls.Add(_globalZaikoCookieFileField, 0, 0);
        fileHost.Controls.Add(_globalZaikoBrowseCookieBtn, 1, 0);

        manualGrid.Controls.Add(_globalZaikoCookieField, 0, 0);
        manualGrid.Controls.Add(fileHost, 1, 0);

        var note = new Label
        {
            Text = "推荐使用「登录 Zaiko」按钮通过内嵌浏览器完成登录（完整支持验证码与 Google/X/Apple 登录），凭证保存在 sessions/zaiko_default.json。",
            Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = Theme.Small,
            ForeColor = Theme.TextMuted,
            BackColor = Theme.Surface,
        };

        content.Controls.Add(loginRow, 0, 0);
        content.Controls.Add(manualGrid, 0, 1);
        content.Controls.Add(note, 0, 2);

        return BuildSectionCard("Zaiko 全局账号", "配置一次即可被所有 Zaiko 一次性录制任务自动复用", content);
    }

    private void BuildOneTimeEmptyPage()
    {
        _oneTimeEmptyPage.Dock = DockStyle.Fill;
        _oneTimeEmptyPage.BackColor = Theme.Background;
        _oneTimeEmptyPage.Visible = false;
        _oneTimeEmptyPage.Resize += (_, _) => CenterOneTimeEmptyCard();

        _oneTimeEmptyCard = new RoundedPanel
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
            RowCount = 5,
            BackColor = Theme.Surface,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 50));

        var title = new Label
        {
            Text = "还没有一次性录制任务",
            Dock = DockStyle.Fill,
            Height = 42,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.PageTitle,
            ForeColor = Theme.TextPrimary,
            BackColor = Theme.Surface,
        };
        var desc = new Label
        {
            Text = "适用于 Zaiko 与 TwitCasting Premier 付费场次：可提前配置好链接，实时与回放自动二选一录完并生成唯一 MP4。",
            Dock = DockStyle.Fill,
            Height = 48,
            TextAlign = ContentAlignment.MiddleCenter,
            Font = Theme.Body,
            ForeColor = Theme.TextSecondary,
            BackColor = Theme.Surface,
            Margin = new Padding(0, 4, 0, 14),
        };

        _oneTimeEmptyAddButton = new ModernButton
        {
            Text = "添加一次性任务",
            IconGlyph = Glyphs.Add,
            Variant = ButtonVariant.Primary,
            BackColor = Theme.Surface,
            AutoSize = false,
            Anchor = AnchorStyles.None,
        };
        _oneTimeEmptyAddButton.Click += (_, _) => AddOneTimeTask();

        layout.Controls.Add(title, 0, 1);
        layout.Controls.Add(desc, 0, 2);
        layout.Controls.Add(_oneTimeEmptyAddButton, 0, 3);
        _oneTimeEmptyCard.Controls.Add(layout);
        _oneTimeEmptyPage.Controls.Add(_oneTimeEmptyCard);
    }

    private void OnModuleSwitched()
    {
        _isOneTimeMode = _moduleSwitch.SelectedIndex == 1;
        _searchField.Value = string.Empty;
        _streamerFlow.Visible = !_isOneTimeMode;
        _oneTimeFlow.Visible = _isOneTimeMode;

        if (_isOneTimeMode)
        {
            _streamerTitle.Text = "一次性录制";
            _searchField.PlaceholderText = "搜索一次性任务";
            RefreshOneTimeStatuses();
            RefreshOneTimeCards(_selectedOneTimeTask);
        }
        else
        {
            _streamerTitle.Text = "长期监视";
            _searchField.PlaceholderText = "搜索主播";
            RefreshStreamerCards(_selectedStreamer);
        }
    }

    private void RefreshOneTimeStatuses()
    {
        _oneTimeStatuses = _statusReader.LoadAll();
        foreach (var card in _oneTimeFlow.Controls.OfType<OneTimeTaskCard>())
        {
            if (card.TaskItem?.Id is { } id && _oneTimeStatuses.TryGetValue(id, out var st))
            {
                card.RuntimeStatus = st;
            }
            else
            {
                card.RuntimeStatus = null;
            }
        }

        UpdateOneTimeBanner(_selectedOneTimeTask);
    }

    private void RefreshOneTimeCards(OneTimeTaskOptions? select = null, bool preservePage = false)
    {
        var wasGlobal = _globalFlow.Visible;
        var previous = select ?? _selectedOneTimeTask;
        _oneTimeStatuses = _statusReader.LoadAll();

        _oneTimeFlow.SuspendLayout();
        try
        {
            foreach (var child in _oneTimeFlow.Controls.Cast<Control>().ToList())
            {
                _oneTimeFlow.Controls.Remove(child);
                child.Dispose();
            }

            foreach (var task in _config.OneTimeTasks)
            {
                _oneTimeStatuses.TryGetValue(task.Id ?? string.Empty, out var rt);
                var card = new OneTimeTaskCard
                {
                    TaskItem = task,
                    RuntimeStatus = rt,
                    Width = Math.Max(180, _oneTimeFlow.ClientSize.Width - 40),
                    Height = Theme.Dpi(_oneTimeFlow, 112),
                    Margin = new Padding(0, 0, 0, Theme.Dpi(_oneTimeFlow, 10)),
                    BackColor = Theme.Sidebar,
                };
                card.Click += (_, _) => SelectOneTimeTask(card.TaskItem);
                _oneTimeFlow.Controls.Add(card);
            }
        }
        finally
        {
            _oneTimeFlow.ResumeLayout();
        }

        if (_isOneTimeMode)
        {
            _streamerCount.Text = $"{_config.OneTimeTasks.Count} 个任务";
            ApplyOneTimeSearchFilter();
        }

        ResizeOneTimeCards();

        if (_isOneTimeMode)
        {
            if (previous is not null && _config.OneTimeTasks.Contains(previous))
            {
                SelectOneTimeTask(previous);
            }
            else if (_config.OneTimeTasks.Count > 0)
            {
                SelectOneTimeTask(_config.OneTimeTasks[0]);
            }
            else
            {
                SelectOneTimeTask(null);
            }

            if (preservePage && wasGlobal)
            {
                ShowGlobalPage();
            }
        }
    }

    private void ApplyOneTimeSearchFilter()
    {
        var query = _searchField.Value.Trim();
        var anyVisible = false;
        foreach (var card in _oneTimeFlow.Controls.OfType<OneTimeTaskCard>())
        {
            var matches = query.Length == 0 ||
                (card.TaskItem?.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (card.TaskItem?.Url?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                Theme.PlatformLabel(card.TaskItem?.Type).Contains(query, StringComparison.OrdinalIgnoreCase);
            card.Visible = matches;
            anyVisible |= matches;
        }

        _sidebarEmptyLabel.Visible = !anyVisible;
        _sidebarEmptyLabel.Text = _oneTimeFlow.Controls.Count == 0
            ? "还没有一次性任务\r\n点击上方「添加」开始"
            : "没有匹配的一次性任务";
        if (!anyVisible)
        {
            _sidebarEmptyLabel.BringToFront();
        }
    }

    private void SelectOneTimeTask(OneTimeTaskOptions? task)
    {
        _selectedOneTimeTask = task;
        BindSelectedOneTimeTask(task);

        if (task is null)
        {
            ShowPage(_oneTimeEmptyPage);
            _globalNavButton.Selected = false;
            _globalNavButton.Invalidate();
            UpdateCardSelection();
            return;
        }

        ShowPage(_oneTimeDetailFlow);
        _globalNavButton.Selected = false;
        _globalNavButton.Invalidate();
        UpdateCardSelection();
        _oneTimeDetailFlow.AutoScrollPosition = Point.Empty;
    }

    private void BindSelectedOneTimeTask(OneTimeTaskOptions? task)
    {
        var prev = _loading;
        _loading = true;
        try
        {
            UpdateOneTimeBanner(task);
            if (task is null)
            {
                return;
            }

            _otEnabledToggle.Checked = task.Enabled;
            _otAllowVodToggle.Checked = task.AllowVod;
            _otNotifyToggle.Checked = task.IsNotify;

            var platformIdx = Array.FindIndex(OneTimePlatformChoices, c => string.Equals(c.Value, task.Type, StringComparison.OrdinalIgnoreCase));
            _otPlatformSelect.SelectedIndex = platformIdx >= 0 ? platformIdx : 0;
            _otNameField.Value = task.Name ?? string.Empty;
            _otUrlField.Value = task.Url ?? string.Empty;
            _otQualitySegment.SelectedIndex = NormalizeQuality(task.Quality) switch
            {
                "medium" => 1,
                "low" => 2,
                _ => 0,
            };

            _otScheduledStartField.Value = task.ScheduledStartTime ?? string.Empty;
            _otEarlyCheckField.Value = task.EarlyCheckMinutes.ToString();
            _otGracePeriodField.Value = task.GracePeriodSeconds.ToString();
            _otKeepRawSwitch.Checked = task.KeepRawSegments;

            _otTcIdField.Value = task.TcId ?? string.Empty;
            _otTcSsField.Value = task.TcSs ?? string.Empty;
            _otTcLivePasswordField.Value = task.LivePassword ?? string.Empty;
            _otTcExtraCookieField.Value = task.ExtraCookie ?? string.Empty;

            _otZaikoRefreshSecField.Value = task.TokenRefreshSeconds.ToString();
            _otZaikoCookieField.Value = task.Cookie ?? string.Empty;
            _otZaikoCookieFileField.Value = task.CookieFile ?? string.Empty;

            UpdateOneTimeAuthCardVisibility();
            UpdateTaskZaikoSessionLabel(task);
        }
        finally
        {
            _loading = prev;
        }
    }

    private void UpdateOneTimeBanner(OneTimeTaskOptions? task)
    {
        if (task is null)
        {
            return;
        }

        _otBannerTitle.Text = string.IsNullOrWhiteSpace(task.Name) ? "未命名一次性任务" : task.Name;
        _otBannerSub.Text = $"{Theme.PlatformLabel(task.Type)}  ·  ID: {task.Id}";

        if (task.Id is not null && _oneTimeStatuses.TryGetValue(task.Id, out var rt))
        {
            var tone = rt.Status switch
            {
                7 => StatusTone.Success,
                8 or 9 => StatusTone.Danger,
                1 or 2 or 4 => StatusTone.Warning,
                _ => StatusTone.Success,
            };
            _otStatusPill.SetState(rt.StatusLabel, tone);

            var details = new List<string>();
            if (!string.IsNullOrWhiteSpace(rt.DiagnosticMessage))
            {
                details.Add(rt.DiagnosticMessage);
            }
            if (rt.Status == 7 && !string.IsNullOrWhiteSpace(rt.FinalOutputPath))
            {
                details.Add($"成品：{rt.FinalOutputPath}");
            }
            _otDiagnosticLabel.Text = details.Count > 0
                ? string.Join("  |  ", details)
                : "任务已入库，等待调度器轮询。";
            _otOpenOutputBtn.Enabled = !string.IsNullOrWhiteSpace(rt.FinalOutputPath);
        }
        else
        {
            _otStatusPill.SetState(task.Enabled ? "尚未运行" : "已停用", StatusTone.Warning);
            _otDiagnosticLabel.Text = "保存配置后主程序会自动热加载该任务并执行开播前鉴权预检。";
            _otOpenOutputBtn.Enabled = false;
        }
    }

    private void UpdateOneTimeAuthCardVisibility()
    {
        var type = OneTimePlatformValue(_otPlatformSelect.SelectedItem);
        var isZaiko = string.Equals(type, "zaiko", StringComparison.OrdinalIgnoreCase);
        _otZaikoAuthCard.Visible = isZaiko;
        _otTcAuthCard.Visible = !isZaiko;
    }

    private void OnOneTimeUrlChanged(object? sender, EventArgs e)
    {
        if (_loading || _selectedOneTimeTask is null)
        {
            return;
        }

        var url = _otUrlField.Value.Trim();
        if (url.Contains("zaiko.io", StringComparison.OrdinalIgnoreCase) && _otPlatformSelect.SelectedIndex != 0)
        {
            _loading = true;
            _otPlatformSelect.SelectedIndex = 0;
            _loading = false;
            UpdateOneTimeAuthCardVisibility();
        }
        else if (url.Contains("twitcasting.tv", StringComparison.OrdinalIgnoreCase) && _otPlatformSelect.SelectedIndex != 1)
        {
            _loading = true;
            _otPlatformSelect.SelectedIndex = 1;
            _loading = false;
            UpdateOneTimeAuthCardVisibility();
        }

        OneTimeFieldChanged(sender, e);
    }

    private void OneTimeFieldChanged(object? sender, EventArgs e)
    {
        if (_loading || _selectedOneTimeTask is null)
        {
            return;
        }

        var task = _selectedOneTimeTask;
        task.Type = OneTimePlatformValue(_otPlatformSelect.SelectedItem);
        task.Name = _otNameField.Value.Trim();
        task.Url = _otUrlField.Value.Trim();
        task.Quality = QualityFromIndex(_otQualitySegment.SelectedIndex);
        task.Enabled = _otEnabledToggle.Checked;
        task.AllowVod = _otAllowVodToggle.Checked;
        task.IsNotify = _otNotifyToggle.Checked;
        task.ScheduledStartTime = ConfigValidator.TrimToNull(_otScheduledStartField.Value);
        if (int.TryParse(_otEarlyCheckField.Value.Trim(), out var early) && early >= 0)
        {
            task.EarlyCheckMinutes = early;
        }
        if (int.TryParse(_otGracePeriodField.Value.Trim(), out var grace) && grace >= 0)
        {
            task.GracePeriodSeconds = grace;
        }
        task.KeepRawSegments = _otKeepRawSwitch.Checked;

        task.TcId = ConfigValidator.TrimToNull(_otTcIdField.Value);
        task.TcSs = ConfigValidator.EmptyToNull(_otTcSsField.Value);
        task.LivePassword = ConfigValidator.EmptyToNull(_otTcLivePasswordField.Value);
        task.ExtraCookie = ConfigValidator.TrimToNull(_otTcExtraCookieField.Value);

        if (int.TryParse(_otZaikoRefreshSecField.Value.Trim(), out var refreshSec) && refreshSec >= 30)
        {
            task.TokenRefreshSeconds = refreshSec;
        }
        task.Cookie = ConfigValidator.TrimToNull(_otZaikoCookieField.Value);
        task.CookieFile = ConfigValidator.TrimToNull(_otZaikoCookieFileField.Value);

        UpdateOneTimeBanner(task);
        foreach (var card in _oneTimeFlow.Controls.OfType<OneTimeTaskCard>())
        {
            if (ReferenceEquals(card.TaskItem, task))
            {
                card.Invalidate();
            }
        }
        MarkDirty();
    }

    private void AddOneTimeTask()
    {
        _searchField.Value = string.Empty;
        var task = new OneTimeTaskOptions
        {
            Id = "task-" + Guid.NewGuid().ToString("N")[..10],
            Type = "zaiko",
            Name = string.Empty,
            Url = string.Empty,
            Quality = "high",
            EarlyCheckMinutes = 30,
            GracePeriodSeconds = 180,
            TokenRefreshSeconds = 240,
            AllowVod = true,
            IsNotify = true,
            Enabled = true,
        };
        _config.OneTimeTasks.Add(task);
        RefreshOneTimeCards(task);
        MarkDirty();
        _otUrlField.FocusInput();
    }

    private void DeleteOneTimeTask()
    {
        if (_selectedOneTimeTask is null)
        {
            return;
        }

        var display = string.IsNullOrWhiteSpace(_selectedOneTimeTask.Name)
            ? _selectedOneTimeTask.Id
            : _selectedOneTimeTask.Name;

        if (MessageBox.Show(
                this,
                $"确定删除一次性任务“{display}”吗？\n不会删除已录制完成的视频文件；保存后生效。",
                "删除一次性任务",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        var index = _config.OneTimeTasks.IndexOf(_selectedOneTimeTask);
        _config.OneTimeTasks.RemoveAt(index);
        var next = _config.OneTimeTasks.Count == 0
            ? null
            : _config.OneTimeTasks[Math.Clamp(index, 0, _config.OneTimeTasks.Count - 1)];
        RefreshOneTimeCards(next);
        MarkDirty();
    }

    private void ResetSelectedOneTimeTaskStatus()
    {
        if (_selectedOneTimeTask?.Id is not { } id)
        {
            return;
        }

        if (MessageBox.Show(
                this,
                "确定重置该任务的运行状态吗？重置后主程序会重新执行鉴权预检，并在满足条件时重新录制。",
                "重置一次性任务状态",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question) != DialogResult.Yes)
        {
            return;
        }

        if (_statusReader.TryResetTask(id, out var err))
        {
            RefreshOneTimeStatuses();
            MessageBox.Show(this, "任务状态已重置为「待命」。", "重置成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        else
        {
            ShowModernError("重置失败", $"无法更新 recorder.db：\n{err}");
        }
    }

    private void OpenOneTimeOutputFolder()
    {
        if (_selectedOneTimeTask?.Id is not { } id ||
            !_oneTimeStatuses.TryGetValue(id, out var rt) ||
            string.IsNullOrWhiteSpace(rt.FinalOutputPath))
        {
            return;
        }

        var dir = Path.GetDirectoryName(rt.FinalOutputPath);
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            ShowModernError("目录不存在", $"未找到输出目录：\n{dir}");
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = dir,
                UseShellExecute = true,
            });
        }
        catch (Exception ex)
        {
            ShowModernError("打开失败", ex.Message);
        }
    }

    private void LoginGlobalZaikoAccount()
    {
        _config.Accounts ??= new AccountsSettings();
        var relPath = string.IsNullOrWhiteSpace(_config.Accounts.ZaikoSessionFile)
            ? Path.Combine("sessions", "zaiko_default.json")
            : _config.Accounts.ZaikoSessionFile;
        var fullPath = ResolveConfigRelativePath(relPath);

        using var dialog = new ZaikoLoginDialog(fullPath, _config.Proxy);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _config.Accounts.ZaikoSessionFile = relPath.Replace('\\', '/');
            UpdateGlobalZaikoStatusLabel();
            MarkDirty();
            MessageBox.Show(
                this,
                $"已保存 Zaiko 全局登录态（共 {dialog.SavedCookieCount} 条 Cookie）。\n请点击右上角「保存」使配置生效。",
                "Zaiko 登录成功",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    private void ClearGlobalZaikoSession()
    {
        var relPath = string.IsNullOrWhiteSpace(_config.Accounts?.ZaikoSessionFile)
            ? Path.Combine("sessions", "zaiko_default.json")
            : _config.Accounts!.ZaikoSessionFile!;
        var fullPath = ResolveConfigRelativePath(relPath);
        try
        {
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }
        }
        catch (Exception ex)
        {
            ShowModernError("清除失败", ex.Message);
            return;
        }

        UpdateGlobalZaikoStatusLabel();
    }

    private void LoginTaskZaikoAccount()
    {
        if (_selectedOneTimeTask is null)
        {
            return;
        }

        var relPath = Path.Combine("sessions", $"zaiko_{_selectedOneTimeTask.Id}.json");
        var fullPath = ResolveConfigRelativePath(relPath);

        using var dialog = new ZaikoLoginDialog(fullPath, _config.Proxy);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            _selectedOneTimeTask.ZaikoSessionFile = relPath.Replace('\\', '/');
            UpdateTaskZaikoSessionLabel(_selectedOneTimeTask);
            MarkDirty();
            MessageBox.Show(
                this,
                $"已为本场任务保存独立 Zaiko 登录态（共 {dialog.SavedCookieCount} 条 Cookie）。",
                "Zaiko 独立登录成功",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
    }

    private void ClearTaskZaikoSession()
    {
        if (_selectedOneTimeTask is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_selectedOneTimeTask.ZaikoSessionFile))
        {
            var fullPath = ResolveConfigRelativePath(_selectedOneTimeTask.ZaikoSessionFile);
            try
            {
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
            }
            catch
            {
                // 忽略文件删除失败
            }
            _selectedOneTimeTask.ZaikoSessionFile = null;
            MarkDirty();
        }

        UpdateTaskZaikoSessionLabel(_selectedOneTimeTask);
    }

    private void UpdateGlobalZaikoStatusLabel()
    {
        var relPath = string.IsNullOrWhiteSpace(_config.Accounts?.ZaikoSessionFile)
            ? Path.Combine("sessions", "zaiko_default.json")
            : _config.Accounts!.ZaikoSessionFile!;
        var (exists, count, updated) = ZaikoLoginDialog.InspectSessionFile(ResolveConfigRelativePath(relPath));
        if (exists)
        {
            _globalZaikoStatusLabel.Text = $"已登录 Zaiko（{count} 条 Cookie · 更新于 {updated:yyyy-MM-dd HH:mm}）";
            _globalZaikoStatusLabel.ForeColor = Theme.Success;
        }
        else
        {
            _globalZaikoStatusLabel.Text = "尚未登录 Zaiko 全局账号";
            _globalZaikoStatusLabel.ForeColor = Theme.TextSecondary;
        }
    }

    private void UpdateTaskZaikoSessionLabel(OneTimeTaskOptions task)
    {
        if (string.IsNullOrWhiteSpace(task.ZaikoSessionFile))
        {
            _otZaikoSessionStatus.Text = "当前策略：继承全局 Zaiko 登录态";
            _otZaikoSessionStatus.ForeColor = Theme.TextSecondary;
            return;
        }

        var (exists, count, updated) = ZaikoLoginDialog.InspectSessionFile(ResolveConfigRelativePath(task.ZaikoSessionFile));
        if (exists)
        {
            _otZaikoSessionStatus.Text = $"已启用本场独立账号（{count} 条 Cookie · {updated:MM-dd HH:mm}）";
            _otZaikoSessionStatus.ForeColor = Theme.Success;
        }
        else
        {
            _otZaikoSessionStatus.Text = $"独立会话文件不存在：{task.ZaikoSessionFile}";
            _otZaikoSessionStatus.ForeColor = Theme.Danger;
        }
    }

    private void BrowseCookieFile(ModernTextField targetField)
    {
        using var dialog = new OpenFileDialog
        {
            Title = "选择 Netscape 格式 cookies.txt 文件",
            Filter = "Cookie 文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*",
            InitialDirectory = _configDirectory,
        };
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            var selected = dialog.FileName;
            if (selected.StartsWith(_configDirectory, StringComparison.OrdinalIgnoreCase))
            {
                selected = Path.GetRelativePath(_configDirectory, selected).Replace('\\', '/');
            }
            targetField.Value = selected;
        }
    }

    private void BindOneTimeGlobals()
    {
        var accounts = _config.Accounts ??= new AccountsSettings();
        _globalZaikoCookieField.Value = accounts.ZaikoCookie ?? string.Empty;
        _globalZaikoCookieFileField.Value = accounts.ZaikoCookieFile ?? string.Empty;
        UpdateGlobalZaikoStatusLabel();
    }

    private void SyncOneTimeGlobalsFromFields()
    {
        _config.Accounts ??= new AccountsSettings();
        _config.Accounts.ZaikoCookie = ConfigValidator.TrimToNull(_globalZaikoCookieField.Value);
        _config.Accounts.ZaikoCookieFile = ConfigValidator.TrimToNull(_globalZaikoCookieFileField.Value);
    }

    private void ResizeOneTimeCards()
    {
        var width = Math.Max(180, _oneTimeFlow.ClientSize.Width - _oneTimeFlow.Padding.Horizontal - 2);
        foreach (var card in _oneTimeFlow.Controls.OfType<OneTimeTaskCard>())
        {
            card.Width = width;
            card.Height = Theme.Dpi(_oneTimeFlow, 112);
            card.Margin = new Padding(0, 0, 0, Theme.Dpi(_oneTimeFlow, 10));
        }
    }

    private void ResizeOneTimeDetailLayout()
    {
        var width = Math.Max(320, _oneTimeDetailFlow.ClientSize.Width - _oneTimeDetailFlow.Padding.Horizontal - 2);
        _otBannerCard.Width = width;
        _otToggleRow.Width = width;
        _otBasicCard.Width = width;
        _otScheduleCard.Width = width;
        _otTcAuthCard.Width = width;
        _otZaikoAuthCard.Width = width;
    }

    private void CenterOneTimeEmptyCard()
    {
        if (_oneTimeEmptyCard is null)
        {
            return;
        }

        _oneTimeEmptyCard.Location = new Point(
            Math.Max(0, (_oneTimeEmptyPage.ClientSize.Width - _oneTimeEmptyCard.Width) / 2),
            Math.Max(0, (_oneTimeEmptyPage.ClientSize.Height - _oneTimeEmptyCard.Height) / 2));
    }

    private void ApplyOneTimeDpiLayout(Func<int, int> S)
    {
        _moduleSwitch.Height = S(40);
        _moduleSwitch.Margin = new Padding(0, 0, 0, S(14));
        _oneTimeFlow.Padding = new Padding(0, S(2), S(4), S(2));
        _oneTimeDetailFlow.Padding = new Padding(0, S(2), S(8), S(20));

        _otBannerCard.Height = S(172);
        _otRefreshStatusBtn.Size = new Size(S(112), S(38));
        _otOpenOutputBtn.Size = new Size(S(136), S(38));
        _otResetStatusBtn.Size = new Size(S(96), S(38));
        _otDeleteBtn.Size = new Size(S(110), S(38));

        _otToggleRow.Height = S(112);
        _otBasicCard.Height = S(316);
        _otPlatformSelect.Height = S(68);
        _otQualityHost.Height = S(68);
        _otQualitySegment.Height = S(42);
        _otUrlField.Height = S(68);
        _otNameField.Height = S(68);

        _otScheduleCard.Height = S(282);
        _otScheduledStartField.Height = S(68);
        _otEarlyCheckField.Height = S(68);
        _otGracePeriodField.Height = S(68);
        _otKeepRawSwitch.Size = new Size(S(56), S(30));

        _otTcAuthCard.Height = S(284);
        _otTcIdField.Height = S(68);
        _otTcSsField.Height = S(68);
        _otTcLivePasswordField.Height = S(68);
        _otTcExtraCookieField.Height = S(68);

        _otZaikoAuthCard.Height = S(340);
        _otZaikoRefreshSecField.Height = S(68);
        _otZaikoCookieField.Height = S(68);

        _globalZaikoCard.Height = S(276);
        _globalZaikoCard.Margin = new Padding(0, 0, 0, S(16));
        _globalZaikoCookieField.Height = S(68);

        _oneTimeEmptyCard.Size = new Size(S(580), S(300));
        _oneTimeEmptyAddButton.Size = new Size(S(180), S(46));

        ResizeOneTimeCards();
        ResizeOneTimeDetailLayout();
        CenterOneTimeEmptyCard();
    }

    private string ResolveConfigRelativePath(string path)
    {
        var trimmed = path.Trim();
        return Path.IsPathRooted(trimmed)
            ? trimmed
            : Path.GetFullPath(Path.Combine(_configDirectory, trimmed));
    }

    private static string OneTimePlatformValue(string? display)
    {
        foreach (var (d, v) in OneTimePlatformChoices)
        {
            if (string.Equals(d, display, StringComparison.OrdinalIgnoreCase))
            {
                return v;
            }
        }
        return "zaiko";
    }
}
