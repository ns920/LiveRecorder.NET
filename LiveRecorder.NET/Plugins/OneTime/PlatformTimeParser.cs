using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace LiveRecorder.NET.Plugins.OneTime
{
    /// <summary>
    /// 面向日本直播平台（Zaiko / TwitCasting）的时区安全时间解析器。
    /// 规则：
    /// 1) 若原始时间包含明确时区偏移（Z / +09:00 / +08:00 等），按原时区解析并归一化为 UTC；
    /// 2) 若原始时间为 Unix 秒级时间戳，按 UTC 解析；
    /// 3) 若原始时间为无时区偏移的裸时间（如 2026/12/31 20:00、2026年12月31日(木) 19時），强制按日本标准时间 JST (UTC+09:00) 解析，绝不受本机时区影响。
    /// </summary>
    public static class PlatformTimeParser
    {
        public static readonly TimeSpan JstOffset = TimeSpan.FromHours(9);

        private static readonly Regex ExplicitTimezoneRegex = new(
            @"(?:[Zz]|[+\-]\d{2}:?\d{2}|GMT|UTC)\s*$",
            RegexOptions.Compiled);

        private static readonly Regex JapaneseDateTimeRegex = new(
            @"(?<y>\d{4})\s*[年/\-\.]\s*(?<m>\d{1,2})\s*[月/\-\.]\s*(?<d>\d{1,2})\s*日?(?:\s*[\(（][^\)）]{1,6}[\)）])?\s*(?:(?<h>\d{1,2})\s*(?:[:：]|時)\s*(?<min>\d{1,2})?\s*分?(?:\s*[:：]\s*(?<s>\d{1,2}))?)?",
            RegexOptions.Compiled);

        public static DateTimeOffset? FromUnixSeconds(long? unixSeconds)
        {
            if (unixSeconds.HasValue && unixSeconds.Value > 1_500_000_000L)
            {
                return DateTimeOffset.FromUnixTimeSeconds(unixSeconds.Value);
            }
            return null;
        }

        public static DateTimeOffset? ParseWithDefaultJst(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return null;
            }

            var text = raw.Trim();

            // 1. 若字符串明确自带时区偏移（如 +09:00 / Z），直接按其原时区精确解析并转 UTC
            if (ExplicitTimezoneRegex.IsMatch(text))
            {
                if (DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
                {
                    return dto.ToUniversalTime();
                }
            }

            // 2. 去掉末尾的 (JST) / JST 标识后再按 JST 解析
            var cleaned = Regex.Replace(text, @"\s*[\(（]?JST[\)）]?\s*$", string.Empty, RegexOptions.IgnoreCase).Trim();

            // 3. 标准无偏移日期字符串（如 "2027-01-09 12:30:00" 或 "2027/01/09 12:30"）-> 强制按 UTC+09:00
            if (DateTime.TryParse(cleaned, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
            {
                var unspecified = DateTime.SpecifyKind(dt, DateTimeKind.Unspecified);
                return new DateTimeOffset(unspecified, JstOffset).ToUniversalTime();
            }

            // 4. 日语格式（如 "2026年12月31日(木) 20:00"、"2026年12月31日(木) 19時"、"2026/12/31(木) 19:30"）-> 强制按 UTC+09:00
            var jp = JapaneseDateTimeRegex.Match(cleaned);
            if (jp.Success &&
                int.TryParse(jp.Groups["y"].Value, out var year) &&
                int.TryParse(jp.Groups["m"].Value, out var month) &&
                int.TryParse(jp.Groups["d"].Value, out var day))
            {
                var hour = jp.Groups["h"].Success && int.TryParse(jp.Groups["h"].Value, out var h) ? h : 0;
                var minute = jp.Groups["min"].Success && int.TryParse(jp.Groups["min"].Value, out var mi) ? mi : 0;
                var second = jp.Groups["s"].Success && int.TryParse(jp.Groups["s"].Value, out var s) ? s : 0;

                // 兼容日本演艺圈常见的 24:00 / 25:00 跨夜表示法
                var extraDays = 0;
                if (hour >= 24 && hour <= 30)
                {
                    extraDays = hour / 24;
                    hour %= 24;
                }

                try
                {
                    var wall = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Unspecified).AddDays(extraDays);
                    return new DateTimeOffset(wall, JstOffset).ToUniversalTime();
                }
                catch
                {
                    return null;
                }
            }

            return null;
        }

        public static string FormatJstAndLocal(DateTimeOffset utcOrOffsetTime)
        {
            var jst = utcOrOffsetTime.ToOffset(JstOffset);
            var local = utcOrOffsetTime.ToLocalTime();
            var localOffsetSign = local.Offset >= TimeSpan.Zero ? "+" : "-";
            var localOffsetStr = $"{localOffsetSign}{local.Offset:hh\\:mm}";
            return $"{jst:yyyy-MM-dd HH:mm} JST (本机 {local:yyyy-MM-dd HH:mm} {localOffsetStr})";
        }
    }
}
