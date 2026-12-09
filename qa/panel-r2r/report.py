"""Verify actual PE flavor and compare unprofiled, same-host exact-source variants."""
from pathlib import Path
import json
from statistics import median
import struct
import sys

def r2r(path):
    b=path.read_bytes()
    u16=lambda off:struct.unpack_from("<H",b,off)[0]
    u32=lambda off:struct.unpack_from("<I",b,off)[0]
    pe=u32(0x3c)
    assert b[pe:pe+4]==b"PE\0\0"
    size=u16(pe+20)
    opt=pe+24
    cor_dir=opt + {0x20b:112,0x10b:96}[u16(opt)] + 14*8
    sections=[]
    for i in range(u16(pe+6)):
        p=opt+size+i*40
        sections.append((u32(p+12),max(u32(p+8),u32(p+16)),u32(p+20)))
    off=lambda rva: next(raw+rva-va for va,len_,raw in sections if va<=rva<va+len_)
    cor=off(u32(cor_dir))
    native=u32(cor+64)
    extra=u32(cor+68)
    if native and extra:
        where=off(native)
        assert b[where:where+4]==b"RTR\0"
        return True
    return False

def write(p,o):
    p.write_text(json.dumps(o,indent=2,ensure_ascii=False),encoding="utf-8")
    print(json.dumps(o,ensure_ascii=False))

def verify(folder,mode,out):
    f={n:{"readyToRun":r2r(folder/n),"sizeBytes":(folder/n).stat().st_size} for n in ["NativeIdle.dll","AFMediaBar.dll"]}
    assert all(m["readyToRun"]==(mode=="readytorun") for m in f.values()),f
    write(out,{"mode":mode,"publishedBytes":sum(p.stat().st_size for p in folder.rglob("*") if p.is_file()),
               "modules":f, "frameworkDependent":True,"singleFile":False})

def compare(root,out):
    groups={"stock-il":[],"readytorun":[]}
    exact_geometry=None
    for path in sorted(root.glob("[0-9][0-9]-*/01-cold.ndjson")):
        rows=[json.loads(x) for x in path.read_text(encoding="utf-8-sig").splitlines()]
        one=lambda stage,p=lambda x: True:next(r["data"] for r in rows if r["stage"]==stage and p(r["data"]))
        assert one("result")["conditionCoverage"]=="complete",path
        openings=[r["data"] for r in rows if r["stage"]=="panel-open"]
        assert len(openings)==3 and all(o["inputRoute"]=="verified-window-mouse" for o in openings), path
        boot=one("panel-boot")
        pre=one("probe-memory",lambda x:x["n"]==0)
        post=one("probe-memory",lambda x:x["n"]==1)
        geom=one("first-screen-controls",lambda x:x["n"]==1)["items"]
        if exact_geometry is None:
            exact_geometry=geom
        same=exact_geometry==geom
        mode=path.parent.name[3:]
        cold=openings[0]
        groups[mode].append({
            "run":path.parent.name,"sameFirstScreenControlGeometryAndStateAsFirstStock":same,
            "managedEntryToRealServicesReadyMs":next(p["ms"] for p in boot["phases"] if p["name"]=="actual-media-services-ready"),
            "approxNativeStartMs":boot["approximateNativeEntryMs"],
            "clickToHwndVisibleMs":cold["visibilityUpperBoundMs"],
            "clickToWpfContentRenderedMs":next(p["ms"] for p in cold["landmarks"] if p["name"]=="wpf-content-rendered"),
            "nativeInputTailMs":cold["nativeMessagesDuringFactoryOrShow"]["max"],
            "coldOpenOnUiJitMs":cold["constructionJitMs"]+cold["showJitMs"],
            "warmClickToHwndVisibleMs":[o["visibilityUpperBoundMs"] for o in openings[1:]],
            "preOpenPrivateMiB":pre["privateBytes"]/2**20,"afterOpenPrivateMiB":post["privateBytes"]/2**20,
            "preOpenWorkingSetMiB":pre["workingSet"]/2**20,"afterOpenWorkingSetMiB":post["workingSet"]/2**20,
        })
    assert all(len(g)==3 for g in groups.values()),"Require full same-host interleaved plan."
    summary={m:{k:round(median(r[k] for r in rows),3) for k in rows[0] if k not in [
        "run","warmClickToHwndVisibleMs","sameFirstScreenControlGeometryAndStateAsFirstStock"]} for m,rows in groups.items()}
    configs={m:json.loads((root/(m+"-build.json")).read_text(encoding="utf-8")) for m in groups}
    write(out,{"scope":"isolated x64 Server 2025; process-cold, no instrumentation/profiler beyond the same observation harness; not full release package",
               "frames":"real Win32 click/own HWND/WPF content, not physical light output",
               "variants":groups,"medians":summary,"publishConfigurations":configs,
               "allFirstScreenControlRectanglesAndLogicalStatesMatch":all(r["sameFirstScreenControlGeometryAndStateAsFirstStock"] for rs in groups.values() for r in rs)})
    assert all(r["sameFirstScreenControlGeometryAndStateAsFirstStock"] for rs in groups.values() for r in rs), \
        "First-screen control geometry/state drift: don't claim the same work."

if sys.argv[1]=="verify": verify(Path(sys.argv[2]),sys.argv[3],Path(sys.argv[4]))
else: compare(Path(sys.argv[2]),Path(sys.argv[3]))
