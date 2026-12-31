using System.Net;
using System.Text;

namespace AFMediaBar.Classes.Services;

/// <summary>Spotify 授权、换票或绑定流程所处阶段。 / Stage of a Spotify authorization, token exchange, or device binding attempt.</summary>
internal enum SpotifyAuthStage
{
    None,
    Authorize,
    TokenExchange,
    CredentialStore,
    BindDevice,
    Disconnect
}

/// <summary>Spotify 授权、换票或绑定失败的脱敏原因分类。 / Sanitized failure category for Spotify authorization, token exchange, or device binding.</summary>
internal enum SpotifyAuthFailureKind
{
    None,
    InvalidClientId,
    BrowserUnavailable,
    PortBusy,
    Timeout,
    AccessDenied,
    Cancelled,
    Network,
    HttpError,
    IncompleteScope,
    ProtectedStorage,
    RedirectedPath,
    StorageIo,
    DeviceMissing,
    Unexpected
}

/// <summary>携带脱敏阶段与失败分类的 Spotify 授权异常。 / Spotify authorization exception carrying a sanitized stage and failure category.</summary>
internal sealed class SpotifyAuthException(
    SpotifyAuthStage stage,
    SpotifyAuthFailureKind failureKind,
    string message,
    HttpStatusCode? httpStatus = null,
    string? oauthError = null,
    Exception? innerException = null)
    : InvalidOperationException(message, innerException)
{
    internal SpotifyAuthStage Stage { get; } = stage;
    internal SpotifyAuthFailureKind FailureKind { get; } = failureKind;
    internal HttpStatusCode? HttpStatus { get; } = httpStatus;
    internal string? OAuthError { get; } = SpotifyAuthDiagnostics.SanitizeOAuthError(oauthError);
}

/// <summary>保留阶段信息的 Spotify 主动取消异常。 / Explicit Spotify cancellation exception preserving the interrupted stage.</summary>
internal sealed class SpotifyAuthCanceledException(
    SpotifyAuthStage stage,
    string message,
    Exception? innerException = null)
    : OperationCanceledException(message, innerException)
{
    internal SpotifyAuthStage Stage { get; } = stage;
}

/// <summary>Spotify 授权链路的限频脱敏诊断记录与白名单解析器。 / Rate-limited, sanitized diagnostics logger and allowlist parser for Spotify authorization flows.</summary>
internal static class SpotifyAuthDiagnostics
{
    private const long RateLimitMilliseconds = 5_000;
    private static readonly Dictionary<string, long> NextReport = new(StringComparer.Ordinal);

    internal static string? SanitizeOAuthError(string? error) => error?.Trim().ToLowerInvariant() switch
    {
        "invalid_request" => "invalid_request",
        "invalid_client" => "invalid_client",
        "invalid_grant" => "invalid_grant",
        "unauthorized_client" => "unauthorized_client",
        "unsupported_grant_type" => "unsupported_grant_type",
        "invalid_scope" => "invalid_scope",
        "access_denied" => "access_denied",
        "server_error" => "server_error",
        "temporarily_unavailable" => "temporarily_unavailable",
        _ => null
    };

    internal static string FormatEvent(
        SpotifyAuthStage stage,
        string outcome,
        HttpStatusCode? httpStatus = null,
        string? oauthError = null)
    {
        var builder = new StringBuilder(64);
        builder.Append("auth stage=").Append(stage).Append(" outcome=").Append(outcome);
        if (httpStatus is { } status && (int)status is >= 100 and <= 599)
            builder.Append(" status=").Append((int)status);
        if (SanitizeOAuthError(oauthError) is { } safeError)
            builder.Append(" error=").Append(safeError);
        return builder.ToString();
    }

    internal static void ReportSuccess(SpotifyAuthStage stage)
    {
        if (stage == SpotifyAuthStage.None || AppLogService.Current is not { } log) return;
        var message = FormatEvent(stage, "Ok");
        if (!ShouldReport(message)) return;
        log.Info("Spotify", message);
    }

