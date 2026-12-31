using AFMediaBar.Classes.Services;
using AFMediaBar.Classes.Settings;
using AFMediaBar.Resources;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AFMediaBar.ViewModels.Pages;

/// <summary>
/// 胶囊排列和待机设置共用的组件行，分别控制顺序和显隐。
/// A component row shared by the order editor and the separate idle visibility list.
///
/// 显示名与说明按当前语言解析后写进来，因此语言变化时由页面视图模型重建列表，而不是在这里监听语言事件（与歌词来源列表同一处理）。
/// The display name and description are resolved in the active language and written in, so a language change rebuilds the lists inside the page view
/// model instead of this item listening for language events, the same handling as the lyric-source list.
/// </summary>
public partial class TaskbarRestComponentSettingItem : ObservableObject
{
    /// <summary>这一项对应的静置层组件。/ The rest-layer component this row stands for.</summary>
    public TaskbarRestComponent Component { get; }

    /// <summary>排列列表中的组件可以上下移动。 / Components in the order list can move up and down.</summary>
    public bool CanMove { get; }

    /// <summary>上方还有可交换的部件。/ There is a movable part above this one.</summary>
    [ObservableProperty]
    private bool _canMoveUp;

    /// <summary>下方还有可交换的部件。/ There is a movable part below this one.</summary>
    [ObservableProperty]
    private bool _canMoveDown;

    /// <summary>当前语言下的组件名。/ The component's name in the active language.</summary>
    [ObservableProperty]
    private string _displayName;

    /// <summary>当前语言下的一句话说明。/ The one-line description in the active language.</summary>
    [ObservableProperty]
    private string _description;

    /// <summary>播放时未显示的原因，独立于待机开关。/ Why this part is missing during playback, independent of idle switches.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOrderStatus))]
    private string _orderStatus = string.Empty;

    public bool HasOrderStatus => OrderStatus.Length > 0;

    /// <summary>仅用于定位，选择提示不改变显隐状态。/ Navigation only. Selecting a hint never changes visibility.</summary>
    internal string? OrderSettingKey { get; private set; }

    [ObservableProperty]
    private string _orderSettingName = string.Empty;

    [ObservableProperty]
    private string _orderPosition = string.Empty;

    /// <summary>先解释未启用的开关，再指出已启用部件的布局限制。/ Explain disabled parts before layout limits on enabled parts.</summary>
    internal void RefreshOrderStatus(TaskbarExperienceSettings bar, CapsulePreviewLayout playing, int position, int count, bool favoritesEnabled = true)
    {
        const string orientation = "DisplayModes.Placement.Row.Orientation.Title";
        const string width = "DisplayModes.Width.Row.Fixed.Title";
        const string placement = "DisplayModes.Placement.Row.Position.Title";
        OrderSettingKey = playing.Parts.Contains(Component) ? null : Component switch
        {
            TaskbarRestComponent.OutputDevice when !bar.OutputDeviceVisible => "DisplayModes.Rest.Row.DeviceButton.Title",
            TaskbarRestComponent.Volume when !bar.VolumeVisible => "DisplayModes.Rest.Row.VolumeButton.Title",
            TaskbarRestComponent.MediaControls when !bar.MediaControlsVisible => "DisplayModes.Rest.Row.Controls.Title",
            TaskbarRestComponent.Favorite when !favoritesEnabled => "Media.QQMusicFavorite.Enabled.Title",
            TaskbarRestComponent.Favorite when !bar.FavoriteVisible => "DisplayModes.Rest.Row.Favorite.Title",
            TaskbarRestComponent.Spectrum when !bar.SpectrumVisible => "Media.Spectrum.Visible.Title",
            _ when playing.Vertical && playing.Trimmed => placement,
            TaskbarRestComponent.Artwork when bar.HideCapsuleArtwork => "DisplayModes.Rest.Row.HideArtwork.Title",
            _ when playing.Vertical => orientation,
            _ when bar.LengthMode == TaskbarLengthMode.FollowContent => placement,
            _ => width
        };
        OrderStatus = OrderSettingKey switch
        {
            null => string.Empty,
            orientation when Component == TaskbarRestComponent.MediaText => Translations.Get("DisplayModes.Rest.Order.NarrowSidebar"),
            orientation => Translations.Get("DisplayModes.Rest.Order.Vertical"),
            placement when playing.Vertical => Translations.Get("DisplayModes.Rest.Order.NoRoom"),
            width or placement => Translations.Get("DisplayModes.Rest.Order.Width"),
            _ => Translations.Get("DisplayModes.Rest.Order.Off")
        };
        OrderSettingName = OrderSettingKey is null ? string.Empty : Translations.Format(
            "DisplayModes.Rest.Order.Open", DisplayName, OrderStatus, Translations.Get(OrderSettingKey));
        var positionText = Translations.Format("DisplayModes.Rest.Order.Position", DisplayName, position, count);
        OrderPosition = HasOrderStatus ? positionText + " · " + OrderStatus : positionText;
    }

