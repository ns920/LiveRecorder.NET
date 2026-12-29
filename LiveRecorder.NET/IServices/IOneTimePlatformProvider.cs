using LiveRecorder.NET.Models.OneTime;
using System.Threading;
using System.Threading.Tasks;

namespace LiveRecorder.NET.IServices
{
    public interface IOneTimePlatformProvider
    {
        /// <summary>
        /// 平台标识（例如 zaiko、twitcasting_premier）
        /// </summary>
        string PlatformType { get; }

        /// <summary>
        /// 探测任务当前状态（鉴权校验 / 候场 / 直播中 / 回放可用 / 已结束）并解析可用流地址
        /// </summary>
        Task<OneTimeProbeResult> ProbeAsync(
            OneTimeTaskOptions task,
            OneTimeTaskRecord record,
            CancellationToken cancellationToken);

        /// <summary>
        /// 录制中主动/被动刷新短时效签名流地址（默认可复用 ProbeAsync）
        /// </summary>
        Task<OneTimeProbeResult?> RefreshStreamAsync(
            OneTimeTaskOptions task,
            OneTimeTaskRecord record,
            bool force,
            CancellationToken cancellationToken);
    }
}