    internal static void ReportFailure(
        SpotifyAuthStage stage,
        SpotifyAuthFailureKind failure,
        HttpStatusCode? httpStatus = null,
        string? oauthError = null,
        Exception? error = null)
    {
        if (stage == SpotifyAuthStage.None || failure == SpotifyAuthFailureKind.None) return;
        if (error is not null)
            ServiceFailureLog.Report("Spotify", error, operation: "Auth." + stage);
        if (AppLogService.Current is not { } log) return;
        var message = FormatEvent(stage, failure.ToString(), httpStatus, oauthError);
        if (!ShouldReport(message)) return;
        log.Warn("Spotify", message);
    }

    // Reconstruct exclusively from allowlisted stage, outcome, HTTP status and RFC 6749 error tokens.
    internal static bool TryFormatSafeReport(string body, out string formatted)
    {
        formatted = string.Empty;
        if (string.IsNullOrEmpty(body) || body.Length > 160 || !body.StartsWith("auth ", StringComparison.Ordinal))
            return false;

        var parts = body[5..].Split(' ');
        if (parts.Length is < 2 or > 4) return false;

        if (!parts[0].StartsWith("stage=", StringComparison.Ordinal) ||
            !TryParseKnownStage(parts[0][6..], out var stage))
            return false;

        if (!parts[1].StartsWith("outcome=", StringComparison.Ordinal) ||
            !TryParseKnownOutcome(parts[1][8..], out var outcome))
            return false;

        int? statusCode = null;
        string? oauthError = null;
        for (int index = 2; index < parts.Length; index++)
        {
            var token = parts[index];
            if (token.StartsWith("status=", StringComparison.Ordinal))
            {
                if (statusCode.HasValue || oauthError is not null) return false;
                var rawStatus = token[7..];
                if (rawStatus.Length != 3 || !rawStatus.All(char.IsAsciiDigit) ||
                    !int.TryParse(rawStatus, out int parsed) || parsed is < 100 or > 599)
                    return false;
                statusCode = parsed;
            }
            else if (token.StartsWith("error=", StringComparison.Ordinal))
            {
                if (oauthError is not null) return false;
                var safe = SanitizeOAuthError(token[6..]);
                if (safe is null || !string.Equals(token[6..], safe, StringComparison.Ordinal))
                    return false;
                oauthError = safe;
            }
            else
            {
                return false;
            }
        }

        var builder = new StringBuilder(64);
        builder.Append("stage=").Append(stage).Append(" outcome=").Append(outcome);
        if (statusCode is { } code)
            builder.Append(" status=").Append(code);
        if (oauthError is not null)
            builder.Append(" error=").Append(oauthError);
        formatted = builder.ToString();
        return true;
    }

    internal static void ResetRateLimitForTests()
    {
        lock (NextReport) NextReport.Clear();
    }

    private static bool ShouldReport(string key)
    {
        long now = Environment.TickCount64;
        lock (NextReport)
        {
            if (NextReport.TryGetValue(key, out long due) && now < due) return false;
            if (NextReport.Count >= 128) NextReport.Clear();
            NextReport[key] = now + RateLimitMilliseconds;
            return true;
        }
    }

    private static bool TryParseKnownStage(string value, out SpotifyAuthStage stage)
    {
        if (Enum.TryParse(value, ignoreCase: false, out stage) &&
            Enum.IsDefined(stage) &&
            stage != SpotifyAuthStage.None &&
            string.Equals(stage.ToString(), value, StringComparison.Ordinal))
            return true;
        stage = SpotifyAuthStage.None;
        return false;
    }

    private static bool TryParseKnownOutcome(string value, out string outcome)
    {
        if (string.Equals(value, "Ok", StringComparison.Ordinal))
        {
            outcome = "Ok";
            return true;
        }
        if (Enum.TryParse<SpotifyAuthFailureKind>(value, ignoreCase: false, out var failure) &&
            Enum.IsDefined(failure) &&
            failure != SpotifyAuthFailureKind.None &&
            string.Equals(failure.ToString(), value, StringComparison.Ordinal))
        {
            outcome = failure.ToString();
            return true;
        }
        outcome = string.Empty;
        return false;
    }
}
