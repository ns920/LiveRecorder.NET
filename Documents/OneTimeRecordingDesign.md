# LiveRecorder.NET 新增 Zaiko 与 TwitCasting Premier 一次性录制技术方案

## 1. 目标与核心设计原则

本文档定义在 `LiveRecorder.NET`（主录制服务）与 `LiveRecorder.Config`（桌面配置程序）中新增 **Zaiko** 与 **TwitCasting Premier（プレミア配信）** 一次性录制能力的完整技术方案。

方案遵循以下五项核心原则：

1. **100% 纯 C# 原生录制引擎（不引入外部下载器）**：
   - 不引入 `yt-dlp`、`streamlink`、`N_m3u8DL-RE` 等外部录制进程，避免外部工具黑盒运行导致的“无法准确判断录制是否结束、无法分辨瞬断还是正常下播、进程僵死难观测”等稳定性问题。
   - 全部网络探测、鉴权保活、WebSocket / HLS 拉流、Token 刷新、分片落盘与断线重连均由 .NET 8 进程内原生代码完成；`FFMpegCore` 仅沿用现有模式，负责录制结束后的**本地无损封装与分段拼接（`-c copy`）**。
2. **实时直播 + 限时回放双支持，单场只产出唯一最终成品**：
   - 支持演出开始前提前配置好任务；无论本次最终通过实时直播录得，还是通过限时回放（Archive / VOD）补录得到，同一场演出最终只生成一个合并封装好的 `.mp4` 成品文件。
   - 一旦确认产出有效完整成品并进入 `Completed` 终态，即使同一链接后续从直播转为回放，也绝不重复录制。
3. **配置程序双模块分离 + 用户确认后手动删除**：
   - 仅通过 `LiveRecorder.Config` 界面与 `appsettings.json` 管理，不引入多余的 CLI 或机器人指令入口。
   - `LiveRecorder.Config` 明确拆分为 **「长期监视」**（原 `streamers`）与 **「一次性录制」**（新 `oneTimeTasks`）两大模块。
   - 主程序绝不反向改写 `appsettings.json`；任务状态持久化到本地 SQLite，录制完成后自动停止轮询，用户确认视频无误后在配置器中手动删除该任务即可。
4. **TwitCasting Premier 复用现有体系并支持单次覆盖**：
   - 复用现有 `tc_id` / `tc_ss` 鉴权方式与 `RecordingWSService` 实时录制链路，同时支持在单次任务中配置独立的 `tc_id` / `tc_ss` 覆盖全局账号，并补齐 HLS 实时/回放录制能力。
5. **Zaiko 完整解决登录与长场次 Token 刷新**：
   - 通过配置器内置登录 + 手动 Cookie 双入口彻底解决 Zaiko 登录配置问题，并由原生 HLS 引擎在后台主动刷新短时效签名 Token，保障 2~4 小时付费演出不断录。

---

## 2. 现有代码评估与改造范围

