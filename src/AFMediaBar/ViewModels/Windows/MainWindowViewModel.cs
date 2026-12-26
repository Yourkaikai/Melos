using System.Windows.Input;
using AFMediaBar.Classes.Services;
using CommunityToolkit.Mvvm.Input;

namespace AFMediaBar.ViewModels.Windows
{
    /// <summary>
    /// 宿主窗口标题和菜单的媒体控制、设置、退出命令。
    /// Host window title and its media control, settings, and exit commands.
    /// </summary>
    public partial class MainWindowViewModel : ObservableObject
    {
        [ObservableProperty]
        private string _applicationTitle = "Melos";

        /// <summary>
        /// 请求宿主窗口打开设置页。
        /// Requests that the host window open the settings page.
        /// </summary>
        public event EventHandler? OpenSettingsRequested;

        /// <summary>请求宿主在退出前处理尚未保存的更改。/ Asks the host to check unsaved changes before exiting.</summary>
        public event EventHandler? ExitApplicationRequested;

        /// <summary>切换到指定媒体会话（参数为会话 Key）。/ Switches to the session identified by the parameter key.</summary>
        public ICommand SelectMediaSessionCommand { get; }

        /// <summary>重新扫描 SMTC 会话并刷新。/ Re-scans SMTC sessions and refreshes.</summary>
        public ICommand ReconnectMediaSessionCommand { get; }

        /// <summary>打开设置窗口（已打开时激活到前台）。/ Opens the settings window, activating it when already open.</summary>
        public ICommand OpenSettingsCommand { get; }

        /// <summary>退出整个程序。/ Exits the application.</summary>
        public ICommand ExitApplicationCommand { get; }

        /// <summary>切换当前媒体播放状态。/ Toggles playback for the selected media session.</summary>
        public ICommand TogglePlayPauseCommand { get; }

        internal Func<string, bool, Task<bool>> SetPlaybackAsync { get; }
    internal Func<string, bool, Task<bool>> ToggleDisplayedPlaybackAsync { get; }

        /// <summary>播放上一首媒体。/ Skips to the previous item in the selected media session.</summary>
        public ICommand SkipPreviousCommand { get; }

        /// <summary>播放下一首媒体。/ Skips to the next item in the selected media session.</summary>
        public ICommand SkipNextCommand { get; }

        /// <summary>切换循环模式。 / Cycles the repeat mode.</summary>
        public ICommand CycleRepeatCommand { get; }

        /// <summary>激活当前媒体来源应用。/ Activates the application that owns the selected media session.</summary>
        public ICommand ActivateMediaSourceCommand { get; }

        /// <summary>
        /// 创建宿主窗口的菜单与媒体控制命令。
        /// Creates the host window's menu and media control commands.
        /// </summary>
        /// <param name="mediaSessionService">媒体会话协调器。/ Media session coordinator.</param>
        public MainWindowViewModel(MediaSessionService mediaSessionService)
        {
            SetPlaybackAsync = (source, play) => mediaSessionService.CurrentSnapshot?.SourceId == source
                ? mediaSessionService.SetPlaybackAsync(play) : Task.FromResult(false);
            ToggleDisplayedPlaybackAsync = (source, playing) => mediaSessionService.CurrentSnapshot?.SourceId == source
            ? mediaSessionService.ToggleDisplayedPlaybackAsync(playing) : Task.FromResult(false);
        SelectMediaSessionCommand = new RelayCommand<string>(key => mediaSessionService.SelectSession(key ?? string.Empty));
            ReconnectMediaSessionCommand = new AsyncRelayCommand(() => mediaSessionService.ReconnectAsync());
            OpenSettingsCommand = new RelayCommand(() => OpenSettingsRequested?.Invoke(this, EventArgs.Empty));
            ExitApplicationCommand = new RelayCommand(() => ExitApplicationRequested?.Invoke(this, EventArgs.Empty));
            TogglePlayPauseCommand = new AsyncRelayCommand(mediaSessionService.TogglePlayPauseAsync);
            SkipPreviousCommand = CreateTransportCommand(mediaSessionService.SkipPreviousAsync);
            SkipNextCommand = CreateTransportCommand(mediaSessionService.SkipNextAsync);
            CycleRepeatCommand = new AsyncRelayCommand(mediaSessionService.CycleRepeatModeAsync);
            ActivateMediaSourceCommand = new RelayCommand(mediaSessionService.ActivateSelectedSource);
        }

        // A player's delayed acknowledgement must not disable the next button release.
        internal static AsyncRelayCommand CreateTransportCommand(Func<Task> send) =>
            new(send, AsyncRelayCommandOptions.AllowConcurrentExecutions);
    }
}
