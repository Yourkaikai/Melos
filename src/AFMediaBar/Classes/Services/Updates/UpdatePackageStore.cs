using System.IO;
using System.Text.Json;
using AFMediaBar.Classes.Models.Updates;

namespace AFMediaBar.Classes.Services.Updates;

/// <summary>
/// 更新目录（<c>%LOCALAPPDATA%\AFMediaBar\updates\melos</c>）的文件所有权。
///
/// 它拥有三样东西：已下载的安装包、记录其身份的 <c>pending.json</c>、以及安装日志。把"文件在哪、还算不算数"
/// 集中在这里，下载服务与更新协调器就都不必自己拼路径，也不会出现两边对同一个文件给出不同判断。
/// File ownership for the update directory (<c>%LOCALAPPDATA%\AFMediaBar\updates\melos</c>).
///
/// It owns three things: the downloaded installer, the <c>pending.json</c> that records its identity, and the
/// install log. Keeping "where the file is and whether it still counts" in one place means neither the downloader
/// nor the coordinator has to build paths, and the two can never disagree about the same file.
/// </summary>
public sealed class UpdatePackageStore
{
    /// <summary>记录已下载安装包身份的文件名。/ Name of the file recording the downloaded installer's identity.</summary>
    public const string PendingRecordFileName = "pending.json";

    /// <summary>安装日志的保留天数。/ Retention in days for install logs.</summary>
    public const int LogRetentionDays = 30;

    private const string PartSuffix = ".part";
    private const string InstallerPattern = "Melos-Setup-*.exe";
    private const string LogPattern = "install-*.log";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string _directoryPath;

    /// <summary>
    /// 创建更新目录的所有者；目录可以覆盖，因此单元测试不必触碰用户真实目录。
    /// Creates the owner of the update directory; the directory can be overridden so unit tests never touch the
    /// user's real one.
    /// </summary>
    /// <param name="directoryPath">更新目录；为 null 时使用 <c>%LOCALAPPDATA%\AFMediaBar\updates\melos</c>。/ Update directory, or <c>%LOCALAPPDATA%\AFMediaBar\updates\melos</c> when null.</param>
    public UpdatePackageStore(string? directoryPath = null)
    {
        IsIsolated = directoryPath is null && SettingsPersistenceService.HasIsolatedDataDirectoryOverride;
        _directoryPath = directoryPath ?? ResolveDirectory(SettingsPersistenceService.ResolveDefaultDataDirectory());
    }

    internal bool IsIsolated { get; }

    internal static string ResolveDirectory(string profile) =>
        Path.Combine(profile, "updates", UpdateManifestClient.ProductId);

    // A profile with no settings can still contain a pending installer. Query
    // the directory entry without opening a file another process may have locked.
    internal static bool HasPendingRecord(string profile) =>
        File.Exists(Path.Combine(ResolveDirectory(profile), PendingRecordFileName));

    /// <summary>更新目录的完整路径。/ Full path of the update directory.</summary>
    public string DirectoryPath => _directoryPath;

    /// <summary>待安装记录的完整路径。/ Full path of the pending record.</summary>
    public string PendingRecordPath => Path.Combine(_directoryPath, PendingRecordFileName);