    /// <summary>没有媒体（没有 SMTC 来源）时是否显示这个组件。/ Whether this component is shown while there is no media (no SMTC source).</summary>
    [ObservableProperty]
    private bool _isVisible;

    /// <summary>显隐变化时通知页面视图模型重新写入设置。/ Notifies the page view model to write the settings again.</summary>
    public event Action<TaskbarRestComponentSettingItem>? VisibilityChanged;

    /// <summary>
    /// 创建一个静置层组件列表项。
    /// Creates one rest-layer component entry.
    /// </summary>
    /// <param name="component">组件。/ The component.</param>
    /// <param name="canMove">能否排序。/ Whether it can be reordered.</param>
    /// <param name="isVisible">没有媒体时是否显示。/ Whether it is shown without media.</param>
    /// <param name="useQuickLaunchName">
    /// 是否用"快速启动小音符"这个名字。无媒体时封面框里画的是音符而不是曲目封面，两个列表因此对同一个组件用不同的名字。
    /// Whether to use the "quick-launch note" name. Without media that box draws the note rather than a track's cover, so the two lists name the
    /// same component differently.
    /// </param>
    public TaskbarRestComponentSettingItem(
        TaskbarRestComponent component,
        bool canMove,
        bool isVisible,
        bool useQuickLaunchName = false)
    {
        Component = component;
        CanMove = canMove;
        _displayName = Translations.Get(useQuickLaunchName ? QuickLaunchNoteNameKey : ResolveNameKey(component));
        _description = Translations.Get(useQuickLaunchName ? QuickLaunchNoteDescriptionKey : ResolveDescriptionKey(component));
        _isVisible = isVisible;
    }

    partial void OnIsVisibleChanged(bool value) => VisibilityChanged?.Invoke(this);

    /// <summary>"没有媒体时显示"列表里小音符那一项的文案键。/ The text key of the note row in the "shown without media" list.</summary>
    public const string QuickLaunchNoteNameKey = "DisplayModes.Rest.Component.QuickLaunchNote";

    /// <summary>"没有媒体时显示"列表里小音符那一项的说明文案键。/ The description key of the note row in the "shown without media" list.</summary>
    public const string QuickLaunchNoteDescriptionKey = "DisplayModes.Rest.Component.QuickLaunchNote.Description";

    /// <summary>组件名对应的文案键。/ The text key of a component's name.</summary>
    /// <param name="component">组件。/ The component.</param>
    public static string ResolveNameKey(TaskbarRestComponent component) => component switch
    {
        TaskbarRestComponent.MediaText => "DisplayModes.Rest.Component.MediaText",
        TaskbarRestComponent.Spectrum => "DisplayModes.Rest.Component.Spectrum",
        TaskbarRestComponent.MediaControls => "DisplayModes.Rest.Component.MediaControls",
        TaskbarRestComponent.Favorite => "DisplayModes.Rest.Component.Favorite",
        TaskbarRestComponent.Performance => "DisplayModes.Rest.Component.Performance",
        TaskbarRestComponent.OutputDevice => "DisplayModes.Rest.Component.OutputDevice",
        TaskbarRestComponent.Volume => "DisplayModes.Rest.Component.Volume",
        _ => "DisplayModes.Rest.Component.Artwork"
    };

    /// <summary>组件说明对应的文案键。/ The text key of a component's description.</summary>
    /// <param name="component">组件。/ The component.</param>
    public static string ResolveDescriptionKey(TaskbarRestComponent component) => component switch
    {
        TaskbarRestComponent.MediaText => "DisplayModes.Rest.Component.MediaText.Description",
        TaskbarRestComponent.Spectrum => "DisplayModes.Rest.Component.Spectrum.Description",
        TaskbarRestComponent.MediaControls => "DisplayModes.Rest.Component.MediaControls.Description",
        TaskbarRestComponent.Favorite => "DisplayModes.Rest.Row.Favorite.Description",
        TaskbarRestComponent.Performance => "DisplayModes.Rest.Component.Performance.Description",
        TaskbarRestComponent.OutputDevice => "DisplayModes.Rest.Component.OutputDevice.Description",
        TaskbarRestComponent.Volume => "DisplayModes.Rest.Component.Volume.Description",
        _ => "DisplayModes.Rest.Component.Artwork.Description"
    };
}
