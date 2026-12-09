using AFMediaBar.Classes.Settings;

namespace AFMediaBar.Classes.Services;

/// <summary>针对稳定应用来源标识执行 SMTC 允许列表判断。 / Applies the SMTC allow-list to stable application source identifiers.</summary>
public static class MediaSourceFilterPolicy
{
    public static bool IsAllowed(string? sourceId, SmtcSourceFilterSettings settings)
    {
        if (MediaSourceKindPolicy.IsBlockedSource(sourceId)) return false;
        settings = settings.Normalize();
        if (!settings.Enabled)
            return true;
        if (string.IsNullOrWhiteSpace(sourceId))
            return false;
        var trimmed = sourceId.Trim();
        if (settings.AllowedSourceIds!.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
            return true;

        var family = MediaSourceKindPolicy.TryResolveCanonicalFamily(trimmed);
        return family is not null && settings.AllowedSourceIds!.Any(allowed =>
            string.Equals(MediaSourceKindPolicy.TryResolveCanonicalFamily(allowed), family, StringComparison.Ordinal));
    }
}
