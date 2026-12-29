using FFMpegCore;
using LiveRecorder.NET.Models.OneTime;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LiveRecorder.NET.Services.Singleton
{
    /// <summary>
    /// 使用本地 FFmpeg（FFMpegCore）对原生录制的单段或多段文件进行无损封装与合并，产出唯一最终 MP4。
    /// </summary>
    public class PostProcessService
    {
        private readonly ILogger<PostProcessService> _logger;

        public PostProcessService(ILogger<PostProcessService> logger)
        {
            _logger = logger;
        }

        public async Task<PostProcessResult> FinalizeAsync(
            IReadOnlyList<RecordedPartInfo> parts,
            string finalOutputPath,
            bool keepRawSegments,
            CancellationToken cancellationToken)
        {
            var validParts = parts
                .Where(p => !string.IsNullOrWhiteSpace(p.VideoPath) && File.Exists(p.VideoPath) && new FileInfo(p.VideoPath).Length > 0)
                .ToList();

            if (validParts.Count == 0)
            {
                return new PostProcessResult
                {
                    Success = false,
                    ErrorMessage = "没有可用于封装的有效录制分段文件"
                };
            }

            var outputDir = Path.GetDirectoryName(finalOutputPath);
            if (!string.IsNullOrWhiteSpace(outputDir))
            {
                Directory.CreateDirectory(outputDir);
            }

            var tempOutputPath = finalOutputPath + ".muxing.mp4";
            var workDir = Path.GetDirectoryName(validParts[0].VideoPath) ?? outputDir ?? AppDomain.CurrentDomain.BaseDirectory;
            var intermediateFiles = new List<string>();

            try
            {
                // 如果存在音视频分离的分段，先把单段音视频合流为临时 mp4，再统一封装/拼接
                var normalizedInputs = new List<string>();
                for (var i = 0; i < validParts.Count; i++)
                {
                    var part = validParts[i];
                    if (!string.IsNullOrWhiteSpace(part.AudioPath) &&
                        File.Exists(part.AudioPath) &&
                        new FileInfo(part.AudioPath).Length > 0)
                    {
                        var muxedPartPath = Path.Combine(workDir, $"muxed_part_{i + 1:D2}.mp4");
                        intermediateFiles.Add(muxedPartPath);

                        _logger.LogInformation("正在无损合流第 {Index} 段音视频轨道: {Video} + {Audio}", i + 1, Path.GetFileName(part.VideoPath), Path.GetFileName(part.AudioPath));
                        var ok = await FFMpegArguments
                            .FromFileInput(part.VideoPath)
                            .AddFileInput(part.AudioPath)
                            .OutputToFile(muxedPartPath, true, options => options
                                .WithCopyCodec()
                                .WithFastStart()
                                .ForceFormat("mp4"))
                            .CancellableThrough(cancellationToken)
                            .ProcessAsynchronously();

                        if (!ok || !File.Exists(muxedPartPath) || new FileInfo(muxedPartPath).Length == 0)
                        {
                            return new PostProcessResult
                            {
                                Success = false,
                                ErrorMessage = $"第 {i + 1} 段音视频合流失败"
                            };
                        }

                        normalizedInputs.Add(muxedPartPath);
                    }
                    else
                    {
                        normalizedInputs.Add(part.VideoPath);
                    }
                }

                if (normalizedInputs.Count == 1)
                {
                    var singleInput = normalizedInputs[0];
                    _logger.LogInformation("正在无损封装单段录制文件为 MP4: {Input} -> {Output}", singleInput, finalOutputPath);

                    var ok = await RemuxSingleAsync(singleInput, tempOutputPath, cancellationToken);
                    if (!ok)
                    {
                        return new PostProcessResult
                        {
                            Success = false,
                            ErrorMessage = "FFmpeg 单段无损封装失败"
                        };
                    }
                }
                else
                {
                    var concatListPath = Path.Combine(workDir, "concat_list.txt");
                    intermediateFiles.Add(concatListPath);

                    var sb = new StringBuilder();
                    foreach (var input in normalizedInputs)
                    {
                        var escaped = Path.GetFullPath(input).Replace("'", "'\\''");
                        sb.AppendLine($"file '{escaped}'");
                    }
                    await File.WriteAllTextAsync(concatListPath, sb.ToString(), new UTF8Encoding(false), cancellationToken);

                    _logger.LogInformation("正在无损拼接 {Count} 个分段为唯一 MP4: {Output}", normalizedInputs.Count, finalOutputPath);
                    var ok = await FFMpegArguments
                        .FromFileInput(concatListPath, verifyExists: true, options => options
                            .ForceFormat("concat")
                            .WithCustomArgument("-safe 0"))
                        .OutputToFile(tempOutputPath, true, options => options
                            .WithCopyCodec()
                            .WithFastStart()
                            .ForceFormat("mp4"))
                        .CancellableThrough(cancellationToken)
                        .ProcessAsynchronously();

                    if (!ok)
                    {
                        return new PostProcessResult
                        {
                            Success = false,
                            ErrorMessage = "FFmpeg 多段无损拼接失败"
                        };
                    }
                }

                if (!File.Exists(tempOutputPath) || new FileInfo(tempOutputPath).Length == 0)
                {
                    return new PostProcessResult
                    {
                        Success = false,
                        ErrorMessage = "封装后的 MP4 文件不存在或为空"
                    };
                }

                if (File.Exists(finalOutputPath))
                {
                    File.Delete(finalOutputPath);
                }
                File.Move(tempOutputPath, finalOutputPath);

                var finalInfo = new FileInfo(finalOutputPath);
                var durationSeconds = await TryProbeDurationSecondsAsync(finalOutputPath, validParts);

                if (!keepRawSegments)
                {
                    CleanupRawFiles(validParts, intermediateFiles, workDir);
                }
                else
                {
                    CleanupIntermediateFiles(intermediateFiles);
                }

                _logger.LogInformation(
                    "后处理完成: {Path} ({SizeMB:F2} MB, 时长约 {Duration}s)",
                    finalOutputPath,
                    finalInfo.Length / (1024.0 * 1024.0),
                    durationSeconds);

                return new PostProcessResult
                {
                    Success = true,
                    FinalOutputPath = finalOutputPath,
                    FileSizeBytes = finalInfo.Length,
                    DurationSeconds = durationSeconds
                };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "后处理封装/合并失败: {Output}", finalOutputPath);
                return new PostProcessResult
                {
                    Success = false,
                    ErrorMessage = $"后处理异常: {ex.Message}"
                };
            }
            finally
            {
                try
                {
                    if (File.Exists(tempOutputPath))
                    {
                        File.Delete(tempOutputPath);
                    }
                }
                catch
                {
                    // 忽略临时文件清理异常
                }
            }
        }

        private async Task<bool> RemuxSingleAsync(string inputPath, string outputPath, CancellationToken cancellationToken)
        {
            var isTs = string.Equals(Path.GetExtension(inputPath), ".ts", StringComparison.OrdinalIgnoreCase);

            try
            {
                var ok = await FFMpegArguments
                    .FromFileInput(inputPath)
                    .OutputToFile(outputPath, true, options =>
                    {
                        options.WithCopyCodec().WithFastStart().ForceFormat("mp4");
                        if (isTs)
                        {
                            options.WithCustomArgument("-bsf:a aac_adtstoasc");
                        }
                    })
                    .CancellableThrough(cancellationToken)
                    .ProcessAsynchronously();

                if (ok && File.Exists(outputPath) && new FileInfo(outputPath).Length > 0)
                {
                    return true;
                }
            }
            catch (Exception ex) when (isTs)
            {
                _logger.LogWarning(ex, "带 aac_adtstoasc 封装 TS 失败，尝试普通无损封装回退");
            }

            // 回退不带 bitstream filter（例如非 AAC 音轨或无音轨）
            return await FFMpegArguments
                .FromFileInput(inputPath)
                .OutputToFile(outputPath, true, options => options
                    .WithCopyCodec()
                    .WithFastStart()
                    .ForceFormat("mp4"))
                .CancellableThrough(cancellationToken)
                .ProcessAsynchronously();
        }

        private async Task<int> TryProbeDurationSecondsAsync(string finalOutputPath, List<RecordedPartInfo> validParts)
        {
            try
            {
                var mediaInfo = await FFProbe.AnalyseAsync(finalOutputPath);
                if (mediaInfo.Duration.TotalSeconds > 0)
                {
                    return (int)Math.Round(mediaInfo.Duration.TotalSeconds);
                }
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "FFProbe 读取时长失败（若未安装 ffprobe 可忽略），回退使用录制统计时长");
            }

            return (int)Math.Round(validParts.Sum(p => p.DurationSeconds));
        }

        private void CleanupIntermediateFiles(List<string> intermediateFiles)
        {
            foreach (var file in intermediateFiles)
            {
                try
                {
                    if (File.Exists(file))
                    {
                        File.Delete(file);
                    }
                }
                catch
                {
                    // 忽略清理异常
                }
            }
        }

        private void CleanupRawFiles(List<RecordedPartInfo> parts, List<string> intermediateFiles, string workDir)
        {
            CleanupIntermediateFiles(intermediateFiles);

            foreach (var part in parts)
            {
                try
                {
                    if (File.Exists(part.VideoPath))
                    {
                        File.Delete(part.VideoPath);
                    }
                    if (!string.IsNullOrWhiteSpace(part.AudioPath) && File.Exists(part.AudioPath))
                    {
                        File.Delete(part.AudioPath);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "清理临时分段文件失败: {File}", part.VideoPath);
                }
            }

            try
            {
                var vodChunksDir = Path.Combine(workDir, "vod_chunks");
                if (Directory.Exists(vodChunksDir))
                {
                    Directory.Delete(vodChunksDir, recursive: true);
                }

                if (Directory.Exists(workDir) && !Directory.EnumerateFileSystemEntries(workDir).Any())
                {
                    Directory.Delete(workDir, recursive: false);
                }
            }
            catch
            {
                // 忽略清理异常
            }
        }
    }
}
