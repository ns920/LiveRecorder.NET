using Microsoft.Extensions.Configuration;
using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace LiveRecorder.NET.Plugins.OneTime
{
    public static class TwitcastingAuthHelper
    {
        public static (string TcId, string TcSs) ResolveCredentials(
            IConfiguration configuration,
            string? overrideTcId = null,
            string? overrideTcSs = null)
        {
            var accounts = configuration.GetSection("accounts");
            var globalId = accounts.GetValue<string>("twitcasting_username")?.Trim() ?? string.Empty;
            var globalSs = accounts.GetValue<string>("twitcasting_token") ?? string.Empty;

            var tcId = !string.IsNullOrWhiteSpace(overrideTcId) ? overrideTcId.Trim() : globalId;
            var tcSs = !string.IsNullOrEmpty(overrideTcSs) ? overrideTcSs : globalSs;
            return (tcId, tcSs);
        }

        public static string BuildCookieHeader(string? tcId, string? tcSs, string? extraCookie = null)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(tcId) && !string.IsNullOrWhiteSpace(tcSs))
            {
                parts.Add($"tc_id={tcId.Trim()}");
                parts.Add($"tc_ss={tcSs.Trim()}");
            }

            if (!string.IsNullOrWhiteSpace(extraCookie))
            {
                parts.Add(extraCookie.Trim().TrimEnd(';'));
            }

            return string.Join("; ", parts);
        }

        public static List<string> GetQualityKeys(string? quality)
        {
            var normalized = quality?.Trim().ToLowerInvariant() ?? "high";
            return normalized switch
            {
                "medium" => new List<string> { "mobilesource", "medium", "base" },
                "low" => new List<string> { "base", "low" },
                _ => new List<string> { "main", "high", "mobilesource", "base" }
            };
        }

        public static string CalculatePasswordHash(string password)
        {
            using var md5 = MD5.Create();
            var inputBytes = Encoding.UTF8.GetBytes(password);
            var hashBytes = md5.ComputeHash(inputBytes);
            var sb = new StringBuilder(hashBytes.Length * 2);
            foreach (var b in hashBytes)
            {
                sb.Append(b.ToString("x2"));
            }
            return sb.ToString();
        }
    }
}