| 现有模块 | 当前文件 | 现状评估 | 本次改造策略 |
| :--- | :--- | :--- | :--- |
| 长期监视调度 | [LiveService.cs](file:///d:/codes/LiveRecorder.NET/LiveRecorder.NET/Services/LiveService.cs) | 按 `streamers` 无限循环轮询，录完即复位 `Offline` | **保持不动**，专门服务「长期监视」模块，零破坏 |
| TwitCasting 插件 | [Twitcasting.cs](file:///d:/codes/LiveRecorder.NET/LiveRecorder.NET/Plugins/Twitcasting.cs) | 已用 `tc_id`/`tc_ss` 调 `frontendapi` 和 `streamserver.php`；存在 `streamer.CustomHeader = headers` 覆盖用户 Header 的小缺陷 | 抽取公共请求/鉴权辅助方法供 Premier 复用，并顺手修复 Header 覆盖问题 |
| WS 录制引擎 | [RecordingWSService.cs](file:///d:/codes/LiveRecorder.NET/LiveRecorder.NET/Services/Singleton/RecordingWSService.cs) | 已实现 TwitCasting `llfmp4` WebSocket 录制 + FFmpeg 封装，但未区分断开原因且无读超时心跳 | **保留并增强**，抽离可返回精细 `RecordingOutcome` 与心跳超时的核心能力 |
| HLS 录制引擎 | [RecordService.cs](file:///d:/codes/LiveRecorder.NET/LiveRecorder.NET/Services/Singleton/RecordService.cs) | 基于 `SharpGrabber.Hls` 的半成品（含阻塞 `Console.ReadLine()`、硬编码 Header、不支持直播滑窗与 Token 刷新） | **废弃替换**为全新纯 C# 原生 `NativeHlsRecorderService` |
| SQLite 持久化 | [AcfunlivedbDbContext.cs](file:///d:/codes/LiveRecorder.NET/LiveRecorder.NET/Data/AcfunlivedbDbContext.cs) | 已接入 EF Core + SQLite，但库名和表结构耦合于 AcFun | 新增独立 `RecorderDbContext`（`./recorder.db`）管理一次性任务状态与会话 Cookie |
| Discord 通知 | [DiscordService.cs](file:///d:/codes/LiveRecorder.NET/LiveRecorder.NET/Services/DiscordService.cs) | 已支持私信推送 | **直接复用**，推送鉴权失效预警、开播开录、断流重连、录制完成摘要 |
| 配置桌面程序 | [MainForm.cs](file:///d:/codes/LiveRecorder.NET/LiveRecorder.Config/MainForm.cs) | 仅支持 `streamers` 和全局设置 | 拆分为 **「长期监视」** 与 **「一次性录制」** 双模块，新增 Zaiko 登录弹窗 |

---

## 3. 总体架构与状态机设计

### 3.1 系统总体架构（纯 .NET 8 闭环）

```mermaid
flowchart TB
    subgraph ConfigLayer["配置层"]
        GUI["LiveRecorder.Config (长期监视 / 一次性录制 / Zaiko登录弹窗)"]
        JSON["appsettings.json (streamers + oneTimeTasks + accounts)"]
    end

    subgraph RuntimeLayer["LiveRecorder.NET 运行时"]
        LIVE["LiveService (原有长期监视)"]
        ONETIME["OneTimeRecordHostedService (一次性录制调度器)"]
        DB[("SQLite recorder.db (任务状态与Cookie保活)")]
        DISCORD["DiscordService (状态与预警通知)"]
    end

    subgraph ProviderLayer["平台适配层 (IOneTimePlatformProvider)"]
        ZAIKO["ZaikoProvider (会话管理 / 预检 / 流与Token刷新)"]
        TCP["TwitcastingPremierProvider (tc_id+tc_ss / Live+VOD解析)"]
    end

    subgraph EngineLayer["纯 C# 原生录制与后处理层"]
        WS["NativeWsRecorder (增强版 llfmp4 WebSocket)"]
        HLS["NativeHlsRecorderService (原生 Live/VOD HLS + Token热刷新)"]
        POST["PostProcessService (FFMpegCore 本地无损封装与合并)"]
    end

    GUI --> JSON
    JSON --> LIVE
    JSON --> ONETIME
    ONETIME <--> DB
    GUI -.只读查询状态 / 写入Zaiko登录态.-> DB
    ONETIME --> DISCORD
    ONETIME --> ZAIKO
    ONETIME --> TCP
    ZAIKO --> HLS
    TCP --> WS
    TCP --> HLS
    WS --> POST
    HLS --> POST
```

### 3.2 一次性任务状态机

任务运行状态实时持久化在 SQLite（`recorder.db`）中，确保即使程序重启、在用户手动删除配置前也绝不重复执行：

```mermaid
stateDiagram-v2
    [*] --> Pending: 读取到新的一次性任务
    Pending --> PreChecking: 首次加载预检 / 进入预约检测窗口

    PreChecking --> Waiting: 鉴权有效，活动尚未开始
    PreChecking --> RecordingLive: 鉴权有效，检测到正在直播
    PreChecking --> RecordingVod: 鉴权有效，检测到回放可用
    PreChecking --> AuthFailed: Cookie失效或无购票权限
    PreChecking --> Failed: 链接无效或受DRM保护
    PreChecking --> Expired: 活动已结束且无回放

    Waiting --> PreChecking: 预约开演前 T-30 分钟复检鉴权
    Waiting --> RecordingLive: 检测到直播开播
    Waiting --> RecordingVod: 检测到已转为回放
    Waiting --> Expired: 超过最大等待窗口仍未开播且活动过期

    RecordingLive --> GracePeriod: WebSocket或HLS流中断/无新分片
    RecordingLive --> PostProcessing: 收到明确结束信号 (如 #EXT-X-ENDLIST 且平台确认下播)

    GracePeriod --> RecordingLive: 宽限期内确认仍在直播 (继续录制下一分段)
    GracePeriod --> PostProcessing: 宽限期满且连续确认下播，且已录得有效数据
    GracePeriod --> Waiting: 直播录制彻底失败 (0字节)，继续等待重开或回放

    RecordingVod --> PostProcessing: 全部 N/N 分片下载完成
    RecordingVod --> Failed: 超过最大重试次数仍无法完成

    PostProcessing --> Completed: FFmpeg 无损封装/合并出唯一最终 MP4
    PostProcessing --> Failed: 输出校验失败

    AuthFailed --> PreChecking: 检测到配置文件更新了Cookie或用户重置状态
    Failed --> Pending: 用户在配置器点击重置状态
    Completed --> [*]: 锁定终态，等待用户确认视频后手动删除配置
```

### 3.3 「单场唯一成品」规则矩阵

为了彻底落实“同一场演出不管是实时还是回放最终只生成一个结果”的要求，调度器严格遵守以下规则：

| 场景 | 调度与落盘行为 | 最终产物 |
| :--- | :--- | :--- |
| **1. 开演前配置，正常录完直播** | `Waiting` → 开播进入 `RecordingLive` → 确认结束后 `PostProcessing` 封装为唯一 `.mp4` → 置为 `Completed`。后续即便该链接上线回放，**不再触发任何下载**。 | 1 个 `.mp4`（直播版） |
| **2. 开演前配置，直播中途发生网络断线或中场休息** | 断线进入 `GracePeriod`（默认 180 秒，每 15 秒复检），确认仍在直播后自动续录 `part02`、`part03`；最终全部结束后用 FFmpeg 无损拼接合并。 | 1 个 `.mp4`（多段无损拼接） |
| **3. 演出已结束，在回放期内配置（或错过了直播窗口）** | 探测到 `VodAvailable` → 进入 `RecordingVod` 完整拉取全部回放分片 → 封装为唯一 `.mp4` → 置为 `Completed`。 | 1 个 `.mp4`（回放版） |
| **4. 直播录制因不可抗力完全失败（0 字节 / 极短异常流）** | 不误标为 `Completed`，而是保持可恢复状态；若稍后回放上线，自动切换 `RecordingVod` 补录完整回放并覆盖生成唯一 `.mp4` 后置为 `Completed`。 | 1 个 `.mp4`（回放补救版） |
| **5. 已完成但用户尚未手动删配置（含程序重启）** | 启动或热重载读取到 `oneTimeTasks` 中该任务 ID 时，查 SQLite 发现状态为 `Completed`，直接跳过，零网络请求、零重复录制。 | 保持原 1 个 `.mp4` 不变 |

---

## 4. 纯 C# 原生录制引擎设计

### 4.1 统一录制抽象与结果模型

所有原生录制引擎统一返回结构化的 `RecordingResult`，让调度器能**确定性地知道发生了什么**，而不是靠猜外部进程退出码：

```csharp
public enum RecordingStopReason
{
    CompletedNormally,   // 明确收到流结束标志（如 #EXT-X-ENDLIST / VOD 100% 完成 / WS 正常关闭）
    StreamEndedByApi,    // 流中断且经平台接口二次确认已下播
    NetworkInterrupted,  // TCP/HTTP/WS 传输中断或读超时（应进入宽限期重连）
    StalledNoNewSegment, // HLS 直播长时间无新分片（需触发平台状态复检）
    AuthOrTokenExpired,  // HTTP 401 / 403（已尝试刷新仍失效）
    DrmProtected,        // 检测到硬件 DRM（如 Widevine / FairPlay），不可录制
    NoDataReceived,      // 连接建立但未收到有效媒体数据
    Cancelled            // 程序退出或任务被禁用/删除
}

public sealed class RecordingSegmentResult
{
    public RecordingStopReason Reason { get; init; }
    public string OutputPath { get; init; } = string.Empty;
    public long BytesWritten { get; init; }
    public TimeSpan Duration { get; init; }
    public int SegmentsDownloaded { get; init; }
    public int SegmentsMissed { get; init; }
    public string? DiagnosticMessage { get; init; }
}
```

### 4.2 增强版 WebSocket 录制引擎（`NativeWsRecorder`）

基于现有 [RecordingWSService.cs](file:///d:/codes/LiveRecorder.NET/LiveRecorder.NET/Services/Singleton/RecordingWSService.cs) 演进，专用于 TwitCasting Premier 实时 `llfmp4` WebSocket 流：

1. **读超时心跳检测**：为 `client.ReceiveAsync` 绑定单次读超时 `CancellationToken`（默认 30 秒）。若网络静默卡死但 TCP 未发 RST，30 秒即主动判定为 `NetworkInterrupted`，交由状态机重连，绝不无限死等。
2. **明确区分关闭类型**：
   - 收到服务端 `WebSocketMessageType.Close` 且已写入有效字节 → 返回 `CompletedNormally`（随后进入 `GracePeriod` 由平台 API 二次确认是否真下播，防止主播短暂切流）；
   - 握手阶段返回 HTTP 401/403 → 返回 `AuthOrTokenExpired`；
   - 传输中抛出 `WebSocketException` / `IOException` / 读超时 → 返回 `NetworkInterrupted`。
3. **落盘策略**：写入指定任务目录下的 `part{index:D2}.fmp4`，不与后处理耦合在同一个 `finally` 里，由上层 `OneTimeRecordHostedService` 在确认整场演出真正结束后统一调用 `PostProcessService` 合并封装，彻底消除“还没确认是否重连就开始删文件/改状态”的竞态问题。

### 4.3 全新纯 C# 原生 HLS 录制引擎（`NativeHlsRecorderService`）

这是支持 **Zaiko（Live + VOD）** 与 **TwitCasting Premier（HLS Live + VOD 回放）** 的核心引擎，完全使用 .NET 8 `HttpClient` + `System.Security.Cryptography.Aes` 构建，分为五个子模块：

#### 1. RFC 8216 轻量 M3U8 解析器 (`M3u8Parser`)
- **Master Playlist 解析**：
  - 解析所有 `#EXT-X-STREAM-INF`（提取 `BANDWIDTH`、`RESOLUTION`、`CODECS`、`AUDIO` 组名），按配置画质（`high` 选最高码率/分辨率，`medium` 选中档，`low` 选最低档）自动选流。
  - 解析 `#EXT-X-MEDIA:TYPE=AUDIO` 独立音轨：若选中视频流关联了独立音频组（部分 Zaiko / AWS IVS / CloudFront 场次采用音视频分离 HLS），同步拉取音轨清单，最后用 FFmpeg `-c copy` 无损合流。
- **Media Playlist 解析**：
  - 完整支持 `#EXT-X-TARGETDURATION`、`#EXT-X-MEDIA-SEQUENCE`、`#EXT-X-DISCONTINUITY`、`#EXT-X-PLAYLIST-TYPE`、`#EXT-X-ENDLIST`；
  - 支持 `#EXT-X-MAP:URI="..."`（fMP4 `.m4s` 初始化段）；
  - 支持 `#EXT-X-KEY`：
    - `METHOD=NONE`：直接明文写入；
    - `METHOD=AES-128`：拉取 Key URI（携带同会话 Cookie/Header，支持 Key 缓存），按分片显式 `IV` 或默认 `MediaSequence` 大端 16 字节 IV，使用 .NET 原生 `Aes.Create()`（CBC + PKCS7）实时解密后写入；
    - 检测到 `METHOD=SAMPLE-AES` / `SAMPLE-AES-CTR` 或 Widevine/FairPlay `KEYFORMAT`：立即判定为 `DrmProtected` 中止并告警。

#### 2. 实时直播滑窗拉流循环（Live Mode）
- 以 `pollInterval = Math.Clamp(targetDuration / 2.0, 1.0, 4.0)` 秒为周期拉取 Media Playlist。
- 使用 `MediaSequence`（无序时回退 URI 哈希）做去重滑窗，严格按序号拉取新分片。
- 分片实时落盘：
  - MPEG-TS（`.ts`）分片直接流式追加写入 `part{n}.ts`，随时断电也保证已写入部分完整可播；
  - 若遇 `#EXT-X-DISCONTINUITY` 或 fMP4 `#EXT-X-MAP` 变化，自动切分为新一段 `part{n+1}`，保证时间戳与编码参数不错乱，供后期无损拼接。
- 单个分片网络错误重试（指数退避，如 300ms / 800ms / 1500ms）；若重试期间该分片已滑出服务端窗口返回 404，记录 `SegmentsMissed++` 并快速跳过追赶最新分片，不阻塞整场录制。

#### 3. 限时回放并发拉流循环（VOD Mode）
- 当清单包含 `#EXT-X-ENDLIST` 或 `PLAYLIST-TYPE:VOD` 时自动进入 VOD 模式。
- 采用 `SemaphoreSlim` 控制并发下载（默认 4 并发），分片先落盘到任务临时目录 `vod_chunks/{seq:D6}.seg`（写入 `.tmp` 后原子重命名为 `.seg`），支持**断点续传**：
  - 哪怕下载到第 800/1500 个分片时网络断掉或程序重启，再次启动会自动跳过已完整落盘的 `.seg` 文件，只补下剩余分片！
- 全部 `N / N` 分片校验存在且非空后，按序号顺序合并写入完整媒体流，确保 100% 完整无缺失。

#### 4. 短时效 Token 主动预刷新 + 401/403 被动热刷新闭环
专门解决 Zaiko（以及未来其他带短时效签名 CDN）的 Token 过期断流问题：

```mermaid
sequenceDiagram
    participant REC as NativeHlsRecorderService
    participant PRV as IOneTimePlatformProvider (ZaikoProvider)
    participant CDN as Zaiko CDN / Origin

    loop 每隔 TargetDuration/2 拉取清单与分片
        REC->>CDN: GET media.m3u8 (Token_v1)
        CDN-->>REC: 200 OK (新分片列表)
        REC->>CDN: GET seg_101.ts (Token_v1)
        CDN-->>REC: 200 OK (写入本地文件)
    end

    Note over REC,PRV: 路径A：主动预刷新 (距JWT过期前60s 或 达到240s周期)
    REC->>PRV: RefreshStreamAsync(task, currentMediaInfo)
    PRV-->>REC: 返回新签名 Master/Media URL (Token_v2) + 新Cookie
    REC->>REC: 原子切换当前 PlaylistUrl 与签名参数，保持 MediaSequence 连续

    Note over REC,CDN: 路径B：被动兜底刷新 (突发 401 / 403)
    REC->>CDN: GET seg_150.ts (Token_v2)
    CDN-->>REC: 403 Forbidden
    REC->>PRV: RefreshStreamAsync(task, force=true)
    PRV-->>REC: 返回新签名 URL (Token_v3)
    REC->>CDN: 重试 GET seg_150.ts (Token_v3)
    CDN-->>REC: 200 OK (无缝续录，零丢片)
```

#### 5. 精准的「正常结束 vs 异常断线」判定逻辑
这是抛弃外部下载器后的最大优势——每一帧状态都完全透明：
- **明确结束**：清单出现 `#EXT-X-ENDLIST` → 下载完清单尾部所有剩余分片 → 返回 `CompletedNormally`。
- **静默卡顿检测**：连续超过 `max(30s, TargetDuration * 6)` 未出现新 `MediaSequence` → 不盲目退出，先触发 `StalledNoNewSegment` 返回调度器，由平台 Provider 调接口确认是真下播还是中场暂停/换流。
- **HTTP 404 / 410**：连续 3 次拉取清单返回 404/410 → 同样交由平台 Provider 二次确认状态，若是旧流下线但演出换了新流，则重新解析新清单续录为 `part{n+1}`。

### 4.4 本地无损后处理服务（`PostProcessService`）

沿用项目现有的 `FFMpegCore`（无需额外下载器），在任务进入 `PostProcessing` 时执行纯本地无损操作：

1. **单段封装**：`ffmpeg -i part01.ts -c copy -movflags +faststart final.mp4`（音频为 ADTS 时按需加 `-bsf:a aac_adtstoasc`）。
2. **多段无损拼接**：生成临时 `concat_list.txt` 列出全部有效分段，执行 `ffmpeg -f concat -safe 0 -i concat_list.txt -c copy -movflags +faststart final.mp4`。
3. **音视频分离合流**：`ffmpeg -i video_merged.ts -i audio_merged.ts -c copy -movflags +faststart final.mp4`。
4. **成品校验与清理**：
   - 使用 `FFProbe.AnalyseAsync(final.mp4)` 校验成品文件存在、非空且视频流时长有效；
   - 校验通过后，将原分段文件移入 `raw/`（或按配置 `keepRawSegments = false` 时删除），并将任务置为 `Completed`。

---

## 5. TwitCasting Premier 专项方案

### 5.1 鉴权机制确认（`tc_id` / `tc_ss`）

经核实，TwitCasting 网页端与前端 API 对**付费 Premier 直播（プレミア配信）及已购票回放（Archive / VOD）**的核心登录鉴权凭证与普通会员直播一致，均依赖 `.twitcasting.tv` 域下的两个 Cookie：

- **`tc_id`**：对应现有全局配置 `accounts.twitcasting_username`（浏览器 Cookie 中的 `tc_id` 值）。
- **`tc_ss`**：对应现有全局配置 `accounts.twitcasting_token`（浏览器 Cookie 中的 `tc_ss` 会话密钥）。

#### 配置继承与单次覆盖策略
- **默认继承**：若单次任务未填写 `tcId` / `tcSs`，自动复用 `appsettings.json` 中现有的 `accounts.twitcasting_username` 和 `accounts.twitcasting_token`。
- **单次覆盖**：若单次任务填写了 `tcId` 和 `tcSs`（例如使用另一个购票账号），本次任务的全部探测、拉流、回放请求均使用单次配置的值，不影响全局其他常驻主播。
- **可选扩展**：
  - 保留可选 `livePassword`（如遇需要合言葉的特殊场次，自动附加 `?word={MD5(livePassword)}`）；
  - 保留高级可选字段 `extraCookie`（默认留空无需配置，仅作未来平台风控扩展的兜底兼容）。

### 5.2 用户需要配置的内容

对于绝大多数使用主号购票的用户，**只需要在配置器中填 1 个字段（演出 URL）即可**：

| 配置项 | 是否必填 | 说明 |
| :--- | :--- | :--- |
| **演出 URL (`url`)** | 必填 | 支持三种格式：<br>1. `https://twitcasting.tv/{channel}/movie/{movieId}`（推荐，精确锁定单场直播或回放）<br>2. `https://twitcasting.tv/{channel}`（未知 `movieId` 时使用，建议配合预约时间）<br>3. `https://twitcasting.tv/{channel}/shopcart/{ticketId}`（自动解析出 `channel`） |
| **任务名称 (`name`)** | 可选 | 留空时自动取 `channel_movieId` 或演出标题，用于文件夹与成品文件名 |
| **预约开演时间 (`scheduledStartTime`)** | 建议填写 | 提前配置时使用；填了之后仅在开演前 `earlyCheckMinutes`（默认 30 分钟）才开启高频监测，避免用频道 URL 时误录主播之前的普通免费直播 |
| **单次 `tc_id` / `tc_ss`** | 可选 | 留空直接复用全局配置；换号购票时填写即可覆盖 |

### 5.3 Live 与 Archive/VOD 双模探测与录制流程

```mermaid
sequenceDiagram
    participant SCH as OneTimeRecordHostedService
    participant PRV as TwitcastingPremierProvider
    participant TC as twitcasting.tv / frontendapi
    participant WS as NativeWsRecorder (llfmp4)
    participant HLS as NativeHlsRecorderService

    SCH->>PRV: ProbeAsync(task)
    PRV->>PRV: 构造认证Cookie (单次tc_id/tc_ss 优先，否则复用全局)

    alt URL 包含 /movie/{movieId}
        PRV->>TC: GET https://twitcasting.tv/{channel}/movie/{movieId} (带 Cookie)
        PRV->>PRV: 检查是否未登录/无购票权 (如出现购票提示或未鉴权标记)
        alt 页面标识正在直播 (Live)
            PRV->>TC: GET streamserver.php?target={channel}&mode=client&player=pc_web
            Note over PRV: 校验返回的 movie.id == 目标 movieId
            alt 存在 llfmp4.streams
                PRV-->>SCH: Live + WebSocketUrl
                SCH->>WS: 复用现有低延迟 WS 录制
            else 存在 tc-hls / hls 流
                PRV-->>SCH: Live + HlsUrl
                SCH->>HLS: 原生 HLS Live 录制
            end
        else 页面存在回放播放清单 (data-movie-playlist / master.m3u8)
            PRV-->>SCH: VodAvailable + MasterM3u8Url
            SCH->>HLS: 原生 HLS VOD 并发下载
        else 尚未开播或等待转码
            PRV-->>SCH: Waiting
        end
    else URL 仅为频道主页或购票页 (无 movieId)
        PRV->>TC: POST frontendapi.twitcasting.tv/watch/user/{channel}
        alt is_live == true 且在预约时间窗内
            PRV->>TC: GET streamserver.php?target={channel}&mode=client&player=pc_web
            Note over PRV: 锁定本次开播的 movie.id 并写入 SQLite，后续重连仅匹配同一场
            PRV-->>SCH: Live + WebSocketUrl / HlsUrl
            SCH->>WS: 启动录制 (或回退 HLS)
        else 未开播
            PRV-->>SCH: Waiting
        end
    end
```

### 5.4 TwitCasting Premier 细节与防踩坑

1. **防止误录普通免费直播**：
   - 使用频道主页 URL 时，除了时间窗限制外，探测到直播时会读取页面/接口中的付费/限定标记（如 Premier 标识或购票关联信息），且一旦开始录制即把该场 `movie.id` 持久化到 SQLite 的 `ResolvedMediaId`，断流重连时严格校验仍是同一 `movie.id`。
2. **回放 HLS 鉴权透传**：
   - TwitCasting 回放的 `master.m3u8` 及分片请求需透传同样的 `Cookie: tc_id=...; tc_ss=...`、`Referer: https://twitcasting.tv/{channel}/movie/{movieId}` 与 `Origin: https://twitcasting.tv`。
3. **DRM 明确边界**：
   - 如特定主办方场次启用硬件 DRM，原生 HLS 解析器会在读取 `#EXT-X-KEY` 时立即识别并返回 `DrmProtected`，终止任务并通过 Discord 告知原因，不尝试绕过。

---

## 6. Zaiko 专项方案（登录方案 + 流解析 + Token 刷新）

### 6.1 Zaiko 登录方案设计

#### 为什么不能只靠“在配置文件里填 Zaiko 账号密码”？
Zaiko 登录页（`https://zaiko.io/login`）具备以下现实约束：
1. 存在 CSRF 防护与动态人机验证（如 Google reCAPTCHA）；
2. 大量用户使用 Google / X (Twitter) / Apple / Facebook / LINE 第三方 OAuth 登录购票，根本没有独立 Zaiko 密码；
3. 会话依赖 Laravel 风格的整组 Cookie（包含 `HttpOnly` 的会话 Cookie 如 `zaiko_session`、`XSRF-TOKEN` 以及“记住登录”生成的持久化 `remember_web_*` 等），并且服务端在访问时会通过 `Set-Cookie` 动态滚动续期。

#### 推荐登录方案：「配置器内嵌浏览器一键登录（主力）」+「手动 Cookie 导入（备选）」

利用 `LiveRecorder.Config` 本身是 Windows 桌面程序（`net8.0-windows`）的优势，引入官方轻量的 `Microsoft.Web.WebView2`：

```mermaid
flowchart LR
    A["用户在 LiveRecorder.Config 点击「登录 Zaiko」"] --> B["弹出内嵌 WebView2 窗口打开 zaiko.io/login (自动走全局代理)"]
    B --> C["用户正常完成登录 (支持邮箱密码 / 第三方OAuth / 验证码)"]
    C --> D["检测到登录成功，通过 CoreWebView2CookieManager 自动提取 .zaiko.io 全量 Cookie"]
    D --> E["写入本地凭证存储 (zaiko_cookies.json 或 SQLite) 并自动验证登录态"]
    E --> F["LiveRecorder.NET 运行时加载到 CookieContainer，响应 Set-Cookie 自动滚动保活"]
```

- **方案 A：配置器一键登录（强烈推荐，对用户零门槛）**
  - 在 `LiveRecorder.Config` 的「全局设置 → Zaiko 账号」中点击**「登录 Zaiko」**按钮（单次任务页也支持为某场次单独点「登录独立账号」）。
  - 弹窗使用系统自带 Edge WebView2（自动应用全局 `proxy`），支持所有登录方式，用户登录成功后自动捕获包含 `HttpOnly` 在内的完整 Cookie 集合（保存为本地文件如 `sessions/zaiko_default.json` 或任务级 `sessions/zaiko_{taskId}.json`，不在 `appsettings.json` 里堆砌超长敏感字符串）。
  - 界面即时显示当前登录状态（如「已登录 · 更新于 2026-12-29 00:15」），并提供「检测登录有效性」与「退出/清除登录」按钮。
- **方案 B：纯手配 Cookie（无 WebView2 环境或习惯手改 JSON 时使用）**
  - 用户也可直接从常用浏览器 F12（Network 面板中复制 `zaiko.io` 请求的 `Cookie` 头，或使用插件导出 Netscape `cookies.txt`），配置到 `accounts.zaiko_cookie` / `accounts.zaiko_cookie_file`（或单次任务的同名覆盖字段）。
- **后台自动保活与滚动续期（`ZaikoSessionManager`）**：
  - `LiveRecorder.NET` 针对每个 Zaiko 账号/任务维护独立的 `CookieContainer`；
  - 每次请求 `zaiko.io` 收到 `Set-Cookie` 响应头时，自动将最新 Cookie 回写持久化，防止长等待期间会话滑窗过期；
  - 任务加载时立即执行一次**开播前鉴权预检**，并在预约开演前 30 分钟二次预检，一旦发现重定向至 `/login` 或 401，立即通过 Discord 提醒用户重新点击登录！

### 6.2 用户使用 Zaiko 需要配置的内容清单

| 阶段 | 用户需要配置的内容 | 说明 |
| :--- | :--- | :--- |
| **首次使用（配一次即可）** | 在 `LiveRecorder.Config` →「全局设置」点**「登录 Zaiko」**完成一次登录<br>*(或手动填写 `zaiko_cookie` / `zaiko_cookie_file`)* | 全局复用，所有用该账号购票的 Zaiko 演出均可直接使用 |
| **每场演出（新增一次性任务）** | 1. **演出观看页 URL**（如 `https://zaiko.io/event/123456/stream/654321/abcdef`）<br>2. **演出名称**（可选，用于输出文件名）<br>3. **预约开演时间**（可选但建议填写）<br>4. **独立账号覆盖**（仅换号购票时按需点击登录/填写） | 无需手动抓 `m3u8`，无需关心 Token 过期刷新 |

### 6.3 Zaiko 纯 C# 流解析与 Token 刷新实现

#### 1. URL 与元数据解析 (`ZaikoMetadataExtractor`)
- 支持标准观看链接 `https://zaiko.io/event/{eventId}/stream/{streamId}/{hash}` 及品牌子域 `https://{org}.zaiko.io/...`（自动跟随 301/302 跳转并保持 `.zaiko.io` Cookie 共享）。
- 为降低站方前端改版带来的脆弱性，解析层采用**策略链（Strategy Chain）**设计：
  1. 请求观看页 HTML，优先检查登录重定向（判断是否跳回 `/login`）与无票权提示；
  2. 提取页面中内嵌的播放器配置载荷（如 Vue `<stream-player>` 属性、JSON 化 `initial_event_info` / `stream_meta` 节点、页面脚本中的播放端点）；
  3. 请求对应的流元数据接口获取当前状态（`waiting` / `live` / `vod` / `ended`）与带签名参数的 HLS Master Playlist URL（`.m3u8`）；
  4. 若所有解析策略均未命中，在 `Debug` 日志中记录脱敏后的页面关键标签摘要，便于快速定位站方字段变更。

#### 2. 长场次短时效 Token 刷新机制
Zaiko 播放地址（及后续媒体清单/分片）通常绑定短时效签名参数或 JWT，单次获取的 `.m3u8` 往往在数分钟后返回 `403 Forbidden`。

在纯 C# `NativeHlsRecorderService` 中，通过 `ZaikoProvider.RefreshStreamAsync()` 彻底解决：
1. **智能计算刷新周期**：
   - 解析当前 `.m3u8` URL 中的 JWT `exp` 或 `Expires` 查询参数；若存在明确过期时间戳，则设定在 `到期前 60 秒` 主动刷新；
   - 若无法直接解析出过期时间，则按配置默认值（`zaikoTokenRefreshSeconds = 240` 秒）定时主动刷新。
2. **无缝热切换（零中断）**：
   - 刷新协程在后台重新调用 `ZaikoMetadataExtractor` 获取新的 Master/Media Playlist URL；
   - 根据当前选定画质定位对应的新 Media Playlist URL，原子替换拉流器中的当前播放清单地址与查询签名；
   - 拉流循环沿用已有 `MediaSequence` 游标继续拉取下一片，全程不断开、不新建进程、不丢失分片。
3. **突发 401/403 即时恢复**：
   - 若任意清单或分片拉取意外收到 `401` 或 `403`，拉流循环立刻暂停当前请求并同步触发一次强制刷新，用新签名重试当前分片序号；
   - 仅当连续刷新 3 次仍失败时，才向上返回 `AuthOrTokenExpired` 并通过 Discord 立即告警。

---

## 7. 配置结构、数据库与文件存储规范

### 7.1 `appsettings.json` 扩展结构（100% 向后兼容）

```json
{
  "interval": 10000,
  "proxy": "http://127.0.0.1:7890",
  "accounts": {
    "twitcasting_username": "你的全局tc_id",
    "twitcasting_token": "你的全局tc_ss",
    "zaiko_session_file": "sessions/zaiko_default.json",
    "zaiko_cookie": "",
    "zaiko_cookie_file": "",
    "discord_token": "",
    "discord_userid": ""
  },
  "streamers": [
    {
      "type": "twitcasting",
      "name": "长期监视主播示例",
      "channel": "c:test",
      "quality": "high",
      "isRecord": true,
      "isNotify": true
    }
  ],
  "oneTimeTasks": [
    {
      "id": "zaiko-20261230-day1",
      "type": "zaiko",
      "name": "某Live_Day1",
      "url": "https://zaiko.io/event/123456/stream/654321/abcdef",
      "quality": "high",
      "scheduledStartTime": "2026-12-30T18:00:00+09:00",
      "earlyCheckMinutes": 30,
      "gracePeriodSeconds": 180,
      "tokenRefreshSeconds": 240,
      "allowVod": true,
      "keepRawSegments": false,
      "zaikoSessionFile": "",
      "cookie": "",
      "cookieFile": "",
      "isNotify": true,
      "enabled": true
    },
    {
      "id": "tc-premier-20261231",
      "type": "twitcasting_premier",
      "name": "某Premier跨年场",
      "url": "https://twitcasting.tv/c:example/movie/800000000",
      "quality": "high",
      "scheduledStartTime": "2026-12-31T20:00:00+09:00",
      "earlyCheckMinutes": 30,
      "gracePeriodSeconds": 180,
      "allowVod": true,
      "keepRawSegments": false,
      "tcId": "",
      "tcSs": "",
      "livePassword": "",
      "extraCookie": "",
      "isNotify": true,
      "enabled": true
    }
  ]
}
```

#### `oneTimeTasks` 核心字段说明

| 字段 | 适用平台 | 必填 | 默认值 | 说明 |
| :--- | :--- | :--- | :--- | :--- |
| `id` | 通用 | 是 | 自动生成 GUID | 任务唯一 ID，用于关联 SQLite 运行态，改名或微调参数不丢状态 |
| `type` | 通用 | 是 | - | `zaiko` 或 `twitcasting_premier` |
| `name` | 通用 | 否 | 自动提取 | 展示名称及输出文件/目录名 |
| `url` | 通用 | 是 | - | 演出页面完整 URL |
| `quality` | 通用 | 否 | `high` | `high` / `medium` / `low` |
| `scheduledStartTime` | 通用 | 否 | `null` | 预约开演时间（ISO-8601 含时区）；留空表示立刻开始探测 |
| `earlyCheckMinutes` | 通用 | 否 | `30` | 提前多少分钟进入高频检测与二次鉴权预检 |
| `gracePeriodSeconds` | 通用 | 否 | `180` | 直播流断开后的宽限观察时间（秒），防中场休息/返场误判结束 |
| `allowVod` | 通用 | 否 | `true` | 允许在回放期内下载回放（同一场已录过直播则不再下载） |
| `keepRawSegments` | 通用 | 否 | `false` | 最终 `.mp4` 合并校验成功后，是否保留原始 `.ts`/`.fmp4` 分段 |
| `tcId` / `tcSs` | TwitCasting Premier | 否 | 继承全局 | 单次任务覆盖全局 `tc_id` / `tc_ss` |
| `livePassword` | TwitCasting Premier | 否 | 空 | 可选合言葉密码 |
| `extraCookie` | TwitCasting Premier | 否 | 空 | 兜底附加 Cookie（一般留空） |
| `tokenRefreshSeconds` | Zaiko | 否 | `240` | 未从 URL 解析到 `exp` 时的默认 Token 主动刷新周期（秒） |
| `zaikoSessionFile` / `cookie` / `cookieFile` | Zaiko | 否 | 继承全局 | 单次任务的 Zaiko 登录态覆盖，优先级：`cookie` > `cookieFile` > `zaikoSessionFile` > 全局账号 |
| `isNotify` | 通用 | 否 | `true` | 是否通过 Discord 推送鉴权告警、开播、断流、完成消息 |
| `enabled` | 通用 | 否 | `true` | 是否启用本任务 |

### 7.2 SQLite 持久化设计（`./recorder.db`）

新建独立 `RecorderDbContext`（自动迁移，与现有 `acfunlive.db` 互不干扰）：

#### 表：`OneTimeTaskRecords`
| 字段 | 类型 | 说明 |
| :--- | :--- | :--- |
| `TaskId` (PK) | `TEXT` | 对应 `oneTimeTasks[].id` |
| `Platform` | `TEXT` | `zaiko` / `twitcasting_premier` |
| `TargetUrl` | `TEXT` | 目标 URL |
| `Status` | `INTEGER` | 任务状态枚举（`Pending` ~ `Completed` / `Failed` / `Expired`） |
| `ResolvedMediaId` | `TEXT` | 锁定的 `movieId` / `streamId` |
| `RecordedMode` | `TEXT` | 最终录制模式：`Live` / `Vod` |
| `PartFilesJson` | `TEXT` | 已录分段文件路径列表（JSON） |
| `FinalOutputPath` | `TEXT` | 唯一最终成品 `.mp4` 绝对路径 |
| `FinalFileSizeBytes` | `INTEGER` | 成品文件大小（字节） |
| `TotalDurationSeconds` | `INTEGER` | 成品总时长（秒） |
| `LastAuthCheckAt` | `DATETIME` | 最近鉴权预检时间 |
| `StartedAt` / `CompletedAt` | `DATETIME` | 开始与完成时间 |
| `DiagnosticMessage` | `TEXT` | 最近一次状态说明或错误原因（供配置器展示） |

> 注：当用户在 `LiveRecorder.Config` 中手动删除某条一次性任务配置并保存后，`OneTimeRecordHostedService` 检测到配置已移除，会自动取消其运行（若未完成）并归档/移除内存跟踪。

### 7.3 输出目录与唯一成品命名

```text
<BaseDirectory>/
  OneTimeRecordings/
    Zaiko/
      20261230_某Live_Day1/
        _work/
          part01.ts            <-- 录制中临时分段（校验合并成功后按 keepRawSegments 清理）
          part02.ts
          vod_chunks/          <-- VOD 断点续传临时分片目录
        某Live_Day1_20261230_180005.mp4   <-- 唯一最终成品
    TwitcastingPremier/
      20261231_某Premier跨年场/
        _work/
          part01.fmp4
        某Premier跨年场_20261231_200003.mp4 <-- 唯一最终成品
```

---

## 8. `LiveRecorder.Config` 双模块界面设计

延续现有 [MainForm.cs](file:///d:/codes/LiveRecorder.NET/LiveRecorder.Config/MainForm.cs) 与 [Theme.cs](file:///d:/codes/LiveRecorder.NET/LiveRecorder.Config/UI/Theme.cs) 的视觉风格，对配置程序进行清晰的模块化拆分：

### 8.1 左侧边栏双模块切换
- 在侧边栏顶部增加明显的**两段式模块切换条**：
  - **「长期监视」**：管理 `streamers`（TwitCasting / AcFun / AcFun 主站），操作与原有完全一致。
  - **「一次性录制」**：管理 `oneTimeTasks`（Zaiko / TwitCasting Premier）。
- 「一次性录制」侧边栏卡片新增：
  - 平台专属渐变徽章（Zaiko 紫红渐变、TwitCasting Premier 金蓝渐变）；
  - 实时任务状态胶囊（从 `recorder.db` 只读加载：`待命` / `候场中` / `录制中` / `已完成` / `鉴权失败`）；
  - 当任务显示为绿色的 **「已完成」** 时，用户可直接点击卡片操作区的「打开输出目录」检查视频，确认无误后点击「删除任务」并保存即可清理配置。

### 8.2 「一次性录制」右侧详情页布局
1. **顶部状态与操作横幅**：显示任务名、平台、当前录制状态、成品大小/时长（已完成时），提供「打开输出目录」「重置任务状态（仅重录用）」「删除」按钮。
2. **基本信息卡片**：
   - 平台选择（`Zaiko` / `TwitCasting Premier`）；
   - **演出 URL 输入框（支持粘贴自动识别平台）**：粘贴包含 `zaiko.io` 自动切 Zaiko，包含 `twitcasting.tv` 自动切 TwitCasting Premier；
   - 显示名称 + 画质分段控件（高 / 中 / 低）。
3. **预约与录制策略卡片**：
   - 预约开演时间选择器（带是否启用预约开关，默认自动带本机时区并支持输入日本时间 `+09:00`）；
   - 提前检测分钟数、断流宽限秒数、允许回放补录开关、Discord 通知开关。
4. **平台专属鉴权卡片（随平台动态切换）**：
   - 选择 **TwitCasting Premier** 时：
     - 默认提示「留空将自动复用全局 `tc_id` / `tc_ss`」；
     - 提供单次覆盖输入框：`tc_id`、`tc_ss`、可选 `直播密码（合言葉）`。
   - 选择 **Zaiko** 时：
     - 默认提示「留空将自动使用全局 Zaiko 登录态」；
     - 提供「为本场次登录独立 Zaiko 账号」按钮（弹出 WebView2 登录窗）以及折叠展开的手动 Cookie / `cookies.txt` 覆盖框。
5. **全局设置页增强**：
   - 「平台账号」卡片新增 **Zaiko 账号区域**：显示当前全局登录态（「已登录 / 未登录」）、**「登录 Zaiko」按钮**、「检测登录状态」按钮，以及手动 Cookie 备选项。

---

## 9. 分阶段实施计划与验收标准

| 阶段 | 主要开发内容 | 核心代码位置 | 验收标准 |
| :--- | :--- | :--- | :--- |
| **Phase 1：一次性任务框架与后处理** | 1. 新增 `OneTimeTaskOptions`、`RecorderDbContext`（`recorder.db`）与自动迁移。<br>2. 实现 `OneTimeRecordHostedService` 完整状态机（含预约窗、宽限期、唯一成品锁定、Discord 通知）。<br>3. 实现 `PostProcessService`（FFmpeg 无损单段封装、多段 concat 拼接、音视频合流与 FFProbe 校验）。 | `LiveRecorder.NET/Models/OneTime/`<br>`LiveRecorder.NET/Data/RecorderDbContext.cs`<br>`LiveRecorder.NET/Services/OneTimeRecordHostedService.cs`<br>`LiveRecorder.NET/Services/Singleton/PostProcessService.cs` | 单元测试覆盖全状态流转；模拟中断生成 `part01`+`part02` 可自动合并为唯一 `.mp4`；完成后重启进程不再触发。 |
| **Phase 2：原生 HLS & 增强 WS 录制引擎** | 1. 实现纯 C# `M3u8Parser` 与 `NativeHlsRecorderService`（支持 Live 滑窗、VOD 并发+断点续传、AES-128、fMP4 `#EXT-X-MAP`、音视频分离轨、DRM 检测、Token 主动+被动热刷新）。<br>2. 增强 `RecordingWSService` 为 `NativeWsRecorder`（30s 读超时心跳 + 结构化 `RecordingSegmentResult`）。<br>3. 清理/下线废弃的 `RecordService.cs`。 | `LiveRecorder.NET/Services/Recording/M3u8Parser.cs`<br>`LiveRecorder.NET/Services/Recording/NativeHlsRecorderService.cs`<br>`LiveRecorder.NET/Services/Recording/NativeWsRecorder.cs` | 本地模拟 HLS 服务端验证：Token 过期主动/被动无缝刷新、断片恢复、VOD 断点续传、AES-128 解密、Live 转 `#EXT-X-ENDLIST` 精准结束。 |
| **Phase 3：TwitCasting Premier 接入** | 1. 抽取 `TwitcastingAuthHelper`（修复 `CustomHeader` 覆盖，支持全局继承 + 单次 `tc_id`/`tc_ss` 覆盖）。<br>2. 实现 `TwitcastingPremierProvider`（解析 `movieId`/频道/购票页、Live WS 优先 + HLS 回退、Archive/VOD `data-movie-playlist` 解析、`movieId` 锁定）。 | `LiveRecorder.NET/Plugins/OneTime/TwitcastingPremierProvider.cs` | 使用真实购票账号验证：实时 Premier 直播开播自动录完并标 `Completed`；已结束 Premier 回放 URL 启动后一次性下载合并为唯一 `.mp4`。 |
| **Phase 4：Zaiko 登录与录制接入** | 1. 实现 `ZaikoSessionManager`（持久化 `CookieContainer` + `Set-Cookie` 滚动保活 + 预检）。<br>2. 实现 `ZaikoMetadataExtractor` 与 `ZaikoProvider`（候场/直播/回放探测 + JWT `exp` 解析与定期刷新回调）。 | `LiveRecorder.NET/Plugins/OneTime/ZaikoSessionManager.cs`<br>`LiveRecorder.NET/Plugins/OneTime/ZaikoMetadataExtractor.cs`<br>`LiveRecorder.NET/Plugins/OneTime/ZaikoProvider.cs` | 使用真实 Zaiko 票务页面验证：开播前预检正常、长场次跨多轮 Token TTL 刷新不中断、直播与回放均产出唯一完整 `.mp4`。 |
| **Phase 5：`LiveRecorder.Config` 双模块与 WebView2 登录** | 1. `ConfigModel` / `ConfigValidator` 支持 `oneTimeTasks` 与 Zaiko 凭证字段。<br>2. `MainForm` 拆分「长期监视」与「一次性录制」双模块，支持只读展示 SQLite 状态与一键打开输出目录。<br>3. 集成 `Microsoft.Web.WebView2` 实现「登录 Zaiko」弹窗与登录态检测。<br>4. 编写用户使用手册 `Documents/Zaiko.md` 与更新 `Documents/Twitcasting.md`。 | `LiveRecorder.Config/ConfigModel.cs`<br>`LiveRecorder.Config/MainForm.cs`<br>`LiveRecorder.Config/UI/ZaikoLoginDialog.cs`<br>`Documents/Zaiko.md` | 全程通过 GUI 完成 Zaiko 登录、两平台一次性任务配置、查看完成状态并手动删除配置，零手写 JSON。 |

---

## 10. 已知风险与实测联调要点

1. **Zaiko 前端结构与接口字段校验**：
   - Zaiko 播放页的 Vue 属性名与流元数据 JSON 结构可能随版本迭代微调。在进入 Phase 4 编码时，需要结合一场真实 Zaiko 观看页（开演前/直播中/回放中任一状态，脱敏后的 HTML / HAR 即可）校准 `ZaikoMetadataExtractor` 的精确字段名与刷新端点。
2. **TwitCasting Premier 实时流与回放页面字段校验**：
   - 需在 Phase 3 联调时用一场真实 Premier 票确认：实时直播期间 `streamserver.php` 是否直接下发 `llfmp4` 或 `tc-hls`，以及回放页 `data-movie-playlist` 在最新网页版中的确切 JSON 结构。
3. **同账号多端登录/观看互踢**：
   - Zaiko 与 TwitCasting Premier 均可能对同一账号的并发播放会话施加限制。建议在最终用户文档中明确提醒：**录制进行期间，尽量不要在浏览器使用同一购票账号同时观看该场直播**，以免触发旧会话被踢或 403 断流。
4. **WebView2 运行时前提**：
   - Windows 10/11 绝大多数环境已预装 Microsoft Edge WebView2 Runtime；若极少数精简版系统未安装，点击「登录 Zaiko」时提示安装链接，同时可无障碍降级使用「手动填写 Cookie / `cookies.txt`」入口。
