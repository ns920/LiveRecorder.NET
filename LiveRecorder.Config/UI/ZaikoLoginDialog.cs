using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Text.Json;

namespace LiveRecorder.Config;

internal sealed class ZaikoStoredCookie
{
    public string Name { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
    public string Domain { get; set; } = ".zaiko.io";
    public string Path { get; set; } = "/";
    public DateTime? ExpiresUtc { get; set; }
    public bool Secure { get; set; } = true;
    public bool HttpOnly { get; set; }
}

internal sealed class ZaikoSessionDocument
{
    public string Platform { get; set; } = "zaiko";
    public string? AccountLabel { get; set; }
    public string? UserAgent { get; set; }
    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    public List<ZaikoStoredCookie> Cookies { get; set; } = new();
}

/// <summary>
/// 内置 Edge WebView2 登录 Zaiko 弹窗，自动提取 .zaiko.io 全量 Cookie（含 HttpOnly）并保存到会话文件。
/// </summary>
internal sealed class ZaikoLoginDialog : Form
{
    private readonly string _targetSessionPath;
    private readonly string? _proxyUrl;
    private readonly WebView2 _webView = new();
    private readonly Label _hintLabel = new();
    private readonly ModernButton _saveCookieButton = new();
    private readonly ModernButton _cancelButton = new();
    private bool _saving;

    public int SavedCookieCount { get; private set; }

    public ZaikoLoginDialog(string targetSessionPath, string? proxyUrl)
    {
        _targetSessionPath = Path.GetFullPath(targetSessionPath);
        _proxyUrl = string.IsNullOrWhiteSpace(proxyUrl) ? null : proxyUrl.Trim();

        Text = "登录 Zaiko 获取录制凭证";
        Size = new Size(980, 760);
        MinimumSize = new Size(760, 560);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Theme.Background;
        Font = Theme.Body;

        BuildLayout();
        Shown += async (_, _) => await InitializeWebViewAsync();
    }

    private void BuildLayout()
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = Theme.Background,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var bar = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 1,
            BackColor = Theme.Surface,
            Padding = new Padding(16, 12, 16, 12),
            Margin = Padding.Empty,
        };
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        bar.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        _hintLabel.Text = "请在下方页面登录您的 Zaiko 账号（支持邮箱密码、Google/X/Apple 及验证码）。登录完成后点击右侧「保存登录态」。";
        _hintLabel.Dock = DockStyle.Fill;
        _hintLabel.AutoSize = false;
        _hintLabel.Height = 40;
        _hintLabel.TextAlign = ContentAlignment.MiddleLeft;
        _hintLabel.Font = Theme.Body;
        _hintLabel.ForeColor = Theme.TextPrimary;
        _hintLabel.BackColor = Theme.Surface;

        _saveCookieButton.Text = "保存登录态";
        _saveCookieButton.Variant = ButtonVariant.Primary;
        _saveCookieButton.AutoSize = false;
        _saveCookieButton.Size = new Size(132, 38);
        _saveCookieButton.Margin = new Padding(10, 0, 8, 0);
        _saveCookieButton.Enabled = false;
        _saveCookieButton.Click += async (_, _) => await SaveCookiesAndCloseAsync();

        _cancelButton.Text = "取消";
        _cancelButton.Variant = ButtonVariant.Secondary;
        _cancelButton.AutoSize = false;
        _cancelButton.Size = new Size(80, 38);
        _cancelButton.Margin = Padding.Empty;
        _cancelButton.Click += (_, _) =>
        {
            DialogResult = DialogResult.Cancel;
            Close();
        };

        bar.Controls.Add(_hintLabel, 0, 0);
        bar.Controls.Add(_saveCookieButton, 1, 0);
        bar.Controls.Add(_cancelButton, 2, 0);

