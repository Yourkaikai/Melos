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
    private JsonObject? _last;

    internal void Observe(AppSettings current, string? propertyName)
    {
        // An undo replaces a surface snapshot. It establishes the next starting point,
        // but does not turn every field of that snapshot into an explicit selection.
        if (propertyName is null)
        {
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
            foreach (var (key, child) in after)
                RecordReturns($"{path}.{key}", before[key], child, start[key]);
            return;
        }

        // Lists of providers, shortcuts, monitors etc. have membership-specific merging rules.
        // Only the two complete layout choices are assigned as a whole.
        if ((previous is JsonArray || value is JsonArray) &&
            path is not ("taskbarExperience.restComponentOrder" or "taskbarExperience.idleComponents"))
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
        if (Fallback.TaskbarDock != edited.TaskbarDock ||
            _reselected.Overlaps(["position", "taskbarBarManualPadding", "taskbarBarSlotCenter"]))
        {
            merged.TaskbarDock = edited.TaskbarDock;
            merged.MonitorDocks = edited.MonitorDocks;
        }
        // A move owns both coordinates even when only one axis moved.
        var desktop = edited.DesktopCard;
        if (Fallback.DesktopCard.Left != desktop.Left || Fallback.DesktopCard.Top != desktop.Top ||
            _reselected.Overlaps(["desktopCard.left", "desktopCard.top"]))
            merged.DesktopCard = merged.DesktopCard with { Left = desktop.Left, Top = desktop.Top };
        return merged;
    }

    private void Merge(JsonObject before, JsonObject after, JsonObject target, string prefix)
    {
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
