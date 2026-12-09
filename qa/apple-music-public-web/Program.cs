using System.Text.Json;
using Windows.Media.Control;

if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
   Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")return 2;
try{
    var bus=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
    var items=new List<object>();
    foreach(var s in bus.GetSessions()){
        try{
            var id=s.SourceAppUserModelId??"";
            if(id.IndexOf("chrome",StringComparison.OrdinalIgnoreCase)<0 &&
                id.IndexOf("firefox",StringComparison.OrdinalIgnoreCase)<0)
            {
                items.Add(new {id,isTargetBrowser=false});continue;
            }
            var media=await s.TryGetMediaPropertiesAsync().AsTask().WaitAsync(TimeSpan.FromMilliseconds(1200));
            var time=s.GetTimelineProperties();
            var state=s.GetPlaybackInfo();
            var c=state.Controls;
            items.Add(new {id,isTargetBrowser=true,title=media?.Title,artist=media?.Artist,
                playback=state.PlaybackStatus.ToString(),position=(time.Position-time.StartTime).TotalSeconds,
                duration=(time.EndTime-time.StartTime).TotalSeconds, play=c.IsPlayEnabled,
                pause=c.IsPauseEnabled,next=c.IsNextEnabled,previous=c.IsPreviousEnabled,seek=c.IsPlaybackPositionEnabled});
        }catch(Exception e){items.Add(new {error=e.GetType().Name,hresult=e.HResult});}
    }
    Console.WriteLine(JsonSerializer.Serialize(new {available=true,sessions=items}));
}catch(Exception e){Console.WriteLine(JsonSerializer.Serialize(new {available=false,error=e.GetType().Name,hresult=e.HResult}));}
return 0;
