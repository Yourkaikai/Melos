using AFMediaBar.Classes.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AFMediaBar.Layout.Tests;

/// <summary>退出边界上的日志生命周期保护。/ Log lifecycle guards at the shutdown boundary.</summary>
[TestClass]
public sealed class AppLogServiceTests
{
    [TestMethod]
    public void WritesAfterDisposeAreIgnored()
    {
        var directory = Path.Combine(Path.GetTempPath(), "AFMediaBar.Tests", Guid.NewGuid().ToString("N"));
        try
        {
            var log = new AppLogService(directory);
            log.Dispose();

            log.Info("Test", "late info");
            log.Warn("Test", "late warning");
            log.Error("Test", "late error");
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }
}

[TestClass]
public sealed class AppLogServiceFlushCadenceTests
{
    [TestMethod]
    public void SustainedWritesStillFlushPeriodically()
    {
        // 上游同款回归：持续写入时 TryTake 的超时分支永远不触发，文件会一直不落盘。
        // 修复后按"距上次落盘"判定，合并窗口照常生效。断言不经过 Flush() 直接读文件，
        // 看到的必须是落盘后的内容而不是内存环形窗口。
        // The upstream regression: with sustained writes TryTake's timeout branch never fires and the file never flushes.
        // Fixed by judging time-since-last-flush, so the coalescing window still works. The file is read directly, without
        // Flush(), so what we see is what reached the disk rather than the in-memory ring.
        var directory = Path.Combine(Path.GetTempPath(), "AFMediaBar.Tests", Guid.NewGuid().ToString("N"));
        var previousInterval = AppLogService.RewriteInterval;
        AppLogService.RewriteInterval = TimeSpan.FromMilliseconds(120);
        try
        {
            var log = new AppLogService(directory);
            log.Info("Test", "marker-early");
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            while (stopwatch.ElapsedMilliseconds < 600)
            {
                log.Info("Test", $"burst {stopwatch.ElapsedMilliseconds}");
                Thread.Sleep(20);
            }

            // 读文件而不 Dispose/Flush：此刻的内容只能来自周期性落盘。
            // Read the file without Dispose/Flush: whatever is here can only have come from the periodic flush.
            var content = File.ReadAllText(Path.Combine(directory, "app.log"));
            StringAssert.Contains(content, "marker-early");
            log.Dispose();
        }
        finally
        {
            AppLogService.RewriteInterval = previousInterval;
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
