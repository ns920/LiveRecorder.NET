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

    [JsonPropertyName("discord_token")]
    public string? DiscordToken { get; set; }

    [JsonPropertyName("discord_userid")]
    public string? DiscordUserId { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalSettings { get; set; }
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
