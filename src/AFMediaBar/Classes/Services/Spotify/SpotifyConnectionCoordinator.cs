using System.Net;
using System.Net.Sockets;

namespace AFMediaBar.Classes.Services;

/// <summary>当前在途的 Spotify 账号操作类型。 / Active Spotify account operation kind.</summary>
internal enum SpotifyOperationKind
{
    None,
    Connecting,
    FinishingSignIn,
    Binding,
    Disconnecting
}

/// <summary>设置页只需要公开应用编号和权限、绑定状态。 / UI projection without credentials or device identifiers.</summary>
internal sealed record SpotifyAccountStatus(string ClientId, bool HasLibraryScopes, bool IsBound)
{
    internal static SpotifyAccountStatus? From(SpotifyConnection? saved) => saved is null
        ? null : new(saved.ClientId, saved.HasLibraryScopes, saved.DeviceId is { Length: > 0 });

    public override string ToString() => nameof(SpotifyAccountStatus);
}

/// <summary>Spotify 连接与最近一次授权或绑定结果的不可变状态快照。 / Immutable snapshot of the Spotify connection and latest authorization or binding outcome.</summary>
internal sealed record SpotifyConnectionState(
    SpotifyAccountStatus? Connection,
    SpotifyOperationKind ActiveOperation,
    SpotifyAuthStage LastFailureStage,
    SpotifyAuthFailureKind LastFailure,
    HttpStatusCode? LastHttpStatus,
    string? LastOAuthError,
    string? PendingClientId)
{
    public override string ToString() => $"{ActiveOperation} {LastFailureStage} {LastFailure}";
    internal bool IsBusy => ActiveOperation != SpotifyOperationKind.None;
    internal bool IsConnected => Connection is not null;
    internal bool HasLibraryScopes => Connection?.HasLibraryScopes == true;
    internal bool IsBound => Connection?.IsBound == true;
    internal bool HasFailure => !IsBusy && LastFailure != SpotifyAuthFailureKind.None;
    internal bool CanConnect => !IsBusy && !HasLibraryScopes && !NeedsDisconnectRetry;
    internal bool CanBind => !IsBusy && IsConnected;
    internal bool CanCancel => ActiveOperation is SpotifyOperationKind.Connecting
        or SpotifyOperationKind.FinishingSignIn or SpotifyOperationKind.Binding;
    internal bool NeedsDisconnectRetry => HasFailure && LastFailureStage == SpotifyAuthStage.Disconnect &&
        LastFailure is SpotifyAuthFailureKind.StorageIo or SpotifyAuthFailureKind.RedirectedPath;
    internal bool CanDisconnect => !IsBusy && (IsConnected || NeedsDisconnectRetry);
    internal string EffectiveClientId => Connection?.ClientId ?? PendingClientId ?? SpotifyAuthorization.BundledClientId ?? string.Empty;
}

/// <summary>脱离设置页生命周期的 Spotify 授权、绑定与脱敏状态协调器。 / Page-independent coordinator managing in-flight Spotify authorization, binding, and sanitized status persistence.</summary>
internal sealed class SpotifyConnectionCoordinator : IDisposable
{
    private static readonly Lazy<SpotifyConnectionCoordinator> Shared = new(() => new(SpotifyTransport.Current));
    internal static SpotifyConnectionCoordinator Current => Shared.Value;

    internal static void ShutdownIfCreated()
    {
        if (Shared.IsValueCreated) Shared.Value.Dispose();
    }

    private readonly SpotifyTransport _transport;
    private readonly Func<string, bool>? _openBrowser;
    private readonly object _gate = new();
    private SpotifyConnectionState _state;
    private CancellationTokenSource? _pendingCts;
    private Task<SpotifyConnectionState>? _activeTask;
    private bool _disposed;

    internal SpotifyConnectionCoordinator(SpotifyTransport transport, Func<string, bool>? openBrowser = null)
    {
        _transport = transport;
        _openBrowser = openBrowser;
        // Do not miss a refresh or disconnect between reading the initial state and subscribing.
        lock (_gate)
        {
            _transport.ConnectionChanged += OnTransportConnectionChanged;
            _state = new SpotifyConnectionState(SpotifyAccountStatus.From(transport.Connection),
                SpotifyOperationKind.None, SpotifyAuthStage.None, SpotifyAuthFailureKind.None, null, null, null);
        }
    }

    internal SpotifyConnectionState CurrentState
    {
        get { lock (_gate) return _state; }
    }

    internal event Action<SpotifyConnectionState>? StateChanged;

