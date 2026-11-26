using System.Text.Json;
using System.Text.Json.Serialization;

namespace LiveRecorder.Config;

/// <summary>
/// 允许把 JSON 数字、true/false 读取为字符串。
/// 例如 accounts.discord_userid 直接写成数字时，主程序可以正常读取，
/// 配置工具也不应该因此拒绝整个配置文件。
/// </summary>
internal sealed class FlexibleStringJsonConverter : JsonConverter<string>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return reader.GetString();
            case JsonTokenType.Null:
                return null;
            case JsonTokenType.Number:
            case JsonTokenType.True:
            case JsonTokenType.False:
                using (var document = JsonDocument.ParseValue(ref reader))
                {
                    return document.RootElement.GetRawText();
                }
            default:
                throw new JsonException($"该配置项应为字符串，但实际是 {reader.TokenType}。");
        }
    }

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(value);
        }
    }
}

internal sealed class FlexibleBooleanJsonConverter : JsonConverter<bool>
{
    public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.True:
                return true;
            case JsonTokenType.False:
            case JsonTokenType.Null:
                return false;
            case JsonTokenType.String:
                return Parse(reader.GetString());
            case JsonTokenType.Number:
                using (var document = JsonDocument.ParseValue(ref reader))
                {
                    var root = document.RootElement;
                    if (root.TryGetInt64(out var integer))
                    {
                        return integer != 0;
                    }

                    return Math.Abs(root.GetDouble()) > double.Epsilon;
                }
            default:
                throw new JsonException($"该配置项应为布尔值，但实际是 {reader.TokenType}。");
        }
    }

    public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options)
    {
        writer.WriteBooleanValue(value);
    }

    private static bool Parse(string? value)
    {
        if (bool.TryParse(value, out var boolean))
        {
            return boolean;
        }

        return value?.Trim().ToLowerInvariant() switch
        {
            "1" or "yes" or "on" => true,
            "0" or "no" or "off" or "" or null => false,
            _ => throw new JsonException($"无法把“{value}”识别为布尔值。"),
        };
    }
}
