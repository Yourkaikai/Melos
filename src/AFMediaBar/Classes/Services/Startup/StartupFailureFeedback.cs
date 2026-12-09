using System.Globalization;
using System.Runtime.InteropServices;

namespace AFMediaBar.Classes.Services;

// This sentinel is deliberately independent of WPF, DI and the normal logger.
// None is also the state after a healthy launch: later crashes must not look like startup errors.
internal enum StartupPhase { None, CheckingInstance, LoadingInterface, StartingServices, OpeningHost }

internal enum StartupFailureKind { Unknown, MissingNativeLibrary, InvalidJson }

internal static class StartupFailureFeedback
{
    private static int _phase;
    private static int _shown;

    internal static void Begin(bool interactive) =>
        Volatile.Write(ref _phase, interactive && Environment.UserInteractive ? (int)StartupPhase.CheckingInstance : 0);

    internal static void Advance(StartupPhase phase)
    {
        if (Volatile.Read(ref _phase) != 0)
            Volatile.Write(ref _phase, (int)phase);
    }

    internal static void Complete() => Volatile.Write(ref _phase, 0);

    internal static void ShowOnce(Exception exception, bool reportSaved)
    {
        var phase = (StartupPhase)Volatile.Read(ref _phase);
        if (phase == StartupPhase.None || exception is OutOfMemoryException or AccessViolationException or StackOverflowException
            || Interlocked.Exchange(ref _shown, 1) != 0)
            return;

        // Best effort only. Preserve the original exception, exit semantics and crash evidence.
        try
        {
            var inner = exception.GetBaseException();
            if (inner is OutOfMemoryException or AccessViolationException or StackOverflowException)
                return;
            var (caption, body) = Describe(phase, Classify(exception), inner.HResult, reportSaved,
                !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(SettingsPersistenceService.DataDirectoryEnvironmentVariable)),
                CultureInfo.CurrentUICulture);
            _ = MessageBoxW(IntPtr.Zero, body, caption, 0x10u | 0x00010000u); // OK, error icon, foreground
        }
        catch (Exception)
        {
            // Failure to present an optional alert must never replace or swallow the original fault.
        }
    }

    private static StartupFailureKind Classify(Exception exception)
    {
        var invalidData = false;
        for (int i = 0; i < 12; i++)
        {
            if (exception is DllNotFoundException)
                return StartupFailureKind.MissingNativeLibrary;
            if (exception is System.IO.InvalidDataException)
                invalidData = true;
            if (invalidData && exception is System.Text.Json.JsonException)
                return StartupFailureKind.InvalidJson;
            if (exception.InnerException is not { } inner)
                break;
            exception = inner;
        }
        return StartupFailureKind.Unknown;
    }

    internal static (string Caption, string Body) Describe(StartupPhase phase, StartupFailureKind kind, int code, bool saved, bool customData, CultureInfo culture)
    {
        var cn = culture.TwoLetterISOLanguageName == "zh";
        var tw = cn && (culture.Name.Contains("Hant", StringComparison.OrdinalIgnoreCase)
            || culture.Name.EndsWith("-TW", StringComparison.OrdinalIgnoreCase)
            || culture.Name.EndsWith("-HK", StringComparison.OrdinalIgnoreCase)
            || culture.Name.EndsWith("-MO", StringComparison.OrdinalIgnoreCase));
        var stage = phase switch
        {
            StartupPhase.CheckingInstance => !cn ? "Checking for a running copy" : tw ? "檢查已執行的 Melos" : "检查已运行的 Melos",
            StartupPhase.LoadingInterface => !cn ? "Loading the application" : tw ? "載入應用程式" : "加载应用",
            StartupPhase.StartingServices => !cn ? "Initializing settings and services" : tw ? "初始化設定和服務" : "初始化设置和服务",
            _ => !cn ? "Starting the main interface" : tw ? "啟動主介面" : "启动主界面",
        };
        // No raw exception messages, arguments or full profile paths in user-facing text.
        var location = customData ? @"logs\crash.log" : @"%LOCALAPPDATA%\AFMediaBar\logs\crash.log";
        var evidence = !cn
            ? saved ? (customData ? $"Diagnostic saved in the Melos data folder: {location}" : $"Diagnostic saved to: {location}") : "A diagnostic file could not be saved."
            : tw ? (saved ? $"診斷記錄：{location}" : "無法儲存診斷記錄。")
                 : (saved ? $"诊断记录：{location}" : "未能保存诊断记录。");
        var hint = kind switch
        {
            StartupFailureKind.MissingNativeLibrary => !cn ? "A required library could not be loaded. Reinstall the complete Melos package." :
                tw ? "無法載入必要元件。請重新安裝完整的 Melos。" : "无法加载必需组件，请重新安装完整的 Melos。",
            StartupFailureKind.InvalidJson => !cn ? "A configuration file could not be read as JSON." :
                tw ? "無法讀取設定檔中的 JSON。" : "配置文件的 JSON 格式无法读取。",
            _ => string.Empty,
        };
        if (hint.Length != 0)
            evidence = hint + "\n" + evidence;
        var caption = !cn ? "Melos could not start" : tw ? "Melos 無法啟動" : "Melos 无法启动";
        var body = !cn ? $"Melos stopped during: {stage}.\nError code: 0x{code:X8}\n\n{evidence}\nIf you report this, include the stage and code."
            : tw ? $"Melos 在「{stage}」時停止。\n錯誤碼：0x{code:X8}\n\n{evidence}\n反映問題時，請附上這個階段和錯誤碼。"
                 : $"Melos 在“{stage}”时停止。\n错误码：0x{code:X8}\n\n{evidence}\n反馈时，请附上这个阶段和错误码。";
        return (caption, body);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);
}