    internal Task<SpotifyConnectionState> ConnectAsync(string? clientId)
    {
        var trimmed = clientId?.Trim() ?? string.Empty;
        if (!SpotifyAuthorization.IsClientId(trimmed))
        {
            SpotifyConnectionState invalidState;
            lock (_gate)
            {
                if (_disposed || _activeTask is { IsCompleted: false })
                    return _activeTask ?? Task.FromResult(_state);
                if (_state.NeedsDisconnectRetry) return Task.FromResult(_state);
                invalidState = _state = new SpotifyConnectionState(
                    SpotifyAccountStatus.From(_transport.Connection),
                    SpotifyOperationKind.None,
                    SpotifyAuthStage.Authorize,
                    SpotifyAuthFailureKind.InvalidClientId,
                    null,
                    null,
                    null);
            }
            Publish(invalidState);
            return Task.FromResult(invalidState);
        }

        return StartOperation(
            SpotifyOperationKind.Connecting,
            SpotifyAuthStage.Authorize,
            pendingClientId: trimmed,
            async cancellation =>
            {
                await _transport.ConnectAsync(trimmed, cancellation, _openBrowser, OnBrowserAuthorized).ConfigureAwait(false);
                return (SpotifyAuthStage.None, SpotifyAuthFailureKind.None, (HttpStatusCode?)null, (string?)null);
            });
    }

    private void OnBrowserAuthorized()
    {
        SpotifyConnectionState updated;
        lock (_gate)
        {
            if (_disposed || _state.ActiveOperation != SpotifyOperationKind.Connecting) return;
            updated = _state = _state with { ActiveOperation = SpotifyOperationKind.FinishingSignIn };
        }
        Publish(updated);
    }

    internal Task<SpotifyConnectionState> BindThisComputerAsync()
    {
        lock (_gate)
        {
            if (_disposed || _activeTask is { IsCompleted: false })
                return _activeTask ?? Task.FromResult(_state);
            if (_transport.Connection is null)
                return Task.FromResult(_state);
        }

        return StartOperation(
            SpotifyOperationKind.Binding,
            SpotifyAuthStage.BindDevice,
            pendingClientId: null,
            async cancellation =>
            {
                bool bound = await _transport.BindThisComputerAsync(cancellation).ConfigureAwait(false);
                return bound
                    ? (SpotifyAuthStage.None, SpotifyAuthFailureKind.None, (HttpStatusCode?)null, (string?)null)
                    : (SpotifyAuthStage.BindDevice, SpotifyAuthFailureKind.DeviceMissing, (HttpStatusCode?)null, (string?)null);
            });
    }

    internal Task<SpotifyConnectionState> DisconnectAsync()
    {
        lock (_gate)
        {
            if (_disposed || _activeTask is { IsCompleted: false })
                return _activeTask ?? Task.FromResult(_state);
        }

        return StartOperation(
            SpotifyOperationKind.Disconnecting,
            SpotifyAuthStage.Disconnect,
            pendingClientId: null,
            run: async _ =>
            {
                await _transport.DisconnectAsync().ConfigureAwait(false);
                return (SpotifyAuthStage.None, SpotifyAuthFailureKind.None, (HttpStatusCode?)null, (string?)null);
            },
            clearPendingClientId: true);
    }

    internal bool CancelPending()
    {
        CancellationTokenSource? pending;
        lock (_gate)
        {
            if (_disposed || !_state.CanCancel) return false;
            pending = _pendingCts;
        }
        return TryCancel(pending);
    }

    private static bool TryCancel(CancellationTokenSource? pending)
    {
        // Network cancellation callbacks may re-enter the coordinator. Do not run them under _gate.
        if (pending is null) return false;
        try { pending.Cancel(); return true; }
        catch (ObjectDisposedException) { return false; }
    }

    internal void ClearFailure()
    {
        SpotifyConnectionState? updated = null;
        lock (_gate)
        {
            if (_disposed || !_state.HasFailure || _state.NeedsDisconnectRetry) return;
            updated = _state = _state with
            {
                Connection = SpotifyAccountStatus.From(_transport.Connection),
                LastFailureStage = SpotifyAuthStage.None,
                LastFailure = SpotifyAuthFailureKind.None,
                LastHttpStatus = null,
                LastOAuthError = null
            };
        }
        Publish(updated);
    }

