"""Loopback-only, generated tone. No Apple account, music, network traffic or secrets."""
import datetime
import http.server
import math
import pathlib
import struct
import tempfile
import sys
import wave

HTML = b"""<!doctype html><title>Melos Issue 6 fixture</title>
<audio id="audio" src="/tone.wav" controls preload="auto"></audio>
<script>
const a = document.querySelector('audio');
let phase = 'before-play';
function log(message) {
  fetch('/sample?' + new URLSearchParams({
    phase, message, position: a.currentTime.toFixed(3), duration: a.duration,
    paused: a.paused, wall: new Date().toISOString()
  }), {cache: 'no-store'}).catch(() => {});
}
function publish() {
  navigator.mediaSession.setPositionState({duration: a.duration, position: a.currentTime, playbackRate: 1});
}
async function play() {
  try {
    navigator.mediaSession.metadata = new MediaMetadata({
      title: 'Melos Issue 6 synthetic media', artist: 'Synthetic artist', album: 'Synthetic album'
    });
    navigator.mediaSession.setActionHandler('seekto', (e) => {
      a.currentTime = e.seekTime;
      publish();
    });
    await a.play();
    navigator.mediaSession.playbackState = 'playing';
    phase = 'no-page-position'; log('started');
    setTimeout(() => { phase = 'explicit-sample'; publish(); log('page sets position'); }, 6000);
    setTimeout(() => { phase = 'cleared'; navigator.mediaSession.setPositionState(); log('page clears position'); }, 12000);
    setTimeout(() => { phase = 'seek'; a.currentTime = 23; publish(); log('page seeks'); }, 18000);
    setTimeout(() => { phase = 'paused'; a.pause(); navigator.mediaSession.playbackState = 'paused'; publish(); log('page pauses'); }, 24000);
    setTimeout(async () => { phase = 'resumed'; await a.play(); navigator.mediaSession.playbackState = 'playing'; publish(); log('page resumes'); }, 28000);
  } catch(e) { log(String(e)); }
}
a.addEventListener('error', () => log('media error: ' + a.error?.message));
if (a.readyState >= 1) play();
else a.addEventListener('loadedmetadata', play, {once: true});
setInterval(() => log('heartbeat'), 1000);
</script>
"""

VIDEO = "<!doctype html><title>Melos Issue 6 fullscreen fixture</title>\n<button id=\"start\" type=\"button\">Play generated video fullscreen</button>\n<video id=\"video\" autoplay playsinline width=\"320\" height=\"180\"></video>\n<script>\nconst video = document.querySelector('video');\nconst c = Object.assign(document.createElement('canvas'), {width:320,height:180});\nconst context = c.getContext('2d');\nlet frame = 0;\nsetInterval(() => {\n  context.fillStyle = frame++ % 2 ? '#223355' : '#315966';\n  context.fillRect(0, 0, c.width, c.height);\n}, 200);\nvideo.srcObject = c.captureStream(5);\nfunction log(message) {\n  fetch('/sample?' + new URLSearchParams({\n    phase: 'fullscreen-video', message, full: !!document.fullscreenElement,\n    displayTime: video.currentTime.toFixed(3), wall: new Date().toISOString()\n  }), {cache:'no-store'}).catch(() => {});\n}\ndocument.querySelector('button').onclick = async () => {\n  try {\n    navigator.mediaSession.metadata = new MediaMetadata({\n      title:'Melos Issue 6 synthetic media', artist:'Synthetic artist'\n    });\n    navigator.mediaSession.setActionHandler('seekto', (e) => publish(e.seekTime));\n    const fullscreen = video.requestFullscreen();\n    await video.play();\n    await fullscreen;\n    navigator.mediaSession.playbackState = 'playing';\n    log('Fullscreen and playback started');\n    publish(0);\n    setTimeout(() => { publish(5); log('page publishes 5'); }, 5000);\n    setTimeout(() => { navigator.mediaSession.setPositionState(); log('page clears position'); }, 10000);\n    setTimeout(() => { publish(19); log('page publishes 19'); }, 17000);\n  } catch (error) { log(String(error)); }\n};\nfunction publish(position) {\n  navigator.mediaSession.setPositionState({duration:75,position,playbackRate:1});\n}\nsetInterval(() => log('heartbeat'), 2000);\n</script>".encode("utf-8")

with tempfile.TemporaryDirectory(prefix="melos-fixture-", dir=sys.argv[1]) as temp:
    tone = pathlib.Path(temp) / "tone.wav"
    rate = 16000
    one_second = b"".join(struct.pack("<h", round(512 * math.sin(2*math.pi*220*n/rate))) for n in range(rate))
    with wave.open(str(tone), "wb") as f:
        f.setnchannels(1)
        f.setsampwidth(2)
        f.setframerate(rate)
        f.writeframes(one_second * 75)

    class Handler(http.server.SimpleHTTPRequestHandler):
        def __init__(self, *args, **kwargs):
            super().__init__(*args, directory=temp, **kwargs)

        def do_GET(self):
            if self.path in ("/", "/video"):
                document = VIDEO if self.path == "/video" else HTML
                self.send_response(200)
                self.send_header("Content-Type", "text/html; charset=UTF-8")
                self.send_header("Content-Length", str(len(document)))
                self.end_headers()
                self.wfile.write(document)
            elif self.path.startswith("/sample?"):
                print(datetime.datetime.now(datetime.timezone.utc).isoformat(), self.path)
                self.send_response_only(204)
                self.end_headers()
            else:
                super().do_GET()

    http.server.ThreadingHTTPServer(("127.0.0.1", 38681), Handler).serve_forever()
