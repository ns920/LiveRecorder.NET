using System.Text.RegularExpressions;

namespace LiveRecorder.Config;

internal static class ConfigValidator
{
    public static readonly string[] KnownPlatformTypes = { "twitcasting", "acfun", "acfunmain" };
    public static readonly string[] KnownOneTimePlatformTypes = { "zaiko", "twitcasting_premier" };
    public static readonly string[] Qualities = { "high", "medium", "low" };

    public static void Normalize(AppSettingsDocument config)
    {
        config.Streamers ??= new List<StreamerOptions>();
        config.Streamers.RemoveAll(static streamer => streamer is null);
        config.OneTimeTasks ??= new List<OneTimeTaskOptions>();
        config.OneTimeTasks.RemoveAll(static task => task is null);
        config.Accounts ??= new AccountsSettings();
        config.Accounts.DiscordUserId = NormalizeDiscordUserId(config.Accounts.DiscordUserId);

        if (config.Interval <= 0)
        {
            config.Interval = 10000;
        }

        foreach (var streamer in config.Streamers)
        {
            streamer.Type = streamer.Type?.Trim() ?? string.Empty;
            streamer.Name = streamer.Name?.Trim() ?? string.Empty;
            streamer.Channel = streamer.Channel?.Trim() ?? string.Empty;
            streamer.Quality = NormalizeQuality(streamer.Quality);
            if (streamer.Status is < 0 or > 3)
            {
                streamer.Status = 0;
            }

            streamer.CustomHeader = NormalizeHeaders(streamer.CustomHeader);
        }

        foreach (var task in config.OneTimeTasks)
        {
            task.Id = task.Id?.Trim();
            if (string.IsNullOrWhiteSpace(task.Id))
            {
                task.Id = "task-" + Guid.NewGuid().ToString("N")[..10];
            }

            task.Type = task.Type?.Trim().ToLowerInvariant() ?? string.Empty;
            task.Name = task.Name?.Trim() ?? string.Empty;
            task.Url = task.Url?.Trim() ?? string.Empty;
            task.Quality = NormalizeQuality(task.Quality);
            if (task.EarlyCheckMinutes < 0)
            {
                task.EarlyCheckMinutes = 30;
            }
            if (task.GracePeriodSeconds < 0)
            {
                task.GracePeriodSeconds = 180;
            }
            if (task.TokenRefreshSeconds < 30)
            {
                task.TokenRefreshSeconds = 240;
            }
        }
    }

    /// <summary>
    /// 校验并将值转换为最终写入 JSON 的形式。
    /// </summary>
    public static List<string> Validate(AppSettingsDocument config)
    {
        config.Streamers ??= new List<StreamerOptions>();
        config.Streamers.RemoveAll(static streamer => streamer is null);
        config.OneTimeTasks ??= new List<OneTimeTaskOptions>();
        config.OneTimeTasks.RemoveAll(static task => task is null);
        config.Accounts ??= new AccountsSettings();

        var errors = new List<string>();

        if (config.Interval <= 0)
        {
            errors.Add("轮询间隔必须大于 0 毫秒。");
        }

        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < config.Streamers.Count; i++)
        {
            var streamer = config.Streamers[i];
            streamer.Type = streamer.Type?.Trim() ?? string.Empty;
            streamer.Name = streamer.Name?.Trim() ?? string.Empty;
            streamer.Channel = streamer.Channel?.Trim() ?? string.Empty;
            streamer.Quality = NormalizeQuality(streamer.Quality);
            if (streamer.Status is < 0 or > 3)
            {
                streamer.Status = 0;
            }

            streamer.CustomHeader = NormalizeHeaders(streamer.CustomHeader);

            var hasError = false;
            if (streamer.Type.Length == 0)
            {
                errors.Add($"第 {i + 1} 个长期监视主播：平台类型不能为空。");
                hasError = true;
            }

            if (streamer.Channel.Length == 0)
            {
                errors.Add($"第 {i + 1} 个长期监视主播：频道不能为空。");
                hasError = true;
            }

            if (streamer.Name.Length == 0)
            {
                streamer.Name = streamer.Channel;
            }

            if (hasError)
            {
                continue;
            }

            var key = $"{streamer.Type}\u0001{streamer.Channel}";
            if (seen.TryGetValue(key, out var firstIndex))
            {
                errors.Add($"第 {i + 1} 个长期监视主播与第 {firstIndex + 1} 个重复：{streamer.Type} / {streamer.Channel}。");
            }
            else
            {
                seen[key] = i;
            }
        }

