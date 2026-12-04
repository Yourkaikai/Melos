using AFMediaBar.Classes.Models;

namespace AFMediaBar.ViewModels.Windows;

/// <summary>音量合成器中的单个应用。 / One application row in the volume mixer.</summary>
public partial class ApplicationVolumeItemViewModel : ObservableObject
{
    private readonly Action<ApplicationVolumeItemViewModel, int, bool> _volumeChanged;
    private bool _isSynchronizing;
    private bool _applyImmediately;

    public string ProcessName { get; }
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Initial))]
    private string _displayName;
    [ObservableProperty] private bool _isCurrentMedia;
    [ObservableProperty] private byte[]? _iconData;
    internal int EditVersion { get; private set; }

    [ObservableProperty]
    private int _volumePercent;

    public string Initial => string.IsNullOrWhiteSpace(DisplayName) ? "?" : DisplayName[..1].ToUpperInvariant();

    public ApplicationVolumeItemViewModel(
        ApplicationVolumeSnapshot snapshot,
        Action<ApplicationVolumeItemViewModel, int, bool> volumeChanged)
    {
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
        if (refreshVolume && !_applyImmediately) SynchronizeVolume(snapshot.VolumePercent);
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
        VolumePercent = Math.Clamp(VolumePercent + delta, 0, 100);
    }
}
