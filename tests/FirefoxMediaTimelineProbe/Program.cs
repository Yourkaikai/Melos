using System.Diagnostics;
using System.Globalization;
using Windows.Media;
using Windows.Media.Control;
using Windows.Media.Playback;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var native = args.Contains("--native-control", StringComparer.Ordinal);
var expected = native ? "Melos Issue 6 Windows control sample" : "Melos Issue 6 synthetic media";
using var fixture = native ? new MediaPlayer() : null;
if (fixture is not null)
{
    fixture.CommandManager.IsEnabled = false;
    var controls = fixture.SystemMediaTransportControls;
    controls.IsEnabled = true;
    controls.IsPauseEnabled = true;
    controls.IsPlayEnabled = true;
    controls.DisplayUpdater.Type = MediaPlaybackType.Music;
    controls.DisplayUpdater.MusicProperties.Title = expected;
    controls.DisplayUpdater.MusicProperties.Artist = "Synthetic artist";
    controls.DisplayUpdater.Update();
    controls.PlaybackStatus = MediaPlaybackStatus.Playing;
    controls.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
    {
        StartTime = TimeSpan.Zero,
        MinSeekTime = TimeSpan.Zero,
        Position = TimeSpan.FromSeconds(5),
        MaxSeekTime = TimeSpan.FromSeconds(75),
        EndTime = TimeSpan.FromSeconds(75)
    });
}
var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
var counted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
var time = Stopwatch.StartNew();
var found = false;
while (time.Elapsed < TimeSpan.FromSeconds(native ? 8 : 43))
{
    foreach (var session in manager.GetSessions())
    {
        try
        {
            var metadata = await session.TryGetMediaPropertiesAsync();
            if (!native && session.SourceAppUserModelId.Contains("firefox", StringComparison.OrdinalIgnoreCase) &&
                counted.Add(session.SourceAppUserModelId))
                Console.WriteLine($"Firefox AUMID observed: {session.SourceAppUserModelId}; synthetic title matches: {metadata.Title == expected}");
            if (metadata.Title != expected) continue;
            found = true;
            var t = session.GetTimelineProperties();
            var play = session.GetPlaybackInfo();
            var duration = (t.EndTime - t.StartTime).TotalSeconds;
            var age = (DateTimeOffset.UtcNow - t.LastUpdatedTime).TotalSeconds;
            var position = (t.Position - t.StartTime).TotalSeconds;
            var projected = duration > 0 ? Math.Clamp(position +
                (play.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing && t.LastUpdatedTime != default
                    ? Math.Max(0, age) * (play.PlaybackRate is > 0 ? play.PlaybackRate.Value : 1) : 0), 0, duration) : 0;
            Console.WriteLine($"SMTC {DateTimeOffset.UtcNow:HH:mm:ss.fffZ} source={session.SourceAppUserModelId} status={play.PlaybackStatus} duration={duration:F3} raw={position:F3} age={age:F3} projected={projected:F3} rate={play.PlaybackRate} canSeek={play.Controls?.IsPlaybackPositionEnabled}");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Console.WriteLine($"Session changed during the read: {ex.GetType().Name}");
        }
    }

    await Task.Delay(500);
}
Console.WriteLine(found ? $"Observed the {(native ? "independent native" : "real Firefox")} fixture media session." :
    $"No {(native ? "independent native" : "Firefox")} SMTC fixture appeared; the runner result is inconclusive.");
return found ? 0 : 2;