    public void Dispose()
    {
        CancellationTokenSource? pending;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            pending = _pendingCts;
            _pendingCts = null;
            StateChanged = null;
        }
        _transport.ConnectionChanged -= OnTransportConnectionChanged;
        TryCancel(pending);
    }

    private Task<SpotifyConnectionState> StartOperation(
        SpotifyOperationKind operation,
        SpotifyAuthStage defaultStage,
        string? pendingClientId,
        Func<CancellationToken, Task<(SpotifyAuthStage Stage, SpotifyAuthFailureKind Failure, HttpStatusCode? HttpStatus, string? OAuthError)>> run,
        bool clearPendingClientId = false)
    {
        CancellationTokenSource cts;
        SpotifyConnectionState startedState;
        Task<SpotifyConnectionState> task;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            if (_disposed || _activeTask is { IsCompleted: false })
                return _activeTask ?? Task.FromResult(_state);

            // Until the saved account is removed, a new failure would hide the only retry action.
            if (_state.NeedsDisconnectRetry && operation != SpotifyOperationKind.Disconnecting)
                return Task.FromResult(_state);

            cts = new CancellationTokenSource();
            _pendingCts = cts;
            string? nextPendingId = clearPendingClientId
                ? null
                : pendingClientId ?? _state.PendingClientId;
            startedState = _state = new SpotifyConnectionState(
                SpotifyAccountStatus.From(_transport.Connection),
                operation,
                SpotifyAuthStage.None,
                SpotifyAuthFailureKind.None,
                null,
                null,
                nextPendingId);
            task = Task.Run(() => RunOperationAsync(started.Task, operation, defaultStage, cts, clearPendingClientId, run));
            _activeTask = task;
        }
        try { Publish(startedState); }
        finally { started.TrySetResult(); }
        return task;
    }

    private async Task<SpotifyConnectionState> RunOperationAsync(
        Task startGate,
        SpotifyOperationKind operation,
        SpotifyAuthStage defaultStage,
        CancellationTokenSource cts,
        bool clearPendingClientId,
        Func<CancellationToken, Task<(SpotifyAuthStage Stage, SpotifyAuthFailureKind Failure, HttpStatusCode? HttpStatus, string? OAuthError)>> run)
    {
        await startGate.ConfigureAwait(false);
        SpotifyAuthStage failureStage = SpotifyAuthStage.None;
        SpotifyAuthFailureKind failureKind = SpotifyAuthFailureKind.None;
        HttpStatusCode? httpStatus = null;
        string? oauthError = null;
        try
        {
            if (operation != SpotifyOperationKind.Disconnecting)
                cts.Token.ThrowIfCancellationRequested();
            (failureStage, failureKind, httpStatus, oauthError) = await run(cts.Token).ConfigureAwait(false);
        }
        catch (SpotifyAuthCanceledException canceled)
        {
            failureStage = canceled.Stage;
            failureKind = SpotifyAuthFailureKind.Cancelled;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            failureStage = defaultStage;
            failureKind = SpotifyAuthFailureKind.Cancelled;
        }
        catch (OperationCanceledException)
        {
            failureStage = defaultStage;
            failureKind = SpotifyAuthFailureKind.Timeout;
        }
        catch (SpotifyAuthException authError)
        {
            failureStage = authError.Stage;
            failureKind = authError.FailureKind;
            httpStatus = authError.HttpStatus;
            oauthError = authError.OAuthError;
        }
        catch (SocketException)
        {
            failureStage = defaultStage;
            failureKind = SpotifyAuthFailureKind.PortBusy;
        }
        catch (SpotifyRedirectedPathException)
        {
            failureStage = SpotifyAuthStage.CredentialStore;
            failureKind = SpotifyAuthFailureKind.RedirectedPath;
        }
        catch (Exception ex)
        {
            failureStage = defaultStage;
            failureKind = SpotifyAuthFailureKind.Unexpected;
            SpotifyAuthDiagnostics.ReportFailure(failureStage, failureKind, error: ex);
        }

        SpotifyConnectionState finalState;
        bool shouldPublish;
        lock (_gate)
        {
            if (ReferenceEquals(_pendingCts, cts))
                _pendingCts = null;
            _activeTask = null;
            var connection = SpotifyAccountStatus.From(_transport.Connection);
            string? pendingId = clearPendingClientId || connection is not null
                ? null
                : _state.PendingClientId;
            finalState = _state = new SpotifyConnectionState(
                connection,
                SpotifyOperationKind.None,
                failureKind == SpotifyAuthFailureKind.None ? SpotifyAuthStage.None : failureStage,
                failureKind,
                httpStatus,
                oauthError,
                pendingId);
            shouldPublish = !_disposed;
        }
        cts.Dispose();
        if (shouldPublish)
            Publish(finalState);
        return finalState;
    }

    private void OnTransportConnectionChanged()
    {
        SpotifyConnectionState? updated = null;
        lock (_gate)
        {
            if (_disposed || _state.IsBusy) return;
            var current = SpotifyAccountStatus.From(_transport.Connection);
            if (Equals(current, _state.Connection)) return;
            bool clearError = current is not null;
            updated = _state = new SpotifyConnectionState(
                current,
                SpotifyOperationKind.None,
                clearError ? SpotifyAuthStage.None : _state.LastFailureStage,
                clearError ? SpotifyAuthFailureKind.None : _state.LastFailure,
                clearError ? null : _state.LastHttpStatus,
                clearError ? null : _state.LastOAuthError,
                current is not null ? null : _state.PendingClientId);
        }
        if (updated is not null)
            Publish(updated);
    }

    private void Publish(SpotifyConnectionState state) => StateChanged?.Invoke(state);
}
