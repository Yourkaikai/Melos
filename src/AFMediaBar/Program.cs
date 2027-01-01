using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using AFMediaBar.Classes.Services;

namespace AFMediaBar;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // 尽早记录进入 Main 后、界面初始化前的异常。运行时在 Main 之前退出时，这里无法写日志。
        // Install the managed guard before WPF loads. Failures before Main cannot reach this logger.
        StartupCrashLogWriter.InstallGlobalHandlers();

        try
        {
            if (args is ["--menu-frame"]) return MenuFrameHost.Run();

            bool interactive = !args.Contains(StartupRegistrationPolicy.BackgroundArgument, StringComparer.OrdinalIgnoreCase);
            using var instance = SingleInstanceActivation.StartOrNotify(interactive);
            if (instance is null)
                return 0;

            return RunWpfApplication(instance);
        }
        catch (Exception ex)
        {
            StartupCrashLogWriter.WriteCrashReport("Startup.Main", ex, isTerminating: true);
            throw;
        }
    }

    // 禁止内联：防止 CLR 在 Main 第一行执行之前就因 JIT 解析 App（继承 WPF Application）而加载 PresentationFramework。
    // Prevent inlining so CLR JIT never resolves WPF's PresentationFramework before Main installs the crash guard.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RunWpfApplication(SingleInstanceActivation instance)
    {
        var app = new App { InstanceActivation = instance };
        app.InitializeComponent();
        return app.Run();
    }
}

/// <summary>
/// Pre-WPF 早期启动崩溃日志守卫：不依赖 DI 容器与 WPF Dispatcher，直接将结构化崩溃现场同步落盘到
/// <c>%LOCALAPPDATA%\AFMediaBar\logs\crash.log</c>（遵循 <see cref="SettingsPersistenceService.ResolveDefaultDataDirectory"/>）。
///
/// Earliest-possible pre-WPF crash log writer: independent of DI and WPF Dispatcher, writing structured crash diagnostics
/// directly to <c>%LOCALAPPDATA%\AFMediaBar\logs\crash.log</c> (honoring <see cref="SettingsPersistenceService.ResolveDefaultDataDirectory"/>).
/// </summary>
internal static class StartupCrashLogWriter
{
    internal const long DefaultMaxLogFileBytes = 1024 * 1024;
    internal const int MaxInnerExceptionDepth = 16;

    internal static readonly string[] KeyNativeRuntimeDlls =
    [
        "wpfgfx_cor3.dll",
        "PresentationNative_cor3.dll",
        "D3DCompiler_47_cor3.dll",
        "PenImc_cor3.dll",
        "vcruntime140_cor3.dll",
        "WebView2Loader.dll"
    ];

    private static readonly object WriteGate = new();
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    private static int _handlersInstalled;
    private static Exception? _lastProductionException;

