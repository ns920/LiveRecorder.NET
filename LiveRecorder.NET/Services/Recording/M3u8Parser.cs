using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace LiveRecorder.NET.Services.Recording
{
    public sealed class M3u8Playlist
    {
        public bool IsMaster { get; init; }
        public Uri BaseUri { get; init; } = null!;
        public List<M3u8Variant> Variants { get; } = new();
        public List<M3u8MediaRendition> MediaRenditions { get; } = new();

        public double TargetDuration { get; set; } = 4.0;
        public long MediaSequence { get; set; }
        public bool IsEndList { get; set; }
        public string? PlaylistType { get; set; }
        public bool IsDrmProtected { get; set; }
        public string? DrmReason { get; set; }
        public List<M3u8Segment> Segments { get; } = new();

        public bool IsVod =>
            IsEndList ||
            string.Equals(PlaylistType, "VOD", StringComparison.OrdinalIgnoreCase);

        public M3u8Variant? SelectVariant(string quality)
        {
            if (Variants.Count == 0)
            {
                return null;
            }

            var ordered = Variants
                .OrderByDescending(v => v.Height)
                .ThenByDescending(v => v.Bandwidth)
                .ToList();

            var normalized = quality?.Trim().ToLowerInvariant() ?? "high";
            return normalized switch
            {
                "low" => ordered[^1],
                "medium" => ordered[ordered.Count / 2],
                _ => ordered[0]
            };
        }

        public M3u8MediaRendition? SelectAudioRendition(M3u8Variant variant)
        {
            if (string.IsNullOrWhiteSpace(variant.AudioGroupId))
            {
                return null;
            }

            var candidates = MediaRenditions
                .Where(r =>
                    string.Equals(r.Type, "AUDIO", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(r.GroupId, variant.AudioGroupId, StringComparison.Ordinal) &&
                    r.Uri != null)
                .ToList();

            if (candidates.Count == 0)
            {
                return null;
            }

            return candidates.FirstOrDefault(c => c.IsDefault)
                ?? candidates.FirstOrDefault(c => c.AutoSelect)
                ?? candidates[0];
        }
    }

    public sealed class M3u8Variant
    {
        public Uri Uri { get; init; } = null!;
        public long Bandwidth { get; init; }
        public int Width { get; init; }
        public int Height { get; init; }
        public string? Codecs { get; init; }
        public string? AudioGroupId { get; init; }
    }

    public sealed class M3u8MediaRendition
    {
        public string Type { get; init; } = string.Empty;
        public string GroupId { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public bool IsDefault { get; init; }
        public bool AutoSelect { get; init; }
        public Uri? Uri { get; init; }
    }

    public sealed class M3u8KeyInfo
    {
        public string Method { get; init; } = "NONE";
        public Uri? Uri { get; init; }
        public byte[]? Iv { get; init; }
        public string? KeyFormat { get; init; }
    }

    public sealed class M3u8ByteRange
    {
        public long Length { get; init; }
        public long? Offset { get; init; }
    }

    public sealed class M3u8Segment
    {
        public long Sequence { get; init; }
        public Uri Uri { get; init; } = null!;
        public double Duration { get; init; }
        public bool Discontinuity { get; init; }
        public Uri? InitMapUri { get; init; }
        public M3u8ByteRange? InitMapByteRange { get; init; }
        public M3u8KeyInfo? Key { get; init; }
        public M3u8ByteRange? ByteRange { get; init; }
    }

    /// <summary>
    /// 原生 RFC 8216 M3U8 清单解析器（支持 Master/Media、画质选择、独立音轨、AES-128、fMP4 Map 与 DRM 检测）。
    /// </summary>
    public static class M3u8Parser
    {
        private static readonly Regex AttributeRegex = new(
            @"([A-Z0-9\-]+)=(?:""([^""]*)""|([^,]*))",
            RegexOptions.Compiled);

        public static M3u8Playlist Parse(string content, Uri baseUri)
        {
            var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var isMaster = lines.Any(l => l.StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase));

            var playlist = new M3u8Playlist
            {
                IsMaster = isMaster,
                BaseUri = baseUri
            };

            if (isMaster)
            {
                ParseMaster(lines, baseUri, playlist);
            }
            else
            {
                ParseMedia(lines, baseUri, playlist);
            }

            return playlist;
        }

        private static void ParseMaster(string[] lines, Uri baseUri, M3u8Playlist playlist)
        {
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (string.IsNullOrEmpty(line))
                {
                    continue;
                }

                if (line.StartsWith("#EXT-X-MEDIA:", StringComparison.OrdinalIgnoreCase))
                {
                    var attrs = ParseAttributes(line["#EXT-X-MEDIA:".Length..]);
                    attrs.TryGetValue("TYPE", out var type);
                    attrs.TryGetValue("GROUP-ID", out var groupId);
                    attrs.TryGetValue("NAME", out var name);
                    attrs.TryGetValue("DEFAULT", out var isDefault);
                    attrs.TryGetValue("AUTOSELECT", out var autoSelect);
                    attrs.TryGetValue("URI", out var uriText);

                    playlist.MediaRenditions.Add(new M3u8MediaRendition
                    {
                        Type = type ?? string.Empty,
                        GroupId = groupId ?? string.Empty,
                        Name = name ?? string.Empty,
                        IsDefault = string.Equals(isDefault, "YES", StringComparison.OrdinalIgnoreCase),
                        AutoSelect = string.Equals(autoSelect, "YES", StringComparison.OrdinalIgnoreCase),
                        Uri = string.IsNullOrWhiteSpace(uriText) ? null : ResolveUri(baseUri, uriText)
                    });
                }
                else if (line.StartsWith("#EXT-X-STREAM-INF:", StringComparison.OrdinalIgnoreCase))
                {
                    var attrs = ParseAttributes(line["#EXT-X-STREAM-INF:".Length..]);
                    var nextUriLine = FindNextNonCommentLine(lines, ref i);
                    if (string.IsNullOrWhiteSpace(nextUriLine))
                    {
                        continue;
                    }

                    long bandwidth = 0;
                    if (attrs.TryGetValue("BANDWIDTH", out var bwText))
                    {
                        long.TryParse(bwText, NumberStyles.Integer, CultureInfo.InvariantCulture, out bandwidth);
                    }

                    int width = 0, height = 0;
                    if (attrs.TryGetValue("RESOLUTION", out var resText))
                    {
                        var parts = resText.Split('x', 'X');
                        if (parts.Length == 2)
                        {
                            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out width);
                            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out height);
                        }
                    }

                    attrs.TryGetValue("CODECS", out var codecs);
                    attrs.TryGetValue("AUDIO", out var audioGroup);

                    playlist.Variants.Add(new M3u8Variant
                    {
                        Uri = ResolveUri(baseUri, nextUriLine),
                        Bandwidth = bandwidth,
                        Width = width,
                        Height = height,
                        Codecs = codecs,
                        AudioGroupId = audioGroup
                    });
                }
            }
        }

        private static void ParseMedia(string[] lines, Uri baseUri, M3u8Playlist playlist)
        {
            long currentSeq = 0;
            bool hasSeq = false;
            double pendingDuration = 0;
            bool pendingDiscontinuity = false;
            M3u8KeyInfo? currentKey = null;
            Uri? currentMapUri = null;
            M3u8ByteRange? currentMapRange = null;
            M3u8ByteRange? pendingByteRange = null;
            long lastByteRangeEnd = 0;

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].Trim();
                if (string.IsNullOrEmpty(line))
                {
                    continue;
                }

                if (line.StartsWith("#EXT-X-TARGETDURATION:", StringComparison.OrdinalIgnoreCase))
                {
                    var val = line["#EXT-X-TARGETDURATION:".Length..].Trim();
                    if (double.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out var td) && td > 0)
                    {
                        playlist.TargetDuration = td;
                    }
                }
                else if (line.StartsWith("#EXT-X-MEDIA-SEQUENCE:", StringComparison.OrdinalIgnoreCase))
                {
                    var val = line["#EXT-X-MEDIA-SEQUENCE:".Length..].Trim();
                    if (long.TryParse(val, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seq))
                    {
                        playlist.MediaSequence = seq;
                        if (!hasSeq)
                        {
                            currentSeq = seq;
                            hasSeq = true;
                        }
                    }
                }
                else if (line.StartsWith("#EXT-X-PLAYLIST-TYPE:", StringComparison.OrdinalIgnoreCase))
                {
                    playlist.PlaylistType = line["#EXT-X-PLAYLIST-TYPE:".Length..].Trim();
                }
                else if (line.Equals("#EXT-X-ENDLIST", StringComparison.OrdinalIgnoreCase))
                {
                    playlist.IsEndList = true;
                }
                else if (line.Equals("#EXT-X-DISCONTINUITY", StringComparison.OrdinalIgnoreCase))
                {
                    pendingDiscontinuity = true;
                }
                else if (line.StartsWith("#EXT-X-MAP:", StringComparison.OrdinalIgnoreCase))
                {
                    var attrs = ParseAttributes(line["#EXT-X-MAP:".Length..]);
                    if (attrs.TryGetValue("URI", out var mapUri) && !string.IsNullOrWhiteSpace(mapUri))
                    {
                        currentMapUri = ResolveUri(baseUri, mapUri);
                    }
                    if (attrs.TryGetValue("BYTERANGE", out var rangeText))
                    {
                        currentMapRange = ParseByteRange(rangeText, 0);
                    }
                    else
                    {
                        currentMapRange = null;
                    }
                }
                else if (line.StartsWith("#EXT-X-KEY:", StringComparison.OrdinalIgnoreCase) ||
                         line.StartsWith("#EXT-X-SESSION-KEY:", StringComparison.OrdinalIgnoreCase))
                {
                    var colonIndex = line.IndexOf(':');
                    var attrs = ParseAttributes(line[(colonIndex + 1)..]);
                    attrs.TryGetValue("METHOD", out var method);
                    attrs.TryGetValue("URI", out var keyUri);
                    attrs.TryGetValue("IV", out var ivHex);
                    attrs.TryGetValue("KEYFORMAT", out var keyFormat);

                    method = (method ?? "NONE").Trim().ToUpperInvariant();

                    if (IsDrmKey(method, keyFormat, keyUri))
                    {
                        playlist.IsDrmProtected = true;
                        playlist.DrmReason = $"检测到受 DRM 保护的流 (METHOD={method}, KEYFORMAT={keyFormat ?? "unknown"})";
                    }

                    if (method == "NONE")
                    {
                        currentKey = null;
                    }
                    else
                    {
                        currentKey = new M3u8KeyInfo
                        {
                            Method = method,
                            Uri = string.IsNullOrWhiteSpace(keyUri) ? null : ResolveUri(baseUri, keyUri),
                            Iv = ParseHexIv(ivHex),
                            KeyFormat = keyFormat
                        };
                    }
                }
                else if (line.StartsWith("#EXT-X-BYTERANGE:", StringComparison.OrdinalIgnoreCase))
                {
                    var rangeText = line["#EXT-X-BYTERANGE:".Length..].Trim();
                    pendingByteRange = ParseByteRange(rangeText, lastByteRangeEnd);
                    if (pendingByteRange != null)
                    {
                        lastByteRangeEnd = (pendingByteRange.Offset ?? lastByteRangeEnd) + pendingByteRange.Length;
                    }
                }
                else if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
                {
                    var body = line["#EXTINF:".Length..];
                    var comma = body.IndexOf(',');
                    var durationStr = (comma >= 0 ? body[..comma] : body).Trim();
                    double.TryParse(durationStr, NumberStyles.Float, CultureInfo.InvariantCulture, out pendingDuration);
                }
                else if (!line.StartsWith('#'))
                {
                    var segmentUri = ResolveUri(baseUri, line);
                    playlist.Segments.Add(new M3u8Segment
                    {
                        Sequence = currentSeq++,
                        Uri = segmentUri,
                        Duration = pendingDuration > 0 ? pendingDuration : playlist.TargetDuration,
                        Discontinuity = pendingDiscontinuity,
                        InitMapUri = currentMapUri,
                        InitMapByteRange = currentMapRange,
                        Key = currentKey,
                        ByteRange = pendingByteRange
                    });

                    pendingDuration = 0;
                    pendingDiscontinuity = false;
                    pendingByteRange = null;
                }
            }
        }

        private static bool IsDrmKey(string method, string? keyFormat, string? keyUri)
        {
            if (method.StartsWith("SAMPLE-AES", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (!string.IsNullOrWhiteSpace(keyFormat))
            {
                var kf = keyFormat.ToLowerInvariant();
                if (kf.Contains("widevine") ||
                    kf.Contains("edef8ba9-79d6-4ace-a3c8-27dcd51d21ed") ||
                    kf.Contains("fairplay") ||
                    kf.Contains("streamingkeydelivery") ||
                    kf.Contains("playready") ||
                    kf.Contains("9a04f079-9840-4286-ab92-e65be0885f95"))
                {
                    return true;
                }
            }

            if (!string.IsNullOrWhiteSpace(keyUri) &&
                keyUri.StartsWith("skd://", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }

        private static Dictionary<string, string> ParseAttributes(string text)
        {
            var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in AttributeRegex.Matches(text))
            {
                var key = match.Groups[1].Value;
                var value = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
                dict[key] = value.Trim();
            }
            return dict;
        }

        private static string? FindNextNonCommentLine(string[] lines, ref int index)
        {
            for (var j = index + 1; j < lines.Length; j++)
            {
                var candidate = lines[j].Trim();
                if (string.IsNullOrEmpty(candidate) || candidate.StartsWith('#'))
                {
                    continue;
                }
                index = j;
                return candidate;
            }
            return null;
        }

        private static M3u8ByteRange? ParseByteRange(string text, long fallbackOffset)
        {
            var parts = text.Split('@');
            if (!long.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var length))
            {
                return null;
            }

            long offset = fallbackOffset;
            if (parts.Length > 1 && long.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedOffset))
            {
                offset = parsedOffset;
            }

            return new M3u8ByteRange { Length = length, Offset = offset };
        }

        private static byte[]? ParseHexIv(string? ivHex)
        {
            if (string.IsNullOrWhiteSpace(ivHex))
            {
                return null;
            }

            var hex = ivHex.Trim();
            if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            {
                hex = hex[2..];
            }

            hex = hex.PadLeft(32, '0');
            if (hex.Length != 32)
            {
                return null;
            }

            try
            {
                return Convert.FromHexString(hex);
            }
            catch
            {
                return null;
            }
        }

        private static Uri ResolveUri(Uri baseUri, string relativeOrAbsolute)
        {
            if (Uri.TryCreate(relativeOrAbsolute, UriKind.Absolute, out var absolute))
            {
                return absolute;
            }

            return new Uri(baseUri, relativeOrAbsolute);
        }
    }
}
