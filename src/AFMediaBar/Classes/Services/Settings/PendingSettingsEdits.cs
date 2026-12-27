using AFMediaBar.Classes.Settings;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AFMediaBar.Classes.Services;

/// <summary>Only lives while the original settings file is unreadable. A final diff alone loses an explicit
/// choice that happens to match the temporary value shown at startup.</summary>
internal sealed class PendingSettingsEdits(AppSettings fallback, JsonSerializerOptions options)
{
    internal AppSettings Fallback { get; } = fallback;
    private readonly JsonObject _original = JsonSerializer.SerializeToNode(fallback, options)!.AsObject();
    private readonly HashSet<string> _reselected = [];
    private readonly HashSet<string> _docks = new(StringComparer.OrdinalIgnoreCase);
    private JsonObject? _last;

    internal void Observe(AppSettings current, string? propertyName)
    {
        // An undo replaces a surface snapshot. It establishes the next starting point,
        // but does not turn every field of that snapshot into an explicit selection.
        if (propertyName is null)
        {
            _reselected.Clear();
            _docks.Clear();
            _last = ToObject(current);
            return;
        }

        var key = options.PropertyNamingPolicy!.ConvertName(propertyName);
        var property = options.GetTypeInfo(typeof(AppSettings)).Properties.FirstOrDefault(p => p.Name == key);
        if (property?.Get is null) return;

        // A slider may update many times. Only serialize the property that raised the event.
        var value = JsonSerializer.SerializeToNode(property.Get(current), property.PropertyType, options);
        _last ??= new JsonObject();
        if (_last.TryGetPropertyValue(key, out var previous))
            RecordReturns(key, previous, value, _original[key]);
        _last[key] = value;
    }

    private void RecordReturns(string path, JsonNode? previous, JsonNode? value, JsonNode? original)
    {
        if (previous is JsonObject before && value is JsonObject after && original is JsonObject start)
        {
            foreach (var key in before.Select(x => x.Key).Union(after.Select(x => x.Key)))
                RecordReturns($"{path}.{key}", before[key], after[key], start[key]);
            return;
        }

        if (path == "monitorDocks" && value is JsonArray monitors && previous is JsonArray prior)
        {
            foreach (var dock in monitors.OfType<JsonObject>())
                if (dock["deviceId"] is JsonValue id && !prior.Any(old => JsonNode.DeepEquals(old, dock)))
                    _docks.Add(id.ToString());
        }

        // Lists of providers, shortcuts, monitors etc. have membership-specific merging rules.
        // Complete layout choices, including a deliberate return to automatic docking, are atomic.
        if ((previous is JsonArray || value is JsonArray) &&
            path is not ("monitorDocks" or "taskbarExperience.restComponentOrder" or "taskbarExperience.idleComponents"))
            return;
        if (!JsonNode.DeepEquals(previous, value) && JsonNode.DeepEquals(value, original))
            _reselected.Add(path);
    }

    private JsonObject ToObject(AppSettings value) => JsonSerializer.SerializeToNode(value, options)!.AsObject();

    internal AppSettings Apply(AppSettings edited, AppSettings restored)
    {
        var target = ToObject(restored);
        Merge(_original, ToObject(edited), target, "");
        var merged = target.Deserialize<AppSettings>(options)!;
        if (SettingsResetPolicy.SameTarget(Fallback, edited))
        {
            merged.TaskbarTargetMonitorDeviceIds = restored.TaskbarTargetMonitorDeviceIds;
            merged.TaskbarTargetMonitorDeviceId = restored.TaskbarTargetMonitorDeviceId;
        }
        if (edited.MonitorDocks.Count == 0 && (Fallback.TaskbarDock != edited.TaskbarDock ||
            _reselected.Overlaps(["monitorDocks", "position", "taskbarBarManualPadding", "taskbarBarSlotCenter"])))
        {
            merged.TaskbarDock = edited.TaskbarDock;
            merged.MonitorDocks = edited.MonitorDocks;
        }
        // A move owns both coordinates even when only one axis moved.
        else if (edited.MonitorDocks.Count > 0)
        {
            // A drag on one screen must not replace untouched placements recovered from disk.
            var retired = Fallback.MonitorDocks.Select(dock => dock.DeviceId).Except(
                edited.MonitorDocks.Select(dock => dock.DeviceId), StringComparer.OrdinalIgnoreCase)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            merged.MonitorDocks = [.. edited.MonitorDocks.Where(d => _docks.Contains(d.DeviceId) || !Fallback.MonitorDocks.Contains(d)),
                .. restored.MonitorDocks.Where(dock => !retired.Contains(dock.DeviceId))];
        }
        var desktop = edited.DesktopCard;
        if (Fallback.DesktopCard.Left != desktop.Left || Fallback.DesktopCard.Top != desktop.Top ||
            _reselected.Overlaps(["desktopCard.left", "desktopCard.top"]))
            merged.DesktopCard = merged.DesktopCard with { Left = desktop.Left, Top = desktop.Top };
        return merged;
    }

    private void Merge(JsonObject before, JsonObject after, JsonObject target, string prefix)
    {
        foreach (var key in target.Select(pair => pair.Key).ToArray())
            if (!after.ContainsKey(key) && _reselected.Contains(prefix + key)) target.Remove(key);

        foreach (var (key, _) in before)
            if (!after.ContainsKey(key)) target.Remove(key);

        foreach (var (key, value) in after)
        {
            if (before[key] is JsonObject oldChild && value is JsonObject newChild && target[key] is JsonObject child)
                Merge(oldChild, newChild, child, $"{prefix}{key}.");
            else if (!JsonNode.DeepEquals(before[key], value) || _reselected.Contains(prefix + key))
                target[key] = value?.DeepClone();
        }
    }
}
