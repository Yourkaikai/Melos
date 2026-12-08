using System.Diagnostics;
using System.Globalization;
using Windows.Media.Control;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
var time = Stopwatch.StartNew();
var found = false;
while (time.Elapsed < TimeSpan.FromSeconds(39))
{
    foreach (var session in manager.GetSessions())
    {
        try
        {
            var metadata = await session.TryGetMediaPropertiesAsync();
            if (metadata.Title != "Melos Issue 6 synthetic media") continue;
            found = true;
            var t = session.GetTimelineProperties();
            var play = session.GetPlaybackInfo();
            var duration = (t.EndTime - t.StartTime).TotalSeconds;
            var age = (DateTimeOffset.UtcNow - t.LastUpdatedTime).TotalSeconds;
            var position = (t.Position - t.StartTime).TotalSeconds;
            var projected = duration > 0 ? Math.Clamp(position +
                (play.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing && t.LastUpdatedTime != default
                    ? Math.Max(0, age) * (play.PlaybackRate ?? 1) : 0), 0, duration) : 0;
            Console.WriteLine($"SMTC {DateTimeOffset.UtcNow:HH:mm:ss.fffZ} source={session.SourceAppUserModelId} status={play.PlaybackStatus} duration={duration:F3} raw={position:F3} age={age:F3} projected={projected:F3} rate={play.PlaybackRate} canSeek={play.Controls?.IsPlaybackPositionEnabled}");
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            Console.WriteLine($"Session changed during the read: {ex.GetType().Name}");
        }
    }

    await Task.Delay(500);
}
Console.WriteLine(found ? "Observed the real Firefox fixture media session." :
    "No Firefox SMTC fixture appeared; the runner result is inconclusive.");
return found ? 0 : 2;