    /// <summary>
    /// 注册进程级 <see cref="AppDomain.UnhandledException"/> 与 <see cref="TaskScheduler.UnobservedTaskException"/> 崩溃落盘处理器（幂等）。
    /// Installs process-wide <see cref="AppDomain.UnhandledException"/> and <see cref="TaskScheduler.UnobservedTaskException"/> crash log handlers (idempotent).
    /// </summary>
    internal static void InstallGlobalHandlers()
    {
        if (Interlocked.Exchange(ref _handlersInstalled, 1) != 0)
        {
            return;
        }

        AppDomain.CurrentDomain.UnhandledException += OnAppDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    /// <summary>
    /// 解析崩溃日志路径（默认 <c>%LOCALAPPDATA%\AFMediaBar\logs\crash.log</c>，并尊重沙盒环境变量覆盖）。
    /// Resolves the crash log path (defaulting to <c>%LOCALAPPDATA%\AFMediaBar\logs\crash.log</c> and honoring isolated sandbox overrides).
    /// </summary>
    internal static string ResolveCrashLogPath(string? dataDirectoryOverride = null)
    {
        var root = string.IsNullOrWhiteSpace(dataDirectoryOverride)
            ? SettingsPersistenceService.ResolveDefaultDataDirectory()
            : dataDirectoryOverride;
        return Path.Combine(root, "logs", "crash.log");
    }

    /// <summary>
    /// 将异常与当前系统/运行时/原生 DLL 布局格式化为结构化诊断文本。
    /// Formats an exception together with OS, .NET runtime, and native sibling DLL diagnostics into a structured crash entry.
    /// </summary>
    internal static string FormatCrashReport(
        string source,
        Exception? exception,
        bool isTerminating,
        string? nonExceptionPayload = null,
        string? baseDirectoryOverride = null,
        DateTimeOffset? timestampUtc = null)
    {
        var utcNow = timestampUtc?.ToUniversalTime() ?? DateTimeOffset.UtcNow;
        var localNow = utcNow.ToLocalTime();
        var assembly = typeof(Program).Assembly;
        var numericVersion = assembly.GetName().Version?.ToString() ?? "unknown";
        var displayVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                             ?? numericVersion;
        var baseDir = string.IsNullOrWhiteSpace(baseDirectoryOverride)
            ? AppContext.BaseDirectory
            : baseDirectoryOverride;

        var (deploymentMode, presentDlls, missingDlls) = InspectNativeDllLayout(baseDir);

        var sb = new StringBuilder(1024);
        sb.AppendLine("========================================================================");
        sb.AppendLine($"[CRASH] Source={source} | IsTerminating={isTerminating}");
        sb.AppendLine(FormattableString.Invariant($"TimestampUtc:   {utcNow:yyyy-MM-ddTHH:mm:ss.fffZ}"));
        sb.AppendLine(FormattableString.Invariant($"TimestampLocal: {localNow:yyyy-MM-dd HH:mm:ss.fff zzz}"));
        sb.AppendLine($"MelosVersion:   {displayVersion} ({numericVersion})");
        sb.AppendLine($"OSVersion:      {Environment.OSVersion.VersionString} (Build {Environment.OSVersion.Version})");
        sb.AppendLine($"OSDescription:  {RuntimeInformation.OSDescription} (OS64Bit={Environment.Is64BitOperatingSystem}, Process64Bit={Environment.Is64BitProcess})");
        sb.AppendLine($"DotNetRuntime:  {RuntimeInformation.FrameworkDescription} (CLR {Environment.Version})");
        sb.AppendLine($"BaseDirectory:  {baseDir}");
        sb.AppendLine($"NativeLayout:   Mode={deploymentMode}; Present=[{string.Join(", ", presentDlls)}]; Missing=[{string.Join(", ", missingDlls)}]");

        if (exception is not null)
        {
            sb.AppendLine($"ExceptionType:  {exception.GetType().FullName}");
            sb.AppendLine($"Message:        {AppLogService.SafeDescription(exception, true)}");
            sb.AppendLine($"HResult:        0x{exception.HResult:X8} ({exception.HResult})");
            AppendInnerExceptions(sb, exception);
            sb.AppendLine("StackTrace:");
            sb.AppendLine(AppLogService.SafeDescription(exception));
        }
        else
        {
            sb.AppendLine($"ExceptionObject: {nonExceptionPayload ?? "<null>"}");
        }

        sb.AppendLine();
        return AppLogService.Sanitize(sb.ToString());
    }

    /// <summary>
    /// 将早期启动失败或锁竞争中止格式化为结构化脱敏诊断文本（不含原始路径、用户名或异常消息正文）。
    /// Formats an early startup abort diagnostic into a structured sanitized entry without raw paths, user names, or raw exception messages.
    /// </summary>
    internal static string FormatStartupDiagnostic(
        string source,
        string stage,
        string outcome,
        string detail,
        string? baseDirectoryOverride = null,
        DateTimeOffset? timestampUtc = null)
    {
        var utcNow = timestampUtc?.ToUniversalTime() ?? DateTimeOffset.UtcNow;
        var localNow = utcNow.ToLocalTime();
        var assembly = typeof(Program).Assembly;
        var numericVersion = assembly.GetName().Version?.ToString() ?? "unknown";
        var displayVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                             ?? numericVersion;
        var baseDir = string.IsNullOrWhiteSpace(baseDirectoryOverride)
            ? AppContext.BaseDirectory
            : baseDirectoryOverride;

        var (deploymentMode, presentDlls, missingDlls) = InspectNativeDllLayout(baseDir);

        var sb = new StringBuilder(512);
        sb.AppendLine("========================================================================");
        sb.AppendLine($"[STARTUP] Source={SingleLine(source)} | Stage={SingleLine(stage)} | Outcome={SingleLine(outcome)}");
        sb.AppendLine(FormattableString.Invariant($"TimestampUtc:   {utcNow:yyyy-MM-ddTHH:mm:ss.fffZ}"));
        sb.AppendLine(FormattableString.Invariant($"TimestampLocal: {localNow:yyyy-MM-dd HH:mm:ss.fff zzz}"));
        sb.AppendLine($"MelosVersion:   {displayVersion} ({numericVersion})");
        sb.AppendLine($"OSVersion:      {Environment.OSVersion.VersionString} (Build {Environment.OSVersion.Version})");
        sb.AppendLine($"OSDescription:  {RuntimeInformation.OSDescription} (OS64Bit={Environment.Is64BitOperatingSystem}, Process64Bit={Environment.Is64BitProcess})");
        sb.AppendLine($"DotNetRuntime:  {RuntimeInformation.FrameworkDescription} (CLR {Environment.Version})");
        sb.AppendLine($"NativeLayout:   Mode={deploymentMode}; Present=[{string.Join(", ", presentDlls)}]; Missing=[{string.Join(", ", missingDlls)}]");
        sb.AppendLine($"Detail:         {SingleLine(detail)}");
        sb.AppendLine();
        return AppLogService.Sanitize(sb.ToString());
    }

    /// <summary>
    /// 在 <see cref="AppLogService"/> 初始化之前将结构化脱敏启动诊断追加写入 <c>crash.log</c>（共用容量轮转；任何 IO 异常静默返回 false）。
    /// Appends a structured sanitized pre-AppLog startup diagnostic to <c>crash.log</c> (sharing size-cap rotation; swallows any I/O failure).
    /// </summary>
    internal static bool WriteStartupDiagnostic(
        string source,
        string stage,
        string outcome,
        string detail,
        string? dataDirectoryOverride = null,
        long maxFileBytes = DefaultMaxLogFileBytes,
        string? baseDirectoryOverride = null,
        DateTimeOffset? timestampUtc = null)
    {
        try
        {
            lock (WriteGate)
            {
                var report = FormatStartupDiagnostic(
                    source,
                    stage,
                    outcome,
                    detail,
                    baseDirectoryOverride,
                    timestampUtc);
                return AppendFormattedReportLocked(report, dataDirectoryOverride, maxFileBytes);
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 将崩溃诊断安全追加写入 <c>crash.log</c>（超出容量上限时自动轮转至 <c>crash.log.prev</c>）；任何 IO 异常一律静默吞掉，绝不掩盖原始崩溃。
    /// Safely appends a crash report to <c>crash.log</c> (rotating to <c>crash.log.prev</c> when capped); swallows any I/O failure so the original crash is never masked.
    /// </summary>
    internal static bool WriteCrashReport(
        string source,
        Exception? exception,
        bool isTerminating,
        string? dataDirectoryOverride = null,
        long maxFileBytes = DefaultMaxLogFileBytes,
        string? nonExceptionPayload = null,
        string? baseDirectoryOverride = null,
        DateTimeOffset? timestampUtc = null)
    {
        try
        {
            var isProductionCall = string.IsNullOrWhiteSpace(dataDirectoryOverride);
            lock (WriteGate)
            {
                if (isProductionCall && isTerminating && exception is not null &&
                    ReferenceEquals(exception, _lastProductionException))
                {
                    return true;
                }

                var report = FormatCrashReport(
                    source,
                    exception,
                    isTerminating,
                    nonExceptionPayload,
                    baseDirectoryOverride,
                    timestampUtc);
                if (!AppendFormattedReportLocked(report, dataDirectoryOverride, maxFileBytes))
                {
                    return false;
                }

                if (isProductionCall && isTerminating && exception is not null)
                {
                    _lastProductionException = exception;
                }

                return true;
            }
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool AppendFormattedReportLocked(string report, string? dataDirectoryOverride, long maxFileBytes)
    {
        var logPath = ResolveCrashLogPath(dataDirectoryOverride);
        var logDir = Path.GetDirectoryName(logPath);
        if (string.IsNullOrWhiteSpace(logDir))
        {
            return false;
        }

        Directory.CreateDirectory(logDir);

        var payloadBytes = Utf8NoBom.GetBytes(report);
        var effectiveMaxBytes = Math.Max(256L, maxFileBytes);
        var fileMode = FileMode.Append;

        if (File.Exists(logPath))
        {
            var existingLength = new FileInfo(logPath).Length;
            if (existingLength > 0 && existingLength + payloadBytes.Length > effectiveMaxBytes)
            {
                var rotatedPath = logPath + ".prev";
                try
                {
                    File.Move(logPath, rotatedPath, overwrite: true);
                }
                catch (Exception)
                {
                    // 若旧备份文件被占用，则直接覆写当前 crash.log 以保证容量上限与最新现场不丢。
                    // If the backup file is locked by a viewer, truncate crash.log directly to preserve the size cap and latest crash.
                    fileMode = FileMode.Create;
                }
            }
        }

        using (var stream = new FileStream(logPath, fileMode, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
        {
            stream.Write(payloadBytes, 0, payloadBytes.Length);
            stream.Flush(flushToDisk: true);
        }

        return true;
    }

    private static string SingleLine(string? text) => (text ?? string.Empty).ReplaceLineEndings(" ");

    private static void OnAppDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception exception)
        {
            WriteCrashReport("AppDomain.UnhandledException", exception, e.IsTerminating);
        }
        else
        {
            WriteCrashReport(
                "AppDomain.UnhandledException",
                exception: null,
                isTerminating: e.IsTerminating,
                nonExceptionPayload: e.ExceptionObject?.ToString() ?? "<null>");
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        ThreadPool.QueueUserWorkItem(static error =>
            WriteCrashReport("TaskScheduler.UnobservedTaskException", error, isTerminating: false),
            e.Exception, preferLocal: false);
    }

    private static void AppendInnerExceptions(StringBuilder sb, Exception root)
    {
        var visited = new HashSet<object?>(ReferenceEqualityComparer.Instance) { root };
        var queue = new Queue<(Exception Exception, int Depth)>();
        EnqueueChildren(root, 1, visited, queue);

        var index = 0;
        while (queue.Count > 0 && index < MaxInnerExceptionDepth)
        {
            var (inner, depth) = queue.Dequeue();
            index++;
            sb.AppendLine($"InnerException[{index}] (Depth={depth}): {inner.GetType().FullName} | HResult=0x{inner.HResult:X8} | Message={AppLogService.SafeDescription(inner, true)}");
            if (depth < MaxInnerExceptionDepth)
            {
                EnqueueChildren(inner, depth + 1, visited, queue);
            }
        }
    }

    private static void EnqueueChildren(
        Exception parent,
        int depth,
        HashSet<object?> visited,
        Queue<(Exception Exception, int Depth)> queue)
    {
        if (parent is AggregateException aggregate && aggregate.InnerExceptions.Count > 0)
        {
            foreach (var child in aggregate.InnerExceptions)
            {
                if (child is not null && visited.Add(child))
                {
                    queue.Enqueue((child, depth));
                }
            }

            return;
        }

        if (parent.InnerException is { } inner && visited.Add(inner))
        {
            queue.Enqueue((inner, depth));
        }
    }

    private static (string Mode, List<string> Present, List<string> Missing) InspectNativeDllLayout(string baseDirectory)
    {
        var present = new List<string>();
        var missing = new List<string>();

        try
        {
            if (Directory.Exists(baseDirectory))
            {
                foreach (var dll in KeyNativeRuntimeDlls)
                {
                    if (File.Exists(Path.Combine(baseDirectory, dll)))
                    {
                        present.Add(dll);
                    }
                    else
                    {
                        missing.Add(dll);
                    }
                }
            }
            else
            {
                missing.AddRange(KeyNativeRuntimeDlls);
            }
        }
        catch (Exception)
        {
            return ("ProbeFailed", present, missing);
        }

        var mode = present.Count > 0 ? "ExternalSiblingDlls" : "SelfExtractOrDev";
        return (mode, present, missing);
    }
}