    /// <summary>
    /// 保留可回收的安装包命名。第三方文件名统一改用版本号。
    /// Use the cleanup namespace even for a custom download URL.
    /// </summary>
    /// <param name="sourceUrl">安装包直链。/ Installer direct link.</param>
    /// <param name="version">安装包版本，用于回退命名。/ Version used for the fallback name.</param>
    public string ResolveInstallerPath(string sourceUrl, string version)
    {
        var name = string.Empty;
        if (Uri.TryCreate(sourceUrl, UriKind.Absolute, out var uri))
        {
            name = Path.GetFileName(uri.LocalPath);
        }

        name = SanitizeFileName(name);
        if (!name.StartsWith("Melos-Setup-", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            name = $"Melos-Setup-{UpdateVersionPolicy.FormatDisplay(version)}.exe";
        }

        return Path.Combine(_directoryPath, name);
    }

    /// <summary>解析某版本的安装日志路径，供静默安装的 <c>/LOG</c> 使用。/ Resolves the install log path for a version, used by the installer's <c>/LOG</c>.</summary>
    /// <param name="version">版本号。/ Version.</param>
    public string ResolveLogPath(string version) => Path.Combine(_directoryPath, $"install-{SanitizeFileName(version)}.log");

    /// <summary>读取待安装记录；不存在或已损坏时返回 null。/ Reads the pending record, returning null when it is missing or damaged.</summary>
    public UpdatePendingFileRecord? ReadPendingRecord() => ReadPendingRecord(out _);

    internal UpdatePendingFileRecord? ReadPendingRecord(out bool unavailable)
    {
        unavailable = false;
        try
        {
            var record = JsonSerializer.Deserialize<UpdatePendingFileRecord>(File.ReadAllText(PendingRecordPath), JsonOptions);
            if (record is null || !UpdateVersionPolicy.TryParse(record.Version, out _) ||
                record.Sha256 is not { Length: 64 } || !record.Sha256.All(Uri.IsHexDigit) ||
                string.IsNullOrWhiteSpace(record.Path) || !Path.IsPathFullyQualified(record.Path))
                return null;

            var path = Path.GetFullPath(record.Path);
            return string.Equals(Path.GetDirectoryName(path), Path.TrimEndingDirectorySeparator(Path.GetFullPath(_directoryPath)),
                       StringComparison.OrdinalIgnoreCase) && path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                ? record with { Path = path }
                : null;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // An unreadable pointer may still refer to a valid installer. Do not purge its target.
            unavailable = exception is IOException or UnauthorizedAccessException;
            ServiceFailureLog.Report("UpdatePackageStore", exception);
            return null;
        }
    }

    /// <summary>写入待安装记录。/ Writes the pending record.</summary>
    /// <param name="record">已通过校验的安装包记录。/ Record of an installer that passed verification.</param>
    public void WritePendingRecord(UpdatePendingFileRecord record)
    {
        Directory.CreateDirectory(_directoryPath);
        var temporary = PendingRecordPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, record, JsonOptions);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, PendingRecordPath, overwrite: true);
        }
        finally
        {
            RemoveInstaller(temporary);
        }
    }

    // Transfer the recovery restriction to the existing package only. A locked
    // record keeps the profile flag set, so the next startup can safely retry.
    internal bool TryRequireManualInstall(ref UpdatePendingFileRecord? pending)
    {
        if (pending is not { InstallAttempted: false }) return true;
        try
        {
            var manual = pending with { InstallAttempted = true };
            WritePendingRecord(manual);
            pending = manual;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            ServiceFailureLog.Report("UpdatePackageStore", error);
            return false;
        }
    }

    // Never overwrite a file the previous pending.json may still point at. Publishing the new
    // record is the commit point, so even a crash between moves leaves the old pair usable.
    internal UpdatePendingFileRecord CommitDownload(string temporary, string target, string version,
        UpdatePackageAsset asset, long receivedBytes)
    {
        if (File.Exists(target))
            target = Path.Combine(_directoryPath, $"Melos-Setup-{Guid.NewGuid():N}.exe");

        File.Move(temporary, target);
        try
        {
            return RecordVerified(target, version, asset, receivedBytes);
        }
        catch
        {
            RemoveInstaller(target);
            throw;
        }
    }

    internal UpdatePendingFileRecord RecordVerified(string path, string version, UpdatePackageAsset asset, long size)
    {
        var previous = ReadPendingRecord(out var unavailable);
        if (unavailable)
            throw new IOException("The previous pending record is unavailable.");

        var record = UpdatePendingFilePolicy.CreateRecord(
            path, version, asset, size, new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero));
        if (previous is { InstallAttempted: true } &&
            string.Equals(previous.Sha256, asset.Sha256, StringComparison.OrdinalIgnoreCase) &&
            UpdateVersionPolicy.IsSameVersion(previous.Version, version))
            record = record with { InstallAttempted = true };

        WritePendingRecord(record);
        if (previous is not null && !string.Equals(previous.Path, path, StringComparison.OrdinalIgnoreCase))
            RemoveInstaller(previous.Path);
        return record;
    }

    // 留住仍在运行的旧安装包记录，供下一次启动清理，包括旧版自定义文件名。
    internal void Retire(UpdatePendingFileRecord record)
    {
        RemoveInstaller(record.Path);
        if (!File.Exists(record.Path) && ReadPendingRecord() == record)
            ClearPendingRecord();
    }

    internal void DiscardInvalidInstaller(string path)
    {
        RemoveInstaller(path);
        // An attempted setup stays manual across cache damage and even a restart before
        // the replacement arrives. A missing file cannot become Ready or be reused.
        // RecordVerified carries the flag forward only for the same version AND digest.
        if (ReadPendingRecord() is { InstallAttempted: false } pending &&
            string.Equals(pending.Path, path, StringComparison.OrdinalIgnoreCase))
            ClearPendingRecord();
    }

    /// <summary>删除待安装记录。/ Deletes the pending record.</summary>
    public void ClearPendingRecord()
    {
        try
        {
            if (File.Exists(PendingRecordPath))
            {
                File.Delete(PendingRecordPath);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ServiceFailureLog.Report("UpdatePackageStore", exception);
        }
    }

    /// <summary>
    /// 判断清单里的安装包在本机是否已有可用副本。
    /// Decides whether a usable local copy of the manifest's installer already exists.
    /// </summary>
    /// <param name="asset">清单里的安装包。/ Package from the manifest.</param>
    public UpdatePendingFileAction Evaluate(UpdatePackageAsset asset)
    {
        var record = ReadPendingRecord();
        if (record is null)
        {
            return UpdatePendingFileAction.Download;
        }

        var exists = false;
        long size = 0;
        var modified = DateTimeOffset.MinValue;
        try
        {
            var info = new FileInfo(record.Path);
            exists = info.Exists;
            if (exists)
            {
                size = info.Length;
                modified = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            ServiceFailureLog.Report("UpdatePackageStore", exception);
        }

        return UpdatePendingFilePolicy.Decide(record, asset, exists, size, modified);
    }

    /// <summary>删除一个安装包文件，不抛出。/ Deletes one installer file without throwing.</summary>
    /// <param name="path">要删除的路径。/ Path to delete.</param>
    public void RemoveInstaller(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 文件可能正被安装程序使用；留下它比让启动路径抛异常好。
            // The file may be in use by the running installer; leaving it beats throwing on a startup path.
            ServiceFailureLog.Report("UpdatePackageStore", exception);
        }
    }

    /// <summary>
    /// 清理残留：除待安装的那一个以外的安装包、所有未完成的 <c>.part</c> 文件、以及超过保留期的日志。
    ///
    /// 只删除已知模式的文件，绝不递归删除目录：这个目录与用户的设置文件同级，误删的代价无法接受。
    /// Cleans up leftovers: every installer except the pending one, all unfinished <c>.part</c> files, and logs past
    /// their retention window.
    ///
    /// Only known file patterns are deleted and the directory is never removed recursively: it sits next to the
    /// user's settings file, where an over-eager delete would be unacceptable.
    /// </summary>
    /// <param name="keepPath">必须保留的安装包路径（待安装的那一个）；没有时传 null。/ Installer path to keep (the pending one), or null.</param>
    public void CleanupObsolete(string? keepPath)
    {
        try
        {
            if (!Directory.Exists(_directoryPath))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(_directoryPath, InstallerPattern))
            {
                if (keepPath is not null && string.Equals(file, keepPath, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                RemoveInstaller(file);
            }

            foreach (var part in Directory.EnumerateFiles(_directoryPath, "*" + PartSuffix))
            {
                RemoveInstaller(part);
            }

            var cutoff = DateTime.UtcNow.AddDays(-LogRetentionDays);
            foreach (var log in Directory.EnumerateFiles(_directoryPath, LogPattern))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(log) < cutoff)
                    {
                        File.Delete(log);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    ServiceFailureLog.Report("UpdatePackageStore", exception);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ServiceFailureLog.Report("UpdatePackageStore", exception);
        }
    }

    private static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder(name.Length);
        foreach (var character in name)
        {
            builder.Append(Array.IndexOf(invalid, character) >= 0 ? '_' : character);
        }

        return builder.ToString();
    }
}
