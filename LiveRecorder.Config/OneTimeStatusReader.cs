using Microsoft.Data.Sqlite;

namespace LiveRecorder.Config;

internal sealed class OneTimeRuntimeStatus
{
    public string TaskId { get; init; } = string.Empty;
    public int Status { get; init; }
    public string? RecordedMode { get; init; }
    public string? FinalOutputPath { get; init; }
    public long FinalFileSizeBytes { get; init; }
    public int TotalDurationSeconds { get; init; }
    public string? DiagnosticMessage { get; init; }
    public string? UpdatedAt { get; init; }

    public string StatusLabel => Status switch
    {
        0 => "待命",
        1 => "鉴权预检",
        2 => "候场等待",
        3 => "直播录制中",
        4 => "断流观察期",
        5 => "回放下载中",
        6 => "无损封装中",
        7 => "已完成",
        8 => "鉴权失败",
        9 => "录制失败",
        10 => "已过期",
        _ => "未知",
    };

    public Color StatusColor => Status switch
    {
        7 => Theme.Success,
        3 or 5 or 6 => Theme.Info,
        1 or 2 or 4 => Theme.Warning,
        8 or 9 => Theme.Danger,
        _ => Theme.TextMuted,
    };
}

/// <summary>
/// 读取（并在用户主动要求时重置）主程序 recorder.db 中的一次性任务状态。
/// </summary>
internal sealed class OneTimeStatusReader
{
    private readonly string _dbPath;

    public OneTimeStatusReader(string configDirectory)
    {
        SQLitePCL.Batteries.Init();
        _dbPath = Path.Combine(configDirectory, "recorder.db");
    }

    public Dictionary<string, OneTimeRuntimeStatus> LoadAll()
    {
        var result = new Dictionary<string, OneTimeRuntimeStatus>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(_dbPath))
        {
            return result;
        }

        try
        {
            var connStr = new SqliteConnectionStringBuilder
            {
                DataSource = _dbPath,
                Mode = SqliteOpenMode.ReadOnly,
                DefaultTimeout = 3,
            }.ToString();

            using var conn = new SqliteConnection(connStr);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT TaskId, Status, RecordedMode, FinalOutputPath, FinalFileSizeBytes, TotalDurationSeconds, DiagnosticMessage, UpdatedAt
                FROM OneTimeTaskRecords
                """;

            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var taskId = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                if (string.IsNullOrWhiteSpace(taskId))
                {
                    continue;
                }

                result[taskId] = new OneTimeRuntimeStatus
                {
                    TaskId = taskId,
                    Status = reader.IsDBNull(1) ? 0 : reader.GetInt32(1),
                    RecordedMode = reader.IsDBNull(2) ? null : reader.GetString(2),
                    FinalOutputPath = reader.IsDBNull(3) ? null : reader.GetString(3),
                    FinalFileSizeBytes = reader.IsDBNull(4) ? 0 : reader.GetInt64(4),
                    TotalDurationSeconds = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                    DiagnosticMessage = reader.IsDBNull(6) ? null : reader.GetString(6),
                    UpdatedAt = reader.IsDBNull(7) ? null : reader.GetString(7),
                };
            }
        }
        catch
        {
            // 数据库尚未初始化或正在写入时静默忽略
        }

        return result;
    }

    public bool TryResetTask(string taskId, out string? error)
    {
        error = null;
        if (!File.Exists(_dbPath))
        {
            return true;
        }

        try
        {
            var connStr = new SqliteConnectionStringBuilder
            {
                DataSource = _dbPath,
                Mode = SqliteOpenMode.ReadWrite,
                DefaultTimeout = 5,
            }.ToString();

            using var conn = new SqliteConnection(connStr);
            conn.Open();

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE OneTimeTaskRecords
                SET Status = 0,
                    RecordedMode = NULL,
                    PartFilesJson = '[]',
                    FinalOutputPath = NULL,
                    FinalFileSizeBytes = 0,
                    TotalDurationSeconds = 0,
                    CompletedAt = NULL,
                    DiagnosticMessage = '已手动重置状态，等待重新检测',
                    UpdatedAt = @now
                WHERE TaskId = @id
                """;
            cmd.Parameters.AddWithValue("@now", DateTime.UtcNow.ToString("O"));
            cmd.Parameters.AddWithValue("@id", taskId);
            cmd.ExecuteNonQuery();
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