        var seenTaskIds = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < config.OneTimeTasks.Count; i++)
        {
            var task = config.OneTimeTasks[i];
            task.Id = string.IsNullOrWhiteSpace(task.Id)
                ? "task-" + Guid.NewGuid().ToString("N")[..10]
                : task.Id.Trim();
            task.Type = task.Type?.Trim().ToLowerInvariant() ?? string.Empty;
            task.Name = task.Name?.Trim() ?? string.Empty;
            task.Url = task.Url?.Trim() ?? string.Empty;
            task.Quality = NormalizeQuality(task.Quality);

            if (task.Type.Length == 0)
            {
                errors.Add($"第 {i + 1} 个一次性任务：平台类型不能为空。");
            }

            if (task.Url.Length == 0)
            {
                errors.Add($"第 {i + 1} 个一次性任务：演出 URL 不能为空。");
            }

            if (task.Name.Length == 0)
            {
                task.Name = DeriveTaskName(task.Type, task.Url, task.Id);
            }

            if (!string.IsNullOrWhiteSpace(task.ScheduledStartTime) &&
                !DateTimeOffset.TryParse(task.ScheduledStartTime.Trim(), out _))
            {
                errors.Add($"第 {i + 1} 个一次性任务（{task.Name}）：预约开演时间格式无效，请使用如 2026-12-30T18:00:00+09:00。");
            }

            if (seenTaskIds.TryGetValue(task.Id, out var dupIdx))
            {
                errors.Add($"第 {i + 1} 个一次性任务与第 {dupIdx + 1} 个任务 ID 重复：{task.Id}。");
            }
            else
            {
                seenTaskIds[task.Id] = i;
            }
        }

        config.Accounts.DiscordUserId = NormalizeDiscordUserId(config.Accounts.DiscordUserId);
        var discordUserId = config.Accounts.DiscordUserId;
        if (!string.IsNullOrEmpty(discordUserId) &&
            (!discordUserId.All(static character => character is >= '0' and <= '9') ||
             !ulong.TryParse(discordUserId, out _)))
        {
            errors.Add("Discord 用户 ID 必须是纯数字 snowflake（通常是 17-20 位），不要填用户名或带 @ 的名称。");
        }

        var proxy = config.Proxy?.Trim();
        if (!string.IsNullOrEmpty(proxy) && !Uri.TryCreate(proxy, UriKind.Absolute, out _))
        {
            errors.Add("代理地址必须是有效的绝对 URI，例如 http://127.0.0.1:7890。");
        }

        return errors;
    }

    /// <summary>
    /// 清理可选项，避免把空字符串写进配置文件。
    /// </summary>
    public static void CleanForSerialization(AppSettingsDocument config)
    {
        config.Proxy = TrimToNull(config.Proxy);
        config.Accounts ??= new AccountsSettings();
        config.Accounts.TwitcastingUsername = TrimToNull(config.Accounts.TwitcastingUsername);
        config.Accounts.TwitcastingToken = EmptyToNull(config.Accounts.TwitcastingToken);
        config.Accounts.ZaikoSessionFile = TrimToNull(config.Accounts.ZaikoSessionFile);
        config.Accounts.ZaikoCookie = TrimToNull(config.Accounts.ZaikoCookie);
        config.Accounts.ZaikoCookieFile = TrimToNull(config.Accounts.ZaikoCookieFile);
        config.Accounts.DiscordToken = EmptyToNull(config.Accounts.DiscordToken);
        config.Accounts.DiscordUserId = NormalizeDiscordUserId(config.Accounts.DiscordUserId);

        foreach (var streamer in config.Streamers)
        {
            streamer.UserName = TrimToNull(streamer.UserName);
            streamer.Password = EmptyToNull(streamer.Password);
            streamer.Token = EmptyToNull(streamer.Token);
            streamer.LivePassword = EmptyToNull(streamer.LivePassword);
            streamer.CustomHeader = NormalizeHeaders(streamer.CustomHeader);
        }

        foreach (var task in config.OneTimeTasks)
        {
            task.ScheduledStartTime = TrimToNull(task.ScheduledStartTime);
            task.TcId = TrimToNull(task.TcId);
            task.TcSs = EmptyToNull(task.TcSs);
            task.LivePassword = EmptyToNull(task.LivePassword);
            task.ExtraCookie = TrimToNull(task.ExtraCookie);
            task.ZaikoSessionFile = TrimToNull(task.ZaikoSessionFile);
            task.Cookie = TrimToNull(task.Cookie);
            task.CookieFile = TrimToNull(task.CookieFile);
        }
    }

    public static string DeriveTaskName(string? type, string? url, string? fallbackId)
    {
        if (!string.IsNullOrWhiteSpace(url) && Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
        {
            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length > 0)
            {
                return $"{Theme.PlatformLabel(type)}_{segments[^1]}";
            }
        }
        return string.IsNullOrWhiteSpace(fallbackId) ? "一次性录制任务" : fallbackId;
    }

    public static string NormalizeQuality(string? quality)
    {
        var normalized = quality?.Trim().ToLowerInvariant();
        return normalized is "high" or "medium" or "low" ? normalized : "high";
    }

    public static Dictionary<string, string>? NormalizeHeaders(Dictionary<string, string>? headers)
    {
        if (headers is null || headers.Count == 0)
        {
            return null;
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rawKey, rawValue) in headers)
        {
            var key = rawKey?.Trim();
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            result[key] = rawValue ?? string.Empty;
        }

        return result.Count == 0 ? null : result;
    }

    public static string? NormalizeDiscordUserId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        var mention = Regex.Match(text, @"^<@!?(\d+)>$");
        if (mention.Success)
        {
            text = mention.Groups[1].Value;
        }

        var cleaned = new string(text
            .Where(static character => !char.IsWhiteSpace(character) &&
                                       character is not '\u200B' and not '\uFEFF')
            .ToArray());
        return cleaned.Length == 0 ? null : cleaned;
    }

    public static string? EmptyToNull(string? value)
    {
        return string.IsNullOrEmpty(value) ? null : value;
    }

    public static string? TrimToNull(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
