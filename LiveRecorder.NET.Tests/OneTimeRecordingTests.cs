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
    public void TwitcastingPremier_ParsesUrlsOverridesReversedBase64AndMultiPartVod()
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

        Assert.Equal(("global_id", "global_ss"), TwitcastingAuthHelper.ResolveCredentials(cfg));
        Assert.Equal(("sub_id", "sub_ss"), TwitcastingAuthHelper.ResolveCredentials(cfg, "sub_id", "sub_ss"));

        // Reversed Base64 multi-part data-movie-playlist (real TwitCasting format)
        const string playlistJson = """{"2":[{"source":{"url":"https://dl1.twitcasting.tv/tc.vod.v2/v1/streams/812345678.0.2/hls/master.m3u8"}},{"source":{"url":"https://dl1.twitcasting.tv/tc.vod.v2/v1/streams/812345678.1.2/hls/master.m3u8"}}]}""";
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(playlistJson));
        var reversedB64 = new string(b64.Reverse().ToArray());
        var htmlWithReversed = $"<video data-movie-playlist='{reversedB64}'></video>";

        var urls = TwitcastingPremierProvider.ExtractVodPlaylistUrls(htmlWithReversed, "high");
        Assert.Equal(2, urls.Count);
        Assert.EndsWith("/812345678.0.2/hls/master.m3u8", urls[0]);
        Assert.EndsWith("/812345678.1.2/hls/master.m3u8", urls[1]);

        // data-movie-url single manifest format
        var htmlWithDmu = """<div data-movie-url="https://dl2.twitcasting.tv/tc.vod.v2/v1/streams/999.0.2/hls/master.m3u8"></div>""";
        var dmuUrls = TwitcastingPremierProvider.ExtractVodPlaylistUrls(htmlWithDmu, "high");
        Assert.Single(dmuUrls);
        Assert.Equal("https://dl2.twitcasting.tv/tc.vod.v2/v1/streams/999.0.2/hls/master.m3u8", dmuUrls[0]);
    }

    [Fact]
    public void ZaikoMetadataExtractor_Parses2026InertiaThreeStepChainAndLegacyFallback()
    {
        // Step 0: e-ticket HTML -> stream URL
        const string eticketHtml = """<eticket :streams='[{"url":"https://zaiko.io/event/387059/stream/216509/172102"}]'></eticket>""";
        var resolvedStream = ZaikoMetadataExtractor.ExtractStreamUrlFromETicketHtml(
            eticketHtml,
            new Uri("https://zaiko.io/account/eticket/TZjMwMzQ2Y2EzMXwyMDIzMDYwNzEyMTMyNXw1MDViOWU2Mw=="));
        Assert.Equal("https://zaiko.io/event/387059/stream/216509/172102", resolvedStream);

        // Step 1 (2026 Inertia.js format): <script data-page="app"> -> props.streamAccess.videoSource
        const string streamPageHtml = """
            <html><body>
            <script type="application/json" data-page="app">
            {"component":"Event/Stream","props":{"event":{"name":"Zaiko 2026 Live"},"stream":{"start":{"iso":"2026-12-30T18:00:00+09:00"}},"streamAccess":{"videoSource":"https://live.zaiko.services/player/172102"}}}
            </script>
            </body></html>
            """;
        var pageInfo = ZaikoMetadataExtractor.ExtractStreamPageInfo(
            streamPageHtml,
            new Uri("https://zaiko.io/event/387059/stream/216509/172102"));
        Assert.Equal("387059", pageInfo.EventId);
        Assert.Equal("172102", pageInfo.StreamId);
        Assert.Equal("https://live.zaiko.services/player/172102", pageInfo.PlayerUrl);
        Assert.Equal("Zaiko 2026 Live", pageInfo.Title);

        // No-ticket redirect detection (/_buy/)
        var buyRedirect = ZaikoMetadataExtractor.ExtractStreamPageInfo("<html></html>", new Uri("https://zaiko.io/event/387059/_buy/123"));
        Assert.True(buyRedirect.LooksNoTicket);

        // 200 OK waiting page containing "チケットを購入" in header/nav with null videoSource MUST NOT false-positive as NoTicket!
        const string preOpenHtml = """
            <html><body>
            <a href="/buy">チケットを購入</a>
            <script type="application/json" data-page="app">
            {"component":"Event/Stream","props":{"event":{"name":"Smoothie seeds vol.2"},"stream":{"start":{"iso":"2027-01-09T12:30:00+09:00"}},"streamAccess":{"videoSource":null}}}
            </script>
            </body></html>
            """;
        var preOpenInfo = ZaikoMetadataExtractor.ExtractStreamPageInfo(
            preOpenHtml,
            new Uri("https://zaiko.io/event/387059/stream/216509/172102"));
        Assert.False(preOpenInfo.LooksNoTicket);
        Assert.False(preOpenInfo.LooksUnauthorized);
        Assert.True(preOpenInfo.HasPageProps);
        Assert.Null(preOpenInfo.PlayerUrl);

        // Step 2 (2026 player-data format): <script id="player-data"> -> event_info
        const string playerHtml = """
            <html><body>
            <script id="player-data" type="application/json">
            {"event_info":{"status":"vod","is_jwt_protected":true,"jwt_token_url":"https://live.zaiko.services/api/v1/jwt/172102","title":"Zaiko 2026 Concert"}}
            </script>
            </body></html>
            """;
        var playerInfo = ZaikoMetadataExtractor.ExtractPlayerInfo(playerHtml, new Uri("https://live.zaiko.services/player/172102"));
        Assert.Equal("vod", playerInfo.Status);
        Assert.True(playerInfo.IsJwtProtected);
        Assert.Equal("https://live.zaiko.services/api/v1/jwt/172102", playerInfo.JwtTokenUrl);
        Assert.Equal("Zaiko 2026 Concert", playerInfo.Title);

        // Step 2 Legacy fallback: <player :initial_event_info="...">
        const string legacyPlayerHtml = """<player :initial_event_info='{"status":"live","is_jwt_protected":false,"endpoint":"https://cdn.zaiko.io/live/master.m3u8"}'></player>""";
        var legacyPlayerInfo = ZaikoMetadataExtractor.ExtractPlayerInfo(legacyPlayerHtml, new Uri("https://live.zaiko.services/player/99"));
        Assert.Equal("live", legacyPlayerInfo.Status);
        Assert.False(legacyPlayerInfo.IsJwtProtected);
        Assert.Equal("https://cdn.zaiko.io/live/master.m3u8", legacyPlayerInfo.EndpointUrl);

        // Step 3: jwt_token_url JSON response -> playback_url + path JWT root + exp
        var header = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}")).TrimEnd('=');
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"exp\":1900000000,\"ssn\":true}")).TrimEnd('=');
        var jwt = $"{header}.{payload}.sig12345";
        var jwtJson = $$"""{"playback_url":"https://d2y3mlel7uksux.cloudfront.net/DWmVVBJirwbv.{{jwt}}/event_abc/master.m3u8"}""";

        var playback = ZaikoMetadataExtractor.ExtractPlaybackFromJwtApiJson(jwtJson);
        Assert.NotNull(playback);
        Assert.Equal($"https://d2y3mlel7uksux.cloudfront.net/DWmVVBJirwbv.{jwt}/", playback!.JwtPathRoot);
        Assert.Equal(1900000000L, playback.ExpiresAt!.Value.ToUnixTimeSeconds());
    }

    [Fact]
    public async Task NativeHlsRecorder_VodPathJwtHotSwap_Aes128_AndPrerollFilter_WorkEndToEnd()
    {
        var port = GetFreeTcpPort();
        var baseUrl = $"http://127.0.0.1:{port}/";
        var key = RandomNumberGenerator.GetBytes(16);
        var plain0 = Encoding.UTF8.GetBytes("SEGMENT-ZERO-PAYLOAD-1234567890");
        var plain1 = Encoding.UTF8.GetBytes("SEGMENT-ONE-PAYLOAD-ABCDEFGHIJ");
        var plain2 = Encoding.UTF8.GetBytes("SEGMENT-TWO-PAYLOAD-KLMNOPQRST");
        var jwtHeader = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\"}")).TrimEnd('=');
        var jwtPayload1 = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"exp\":1900000100}")).TrimEnd('=');
        var jwtPayload2 = Convert.ToBase64String(Encoding.UTF8.GetBytes("{\"exp\":1900003600}")).TrimEnd('=');
        var jwtRoot1 = $"{baseUrl}pref.{jwtHeader}.{jwtPayload1}.sig1/";
        var jwtRoot2 = $"{baseUrl}pref.{jwtHeader}.{jwtPayload2}.sig2/";

        var jwtRefreshCalls = 0;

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
                        preroll-ad-0.ts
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
                    await WriteBytes(ctx.Response, 200, EncryptAes128(plain0, key, 1));
                }
                else if (path == "/vod/seg1.ts")
                {
                    await WriteBytes(ctx.Response, 200, EncryptAes128(plain1, key, 2));
                }
                // Zaiko-style path-JWT VOD: sig1 rejects seg2 with 401; sig2 succeeds!
                else if (path.EndsWith("/zaiko/master.m3u8"))
                {
                    var m3u8 = """
                        #EXTM3U
                        #EXT-X-TARGETDURATION:2
                        #EXT-X-MEDIA-SEQUENCE:0
                        #EXT-X-PLAYLIST-TYPE:VOD
                        #EXTINF:2.0,
                        seg0.ts
                        #EXTINF:2.0,
                        seg1.ts
                        #EXTINF:2.0,
                        seg2.ts
                        #EXT-X-ENDLIST
                        """;
                    await WriteText(ctx.Response, 200, m3u8);
                }
                else if (path.EndsWith("/zaiko/seg0.ts"))
                {
                    await WriteBytes(ctx.Response, 200, plain0);
                }
                else if (path.EndsWith("/zaiko/seg1.ts"))
                {
                    await WriteBytes(ctx.Response, 200, plain1);
                }
                else if (path.EndsWith("/zaiko/seg2.ts"))
                {
                    if (path.Contains(".sig1/"))
                    {
                        await WriteText(ctx.Response, 401, "JWT expired");
                    }
                    else
                    {
                        await WriteBytes(ctx.Response, 200, plain2);
                    }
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

            // 1. VOD + AES-128 + preroll- ad segment filtering
            var vodDir = Path.Combine(tempDir, "vod");
            var vodResult = await recorder.RecordAsync(new HlsRecordingRequest
            {
                TaskId = "vod-1",
                TaskName = "VodAesPrerollTest",
                PlaylistUrl = baseUrl + "vod/index.m3u8",
                WorkDirectory = vodDir,
                PartIndex = 1,
                ShouldSkipSegment = seg => seg.Uri.AbsoluteUri.Contains("preroll-", StringComparison.OrdinalIgnoreCase)
            }, CancellationToken.None);

            Assert.Equal(RecordingStopReason.CompletedNormally, vodResult.Reason);
            Assert.Equal(2, vodResult.SegmentsDownloaded);
            var vodContent = await File.ReadAllBytesAsync(vodResult.OutputPath);
            Assert.Equal(plain0.Concat(plain1).ToArray(), vodContent);

            // 2. Zaiko path-JWT VOD: seg2 hits 401 on sig1 -> hot-swaps path root to sig2 -> succeeds!
            var zaikoDir = Path.Combine(tempDir, "zaiko_jwt");
            var zaikoResult = await recorder.RecordAsync(new HlsRecordingRequest
            {
                TaskId = "zaiko-jwt-1",
                TaskName = "ZaikoJwtHotSwapTest",
                PlaylistUrl = jwtRoot1 + "zaiko/master.m3u8",
                InitialJwtPathRoot = jwtRoot1,
                WorkDirectory = zaikoDir,
                PartIndex = 1,
                TokenRefreshSeconds = 600,
                RefreshStreamAsync = (_, _) =>
                {
                    Interlocked.Increment(ref jwtRefreshCalls);
                    return Task.FromResult<OneTimeProbeResult?>(new OneTimeProbeResult
                    {
                        State = OneTimeProbeState.VodAvailable,
                        Protocol = StreamProtocol.Hls,
                        StreamUrl = jwtRoot2 + "zaiko/master.m3u8",
                        JwtPathRoot = jwtRoot2,
                        TokenExpiresAt = DateTimeOffset.FromUnixTimeSeconds(1900003600)
                    });
                }
            }, CancellationToken.None);

            Assert.Equal(RecordingStopReason.CompletedNormally, zaikoResult.Reason);
            Assert.True(jwtRefreshCalls >= 1);
            Assert.Equal(3, zaikoResult.SegmentsDownloaded);
            var zaikoContent = await File.ReadAllBytesAsync(zaikoResult.OutputPath);
            Assert.Equal(plain0.Concat(plain1).Concat(plain2).ToArray(), zaikoContent);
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

    [Fact]
    public void ZaikoSessionManager_SelfPersistDoesNotChangeExternalStamp()
    {
        var sessionPath = Path.Combine(Path.GetTempPath(), $"zaiko_sess_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(sessionPath, """
                {"platform":"zaiko","cookies":[{"name":"zaiko_session","value":"v1","domain":".zaiko.io","path":"/","secure":true}]}
                """);

            var cfg = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["accounts:zaiko_session_file"] = sessionPath })
                .Build();
            var mgr = new ZaikoSessionManager(cfg, NullLogger<ZaikoSessionManager>.Instance);
            var task = new OneTimeTaskOptions { Id = "t1", Type = "zaiko", Url = "https://zaiko.io/event/1/stream/2/3" };

            var stampBefore = mgr.GetCurrentCredentialStamp(task);
            var (container, backing, hasCookie, _) = mgr.GetSession(task);
            Assert.True(hasCookie);

            // Simulate server Set-Cookie rotating zaiko_session -> PersistUpdatedCookies writes file
            container.Add(new Cookie("zaiko_session", "v2_from_server", "/", ".zaiko.io") { Secure = true });
            mgr.PersistUpdatedCookies(container, backing);

            // External stamp must NOT change (no infinite retry loop!)
            var stampAfterSelfWrite = mgr.GetCurrentCredentialStamp(task);
            Assert.Equal(stampBefore, stampAfterSelfWrite);
        }
        finally
        {
            if (File.Exists(sessionPath)) File.Delete(sessionPath);
        }
    }

    [Fact]
    public void PlatformTimeParser_AndTwitcastingShopcart_HandleJstTimezoneAccurately()
    {
        // 1. Explicit +09:00 ISO -> exact UTC (12:30 JST == 03:30 UTC)
        var jstIso = PlatformTimeParser.ParseWithDefaultJst("2027-01-09T12:30:00+09:00");
        Assert.NotNull(jstIso);
        Assert.Equal(new DateTimeOffset(2027, 1, 9, 3, 30, 0, TimeSpan.Zero), jstIso!.Value);

        // 2. Naive Japanese string WITHOUT offset MUST be treated as JST (+09:00), NOT local machine timezone!
        var naiveJp = PlatformTimeParser.ParseWithDefaultJst("2026年12月31日(木) 20:00");
        Assert.NotNull(naiveJp);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 11, 0, 0, TimeSpan.Zero), naiveJp!.Value);

        // 3. Japanese "19時" without minutes -> 19:00 JST == 10:00 UTC
        var jpHourOnly = PlatformTimeParser.ParseWithDefaultJst("2026年11月26日(木) 19時");
        Assert.NotNull(jpHourOnly);
        Assert.Equal(new DateTimeOffset(2026, 11, 26, 10, 0, 0, TimeSpan.Zero), jpHourOnly!.Value);

        // 4. TwitCasting shopcart HTML with JSON-LD startDate
        const string shopcartJsonLd = """
            <html><head>
            <script type="application/ld+json">{"@type":"Event","name":"Premier","startDate":"2026-12-31T20:00:00+09:00"}</script>
            </head><body>視聴期限：2027年1月14日 23:59</body></html>
            """;
        var sc1 = TwitcastingPremierProvider.ExtractStartTimeFromHtml(shopcartJsonLd);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 11, 0, 0, TimeSpan.Zero), sc1);

        // 5. TwitCasting shopcart HTML with text label "配信日時" (and archive end date after it — must pick broadcast start, NOT archive deadline!)
        const string shopcartText = """
            <div>
              <dt>配信日時</dt><dd>2027年1月9日(土) 18:30 START</dd>
              <dt>視聴期限</dt><dd>2027年1月23日(土) 23:59</dd>
            </div>
            """;
        var sc2 = TwitcastingPremierProvider.ExtractStartTimeFromHtml(shopcartText);
        Assert.Equal(new DateTimeOffset(2027, 1, 9, 9, 30, 0, TimeSpan.Zero), sc2);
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
