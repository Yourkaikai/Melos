"""Talk only to an owned CI VM's Unix-domain QEMU monitor."""
from pathlib import Path
import socket
import sys,json
q=Path(sys.argv[1])
if not q.parent.name.startswith("own-melos-win10-eval-") or q.name != "qa.qmp":
    raise RuntimeError("Unrecognized owned lab socket")
cmd=sys.argv[2]
sock=socket.socket(socket.AF_UNIX)
sock.settimeout(4)
sock.connect(str(q))
stream=sock.makefile("rwb",buffering=0)
stream.readline()
def call(obj):
    stream.write((json.dumps(obj)+"\n").encode())
    while True:
        line=stream.readline()
        if not line:
            raise EOFError()
        obj=json.loads(line)
        if "error" in obj: raise RuntimeError(obj["error"])
        if "return" in obj: return obj["return"]
call({"execute":"qmp_capabilities"})
if cmd == "initial-install-media-key":
    call({"execute":"human-monitor-command","arguments":{"command-line":"sendkey ret"}})
elif cmd == "snapshot":
    call({"execute":"screendump","arguments":{"filename":str(q.parent/"last-guest-screen.ppm")}})
elif cmd == "finish-owned-vm":
    try: call({"execute":"quit"})
    except EOFError: pass
else:
    raise RuntimeError("unsupported own VM operation")
