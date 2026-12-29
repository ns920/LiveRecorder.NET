using LiveRecorder.NET.Models.OneTime;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text.Json;

namespace LiveRecorder.NET.Plugins.OneTime
{
    public sealed class StoredCookieItem
    {
        public string Name { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public string Domain { get; set; } = ".zaiko.io";
        public string Path { get; set; } = "/";
        public DateTime? ExpiresUtc { get; set; }
        public bool Secure { get; set; } = true;
        public bool HttpOnly { get; set; }
    }

    public sealed class StoredSessionFile
    {
        public string Platform { get; set; } = "zaiko";
        public string? AccountLabel { get; set; }
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
        public List<StoredCookieItem> Cookies { get; set; } = new();
    }

    /// <summary>
    /// 管理 Zaiko 的登录会话 Cookie（支持配置器 WebView2 导出的 JSON 会话文件、Netscape cookies.txt 与原始 Cookie 字符串），
    /// 并在运行时自动持久化服务端 Set-Cookie 滚动续期结果。
    /// </summary>
    public class ZaikoSessionManager
    {
        private readonly IConfiguration _configuration;
        private readonly ILogger<ZaikoSessionManager> _logger;
        private readonly ConcurrentDictionary<string, CachedSession> _sessions = new(StringComparer.OrdinalIgnoreCase);

        public ZaikoSessionManager(IConfiguration configuration, ILogger<ZaikoSessionManager> logger)
        {
            _configuration = configuration;
            _logger = logger;
        }

        public (CookieContainer Container, string? JsonBackingPath, bool HasAnyCookie) GetSession(OneTimeTaskOptions task)
        {
            var source = ResolveSource(task);
            var cacheKey = $"{source.Kind}|{source.Key}";

            var currentStamp = GetSourceStamp(source);
            if (_sessions.TryGetValue(cacheKey, out var cached) && cached.SourceStamp == currentStamp)
            {
                return (cached.Container, cached.JsonBackingPath, HasZaikoCookies(cached.Container));
            }

            var container = new CookieContainer();
            string? jsonBackingPath = null;

            switch (source.Kind)
            {
                case CredentialKind.RawCookieString:
                    LoadRawCookieString(container, source.RawValue!);
                    break;
                case CredentialKind.NetscapeFile:
                    LoadNetscapeCookieFile(container, source.FilePath!);
                    break;
                case CredentialKind.JsonSessionFile:
                    jsonBackingPath = source.FilePath!;
                    LoadJsonSessionFile(container, jsonBackingPath);
                    break;
            }

            var entry = new CachedSession
            {
                Container = container,
                JsonBackingPath = jsonBackingPath,
                SourceStamp = currentStamp
            };
            _sessions[cacheKey] = entry;

            return (container, jsonBackingPath, HasZaikoCookies(container));
        }

        public void PersistUpdatedCookies(CookieContainer container, string? jsonBackingPath)
        {
            if (string.IsNullOrWhiteSpace(jsonBackingPath))
            {
                return;
            }

            try
            {
                var cookies = new List<StoredCookieItem>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var uri in new[] { new Uri("https://zaiko.io/"), new Uri("https://www.zaiko.io/") })
                {
                    foreach (Cookie c in container.GetCookies(uri))
                    {
                        var key = $"{c.Domain}|{c.Path}|{c.Name}";
                        if (!seen.Add(key))
                        {
                            continue;
                        }
                        cookies.Add(new StoredCookieItem
                        {
                            Name = c.Name,
                            Value = c.Value,
                            Domain = string.IsNullOrWhiteSpace(c.Domain) ? ".zaiko.io" : c.Domain,
                            Path = string.IsNullOrWhiteSpace(c.Path) ? "/" : c.Path,
                            ExpiresUtc = c.Expires == DateTime.MinValue ? null : c.Expires.ToUniversalTime(),
                            Secure = c.Secure,
                            HttpOnly = c.HttpOnly
                        });
                    }
                }

                if (cookies.Count == 0)
                {
                    return;
                }

                string? existingAccountLabel = null;
                if (File.Exists(jsonBackingPath))
                {
                    try
                    {
                        var prev = JsonSerializer.Deserialize<StoredSessionFile>(File.ReadAllText(jsonBackingPath));
                        existingAccountLabel = prev?.AccountLabel;
                    }
                    catch
                    {
                        // 忽略旧元数据读取异常
                    }
                }

                var session = new StoredSessionFile
                {
                    Platform = "zaiko",
                    AccountLabel = existingAccountLabel,
                    UpdatedAtUtc = DateTime.UtcNow,
                    Cookies = cookies
                };

                var dir = Path.GetDirectoryName(jsonBackingPath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                var tmp = jsonBackingPath + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(session, new JsonSerializerOptions { WriteIndented = true }));
                File.Move(tmp, jsonBackingPath, overwrite: true);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "回写 Zaiko 滚动更新 Cookie 失败: {Path}", jsonBackingPath);
            }
        }

