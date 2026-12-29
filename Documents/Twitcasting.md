# General
Twitcasting录播模块提供完整的录播下载功能，对于需要权限的直播需要用户自行填写相关参数，公开直播可以直接下载。

## 会员直播
会员直播需要用户身份才能下载，请使用浏览器登录Twitcasting，获取cookie后填写到配置文件中。
```json
  "accounts": {
    "twitcasting_username": "username",
    "twitcasting_token": "1HWwefaefaefaefaAX-Uefae63UY",
    }
```

## 密码直播
密码直播需要用户填写密码。
```json
  {
      "type": "twitcasting",
      "name": "test",
      "channel": "c:test",
      "livepassword": "合言葉"
    }
```

## TwitCasting Premier（プレミア配信一次性录制）
付费 Premier 演出请在 `LiveRecorder.Config` 中切换至 **「一次性录制」** 模块添加（平台选 `TwitCasting Premier`），对应配置在 `appsettings.json` 的 `oneTimeTasks` 数组中：
- **鉴权复用与单次覆盖**：默认直接复用全局 `accounts.twitcasting_username`（`tc_id`）与 `accounts.twitcasting_token`（`tc_ss`）；若换号购票，可在单次任务中填写 `tcId` / `tcSs` 单独覆盖。
- **实时与回放双支持**：
  - 推荐使用精确场次链接 `https://twitcasting.tv/{channel}/movie/{movieId}`（同时支持实时直播与限时回放补录）；
  - 若开演前尚无 `movieId`，也可填写频道链接 `https://twitcasting.tv/{channel}` 或购票页链接，并务必填写 `scheduledStartTime`（预约开演时间）以防误录主播日常免费直播。
- **唯一成品锁定**：实时直播优先复用低延迟 WebSocket（`llfmp4`）录制并自动回退原生 HLS；无论实时还是回放最终只输出一个 `.mp4` 并锁定完成态，确认无误后在配置器中手动删除该任务即可。

```json
  "oneTimeTasks": [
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
      "tcId": "",
      "tcSs": "",
      "livePassword": "",
      "isNotify": true,
      "enabled": true
    }
  ]
```
