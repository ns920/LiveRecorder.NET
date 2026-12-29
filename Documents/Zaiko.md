# Zaiko 一次性录制使用指南

Zaiko 模块面向**付费票务制单场演出**，归属于「一次性录制」模块，全部采用纯 C# 原生 HLS 引擎实现，同时支持**实时直播守候录制**与**限时回放（Archive / VOD）补录**，并内置短时效签名 Token 自动热刷新能力。

## 1. 首次登录 Zaiko（推荐方式）

1. 打开 `LiveRecorder.Config` 配置程序，点击左下角 **「全局设置」**。
2. 在 **「Zaiko 全局账号」** 卡片中点击 **「登录 Zaiko」**。
3. 在弹出的内嵌浏览器中正常登录您购票所用的 Zaiko 账号（完整支持邮箱密码、Google / X / Apple 第三方登录及人机验证）。
4. 登录成功后点击右上角 **「保存登录态」**，回到主界面点击右上角 **「保存」**。

凭证将保存在 `sessions/zaiko_default.json` 中，并在主程序运行期间自动接管服务端 `Set-Cookie` 滚动保活。

> 备选方式：如系统未安装 Edge WebView2 或习惯手动配置，也可在「Zaiko 全局账号」或单次任务中直接填写浏览器 F12 复制的 `Cookie` 字符串，或选择导出的 Netscape `cookies.txt` 文件路径。

## 2. 添加 Zaiko 一次性录制任务

1. 在 `LiveRecorder.Config` 左侧顶部切换至 **「一次性录制」** 模块，点击 **「添加」**。
2. 粘贴演出观看页 URL（例如 `https://zaiko.io/event/123456/stream/654321/abcdef`，亦支持直接粘贴电子票链接 `https://zaiko.io/account/eticket/...`），界面会自动识别平台为 **Zaiko**。
3. 填写演出名称，并建议填写 **预约开演时间**（例如 `2026-12-30T18:00:00+09:00`），程序会在开演前 `earlyCheckMinutes`（默认 30 分钟）自动进入高频检测与二次鉴权预检。
4. 如本场演出使用其他小号购票，可点击该任务中的 **「登录独立 Zaiko 账号」** 单独覆盖全局登录态。
5. 点击右上角 **「保存」**，主程序会自动热加载并在加载时执行一次鉴权预检。

## 3. 配置示例 (`appsettings.json`)

```json
{
  "accounts": {
    "zaiko_session_file": "sessions/zaiko_default.json"
  },
  "oneTimeTasks": [
    {
      "id": "zaiko-20261230-day1",
      "type": "zaiko",
      "name": "某演唱会_Day1",
      "url": "https://zaiko.io/event/123456/stream/654321/abcdef",
      "quality": "high",
      "scheduledStartTime": "2026-12-30T18:00:00+09:00",
      "earlyCheckMinutes": 30,
      "gracePeriodSeconds": 180,
      "tokenRefreshSeconds": 240,
      "allowVod": true,
      "keepRawSegments": false,
      "isNotify": true,
      "enabled": true
    }
  ]
}
```

## 4. 录制完成与清理

- 无论本场演出最终通过实时直播还是限时回放录得，完成后均会在 `OneTimeRecordings/Zaiko/<日期>_<名称>/` 下生成**唯一一个无损封装/合并的 `.mp4` 文件**，并在 `recorder.db` 中锁定为「已完成」（不会重复下载）。
- 在 `LiveRecorder.Config` 中看到该任务状态变为 **「已完成」** 后，可点击 **「打开成品目录」** 核对视频；确认无误后手动点击 **「删除任务」** 并保存即可。

## 注意事项

- **避免同账号多端互踢**：录制期间尽量不要在浏览器使用同一购票账号同时观看该场直播。
- **DRM 边界**：如特定场次启用硬件 DRM（如 Widevine / FairPlay），软件会在检测阶段明确报错中止，不尝试绕过 DRM。