        _webView.Dock = DockStyle.Fill;
        root.Controls.Add(bar, 0, 0);
        root.Controls.Add(_webView, 0, 1);
        Controls.Add(root);
    }

    private async Task InitializeWebViewAsync()
    {
        try
        {
            var userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LiveRecorder.Config",
                "WebView2_Zaiko");
            Directory.CreateDirectory(userDataDir);

            CoreWebView2EnvironmentOptions? options = null;
            if (!string.IsNullOrEmpty(_proxyUrl))
            {
                options = new CoreWebView2EnvironmentOptions($"--proxy-server={_proxyUrl}");
            }

            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir, options);
            await _webView.EnsureCoreWebView2Async(env);

            _webView.CoreWebView2.NavigationCompleted += async (_, args) =>
            {
                if (!args.IsSuccess)
                {
                    return;
                }

                var currentUrl = _webView.Source?.AbsoluteUri ?? string.Empty;
                if (currentUrl.Contains("zaiko.io", StringComparison.OrdinalIgnoreCase) &&
                    !currentUrl.Contains("/login", StringComparison.OrdinalIgnoreCase))
                {
                    var cookies = await _webView.CoreWebView2.CookieManager.GetCookiesAsync("https://zaiko.io");
                    if (HasSessionCookies(cookies))
                    {
                        _hintLabel.Text = "已检测到 Zaiko 登录成功！请点击右侧「保存登录态」完成配置。";
                        _hintLabel.ForeColor = Theme.Success;
                    }
                }
            };

            _saveCookieButton.Enabled = true;
            _webView.Source = new Uri("https://zaiko.io/login");
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(
                this,
                "当前系统未安装 Microsoft Edge WebView2 Runtime，无法打开内置登录窗口。\n\n您仍可前往微软官网安装 WebView2 Runtime，或者在配置界面中直接粘贴浏览器 Cookie / cookies.txt 文件路径。",
                "未检测到 WebView2 Runtime",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
            DialogResult = DialogResult.Cancel;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                this,
                $"初始化内置登录浏览器失败：\n{ex.Message}",
                "无法打开 Zaiko 登录窗口",
                MessageBoxButtons.OK,
                MessageBoxIcon.Error);
            DialogResult = DialogResult.Cancel;
            Close();
        }
    }

    private async Task SaveCookiesAndCloseAsync()
    {
        if (_saving || _webView.CoreWebView2 is null)
        {
            return;
        }

        _saving = true;
        _saveCookieButton.Enabled = false;
        try
        {
            // 传入空字符串获取全量 Cookie，再筛选 zaiko.io 与 zaiko.services（避免漏掉品牌子域或 live.zaiko.services 的 Cookie）
            var rawCookies = await _webView.CoreWebView2.CookieManager.GetCookiesAsync(string.Empty);
            var stored = new List<ZaikoStoredCookie>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var c in rawCookies)
            {
                if (!c.Domain.Contains("zaiko.io", StringComparison.OrdinalIgnoreCase) &&
                    !c.Domain.Contains("zaiko.services", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var key = $"{c.Domain}|{c.Path}|{c.Name}";
                if (!seen.Add(key))
                {
                    continue;
                }

                DateTime? expiresUtc = null;
                if (!c.IsSession && c.Expires > DateTime.UnixEpoch)
                {
                    expiresUtc = c.Expires.ToUniversalTime();
                }

                stored.Add(new ZaikoStoredCookie
                {
                    Name = c.Name,
                    Value = c.Value,
                    Domain = c.Domain,
                    Path = string.IsNullOrWhiteSpace(c.Path) ? "/" : c.Path,
                    ExpiresUtc = expiresUtc,
                    Secure = c.IsSecure,
                    HttpOnly = c.IsHttpOnly,
                });
            }

            if (stored.Count == 0)
            {
                MessageBox.Show(
                    this,
                    "尚未读取到任何 zaiko.io 的 Cookie，请先在页面中完成登录。",
                    "未检测到登录态",
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Information);
                return;
            }

            if (!HasSessionCookies(rawCookies))
            {
                var confirm = MessageBox.Show(
                    this,
                    "读取到了部分 Zaiko Cookie，但似乎尚未检测到完整登录会话。确定仍要保存吗？",
                    "确认保存",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question);
                if (confirm != DialogResult.Yes)
                {
                    return;
                }
            }

            string? userAgent = null;
            try
            {
                var uaJson = await _webView.CoreWebView2.ExecuteScriptAsync("navigator.userAgent");
                userAgent = JsonSerializer.Deserialize<string>(uaJson);
            }
            catch
            {
                // 忽略 UA 读取失败
            }

            var doc = new ZaikoSessionDocument
            {
                Platform = "zaiko",
                UserAgent = userAgent,
                UpdatedAtUtc = DateTime.UtcNow,
                Cookies = stored,
            };

            var dir = Path.GetDirectoryName(_targetSessionPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tmp = _targetSessionPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _targetSessionPath, overwrite: true);

            SavedCookieCount = stored.Count;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"保存 Zaiko 登录态失败：\n{ex.Message}", "保存失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _saving = false;
            if (!IsDisposed)
            {
                _saveCookieButton.Enabled = true;
            }
        }
    }

    private static bool HasSessionCookies(IReadOnlyList<CoreWebView2Cookie> cookies)
    {
        return cookies.Any(c =>
            c.Name.Contains("session", StringComparison.OrdinalIgnoreCase) ||
            c.Name.StartsWith("remember_web", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(c.Name, "z_session", StringComparison.OrdinalIgnoreCase));
    }

    public static (bool Exists, int CookieCount, DateTime? UpdatedAtLocal) InspectSessionFile(string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || !File.Exists(fullPath))
        {
            return (false, 0, null);
        }

        try
        {
            var doc = JsonSerializer.Deserialize<ZaikoSessionDocument>(
                File.ReadAllText(fullPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (doc?.Cookies is null || doc.Cookies.Count == 0)
            {
                return (false, 0, null);
            }

            return (true, doc.Cookies.Count, doc.UpdatedAtUtc.ToLocalTime());
        }
        catch
        {
            return (false, 0, null);
        }
    }
}
