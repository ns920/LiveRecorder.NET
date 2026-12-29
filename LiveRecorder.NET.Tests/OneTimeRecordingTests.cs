using LiveRecorder.NET.Data;
using LiveRecorder.NET.Models.OneTime;
using LiveRecorder.NET.Plugins.OneTime;
using LiveRecorder.NET.Services.Recording;
using LiveRecorder.NET.Services.Singleton;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace LiveRecorder.NET.Tests;

public class OneTimeRecordingTests
{
    [Fact]
    public void M3u8Parser_MasterPlaylist_SelectsQualityAndSeparateAudio()
    {
        const string master = """
            #EXTM3U
            #EXT-X-MEDIA:TYPE=AUDIO,GROUP-ID="aud-hi",NAME="Main",DEFAULT=YES,AUTOSELECT=YES,URI="audio/main.m3u8"
            #EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360,AUDIO="aud-hi"
            low/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=2500000,RESOLUTION=1280x720,AUDIO="aud-hi"
            mid/index.m3u8
            #EXT-X-STREAM-INF:BANDWIDTH=6000000,RESOLUTION=1920x1080,AUDIO="aud-hi"
            high/index.m3u8
            """;

        var parsed = M3u8Parser.Parse(master, new Uri("https://cdn.example.com/live/master.m3u8"));
        Assert.True(parsed.IsMaster);
        Assert.Equal(3, parsed.Variants.Count);

        var high = parsed.SelectVariant("high");
        Assert.NotNull(high);
        Assert.Equal(1080, high!.Height);
        Assert.Equal("https://cdn.example.com/live/high/index.m3u8", high.Uri.AbsoluteUri);

        var low = parsed.SelectVariant("low");
        Assert.NotNull(low);
        Assert.Equal(360, low!.Height);

        var audio = parsed.SelectAudioRendition(high);
        Assert.NotNull(audio);
        Assert.Equal("https://cdn.example.com/live/audio/main.m3u8", audio!.Uri!.AbsoluteUri);
    }

    [Fact]
    public void M3u8Parser_DetectsWidevineDrm()
    {
        const string media = """
            #EXTM3U
            #EXT-X-TARGETDURATION:4
            #EXT-X-KEY:METHOD=SAMPLE-AES,URI="data:text/plain;base64,AAAA",KEYFORMAT="urn:uuid:edef8ba9-79d6-4ace-a3c8-27dcd51d21ed"
            #EXTINF:4.0,
            seg0.m4s
            #EXT-X-ENDLIST
            """;

        var parsed = M3u8Parser.Parse(media, new Uri("https://cdn.example.com/drm/index.m3u8"));
        Assert.True(parsed.IsDrmProtected);
        Assert.Contains("DRM", parsed.DrmReason);
    }

