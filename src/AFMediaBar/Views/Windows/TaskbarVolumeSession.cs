using AFMediaBar.Classes.Models;

namespace AFMediaBar.Views.Windows;

internal sealed class TaskbarVolumeSession
{
    internal sealed record Write(int SourceVersion, string ProcessName, int Percent);

    private Write? _latestWrite;
    internal int SourceVersion { get; private set; }
    internal int EditVersion { get; private set; }
    internal ApplicationVolumeSnapshot? Current { get; private set; }
    internal int? DisplayedPercent => _latestWrite?.Percent ?? Current?.VolumePercent;
    internal Write? Pending { get; private set; }

    internal void Reset()
    {
        SourceVersion++;
        Current = null;
        Pending = _latestWrite = null;
    }

    internal bool AcceptRead(int version, ApplicationVolumeSnapshot? volume)
    {
        if (version != SourceVersion) return false;
        if (!string.Equals(Current?.ProcessName, volume?.ProcessName, StringComparison.OrdinalIgnoreCase))
            Pending = _latestWrite = null;
        Current = volume;
        return true;
    }

    internal bool AcceptRefresh(int sourceVersion, int editVersion, ApplicationVolumeSnapshot? volume)
    {
        if (sourceVersion != SourceVersion) return false;
        if (editVersion == EditVersion && _latestWrite is null) AcceptRead(sourceVersion, volume);
        return true;
    }

    internal void Queue(int percent)
    {
        if (Current is { } volume)
        {
            EditVersion++;
            Pending = _latestWrite = new Write(SourceVersion, volume.ProcessName, Math.Clamp(percent, 0, 100));
        }
    }

    internal Write? TakePending()
    {
        var write = Pending;
        Pending = null;
        return write;
    }

    internal bool IsCurrent(Write write) => ReferenceEquals(write, _latestWrite);

    internal void FinishWrite() => _latestWrite = null;

    internal void ConfirmPercent(int percent)
    {
        EditVersion++;
        if (Current is { } current) Current = current with { VolumePercent = percent, IsMuted = false };
    }
}
