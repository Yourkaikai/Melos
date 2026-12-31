namespace AFMediaBar.Classes.Settings;

/// <summary>每种卡片在当前设置窗口中各保留一次可撤销编辑，拖动合并为一次。 / Keep one edit per surface and settings session, coalescing slider drags.</summary>
internal sealed class SurfaceEditHistory
{
    private sealed record EditStep(AppSettings Before, AppSettings After);

    private readonly Dictionary<SettingsResetScope, EditStep> _edits = [];
    private AppSettings? _start;
    private SettingsResetScope _scope;
    private bool _applying;
    private EditStep? _previous;

    internal event Action? Edited;

    // UI Automation and popup selections can change a binding without a routed key or mouse event.
    // The mutation owns its undo boundary. A drag only extends that boundary across several writes.
    internal void Edit(SettingsResetScope scope, Action action)
    {
        if (_applying)
        {
            action();
            return;
        }

        bool single = _start is null || _scope != scope;
        Begin(scope);
        _applying = true;
        try { action(); }
        finally
        {
            _applying = false;
            Observe(scope, true);
            if (single) End();
            Edited?.Invoke();
        }
    }

    public void End()
    {
        _start = null;
        _previous = default;
    }

    public void Clear()
    {
        End();
        _edits.Clear();
    }

    public void Begin(SettingsResetScope scope)
    {
        if (_start is not null && _scope == scope)
        {
            // Press and drag can both announce the same gesture. A queued settings change
            // can also arrive after the next slider tick, so recheck before writing.
            RefreshDragBaseline();
            return;
        }

        _scope = scope;
        if (_edits.TryGetValue(scope, out _previous) && Changed(scope, _previous.After, _previous.Before))
        {
            _previous = null;
            _edits.Remove(scope);
        }
        _start = SettingsManager.Current.Clone();
    }

    private void RefreshDragBaseline(bool reset = false)
    {
        if (_start is null) return;
        var expected = _edits.TryGetValue(_scope, out var active) ? active.After : _start;
        if (!reset && !Changed(_scope, expected)) return;

        // The thumb or key is still down. Only the remaining ticks belong to this undo.
        _edits.Remove(_scope);
        _previous = null;
        _start = SettingsManager.Current.Clone();
    }

    // Height and font also belong to Appearance. Only an edit that moved those
    // controls owns their undo. A later Appearance change must survive other undos.
    private static bool Changed(SettingsResetScope scope, AppSettings snapshot, AppSettings? before = null) =>
        SettingsManager.CanReset(scope, snapshot) || scope switch
        {
            SettingsResetScope.DisplayModes =>
                snapshot.TaskbarBarEnabled != SettingsManager.Current.TaskbarBarEnabled ||
                (before?.LayoutThicknessScalePercent != snapshot.LayoutThicknessScalePercent &&
                 snapshot.LayoutThicknessScalePercent != SettingsManager.Current.LayoutThicknessScalePercent) ||
                (before?.TaskbarExperience.MediaFontSizePercent != snapshot.TaskbarExperience.MediaFontSizePercent &&
                 snapshot.TaskbarExperience.MediaFontSizePercent != SettingsManager.Current.TaskbarExperience.MediaFontSizePercent),
            SettingsResetScope.DesktopCard => snapshot.DesktopCard.IsOpen != SettingsManager.Current.DesktopCard.IsOpen,
            _ => false
        };

    public void Observe(SettingsResetScope scope, bool userEditing)
    {
        if (_applying) return;
        if (!userEditing)
        {
            ObserveExternalChange();
            return;
        }
        if (scope != _scope || _start is null) return;
        if (Changed(scope, _start))
            _edits[scope] = new EditStep(_start, SettingsManager.Current.Clone());
        else if (_previous is not null)
            _edits[scope] = _previous;
        else
            _edits.Remove(scope);
    }

    // A reset can leave the same values in place. Invalidate its old snapshot even then.
    // A reset confirmed in this editor goes through Edit and owns a fresh undo step.
    internal void ObserveExternalChange(SettingsChangedEventArgs? change = null)
    {
        if (_applying) return;
        if (change is { ResetScope: SettingsResetScope.All } or { ResetScope: null, PropertyName: null })
        {
            Clear();
            return;
        }

        // The legacy layout reset also owns capsule placement, orientation and visibility.
        var reset = change?.ResetScope == SettingsResetScope.Layout ? SettingsResetScope.DisplayModes : change?.ResetScope;
        RefreshDragBaseline(reset == _scope);
        foreach (var (scope, step) in _edits)
            if (reset == scope || Changed(scope, step.After, step.Before))
                _edits.Remove(scope);
    }

    public bool CanUndo(SettingsResetScope scope) =>
        _edits.TryGetValue(scope, out var step) && !Changed(scope, step.After, step.Before);

    public void Undo(SettingsResetScope scope)
    {
        if (!CanUndo(scope)) return;
        var (before, after) = _edits[scope];
        if (_scope == scope) End();
        _edits.Remove(scope);
        RestoreEdit(scope, before, after);
    }

    internal bool Reset(SurfaceResetPlan plan)
    {
        if (plan.GetConfirmedSettings() is not { } next) return false;
        Edit(plan.Scope, () => SettingsManager.Replace(next, plan.Scope));
        return true;
    }

    private void RestoreEdit(SettingsResetScope scope, AppSettings before, AppSettings after)
    {
        _applying = true;
        try
        {
            // An undo includes the live visibility or theme switch. Restore it in the same
            // operation so it cannot be mistaken for a new edit during startup recovery.
            var next = SettingsResetPolicy.RestoreSurface(scope, SettingsManager.Current, before);
            switch (scope)
            {
                case SettingsResetScope.DisplayModes:
                    next.TaskbarBarEnabled = before.TaskbarBarEnabled;
                    if (before.LayoutThicknessScalePercent != after.LayoutThicknessScalePercent)
                        next.LayoutThicknessScalePercent = before.LayoutThicknessScalePercent;
                    if (before.TaskbarExperience.MediaFontSizePercent != after.TaskbarExperience.MediaFontSizePercent)
                        next.TaskbarExperience = next.TaskbarExperience with { MediaFontSizePercent = before.TaskbarExperience.MediaFontSizePercent };
                    break;
                case SettingsResetScope.DesktopCard:
                    next.DesktopCard = next.DesktopCard with { IsOpen = before.DesktopCard.IsOpen };
                    break;
            }
            SettingsManager.Replace(next, scope);
        }
        finally { _applying = false; }
    }
}