        public static string? TryGetXsrfToken(CookieContainer container, Uri targetUri)
        {
            foreach (Cookie c in container.GetCookies(targetUri))
            {
                if (string.Equals(c.Name, "XSRF-TOKEN", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(c.Value))
                {
                    return Uri.UnescapeDataString(c.Value);
                }
            }
            return null;
        }

        private CredentialSource ResolveSource(OneTimeTaskOptions task)
        {
            // 优先级：单次原始Cookie > 单次cookies.txt > 单次JSON会话 > 全局原始Cookie > 全局cookies.txt > 全局JSON会话
            if (!string.IsNullOrWhiteSpace(task.Cookie))
            {
                return new CredentialSource(CredentialKind.RawCookieString, task.Cookie.Trim(), null, task.Cookie.Trim());
            }

            if (!string.IsNullOrWhiteSpace(task.CookieFile))
            {
                var path = ResolveFullPath(task.CookieFile);
                return new CredentialSource(CredentialKind.NetscapeFile, path, path, null);
            }

            if (!string.IsNullOrWhiteSpace(task.ZaikoSessionFile))
            {
                var path = ResolveFullPath(task.ZaikoSessionFile);
                return new CredentialSource(CredentialKind.JsonSessionFile, path, path, null);
            }

            var accounts = _configuration.GetSection("accounts");
            var globalCookie = accounts.GetValue<string>("zaiko_cookie");
            if (!string.IsNullOrWhiteSpace(globalCookie))
            {
                return new CredentialSource(CredentialKind.RawCookieString, globalCookie.Trim(), null, globalCookie.Trim());
            }

            var globalCookieFile = accounts.GetValue<string>("zaiko_cookie_file");
            if (!string.IsNullOrWhiteSpace(globalCookieFile))
            {
                var path = ResolveFullPath(globalCookieFile);
                return new CredentialSource(CredentialKind.NetscapeFile, path, path, null);
            }

            var globalSessionFile = accounts.GetValue<string>("zaiko_session_file");
            if (string.IsNullOrWhiteSpace(globalSessionFile))
            {
                globalSessionFile = Path.Combine("sessions", "zaiko_default.json");
            }

            var sessionPath = ResolveFullPath(globalSessionFile);
            return new CredentialSource(CredentialKind.JsonSessionFile, sessionPath, sessionPath, null);
        }

        private static string ResolveFullPath(string path)
        {
            var trimmed = path.Trim();
            if (Path.IsPathRooted(trimmed))
            {
                return trimmed;
            }
            return Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), trimmed));
        }

        private static string GetSourceStamp(CredentialSource source)
        {
            if (source.Kind == CredentialKind.RawCookieString)
            {
                return source.RawValue ?? string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(source.FilePath) && File.Exists(source.FilePath))
            {
                var info = new FileInfo(source.FilePath);
                return $"{info.LastWriteTimeUtc.Ticks}:{info.Length}";
            }

            return "missing";
        }

        private static bool HasZaikoCookies(CookieContainer container)
        {
            return container.GetCookies(new Uri("https://zaiko.io/")).Count > 0;
        }

        private void LoadRawCookieString(CookieContainer container, string rawCookie)
        {
            var pairs = rawCookie.Split(';', StringSplitOptions.RemoveEmptyEntries);
            foreach (var pair in pairs)
            {
                var idx = pair.IndexOf('=');
                if (idx <= 0)
                {
                    continue;
                }

                var name = pair[..idx].Trim();
                var value = pair[(idx + 1)..].Trim();
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                try
                {
                    container.Add(new Cookie(name, value, "/", ".zaiko.io") { Secure = true });
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "忽略无效 Cookie 项: {Name}", name);
                }
            }
        }

        private void LoadNetscapeCookieFile(CookieContainer container, string filePath)
        {
            if (!File.Exists(filePath))
            {
                _logger.LogWarning("Zaiko Netscape Cookie 文件不存在: {Path}", filePath);
                return;
            }

            foreach (var rawLine in File.ReadAllLines(filePath))
            {
                var line = rawLine.Trim();
                if (string.IsNullOrEmpty(line))
                {
                    continue;
                }

                if (line.StartsWith("#HttpOnly_", StringComparison.OrdinalIgnoreCase))
                {
                    line = line["#HttpOnly_".Length..];
                }
                else if (line.StartsWith('#'))
                {
                    continue;
                }

                var parts = line.Split('\t');
                if (parts.Length < 7)
                {
                    continue;
                }

                var domain = parts[0].Trim();
                if (!domain.Contains("zaiko.io", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var path = string.IsNullOrWhiteSpace(parts[2]) ? "/" : parts[2].Trim();
                var secure = string.Equals(parts[3].Trim(), "TRUE", StringComparison.OrdinalIgnoreCase);
                var name = parts[5].Trim();
                var value = parts[6].Trim();

                try
                {
                    var cookie = new Cookie(name, value, path, domain) { Secure = secure };
                    if (long.TryParse(parts[4].Trim(), out var unixSec) && unixSec > 0)
                    {
                        cookie.Expires = DateTimeOffset.FromUnixTimeSeconds(unixSec).UtcDateTime;
                    }
                    container.Add(cookie);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "跳过无法加载的 Netscape Cookie: {Name} ({Domain})", name, domain);
                }
            }
        }

        private void LoadJsonSessionFile(CookieContainer container, string filePath)
        {
            if (!File.Exists(filePath))
            {
                return;
            }

            try
            {
                var json = File.ReadAllText(filePath);
                var session = JsonSerializer.Deserialize<StoredSessionFile>(json, new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });

                if (session?.Cookies == null)
                {
                    return;
                }

                foreach (var item in session.Cookies)
                {
                    if (string.IsNullOrWhiteSpace(item.Name))
                    {
                        continue;
                    }

                    try
                    {
                        var domain = string.IsNullOrWhiteSpace(item.Domain) ? ".zaiko.io" : item.Domain.Trim();
                        var path = string.IsNullOrWhiteSpace(item.Path) ? "/" : item.Path.Trim();
                        var cookie = new Cookie(item.Name.Trim(), item.Value ?? string.Empty, path, domain)
                        {
                            Secure = item.Secure,
                            HttpOnly = item.HttpOnly
                        };
                        if (item.ExpiresUtc.HasValue && item.ExpiresUtc.Value > DateTime.UtcNow)
                        {
                            cookie.Expires = item.ExpiresUtc.Value;
                        }
                        container.Add(cookie);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogDebug(ex, "跳过无法加载的 JSON Cookie: {Name}", item.Name);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "读取 Zaiko 会话文件失败: {Path}", filePath);
            }
        }

        private enum CredentialKind
        {
            RawCookieString,
            NetscapeFile,
            JsonSessionFile
        }

        private sealed record CredentialSource(CredentialKind Kind, string Key, string? FilePath, string? RawValue);

        private sealed class CachedSession
        {
            public CookieContainer Container { get; init; } = new();
            public string? JsonBackingPath { get; init; }
            public string SourceStamp { get; init; } = string.Empty;
        }
    }
}