    [Fact]
    public void TwitcastingPremier_ParsesUrlsAndOverridesCredentials()
    {
        var (ch1, m1) = TwitcastingPremierProvider.ParseTargetUrl("https://twitcasting.tv/c:artist_01/movie/812345678");
        Assert.Equal("c:artist_01", ch1);
        Assert.Equal("812345678", m1);

        var (ch2, m2) = TwitcastingPremierProvider.ParseTargetUrl("https://twitcasting.tv/c:artist_01/shopcart/998877");
        Assert.Equal("c:artist_01", ch2);
        Assert.Null(m2);

        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["accounts:twitcasting_username"] = "global_id",
                ["accounts:twitcasting_token"] = "global_ss",
            })
            .Build();

        var inherited = TwitcastingAuthHelper.ResolveCredentials(cfg);
        Assert.Equal(("global_id", "global_ss"), inherited);

        var overridden = TwitcastingAuthHelper.ResolveCredentials(cfg, "sub_id", "sub_ss");
        Assert.Equal(("sub_id", "sub_ss"), overridden);
    }

    [Fact]
    public void ZaikoMetadataExtractor_ParsesVueMetaAndJwtExpiration()
    {
        // Build a synthetic JWT with exp = 1900000000
        var header = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\"}")).TrimEnd('=');
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"exp\":1900000000}")).TrimEnd('=');
        var jwt = $"{header}.{payload}.sig";

        var html = $$"""
            <html><head><title>Zaiko Test Concert</title></head>
            <body>
              <stream-page :stream-meta='{"status":"live","endpoint":"https://cdn.zaiko.io/hls/master.m3u8?token={{jwt}}"}'></stream-page>
            </body></html>
            """;

        var extracted = ZaikoMetadataExtractor.ExtractFromHtml(html, new Uri("https://zaiko.io/event/12345/stream/67890/abc"));
        Assert.False(extracted.LooksUnauthorized);
        Assert.Equal("67890", extracted.StreamId);
        Assert.Equal("live", extracted.RawStatus);
        Assert.NotNull(extracted.DirectM3u8Url);

        var exp = ZaikoMetadataExtractor.TryExtractExpiration(extracted.DirectM3u8Url);
        Assert.NotNull(exp);
        Assert.Equal(1900000000L, exp!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task NativeHlsRecorder_VodAes128AndLiveTokenRefresh_WorkEndToEnd()
    {
        var port = GetFreeTcpPort();
        var baseUrl = $"http://127.0.0.1:{port}/";
        var key = RandomNumberGenerator.GetBytes(16);
        var plain0 = Encoding.UTF8.GetBytes("SEGMENT-ZERO-PAYLOAD-1234567890");
        var plain1 = Encoding.UTF8.GetBytes("SEGMENT-ONE-PAYLOAD-ABCDEFGHIJ");
        var plain2 = Encoding.UTF8.GetBytes("SEGMENT-TWO-PAYLOAD-KLMNOPQRST");

        var livePollCount = 0;
        var refreshCalls = 0;

        using var listener = new HttpListener();
        listener.Prefixes.Add(baseUrl);
        listener.Start();

        using var serverCts = new CancellationTokenSource();
        var serverTask = Task.Run(async () =>
        {
            while (!serverCts.IsCancellationRequested)
            {
                HttpListenerContext ctx;
                try
                {
                    ctx = await listener.GetContextAsync();
                }
                catch
                {
                    break;
                }

                var path = ctx.Request.Url!.AbsolutePath;
                var query = ctx.Request.Url.Query;

                if (path == "/vod/key.bin")
                {
                    await WriteBytes(ctx.Response, 200, key);
                }
                else if (path == "/vod/index.m3u8")
                {
                    var m3u8 = """
                        #EXTM3U
                        #EXT-X-VERSION:3
                        #EXT-X-TARGETDURATION:2
                        #EXT-X-MEDIA-SEQUENCE:0
                        #EXT-X-PLAYLIST-TYPE:VOD
                        #EXT-X-KEY:METHOD=AES-128,URI="key.bin"
                        #EXTINF:2.0,
                        seg0.ts
                        #EXTINF:2.0,
                        seg1.ts
                        #EXT-X-ENDLIST
                        """;
                    await WriteText(ctx.Response, 200, m3u8);
                }
                else if (path == "/vod/seg0.ts")
                {
                    await WriteBytes(ctx.Response, 200, EncryptAes128(plain0, key, 0));
                }
                else if (path == "/vod/seg1.ts")
                {
                    await WriteBytes(ctx.Response, 200, EncryptAes128(plain1, key, 1));
                }
                else if (path == "/live/index.m3u8")
                {
                    var poll = Interlocked.Increment(ref livePollCount);
                    // On 2nd poll, reject old token v1 with 403 to prove reactive refresh switches to v2!
                    if (poll >= 2 && query.Contains("token=v1"))
                    {
                        await WriteText(ctx.Response, 403, "Token expired");
                    }
                    else if (poll == 1)
                    {
                        var m3u8 = """
                            #EXTM3U
                            #EXT-X-TARGETDURATION:1
                            #EXT-X-MEDIA-SEQUENCE:10
                            #EXTINF:1.0,
                            seg10.ts
                            """;
                        await WriteText(ctx.Response, 200, m3u8);
                    }
                    else
                    {
                        var m3u8 = """
                            #EXTM3U
                            #EXT-X-TARGETDURATION:1
                            #EXT-X-MEDIA-SEQUENCE:10
                            #EXTINF:1.0,
                            seg10.ts
                            #EXTINF:1.0,
                            seg11.ts
                            #EXT-X-ENDLIST
                            """;
                        await WriteText(ctx.Response, 200, m3u8);
                    }
                }
                else if (path == "/live/seg10.ts")
                {
                    await WriteBytes(ctx.Response, 200, plain1);
                }
                else if (path == "/live/seg11.ts")
                {
                    await WriteBytes(ctx.Response, 200, plain2);
                }
                else
                {
                    await WriteText(ctx.Response, 404, "Not Found");
                }
            }
        }, serverCts.Token);

        var tempDir = Path.Combine(Path.GetTempPath(), "LiveRecorderTests_" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfg = new ConfigurationBuilder().Build();
            var recorder = new NativeHlsRecorderService(cfg, NullLogger<NativeHlsRecorderService>.Instance);

            // 1. Test VOD + AES-128 decryption
            var vodDir = Path.Combine(tempDir, "vod");
            var vodResult = await recorder.RecordAsync(new HlsRecordingRequest
            {
                TaskId = "vod-1",
                TaskName = "VodTest",
                PlaylistUrl = baseUrl + "vod/index.m3u8",
                WorkDirectory = vodDir,
                PartIndex = 1
            }, CancellationToken.None);

            Assert.Equal(RecordingStopReason.CompletedNormally, vodResult.Reason);
            Assert.Equal(2, vodResult.SegmentsDownloaded);
            var vodContent = await File.ReadAllBytesAsync(vodResult.OutputPath);
            Assert.Equal(plain0.Concat(plain1).ToArray(), vodContent);

            // 2. Test Live sliding window + 403 Token Refresh + #EXT-X-ENDLIST
            var liveDir = Path.Combine(tempDir, "live");
            var liveResult = await recorder.RecordAsync(new HlsRecordingRequest
            {
                TaskId = "live-1",
                TaskName = "LiveRefreshTest",
                PlaylistUrl = baseUrl + "live/index.m3u8?token=v1",
                WorkDirectory = liveDir,
                PartIndex = 1,
                TokenRefreshSeconds = 600,
                RefreshStreamAsync = (_, _) =>
                {
                    Interlocked.Increment(ref refreshCalls);
                    return Task.FromResult<OneTimeProbeResult?>(new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.Live,
                        Protocol = StreamProtocol.Hls,
                        StreamUrl = baseUrl + "live/index.m3u8?token=v2"
                    });
                }
            }, CancellationToken.None);

            Assert.Equal(RecordingStopReason.CompletedNormally, liveResult.Reason);
            Assert.True(refreshCalls >= 1);
            Assert.Equal(2, liveResult.SegmentsDownloaded);
            var liveContent = await File.ReadAllBytesAsync(liveResult.OutputPath);
            Assert.Equal(plain1.Concat(plain2).ToArray(), liveContent);
        }
        finally
        {
            serverCts.Cancel();
            listener.Stop();
            await Task.WhenAny(serverTask, Task.Delay(1000));
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task OneTimeTaskStore_PersistsCompletedStateAcrossContexts()
    {
        SQLitePCL.Batteries.Init();
        var dbPath = Path.Combine(Path.GetTempPath(), $"recorder_test_{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<RecorderDbContext>()
                .UseSqlite($"Data Source={dbPath};")
                .Options;

            var factory = new SimpleDbFactory(options);
            var store = new OneTimeTaskStore(factory, NullLogger<OneTimeTaskStore>.Instance);
            store.Initialize();

            var task = new OneTimeTaskOptions
            {
                Id = "zaiko-unit-1",
                Type = "zaiko",
                Name = "UnitConcert",
                Url = "https://zaiko.io/event/1/stream/2/hash"
            };

            var record = await store.GetOrCreateAsync(task);
            Assert.Equal(OneTimeTaskStatus.Pending, record.Status);

            record.Status = OneTimeTaskStatus.Completed;
            record.RecordedMode = "Live";
            record.FinalOutputPath = "C:/out/UnitConcert.mp4";
            record.FinalFileSizeBytes = 123456;
            await store.SaveAsync(record);

            var reloaded = await store.GetAsync("zaiko-unit-1");
            Assert.NotNull(reloaded);
            Assert.Equal(OneTimeTaskStatus.Completed, reloaded!.Status);
            Assert.Equal("Live", reloaded.RecordedMode);
            Assert.Equal("C:/out/UnitConcert.mp4", reloaded.FinalOutputPath);
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath))
            {
                File.Delete(dbPath);
            }
        }
    }

    private static byte[] EncryptAes128(byte[] plain, byte[] key, long sequence)
    {
        var iv = new byte[16];
        var seqBytes = BitConverter.GetBytes((ulong)sequence);
        if (BitConverter.IsLittleEndian) Array.Reverse(seqBytes);
        Buffer.BlockCopy(seqBytes, 0, iv, 8, 8);

        using var aes = Aes.Create();
        aes.KeySize = 128;
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        aes.Key = key;
        aes.IV = iv;
        using var enc = aes.CreateEncryptor();
        return enc.TransformFinalBlock(plain, 0, plain.Length);
    }

    private static int GetFreeTcpPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static async Task WriteText(HttpListenerResponse response, int status, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        await WriteBytes(response, status, bytes);
    }

    private static async Task WriteBytes(HttpListenerResponse response, int status, byte[] bytes)
    {
        response.StatusCode = status;
        response.ContentLength64 = bytes.Length;
        await response.OutputStream.WriteAsync(bytes);
        response.OutputStream.Close();
    }

    private sealed class SimpleDbFactory : IDbContextFactory<RecorderDbContext>
    {
        private readonly DbContextOptions<RecorderDbContext> _options;
        public SimpleDbFactory(DbContextOptions<RecorderDbContext> options) => _options = options;
        public RecorderDbContext CreateDbContext() => new(_options);
    }
}
