"""Inclusive managed-stack counts, not exact exclusive time or a traced-vs-untraced A/B."""
from collections import Counter, defaultdict
import json
import re
import sys

with open(sys.argv[1], encoding="utf-8-sig") as f:
    report = json.load(f)

symbols = [f["name"] for f in report["shared"]["frames"]]
panel = re.compile(r"(?:^|[^A-Za-z])TaskbarFullPanelWindow", re.I)
ctor = re.compile(r"TaskbarFullPanelWindow(?:::|\.)[^a-zA-Z]{0,2}(?:ctor|new)\b", re.I)
opening = re.compile(r"(?:TaskbarFullPanelWindow.*(?:ToggleNearPhysical|ShowAtWorkArea)|OpenActualPanel)", re.I)
closing = re.compile(r"TaskbarFullPanelWindow.*(?:RequestClose|OnClosed|DisposePanel)", re.I)
click = re.compile(r"NativeIdle.*(?:MousePress|OpenActualPanel)", re.I)

groups = {
    "initialize_component_and_baml": r"InitializeComponent|LoadBaml|Baml2006|WpfXamlLoader|XamlObjectWriter|LoadComponent",
    "resource_lookup_or_dictionary": r"ResourceDictionary|DeferredResourceReference|FindResource|StaticResourceExtension|DynamicResourceExtension|ResourceReferenceExpression",
    "binding_or_dp_first_value": r"BindingExpression|DataBindEngine|StyleHelper|DependencyObject.*(?:UpdateEffective|ProcessCoerceValue|EvaluateEffectiveValue)|PropertyPathWorker",
    "presentation_preferences": r"InitializePanelPreferences|ApplyPanelDensity|ApplyPlayerVisualTheme|RefreshCardPopupGlass",
    "melody_context_menu": r"MenuItem|ContextMenu",
    "lyrics": r"InitializePanelLyricMotion|KineticLyric|LyricTransitionText|PanelLyric|UpdateLyrics|LyricLinePresenter",
    "background_artwork_tint": r"PanelGradFlow|GradFlowSurface|Panoramic|Palette|SyncPanelGlowColor|GlassAppearance|Backdrop|Artwork|StandbySleeveArt",
    "high_refresh_motion": r"DisplayRefreshRatePolicy|HardwarePerformanceTierPolicy|ResolvePanelMotion|ApplyMotionEffects|UpdatePlaybackMotion|SetDesiredFrameRate|RateLimiter|GlassControlMotion",
    "first_snapshot": r"TaskbarFullPanelWindow.*(?:ApplySnapshot|ApplyFullPanelSettings|BeginTrackPresentationTransition|ApplyFavoriteState|RefreshHeroDeckLayout)",
    "layout_native_host": r"UpdateLayout|(?:UIElement|FrameworkElement).*Measure|(?:UIElement|FrameworkElement).*Arrange|HwndSource|PositionNear|TrySyncFixedPanelEnvelope|EnsurePanelResizeCursors",
    "audio_prefix": r"RefreshAudioCoreAsync|RefreshAudioAsync|AudioInteractionService|AudioEndpoint|MMDevice",
    "window_focus_after_show": r"(?:Window|TaskbarFullPanelWindow).*Activate\(|NativeMethods.*(?:SetWindowPos|SetForegroundWindow)",
    "jit_or_runtime_helpers": r"\b(?:JIT|prestub)\b|RuntimeTypeHandle|RuntimeMethodHandle|RuntimeHelpers",
}
labels = {name: re.compile(pattern, re.I) for name, pattern in groups.items()}
acc = defaultdict(lambda: {"samples": 0, "weight": 0.0, "groups": Counter(), "named_frames": Counter(), "leaves": Counter(), "threads": Counter()})
def observed_stack_segments(prof):
    # Current official Microsoft PerfView export writes evented profiles. Earlier
    # Speedscope producers may already give sampled stacks. Both originate from
    # runtime sampling and represent estimated stack incidence, not method timers.
    if prof.get("type") == "sampled":
        yield from zip(prof["samples"], prof.get("weights", [1] * len(prof["samples"])))
    elif prof.get("type") == "evented":
        active=[]
        previous=float(prof["startValue"])
        for ev in prof["events"]:
            at=float(ev["at"])
            if active and at>previous:
                yield list(active), at-previous
            if ev["type"]=="O":
                active.append(ev["frame"])
            elif ev["type"]=="C":
                if not active or active.pop()!=ev["frame"]:
                    raise ValueError("malformed nested frame close in diagnostic export")
            previous=at

sampled = 0
for prof in report["profiles"]:
    for ids, weight in observed_stack_segments(prof):
        fs = [symbols[int(i)] for i in ids]
        if not any(panel.search(f) or click.search(f) for f in fs):
            continue
        sampled += 1
        if any(ctor.search(f) for f in fs):
            phase = "panel-construction"
        elif any(closing.search(f) for f in fs):
            phase = "panel-close"
        elif any(opening.search(f) for f in fs):
            phase = "panel-show-work-area"
        else:
            phase = "panel-other-lifecycle"
        a = acc[phase]
        a["samples"] += 1
        a["weight"] += float(weight)
        a["threads"][prof.get("name", "unknown")] += 1
        a["sourceProfileFlavor"] = prof.get("type","unknown")
        for label, rx in labels.items():
            if any(rx.search(f) for f in fs):
                a["groups"][label] += 1
        visible = [f for f in fs if len(f)<450 and any(x.search(f) for x in labels.values())]
        for frame in set(visible):
            a["named_frames"][frame] += 1
        if fs: a["leaves"][fs[-1][:450]] += 1

if sampled < 25 or not {"panel-construction", "panel-show-work-area"}.issubset(acc):
    raise SystemExit(f"Managed symbol coverage too weak: profiles={len(report['profiles'])}, named panel frames={sum(bool(panel.search(x)) for x in symbols)}, phase sample spans={dict((k,v['samples']) for k,v in acc.items())}.")
for stage, a in acc.items():
    a["named_frames"] = a["named_frames"].most_common(45)
    a["leaves"] = a["leaves"].most_common(12)
    a["threads"] = a["threads"].most_common(5)
result = {"instrumentation": "pinned Microsoft dotnet-trace EventPipe, managed sampled wall-time stack incidence",
          "do_not_use_for": "exclusive duration, untraced performance comparison or native/GPU attribution",
          "counts_overlap": True, "panel_associated_managed_sample_segments": sampled, "phases": acc}
with open(sys.argv[2], "w", encoding="utf-8") as f:
    json.dump(result, f, ensure_ascii=False, indent=2)
print(json.dumps({stage: {"samples": data["samples"], "groups": dict(data["groups"])}
                  for stage, data in acc.items()}, ensure_ascii=False))
