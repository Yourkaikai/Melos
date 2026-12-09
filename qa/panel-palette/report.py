"""Only compare same-run true native input samples after native resource and UI path gates."""
import json
from pathlib import Path
from statistics import median
import sys

ev=Path(sys.argv[1])
records=json.loads((ev/"records.json").read_text(encoding="utf-8-sig"))
buckets={a:{"cold":[],"warm":[]} for a in ("stock","batch")}
cases={}
evidence={"source":"released V1.4.2, counterfactual changed one block in disposable worktree",
          "host":"same Server 2025 GitHub VM; process cold, not fresh boot; no ReadyToRun, preload or profiler",
          "route":"verified Windows mouse into owned WPF launcher, then same work-area open; not physical user click-to-photon",
          "media":"actual owned Edge via Windows media transport, album art and timed lyrics injected only for the independent visual-semantic gate",
          "policy":"strict value / binding / paired real-window equivalence before timing comparison",
          "fullNativePixelMatch":None,"conclusionsEligible":False,"errors":[]}

def demand(pred,why):
    if not pred: raise RuntimeError(why)

def result_from_file(rec):
    p=ev/rec["key"]/"01-cold.ndjson"
    rows=[json.loads(l) for l in p.read_text(encoding="utf-8-sig").splitlines() if l.strip()]
    named=lambda stage:[r["data"] for r in rows if r["stage"]==stage]
    demand(rec["result"]=="pass" and named("result") and named("result")[-1].get("conditionCoverage")=="complete",
           rec["key"]+" did not complete "+str(named("result"))+" "+str(named("error")))
    opens=named("panel-open")
    demand(len(opens)==3 and len(named("panel-close"))==3 and all(q["inputRoute"]=="verified-window-mouse" for q in opens),
           rec["key"]+" missing true input or native window close")
    if rec["semantics"]:
        proof=named("palette-semantic")
        demand(len(proof)==3 and len(named("palette-contract-pass"))==1,rec["key"]+" missing WPF resource contract result")
        cases[rec["kind"]]=proof
    else:
        boot=named("panel-boot")
        demand(len(boot)==1 and not any("counterfactual" in f["name"] for f in boot[0]["phases"]),"prewarm mixed with stock route")
        rd=lambda v,name: next(f["ms"] for f in v["landmarks"] if f["name"]==name)
        for row in opens:
            buckets[rec["kind"]]["cold" if row["cold"] else "warm"].append({
                "firstHwndVisibleMs": row["visibilityUpperBoundMs"],
                "firstWpfContentRenderedMs":rd(row,"wpf-content-rendered"),
                "panelFactoryMs":row["constructMs"],
                "showMs":row["stockShowRouteMs"],
                "nativeInputQueueTailMs":row["nativeMessagesDuringFactoryOrShow"]["max"],
                "panelArea": [row["width"],row["height"]]
            })
    return opens

for rec in records:
    try:
        result_from_file(rec)
    except Exception as exc: evidence["errors"].append(str(exc))
try:
    for arm,n in buckets.items():
        demand(len(n["cold"])==5 and len(n["warm"])==10,arm+" incomplete timed samples")
    hard=["index","keys","hash","hc","IsDark","tooltip","popupMenuLabel","lyric","darkArgb","popupSurface","popupRim",
          "panelSize","popupSize","dpi"]
    for left,right in zip(cases["stock"],cases["batch"],strict=True):
        differences={k:[left.get(k),right.get(k)] for k in hard if left.get(k)!=right.get(k)}
        demand(not differences,"Unmatched actual native semantic case: "+str(differences))
    evidence["fullNativePixelMatch"]=[
        {k:l[k]==r[k] for k in ("audioPaint","fullCardPaint")} for l,r in zip(cases["stock"],cases["batch"],strict=True)
    ]
    # Exact popup content on these frozen poses is an additional independent check.
    # Main-card bitmap can include non-deterministic renderer/timer pixels; never call it pixel-identical on diff.
    demand(all(x["audioPaint"] for x in evidence["fullNativePixelMatch"]),"Live audio flyout color/layout pixels differ")
except Exception as exc:
    evidence["errors"].append(str(exc))
evidence["conclusionsEligible"]=not evidence["errors"]
evidence["semanticPairs"]=cases
evidence["pairedObservationsMs"]=buckets
if evidence["conclusionsEligible"]:
    observed={}
    for arm,per_phase in buckets.items():
        observed[arm]={}
        for phase,rows in per_phase.items():
            observed[arm][phase]={}
            for k in ("firstHwndVisibleMs","firstWpfContentRenderedMs","panelFactoryMs","showMs","nativeInputQueueTailMs"):
                vals=[r[k] for r in rows if r[k] is not None]
                if vals: observed[arm][phase][k]={"n":len(vals),"min":min(vals),"median":median(vals),"max":max(vals)}
    evidence["descriptivesMs"]=observed
(ev/"comparison.json").write_text(json.dumps(evidence, ensure_ascii=False, indent=2),encoding="utf-8")
print("PALETTE_GATE "+json.dumps({k:v for k,v in evidence.items() if k not in ("semanticPairs","pairedObservationsMs")},ensure_ascii=False))
if not evidence["conclusionsEligible"]: sys.exit(3)
