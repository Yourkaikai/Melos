using System.Runtime.CompilerServices;

namespace AFMediaBar.Classes.Services;

/// <summary>按操作限频，仅记录异常种类和错误码。Rate-limited diagnostics without request or user data.</summary>
internal static class ServiceFailureLog
{
    private static readonly Dictionary<(string Area, string Action), long> NextReport = [];

    internal static void Report(string area, Exception? error = null, int? status = null,
        [CallerMemberName] string operation = "")
    {
        if (AppLogService.Current is not { } log) return;
        long now = Environment.TickCount64;
        lock (NextReport)
        {
            var key = (area, operation);
            if (NextReport.TryGetValue(key, out long due) && now < due) return;
            NextReport[key] = now + 60_000;
        }
        log.Warn(area, Describe(operation, error, status));
    }

    internal static string Describe(string operation, Exception? error, int? status) =>
        error is not null ? $"{operation} · {error.GetType().Name} (0x{error.HResult:X8})" :
        status.HasValue ? $"{operation} · HTTP {status}" : $"{operation} failed";
}
