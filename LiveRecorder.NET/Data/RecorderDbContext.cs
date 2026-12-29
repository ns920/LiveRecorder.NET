using LiveRecorder.NET.Models.OneTime;
using Microsoft.EntityFrameworkCore;

namespace LiveRecorder.NET.Data
{
    /// <summary>
    /// 一次性录制任务的独立状态数据库（./recorder.db），与原有 acfunlive.db 解耦。
    /// </summary>
    public class RecorderDbContext : DbContext
    {
        public RecorderDbContext(DbContextOptions<RecorderDbContext> options) : base(options)
        {
        }

        public DbSet<OneTimeTaskRecord> OneTimeTaskRecords => Set<OneTimeTaskRecord>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<OneTimeTaskRecord>(entity =>
            {
                entity.ToTable("OneTimeTaskRecords");
                entity.HasKey(e => e.TaskId);
                entity.Property(e => e.Platform).IsRequired();
                entity.Property(e => e.TaskName).IsRequired();
                entity.Property(e => e.TargetUrl).IsRequired();
                entity.Property(e => e.PartFilesJson).HasDefaultValue("[]");
            });
        }
    }
}
