using AFMediaBar.Classes.Models;

namespace AFMediaBar.Classes.Services;

/// <summary>Audio writes are reported successful only when both the API result and the reread agree.</summary>
public static class PanelAudioConfirmationPolicy
{
    public static bool VolumeConfirmed(bool applied, string processName, int requested, ApplicationVolumeSnapshot? actual, bool preserveExternalMute = false) =>
        applied && SameProcess(processName, actual) && Math.Abs(actual!.VolumePercent - Math.Clamp(requested, 0, 100)) <= 1 &&
        (requested <= 0 || !actual.IsMuted || preserveExternalMute);

    public static bool MuteConfirmed(bool applied, string processName, bool requested, ApplicationVolumeSnapshot? actual) =>
        applied && SameProcess(processName, actual) && actual!.IsMuted == requested;

    public static bool DeviceConfirmed(string requestedId, IEnumerable<AudioDeviceOption> actual) =>
        actual.Any(device => device.IsDefault && string.Equals(device.Id, requestedId, StringComparison.OrdinalIgnoreCase));

    public static bool SameProcess(string processName, ApplicationVolumeSnapshot? actual) =>
        actual is not null && string.Equals(processName, actual.ProcessName, StringComparison.OrdinalIgnoreCase);
}
