using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiveRecorder.Config;

/// <summary>
/// appsettings.json 的根节点。未知字段通过 JsonExtensionData 原样保留。
/// </summary>
internal sealed class AppSettingsDocument
{
    [JsonPropertyName("interval")]
    public int Interval { get; set; } = 10000;

    [JsonPropertyName("Serilog")]
    public JsonElement? Serilog { get; set; }

    [JsonPropertyName("accounts")]
    public AccountsSettings Accounts { get; set; } = new();

    [JsonPropertyName("streamers")]
    public List<StreamerOptions> Streamers { get; set; } = new();

    [JsonPropertyName("oneTimeTasks")]
    public List<OneTimeTaskOptions> OneTimeTasks { get; set; } = new();

    [JsonPropertyName("proxy")]
    public string? Proxy { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }
}

internal sealed class AccountsSettings
{
    [JsonPropertyName("twitcasting_username")]
    public string? TwitcastingUsername { get; set; }

    [JsonPropertyName("twitcasting_token")]
    public string? TwitcastingToken { get; set; }

    [JsonPropertyName("zaiko_session_file")]
    public string? ZaikoSessionFile { get; set; }

    [JsonPropertyName("zaiko_cookie")]
    public string? ZaikoCookie { get; set; }

    [JsonPropertyName("zaiko_cookie_file")]
    public string? ZaikoCookieFile { get; set; }

    [JsonPropertyName("discord_token")]
    public string? DiscordToken { get; set; }

    [JsonPropertyName("discord_userid")]
    public string? DiscordUserId { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }
}

/// <summary>
/// 对应主程序中的 OneTimeTaskOptions 配置项（Zaiko / TwitCasting Premier 一次性录制）。
/// </summary>
internal sealed class OneTimeTaskOptions
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("quality")]
    public string Quality { get; set; } = "high";

    [JsonPropertyName("scheduledStartTime")]
    public string? ScheduledStartTime { get; set; }

    [JsonPropertyName("earlyCheckMinutes")]
    public int EarlyCheckMinutes { get; set; } = 30;

    [JsonPropertyName("gracePeriodSeconds")]
    public int GracePeriodSeconds { get; set; } = 180;

    [JsonPropertyName("tokenRefreshSeconds")]
    public int TokenRefreshSeconds { get; set; } = 240;

    [JsonPropertyName("allowVod")]
    public bool AllowVod { get; set; } = true;

    [JsonPropertyName("keepRawSegments")]
    public bool KeepRawSegments { get; set; }

    // TwitCasting Premier 单次覆盖项
    [JsonPropertyName("tcId")]
    public string? TcId { get; set; }

    [JsonPropertyName("tcSs")]
    public string? TcSs { get; set; }

    [JsonPropertyName("livePassword")]
    public string? LivePassword { get; set; }

    [JsonPropertyName("extraCookie")]
    public string? ExtraCookie { get; set; }

    // Zaiko 单次覆盖项
    [JsonPropertyName("zaikoSessionFile")]
    public string? ZaikoSessionFile { get; set; }

    [JsonPropertyName("cookie")]
    public string? Cookie { get; set; }

    [JsonPropertyName("cookieFile")]
    public string? CookieFile { get; set; }

    [JsonPropertyName("isNotify")]
    public bool IsNotify { get; set; } = true;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }

    public OneTimeTaskOptions Clone()
    {
        var clone = (OneTimeTaskOptions)MemberwiseClone();
        clone.AdditionalSettings = AdditionalSettings is null
            ? null
            : new Dictionary<string, JsonElement>(AdditionalSettings);
        return clone;
    }
}

/// <summary>
/// 对应主程序中的 Streamer 配置项。
/// 空的可选项保存为 null，从而不会在 JSON 中留下无意义的空字符串。
/// </summary>
internal sealed class StreamerOptions
{
    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("channel")]
    public string? Channel { get; set; }

    [JsonPropertyName("status")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Status { get; set; }

    [JsonPropertyName("userName")]
    public string? UserName { get; set; }

    [JsonPropertyName("password")]
    public string? Password { get; set; }

    [JsonPropertyName("token")]
    public string? Token { get; set; }

    [JsonPropertyName("livePassword")]
    public string? LivePassword { get; set; }

    [JsonPropertyName("quality")]
    public string Quality { get; set; } = "high";

    [JsonPropertyName("customHeader")]
    public Dictionary<string, string>? CustomHeader { get; set; }

    [JsonPropertyName("messageSend")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MessageSend { get; set; }

    [JsonPropertyName("isNotify")]
    public bool IsNotify { get; set; } = true;

    [JsonPropertyName("isRecord")]
    public bool IsRecord { get; set; } = true;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }

    public StreamerOptions Clone()
    {
        var clone = (StreamerOptions)MemberwiseClone();
        clone.CustomHeader = CustomHeader is null
            ? null
            : new Dictionary<string, string>(CustomHeader, StringComparer.OrdinalIgnoreCase);
        clone.AdditionalSettings = AdditionalSettings is null
            ? null
            : new Dictionary<string, JsonElement>(AdditionalSettings);
        return clone;
    }
}

internal static class AppSettingsFile
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters =
        {
            new FlexibleStringJsonConverter(),
            new FlexibleBooleanJsonConverter(),
        },
    };

    public static AppSettingsDocument Deserialize(string json)
    {
        var config = JsonSerializer.Deserialize<AppSettingsDocument>(json, JsonOptions);
        if (config is null)
        {
            throw new JsonException("配置文件内容为空，或根节点不是 JSON 对象。");
        }

        return config;
    }

    public static string Serialize(AppSettingsDocument config)
    {
        return JsonSerializer.Serialize(config, JsonOptions) + Environment.NewLine;
    }

    public static string? LoadEmbeddedTemplate()
    {
        var assembly = typeof(AppSettingsFile).Assembly;
        using var stream = assembly.GetManifestResourceStream("LiveRecorder.Config.DefaultAppSettings.json");
        if (stream is null)
        {
            return null;
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
