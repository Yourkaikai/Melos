using AFMediaBar.Classes.Models;

namespace AFMediaBar.ViewModels.Windows;

/// <summary>音量合成器中的单个应用。 / One application row in the volume mixer.</summary>
public partial class ApplicationVolumeItemViewModel : ObservableObject
{
    private readonly Action<ApplicationVolumeItemViewModel, int, bool> _volumeChanged;
    private bool _isSynchronizing;
    private bool _applyImmediately;

    public string ProcessName { get; }
    internal ApplicationVolumeSnapshot Snapshot { get; private set; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Initial))]
    private string _displayName;
    [ObservableProperty] private bool _isCurrentMedia;
    [ObservableProperty] private byte[]? _iconData;
    internal int EditVersion { get; private set; }

    [ObservableProperty]
    private int _volumePercent;

    public string Initial => string.IsNullOrWhiteSpace(DisplayName) ? "?" : System.Globalization.StringInfo.GetNextTextElement(DisplayName.TrimStart()).ToUpperInvariant();

    public ApplicationVolumeItemViewModel(
        ApplicationVolumeSnapshot snapshot,
        Action<ApplicationVolumeItemViewModel, int, bool> volumeChanged)
    {
        Snapshot = snapshot;
        ProcessName = snapshot.ProcessName;
        _displayName = snapshot.DisplayName;
        _isCurrentMedia = snapshot.IsCurrentMedia;
        _iconData = snapshot.IconData;
        _volumePercent = snapshot.VolumePercent;
        _volumeChanged = volumeChanged;
    }

    partial void OnVolumePercentChanged(int value)
    {
        if (!_isSynchronizing)
        {
            EditVersion++;
            _volumeChanged(this, Math.Clamp(value, 0, 100), _applyImmediately);
        }
    }

    public void SetApplyImmediately(bool applyImmediately) => _applyImmediately = applyImmediately;

    internal void Synchronize(ApplicationVolumeSnapshot snapshot, bool refreshVolume)
    {
        DisplayName = snapshot.DisplayName;
        IsCurrentMedia = snapshot.IsCurrentMedia;
        if (!ReferenceEquals(IconData, snapshot.IconData) && !(IconData is not null && snapshot.IconData is not null &&
            IconData.AsSpan().SequenceEqual(snapshot.IconData))) IconData = snapshot.IconData;
        if (!Snapshot.SameRoute(snapshot) || (refreshVolume && !_applyImmediately))
        {
            Snapshot = snapshot;
            SynchronizeVolume(snapshot.VolumePercent);
        }
    }

    internal void ConfirmVolume(ApplicationVolumeSnapshot expected, int value)
    {
        if (!ReferenceEquals(expected, Snapshot)) return;
        // Only explicit unmute on a snapshot that was muted can turn that flag off.
        Snapshot = expected with { VolumePercent = value, IsMuted = value <= 0 && expected.IsMuted };
    }

    public void SynchronizeVolume(int value)
    {
        _isSynchronizing = true;
        VolumePercent = value;
        _isSynchronizing = false;
    }

    public void AdjustVolume(int delta)
    {
        _applyImmediately = false;
        int next = Math.Clamp(VolumePercent + delta, 0, 100);
        if (next == VolumePercent && delta > 0 && Snapshot.IsMuted)
        {
            EditVersion++;
            _volumeChanged(this, next, false);
        }
        else VolumePercent = next;
    }
}
