"""A one-block source counterfactual, only inside an owned disposable Windows CI worktree."""
from pathlib import Path
import sys

root=Path(sys.argv[1]).resolve()
if not root.name.startswith("own-palette-batch-worktree-"):
    raise RuntimeError("Only on a disposable owned QA worktree")
path=root/"src/AFMediaBar/Views/Windows/TaskbarFullPanelWindow.Appearance.cs"
raw=path.read_bytes()
uses_crlf=b"\r\n" in raw
s=raw.decode("utf-8").replace("\r\n","\n")
old="""        SettingsGlassPalette.Apply(Resources, theme.IsDark, theme.Accent, highContrast);
        SettingsGlassPalette.ApplyPopup(Resources, theme.Surface, theme.Accent, theme.IsDark, highContrast);
        SettingsGlassPalette.ApplyPopupControls(Resources, theme.Surface, theme.Accent, theme.IsDark, highContrast);"""
new="""        var resources = Resources;
        resources.BeginInit();
        try
        {
            SettingsGlassPalette.Apply(resources, theme.IsDark, theme.Accent, highContrast);
            SettingsGlassPalette.ApplyPopup(resources, theme.Surface, theme.Accent, theme.IsDark, highContrast);
            SettingsGlassPalette.ApplyPopupControls(resources, theme.Surface, theme.Accent, theme.IsDark, highContrast);
        }
        finally
        {
            resources.EndInit();
        }"""
if s.count(old)!=1:
    raise RuntimeError("Unexpected source: exact released write sequence missing")
s=s.replace(old,new)
path.write_bytes(s.replace("\n","\r\n" if uses_crlf else "\n").encode("utf-8"))
