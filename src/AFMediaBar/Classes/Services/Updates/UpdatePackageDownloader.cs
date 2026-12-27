using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using AFMediaBar.Classes.Models.Updates;

namespace AFMediaBar.Classes.Services.Updates;

/// <summary>
/// 一次下载或校验的结果。
/// Result of one download or verification.
/// </summary>
/// <param name="FilePath">通过校验的安装包路径。/ Path of the installer that passed verification.</param>
/// <param name="Record">写下的待安装记录。/ Pending record that was written.</param>
/// <param name="FailureReason">失败原因；可直接展示。/ Failure reason, ready to display.</param>
/// <param name="Canceled">是否由取消引起。/ Whether the operation was cancelled.</param>
/// <param name="SourceHost">实际使用的来源主机名。/ Host name of the source that was used.</param>
public sealed record UpdateDownloadOutcome(
    string? FilePath,
    UpdatePendingFileRecord? Record,
    string? FailureReason,
    bool Canceled,
    string? SourceHost)
{
    /// <summary>是否成功。/ Whether the operation succeeded.</summary>
    public bool Succeeded => Record is not null;
    internal UpdateFailure? FailureDetail { get; init; }

    internal static UpdateDownloadOutcome Failure(UpdateFailure reason, string? host) =>
        new(null, null, reason.Text, false, host) { FailureDetail = reason };

    internal bool RangeDigestMismatch { get; init; }

    /// <summary>构造成功结果。/ Creates a success result.</summary>
    /// <param name="record">已通过校验的记录。/ Record that passed verification.</param>
    /// <param name="host">来源主机名。/ Source host name.</param>
    public static UpdateDownloadOutcome Success(UpdatePendingFileRecord record, string? host) =>
        new(record.Path, record, null, false, host);

    /// <summary>构造失败结果。/ Creates a failure result.</summary>
    /// <param name="reason">失败原因。/ Failure reason.</param>
    /// <param name="host">来源主机名。/ Source host name.</param>
    public static UpdateDownloadOutcome Failure(string reason, string? host) => new(null, null, reason, false, host);

    /// <summary>构造取消结果。/ Creates a cancellation result.</summary>
    public static UpdateDownloadOutcome CanceledOutcome { get; } = new(null, null, null, true, null);
}

/// <summary>
/// 安装包的下载与校验。
///
/// 哈希在下载过程中流式计算，因此"校验"不是额外一遍 70 MB 的读取；只有复核一个早已存在的文件时才会重新读取。
/// 任何哈希不符都会删除文件并且**绝不允许安装**：那是唯一能挡住被代理换包或下载截断的东西。
/// Downloading and verifying installers.
///
/// The hash is computed while streaming, so verification is not a second 70 MB pass; only re-checking a file that
/// already existed reads it again. Any hash mismatch deletes the file and <b>never allows installation</b>: that is
/// the only thing standing between the user and a swapped or truncated download.
/// </summary>
public sealed class UpdatePackageDownloader
{
    private const int CopyBufferSize = 81920;

    /// <summary>
    /// 单次下载的保护上限。它不是对清单的校验，而是防止一个失控或恶意的地址把磁盘写满；
    /// 完整性只由 SHA-256 判定，因此这个上限与清单里是否声明长度无关。
    /// Runaway guard for one download. It is not manifest validation: it only stops a runaway or hostile address
    /// from filling the disk, and because integrity is decided by SHA-256 alone it has nothing to do with whether the
    /// manifest declares a length.
    /// </summary>
    public const long MaximumDownloadBytes = 400L * 1024 * 1024;

