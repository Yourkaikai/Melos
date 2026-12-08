"""Plain W3C WebDriver on loopback. A Selenium click activates only our local generated fixture."""
import json
import os
import pathlib
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parent
WEB = "http://127.0.0.1:38681"
DRIVER = "http://127.0.0.1:38682"
exe = pathlib.Path(os.environ["GECKOWEBDRIVER"])
if exe.is_dir():
    exe = exe / "geckodriver.exe"

def http(url, payload=None):
    data = None if payload is None else json.dumps(payload).encode("utf-8")
    headers = {} if data is None else {"Content-Type": "application/json"}
    req = urllib.request.Request(url, data, headers)
    with urllib.request.urlopen(req, timeout=20) as r:
        return r.read()

def wait_ready(url):
    for _ in range(25):
        try:
            return http(url)
        except (urllib.error.URLError, TimeoutError):
            time.sleep(0.25)
    raise RuntimeError("Local fixture server did not respond: " + url)

with tempfile.TemporaryDirectory(prefix="melos-firefox-fullscreen-") as temp:
    logpath = pathlib.Path(temp) / "fixture.log"
    with open(logpath, "w+", encoding="utf-8") as log:
        site = subprocess.Popen([sys.executable, "-u", str(ROOT / "fixture.py"), temp], stdout=log, stderr=log)
        driver = subprocess.Popen([str(exe), "--host", "127.0.0.1", "--port", "38682"])
        session = None
        try:
            wait_ready(WEB + "/video")
            wait_ready(DRIVER + "/status")
            result = json.loads(http(DRIVER + "/session", {"capabilities":{"alwaysMatch":{
                "browserName":"firefox", "moz:firefoxOptions":{"prefs":{
                   "media.hardwaremediakeys.enabled":True,
                   "media.autoplay.default":0,
                   "browser.shell.checkDefaultBrowser":False
                }}
            }}}))
            session = DRIVER + "/session/" + result["value"]["sessionId"]
            http(session + "/url", {"url": WEB + "/video"})
            found = json.loads(http(session + "/element", {"using":"css selector","value":"#start"}))["value"]
            element = next(iter(found.values()))
            http(session + "/element/" + element + "/click", {})
            result = subprocess.run(["dotnet","run","--project",str(ROOT / "FirefoxMediaTimelineProbe.csproj"),"-c","Release","--no-build"], timeout=75)
            sys.exit(result.returncode)
        finally:
            if session:
                try:
                    urllib.request.urlopen(urllib.request.Request(session, method="DELETE"), timeout=5).close()
                except (urllib.error.URLError, TimeoutError):
                    pass
            driver.terminate()
            driver.wait(timeout=10)
            site.terminate()
            site.wait(timeout=10)
            log.seek(0)
            print(log.read(), flush=True)
