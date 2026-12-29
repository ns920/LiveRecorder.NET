namespace LiveRecorder.NET.Models.OneTime
{
    public enum OneTimeTaskStatus
    {
        Pending = 0,
        PreChecking = 1,
        Waiting = 2,
        RecordingLive = 3,
        GracePeriod = 4,
        RecordingVod = 5,
        PostProcessing = 6,
        Completed = 7,
        AuthFailed = 8,
        Failed = 9,
        Expired = 10
    }
}