    // Only the package probes and payload use this transport. Keep manifest checks and
    // other features on their own clients. Do not drain losing responses after selection.
    internal static SocketsHttpHandler CreateDownloadHandler() => new()
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
        MaxResponseDrainSize = 0
    };

    private static readonly HttpClient SharedClient = new(new UpdatePackageRedirectHandler(CreateDownloadHandler()))
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
    private readonly UpdatePackageStore _store;
    private readonly HttpClient _client;
    private readonly TimeSpan _idleTimeout;
    private readonly Func<bool>? _isFullscreen;

    /// <summary>创建下载器。/ Creates the downloader.</summary>
    /// <param name="store">更新目录的所有者。/ Owner of the update directory.</param>
    public UpdatePackageDownloader(UpdatePackageStore store)
        : this(store, SharedClient, TimeSpan.FromSeconds(15)) { }

    /// <summary>全屏应用在前台时为它保留带宽。/ Yields bandwidth to a foreground full-screen application.</summary>
    public UpdatePackageDownloader(UpdatePackageStore store, IDisplayMonitorService display)
        : this(store, SharedClient, TimeSpan.FromSeconds(15), display.IsForegroundWindowFullscreen) { }

    internal UpdatePackageDownloader(UpdatePackageStore store, HttpClient client, TimeSpan idleTimeout,
        Func<bool>? isFullscreen = null)
    {
        _store = store;
        _client = client;
        _idleTimeout = idleTimeout;
        _isFullscreen = isFullscreen;
    }

    /// <summary>
    /// 从给定来源下载并校验安装包，成功时写下待安装记录。
    /// Downloads and verifies the installer from the given source, writing the pending record on success.
    /// </summary>
    /// <param name="source">要尝试的来源。/ Source to try.</param>
    /// <param name="asset">清单里的安装包（提供目标长度与哈希）。/ Package from the manifest, providing the expected size and hash.</param>
    /// <param name="version">安装包版本，仅用于日志与记录。/ Installer version, used for the record and the log.</param>
    /// <param name="progress">0–100 的进度回调。/ Progress callback reporting 0–100.</param>
    /// <param name="cancellationToken">取消标记。/ Cancellation token.</param>
    public Task<UpdateDownloadOutcome> DownloadAsync(
        UpdateDownloadSource source,
        UpdatePackageAsset asset,
        string version,
        IProgress<double>? progress,
        CancellationToken cancellationToken) =>
        DownloadCoreAsync(source, asset, version, progress, cancellationToken, null);

    internal async Task<UpdateDownloadOutcome> DownloadFromPlanAsync(
        IReadOnlyList<UpdateDownloadSource> plan, UpdatePackageAsset asset, string version,
        Action<UpdateDownloadSource> onSource, IProgress<double>? progress, CancellationToken token)
    {
        UpdateDownloadOutcome? outcome = null;
        UpdateDownloadSource? first = null;
        UpdateDownloadSource? backup = null;
        UpdateDownloadSource? retryWhole = null;
        bool mixedDigestMismatch = false;
        // Skip parallel route sampling in full screen. A slow transfer can later
        // request ranges using the same pacing budget.
        using (var start = _isFullscreen?.Invoke() == true ? null :
            await UpdateDownloadStart.SelectAsync(_client, plan, _idleTimeout, token).ConfigureAwait(false))
        {
            if (start is not null && !token.IsCancellationRequested)
            {
                first = start.Source;
                backup = start.FastBackup;
                onSource(first);
                outcome = await DownloadCoreAsync(first, asset, version, progress, token, start, plan).ConfigureAwait(false);
                if (outcome.Succeeded) return outcome;
                mixedDigestMismatch = outcome.RangeDigestMismatch;
                if (start.YieldedToBackup || mixedDigestMismatch) retryWhole = first;
            }
        }

        // Try a proven alternative first. Reserve at most one last attempt across the whole plan.
        foreach (var source in plan.OrderByDescending(s => s == backup))
        {
            if (token.IsCancellationRequested) return UpdateDownloadOutcome.CanceledOutcome;
            if (source == first) continue;
            onSource(source);
            // Yielding a slow route reserves its retry. Only a digest mismatch
            // disables range sharing on later routes.
            outcome = await DownloadCoreAsync(source, asset, version, progress, token, null,
                mixedDigestMismatch ? null : plan, allowRanges: !mixedDigestMismatch).ConfigureAwait(false);
            if (outcome.Succeeded || outcome.Canceled) return outcome;
            if (outcome.RangeDigestMismatch)
            {
                mixedDigestMismatch = true;
                retryWhole = source;
            }
        }

        // A bad suffix invalidates the assembled copy, not necessarily the primary URL.
        // Reuse the slow-route retry slot. Never mix bytes on this final attempt.
        if (token.IsCancellationRequested) return UpdateDownloadOutcome.CanceledOutcome;
        if (retryWhole is not null)
        {
            onSource(retryWhole);
            outcome = await DownloadCoreAsync(retryWhole, asset, version, progress, token, null,
                allowRanges: false).ConfigureAwait(false);
            if (outcome.Succeeded || outcome.Canceled) return outcome;
        }
        // Keep direct routes first. A proxy-only network may still allow the same verified package
        // through the system proxy already used for checking updates. Never mix the two byte streams.
        if (ReferenceEquals(_client, SharedClient) && !token.IsCancellationRequested)
        {
            foreach (var source in plan.Where(s => !s.IsAccelerated))
            {
                if (token.IsCancellationRequested) return UpdateDownloadOutcome.CanceledOutcome;
                if (!Uri.TryCreate(source.Url, UriKind.Absolute, out var uri) ||
                    uri.Scheme != Uri.UriSchemeHttps || !HasProxyRoute(HttpClient.DefaultProxy, uri)) continue;
                using var handler = CreateDownloadHandler();
                handler.UseProxy = true;
                using var proxyClient = new HttpClient(new UpdatePackageRedirectHandler(handler)) { Timeout = Timeout.InfiniteTimeSpan };
                var fallback = new UpdatePackageDownloader(_store, proxyClient, _idleTimeout, _isFullscreen);
                onSource(source);
                outcome = await fallback.DownloadCoreAsync(source, asset, version, progress, token, null,
                    allowRanges: false).ConfigureAwait(false);
                if (outcome.Succeeded || outcome.Canceled) return outcome;
            }
        }
        return outcome ?? UpdateDownloadOutcome.Failure(new UpdateFailure("Update.Reason.NoUsableSource"), null);
    }

    internal static bool HasProxyRoute(System.Net.IWebProxy proxy, Uri target)
    {
        try { return !proxy.IsBypassed(target) && proxy.GetProxy(target) is { IsAbsoluteUri: true } route && route != target; }
        catch (Exception e) when (e is InvalidOperationException or NotSupportedException or System.Net.WebException or UriFormatException)
        { return false; }
    }

    private async Task<UpdateDownloadOutcome> DownloadCoreAsync(
        UpdateDownloadSource source, UpdatePackageAsset asset, string version,
        IProgress<double>? progress, CancellationToken cancellationToken, UpdateDownloadStart? start,
        IReadOnlyList<UpdateDownloadSource>? plan = null, bool allowRanges = true)
    {
        var target = _store.ResolveInstallerPath(source.Url, version);
        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Directory.CreateDirectory(_store.DirectoryPath);
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            idle.CancelAfter(_idleTimeout);
            using var response = start is null
                ? await _client.GetAsync(source.Url, HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false)
                : null;
            if (response is { IsSuccessStatusCode: false })
            {
                return UpdateDownloadOutcome.Failure(
                    new UpdateFailure("Update.Reason.DownloadHttp", (int)response.StatusCode),
                    source.HostName);
            }

            // 不再用服务器声明的 Content-Length 做预检：清单一律只以 SHA-256 判定，长度既不是承诺也不是证据。
            // 长度只在下载过程中充当一个防止失控的保护上限（见 MaximumDownloadBytes），与清单无关。
            // The server's Content-Length is no longer used as a pre-flight: the manifest is judged by SHA-256 alone,
            // and a length is neither a promise nor evidence. It only acts as a runaway guard while streaming (see
            // MaximumDownloadBytes) and has nothing to do with the manifest.
            progress?.Report(0d);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long received = 0;
            bool usedRanges = false;
            await using (var sourceStream = start?.Stream ??
                await response!.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false))
            await using (var destination = new FileStream(
                             temporary,
                             FileMode.Create,
                             FileAccess.ReadWrite,
                             FileShare.None,
                             CopyBufferSize,
                             FileOptions.Asynchronous))
            {
                if (start is not null)
                {
                    hash.AppendData(start.Prefix.Span);
                    await destination.WriteAsync(start.Prefix, cancellationToken).ConfigureAwait(false);
                    received = start.Prefix.Length;
                }

                var buffer = new byte[CopyBufferSize];
                var networkTime = new Stopwatch();
                var pace = new DownloadPacing(_isFullscreen);
                var began = Stopwatch.GetTimestamp();
                await using var tail = new UpdateRangeDownload(_client, source.Url, allowRanges ? asset.Size : null,
                    response ?? start!.Response, pace, _idleTimeout, cancellationToken, plan);
                long reported = 0;
                void Report()
                {
                    var bytes = tail.ReceivedBytes(received);
                    if (bytes <= reported) return;
                    reported = bytes;
                    // Reserve 100% for the verified, committed file.
                    progress?.Report(asset.Size is { } size && size > 0 ? Math.Min(99d, bytes * 100d / size) : 0d);
                }
                Action report = Report;
                while (received < tail.PrefixEnd)
                {
                    var length = pace.ReadSize((int)Math.Min(buffer.Length, tail.PrefixEnd - received));
                    idle.CancelAfter(_idleTimeout);
                    networkTime.Start();
                    var read = await tail.ReadAsync(sourceStream, buffer.AsMemory(0, length), idle, destination,
                        received, began, report).ConfigureAwait(false);
                    networkTime.Stop();
                    idle.CancelAfter(Timeout.InfiniteTimeSpan);
                    if (read == 0)
                    {
                        break;
                    }

                    received += read;
                    if (start?.TryYieldToBackup(tail.ReceivedBytes(received), asset.Size, networkTime.Elapsed) == true)
                        throw new IOException("下载线路持续低速，尝试备用线路。");
                    if (received > MaximumDownloadBytes)
                    {
                        throw new InvalidDataException("下载内容超过保护上限。");
                    }

                    hash.AppendData(buffer, 0, read);
                    await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    await tail.AdvanceAsync(destination, received, Stopwatch.GetElapsedTime(began)).ConfigureAwait(false);
                    Report();
                    // Deliberate delays are neither network stalls nor evidence of a slow route.
                    await pace.YieldAsync(read, cancellationToken).ConfigureAwait(false);
                }

                // The prefix has already been hashed. Hash only the completed
                // suffix, in file order, before allowing the pending record.
                if (tail.CompletedBytes > 0)
                {
                    if (received != tail.PrefixEnd) throw new EndOfStreamException();
                    usedRanges = true;
                    long remaining = tail.CompletedBytes;
                    while (remaining > 0)
                    {
                        int n = await destination.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)),
                            cancellationToken).ConfigureAwait(false);
                        if (n == 0) throw new EndOfStreamException();
                        hash.AppendData(buffer, 0, n);
                        remaining -= n;
                        received += n;
                    }
                }

                // An out-of-order range can extend the file before the final block
                // arrives. Never commit bytes outside the sequential digest.
                if (destination.Length != received) throw new EndOfStreamException();
                await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
                destination.Flush(flushToDisk: true);
            }

            var actual = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(actual, asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                _store.RemoveInstaller(temporary);
                return UpdateDownloadOutcome.Failure(
                    new UpdateFailure("Update.Reason.DownloadHashMismatch", received),
                    source.HostName) with { RangeDigestMismatch = usedRanges };
            }

            cancellationToken.ThrowIfCancellationRequested();
            var record = _store.CommitDownload(temporary, target, version, asset, received);
            progress?.Report(100d);
            return UpdateDownloadOutcome.Success(record, source.HostName);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _store.RemoveInstaller(temporary);
            return UpdateDownloadOutcome.CanceledOutcome;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or UnauthorizedAccessException or OperationCanceledException or InvalidDataException)
        {
            ServiceFailureLog.Report("UpdatePackageDownloader", exception);
            _store.RemoveInstaller(temporary);
            return UpdateDownloadOutcome.Failure(
                exception is OperationCanceledException
                    ? new UpdateFailure("Update.Reason.DownloadTimeout")
                    : new UpdateFailure("Update.Reason.DownloadFailed"),
                source.HostName);
        }
    }

    /// <summary>
    /// 重新校验一个已经存在的安装包。文件没有被改动过时走的是"复用"，只有时间戳变了才走到这里。
    /// Verifies an installer that already exists. An untouched file is reused instead; this path runs only when the
    /// timestamp changed.
    /// </summary>
    /// <param name="path">安装包路径。/ Installer path.</param>
    /// <param name="asset">清单里的安装包。/ Package from the manifest.</param>
    /// <param name="version">安装包版本。/ Installer version.</param>
    /// <param name="progress">0–100 的进度回调。/ Progress callback reporting 0–100.</param>
    /// <param name="cancellationToken">取消标记。/ Cancellation token.</param>
    public async Task<UpdateDownloadOutcome> VerifyAsync(
        string path,
        UpdatePackageAsset asset,
        string version,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long read = 0;
            await using (var stream = new FileStream(
                             path,
                             FileMode.Open,
                             FileAccess.Read,
                             FileShare.Read,
                             CopyBufferSize,
                             FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[CopyBufferSize];
                while (true)
                {
                    var count = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                    if (count == 0)
                    {
                        break;
                    }

                    read += count;
                    hash.AppendData(buffer, 0, count);
                    progress?.Report(asset.Size is { } declared && declared > 0
                        ? Math.Min(100d, read * 100d / declared)
                        : 0d);
                }
            }

            var actual = Convert.ToHexString(hash.GetHashAndReset());
            if (!string.Equals(actual, asset.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                _store.DiscardInvalidInstaller(path);
                return UpdateDownloadOutcome.Failure(
                    new UpdateFailure("Update.Reason.VerifyHashMismatch"),
                    null);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var record = _store.RecordVerified(path, version, asset, read);
            progress?.Report(100d);
            return UpdateDownloadOutcome.Success(record, null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return UpdateDownloadOutcome.CanceledOutcome;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ServiceFailureLog.Report("UpdatePackageDownloader", exception);
            // Only a confirmed digest mismatch invalidates the package. A locked file or
            // failed metadata write can be retried without destroying the last good pair.
            return UpdateDownloadOutcome.Failure(new UpdateFailure("Update.Reason.VerifyUnreadable"), null);
        }
    }
}
