using AFMediaBar.Classes.Services;

namespace AFMediaBar.Views.Windows;

// Deliberately not an AppSettings option: an experiment must not migrate or mutate user preferences.
internal enum FocusEntryArm { Off, Flight, Direct }

internal static class FocusEntryExperiment
{
    internal const string Variable = "MELOS_FOCUS_ENTRY_COMPARE";
    internal static readonly FocusEntryArm Arm = Parse(Environment.GetEnvironmentVariable(Variable));

    internal static FocusEntryArm Parse(string? value) => value switch
    {
        "flight" => FocusEntryArm.Flight,
        "direct" => FocusEntryArm.Direct,
        _ => FocusEntryArm.Off
    };

    internal static void Record(string route)
    {
        if (Arm != FocusEntryArm.Off)
            AppLogService.Current?.Info("FocusEntryCompare", $"arm={Arm}; route={route}");
    }
}
