"""Only apply diagnostics in an explicitly named throwaway worktree; no released changes."""
import json
from collections import defaultdict
from pathlib import Path
import sys

CTOR = Path("src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.xaml.cs")
PREF = Path("src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.Preferences.cs")
new_unit = r"""using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace AFMediaBar.Views.Windows;

// QA-only append in memory, serialize at process exit only.
internal static class __PanelQaBoundaries
{
    private readonly record struct Marker(string Id, long At, long JitTicks, long AllocBytes);
    private static readonly List<Marker> Marks = new(512);
    private static readonly string? Output = Environment.GetEnvironmentVariable("MELOS_QA_PANEL_BOUNDARIES");

    static __PanelQaBoundaries()
    {
        if (string.IsNullOrEmpty(Output)) throw new InvalidOperationException("isolated QA source, never use as an application");
        AppDomain.CurrentDomain.ProcessExit += (_,_) =>
        {
            lock (Marks)
            {
                using var writer = new StreamWriter(Output);
                writer.WriteLine(JsonSerializer.Serialize(new { frequency = Stopwatch.Frequency }));
                foreach (var mark in Marks) writer.WriteLine(JsonSerializer.Serialize(mark));
            }
        };
    }

    internal static void Mark(string label)
    {
        var now = Stopwatch.GetTimestamp();
        var jit = System.Runtime.JitInfo.GetCompilationTime(currentThread:true).Ticks;
        lock (Marks)
            Marks.Add(new(label, now, jit, GC.GetAllocatedBytesForCurrentThread()));
    }
}
"""

def replace_once(s: str, expected: str, replacement: str) -> str:
    if s.count(expected) != 1:
        raise ValueError(f"expected exactly one full source needle {expected[:125]!r}, got {s.count(expected)}")
    return s.replace(expected, replacement)

def surround(s: str, phase: str, body: str, indent=8) -> str:
    lead = " " * indent
    return replace_once(s, body, f'{lead}__PanelQaBoundaries.Mark("{phase}.begin");\n'
                         f'{body}\n{lead}__PanelQaBoundaries.Mark("{phase}.end");')

def apply(root: Path):
    if not root.name.startswith("distinct-stage-diagnostic-"):
        raise RuntimeError("do not instrument a regular checkout")
    c = (root / CTOR).read_text(encoding="utf-8-sig")
    i = c.index("        _pruneCoordinator = pruneCoordinator;")
    j = c.index("    public void ToggleNear(", i)
    window_ctor = c[i:j]
    for tag, code in [
        ("cold.InitializeComponent-BAML", "        InitializeComponent();"),
        ("cold.wire-visual-events", "        InitializePanelVisuals();"),
        ("cold.resolve-panel-UpdateService", "        _updateService = App.Services.GetService<UpdateService>();"),
        ("cold.initialize-preferences", "        InitializePanelPreferences();"),
        ("cold.initialize-lyric-motion", "        InitializePanelLyricMotion();"),
        ("cold.initialize-actual-interactions", "        InitializePanelInteractions();"),
        ("cold.initial-motion", "        ApplyMotionEffects();"),
        ("cold.attach-rounded-surface", "        appearanceService.AttachCustomRoundedSurface(this);"),
        ("cold.subscribe-and-update-badge", window_ctor[window_ctor.index("        _mediaSessionService.SnapshotChanged +="):window_ctor.index("        Closed += OnClosed;")].rstrip()),
        ("cold.initialize-panel-timers", window_ctor[window_ctor.index("        Closed += OnClosed;"):window_ctor.index("        ApplySnapshot(")].rstrip()),
        ("cold.first-media-snapshot", "        ApplySnapshot(_mediaSessionService.CurrentSnapshot ?? MediaSnapshot.Disconnected);"),
        ("cold.repeated-favorite-state", "        ApplyFavoriteState(_qqMusicFavorite.CurrentState);"),
        ("cold.apply-full-panel-sections", "        ApplyFullPanelSettings(animate: false);"),
    ]:
        window_ctor = surround(window_ctor, tag, code)
    c = c[:i] + window_ctor + c[j:]
    i = c.index("        _anchor = anchor;",c.index("        if (IsVisible)\n",c.index("private void ToggleNearPhysical")))
    i = c.index("        _anchor = anchor;",i+1) # new-opening branch, not the already open path
    j = c.index("\n    }",i)
    show = c[i:j]
    for tag, code in [
        ("show.pre-show-motion-colour-entrance", "        ApplyMotionEffects();\n        SyncPanelGlowColor();\n        PreparePanelEntrance();"),
        ("show.native-window-Show", "        Show();"),
        ("show.explicit-first-UpdateLayout", "        UpdateLayout();"),
        ("show.position-and-possibly-extra-layout", "        PositionNear(anchor, targetMonitorDeviceId);"),
        ("show.second-entrance-and-animation", "        BeginOpenAnimation();"),
        ("show.audio-async-prefix", "        _ = RefreshAudioAsync();"),
        ("show.activate", "        Activate();"),
        ("show.defer-background-refresh", "        ScheduleDeferredOpenRefresh();"),
    ]:
        show = surround(show, tag, code)
    c = c[:i] + show + c[j:]
    (root / CTOR).write_text(c, encoding="utf-8")
    p = (root / PREF).read_text(encoding="utf-8-sig")
    i=p.index("        var melodyMenu = MelodyHoverHintButton.ContextMenu;")
    j=p.index("    private void PanelPreferences_Changed", i)
    preferences = p[i:j]
    for tag, code in [
        ("pref.offscreen-melody-menu-construction", preferences[:preferences.index("        _lastPanelPreferences =")].rstrip()),
        ("pref.first-density-and-pointer", "        ApplyPanelDensity();\n        PanelGradFlow.AttachPointer(PanelRoot);"),
        ("pref.shared-player-visual-theme", "        ApplyPlayerVisualTheme();"),
        ("pref.popup-appearance", "        RefreshCardPopupGlass();"),
    ]:
        preferences = surround(preferences, tag, code)
    p=p[:i]+preferences+p[j:]
    (root / PREF).write_text(p,encoding="utf-8")
    (root / CTOR.with_name("__PanelQaBoundaries.generated.cs")).write_text(new_unit,encoding="utf-8")

def report(source, dest):
    with open(source,encoding="utf-8-sig") as f:
        frequency = json.loads(f.readline())["frequency"]
        active=defaultdict(list)
        durations=defaultdict(list)
        for p in map(json.loads,f):
            phase, suffix=p["Id"].rsplit(".",1)
            if suffix=="begin":
                active[phase].append(p)
            else:
                start=active[phase].pop()
                durations[phase].append({
                    "elapsedMs": round((p["At"]-start["At"])*1000/frequency,3),
                    "uiJitMs": round((p["JitTicks"]-start["JitTicks"])/10000,3),
                    "allocatedOnUiBytes": p["AllocBytes"]-start["AllocBytes"],
                })
    if any(active.values()) or len(durations["cold.InitializeComponent-BAML"])!=3 or len(durations["show.native-window-Show"])!=3:
        raise ValueError("broken experimental markers/3 actual panel traversals required")
    with open(dest,"w",encoding="utf-8") as f:
        json.dump({"scope":"instrumented disposable build, inclusive diagnostic time; do not compare to unmarked stock timings or add nested phases",
                    "freshProcessFirstThenWarm": True, "durations":durations},f,ensure_ascii=False,indent=2)
    print(json.dumps(durations,ensure_ascii=False))

if sys.argv[1]=="apply":
    apply(Path(sys.argv[2]))
elif sys.argv[1]=="report":
    report(sys.argv[2],sys.argv[3])
