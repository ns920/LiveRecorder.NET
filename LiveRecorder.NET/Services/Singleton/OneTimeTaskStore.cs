using LiveRecorder.NET.Data;
using LiveRecorder.NET.Models.OneTime;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LiveRecorder.NET.Services.Singleton
{
    /// <summary>
    /// 线程安全的一次性任务状态持久化存储封装。
    /// </summary>
    public class OneTimeTaskStore
    {
        private readonly IDbContextFactory<RecorderDbContext> _dbFactory;
        private readonly ILogger<OneTimeTaskStore> _logger;
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public OneTimeTaskStore(IDbContextFactory<RecorderDbContext> dbFactory, ILogger<OneTimeTaskStore> logger)
        {
            _dbFactory = dbFactory;
            _logger = logger;
        }

        public void Initialize()
        {
            using var db = _dbFactory.CreateDbContext();
            db.Database.EnsureCreated();
            try
            {
                // 开启 WAL 模式，允许 LiveRecorder.Config 并发只读查询状态
                db.Database.ExecuteSqlRaw("PRAGMA journal_mode=WAL;");
                db.Database.ExecuteSqlRaw("PRAGMA busy_timeout=5000;");
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "设置 recorder.db WAL 模式失败，将使用默认模式");
            }
        }

        public async Task<OneTimeTaskRecord> GetOrCreateAsync(OneTimeTaskOptions task, CancellationToken cancellationToken = default)
        {
            await _writeLock.WaitAsync(cancellationToken);
            try
            {
                await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
                var existing = await db.OneTimeTaskRecords.FirstOrDefaultAsync(x => x.TaskId == task.Id, cancellationToken);
                if (existing != null)
                {
                    var changed = false;
                    if (existing.TaskName != task.Name)
                    {
                        existing.TaskName = task.Name;
                        changed = true;
                    }
                    if (existing.TargetUrl != task.Url)
                    {
                        existing.TargetUrl = task.Url;
                        changed = true;
                    }
                    if (existing.Platform != task.Type)
                    {
                        existing.Platform = task.Type;
                        changed = true;
                    }
                    if (changed)
                    {
                        existing.UpdatedAt = DateTime.UtcNow;
                        await db.SaveChangesAsync(cancellationToken);
                    }
                    return existing;
                }

                var created = new OneTimeTaskRecord
                {
                    TaskId = task.Id,
                    Platform = task.Type,
                    TaskName = task.Name,
                    TargetUrl = task.Url,
                    Status = OneTimeTaskStatus.Pending,
                    UpdatedAt = DateTime.UtcNow
                };
                db.OneTimeTaskRecords.Add(created);
                await db.SaveChangesAsync(cancellationToken);
                return created;
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public async Task<OneTimeTaskRecord?> GetAsync(string taskId, CancellationToken cancellationToken = default)
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            return await db.OneTimeTaskRecords.AsNoTracking().FirstOrDefaultAsync(x => x.TaskId == taskId, cancellationToken);
        }

        public async Task SaveAsync(OneTimeTaskRecord record, CancellationToken cancellationToken = default)
        {
            await _writeLock.WaitAsync(cancellationToken);
            try
            {
                record.UpdatedAt = DateTime.UtcNow;
                await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
                var existing = await db.OneTimeTaskRecords.FirstOrDefaultAsync(x => x.TaskId == record.TaskId, cancellationToken);
                if (existing == null)
                {
                    db.OneTimeTaskRecords.Add(record);
                }
                else
                {
                    db.Entry(existing).CurrentValues.SetValues(record);
                }
                await db.SaveChangesAsync(cancellationToken);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public async Task<List<OneTimeTaskRecord>> ListAllAsync(CancellationToken cancellationToken = default)
        {
            await using var db = await _dbFactory.CreateDbContextAsync(cancellationToken);
            return await db.OneTimeTaskRecords.AsNoTracking().ToListAsync(cancellationToken);
        }
    }
}
