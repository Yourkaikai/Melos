using System.Runtime.InteropServices;
using System.Text;

namespace AFMediaBar.Classes.Utils;

/// <summary>
/// DPAPI（Windows 数据保护 API，当前用户范围）加解密的薄封装，用于把 QQ 音乐 Cookie 这样的账号凭据
/// 与机器上的其他内容隔开：密文只有以同一个 Windows 账号运行时才能解开，settings.json 备份、同步盘
/// 泄露时凭据本身仍是密文。
///
/// 输出带 <c>dpapi:v1:</c> 前缀：前缀让"这份密文是谁产生的、怎么解开"成为数据自身的属性，将来若换
/// 保护方案（例如换成机器范围），加一个 v2 前缀即可并存迁移，不需要另找存储位来记版本。
///
/// A thin DPAPI wrapper (Windows Data Protection API, current-user scope) that keeps account credentials such as the
/// QQ Music cookie fenced off from the rest of the machine: the ciphertext can only be opened while running as the same
/// Windows account, so a leaked settings.json backup or sync share exposes nothing readable.
///
/// Output carries a <c>dpapi:v1:</c> prefix: the prefix makes "who produced this ciphertext and how to open it" a property
/// of the data itself, so switching protection schemes later (say, to machine scope) adds a v2 prefix and the two coexist
/// during migration instead of needing a separate version field somewhere.
/// </summary>
public static class WindowsDataProtector
{
    /// <summary>密文前缀；读取时按它识别"这串是本类加密的"。/ The ciphertext prefix; readers use it to recognize strings this class produced.</summary>
    public const string Prefix = "dpapi:v1:";

    /// <summary>
    /// 加密明文；失败（例如系统调用出错）时返回 null 而不是抛异常——调用方（保存设置）把 null 当作
    /// "这次没有可保存的凭据"处理，绝不能因为加密失败把明文写进设置文件。
    /// Encrypts plaintext; returns null on failure (e.g. a failing system call) instead of throwing — the caller (saving
    /// settings) treats null as "no credential to save this time", and a failed encryption must never degrade into
    /// writing plaintext to the settings file.
    /// </summary>
    public static string? Protect(string plaintext)
    {
        if (string.IsNullOrEmpty(plaintext))
        {
            return null;
        }

        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        // 数组必须在整个系统调用期间被固定：DPAPI 直接读这块内存，而 GC 随时可能移动未固定的数组，
        // 读到搬移前的旧地址轻则失败、重则把别的内存当密文源。Pinned 句柄在 using 范围内保持固定。
        // The array must stay pinned for the whole system call: DPAPI reads this memory directly and the GC may move an
        // unpinned array at any moment — reading the stale address fails at best and hands over foreign memory at worst.
        // The pinned handle holds it for the using scope.
        var handle = GCHandle.Alloc(plainBytes, GCHandleType.Pinned);
        try
        {
            var result = CryptProtectData(
                new DataBlob(plainBytes.Length, handle.AddrOfPinnedObject()),
                Description,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectFlags.None,
                out var cipherBlob);
            if (!result || cipherBlob.CbData == 0 || cipherBlob.PbData == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var cipherBytes = new byte[cipherBlob.CbData];
                Marshal.Copy(cipherBlob.PbData, cipherBytes, 0, cipherBytes.Length);
                return Prefix + Convert.ToBase64String(cipherBytes);
            }
            finally
            {
                Marshal.FreeCoTaskMem(cipherBlob.PbData);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or InvalidOperationException or OutOfMemoryException)
        {
            return null;
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>
    /// 解开 <see cref="Protect"/> 产出的密文。不是本类前缀的输入原样返回：这让"手动把明文 Cookie 粘进
    /// settings.json"的高级用法仍然可用（读取方优先当明文用），也保证了本类不会把别人的数据当作密文破坏掉。
    /// Decrypts what <see cref="Protect"/> produced. Input without this class's prefix returns unchanged: hand-pasting a
    /// plaintext cookie into settings.json keeps working as a power-user path (readers treat it as plaintext), and the
    /// class can never mangle someone else's data by mistaking it for its own ciphertext.
    /// </summary>
    public static string? Unprotect(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
        {
            return null;
        }

        if (!stored.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return stored;
        }

        byte[] cipherBytes;
        try
        {
            cipherBytes = Convert.FromBase64String(stored[Prefix.Length..]);
        }
        catch (FormatException)
        {
            return null;
        }

        var handle = GCHandle.Alloc(cipherBytes, GCHandleType.Pinned);
        try
        {
            // ppszDataDescr 允许传 NULL：我们不需要描述串，也就免去一次 LocalFree。
            // ppszDataDescr accepts NULL: we do not need the description string, which also skips one LocalFree.
            var result = CryptUnprotectData(
                new DataBlob(cipherBytes.Length, handle.AddrOfPinnedObject()),
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                IntPtr.Zero,
                CryptProtectFlags.None,
                out var plainBlob);
            if (!result || plainBlob.CbData == 0 || plainBlob.PbData == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var plainBytes = new byte[plainBlob.CbData];
                Marshal.Copy(plainBlob.PbData, plainBytes, 0, plainBytes.Length);
                return Encoding.UTF8.GetString(plainBytes);
            }
            finally
            {
                Marshal.FreeCoTaskMem(plainBlob.PbData);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or InvalidOperationException or OutOfMemoryException)
        {
            return null;
        }
        finally
        {
            handle.Free();
        }
    }

    /// <summary>CryptProtectData 的描述串，仅用于诊断。/ Description string for CryptProtectData, diagnostic only.</summary>
    private const string Description = "AFMediaBar.QQMusicCookie";

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct DataBlob(int CbData, IntPtr PbData);

    [Flags]
    private enum CryptProtectFlags
    {
        None = 0
    }

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptProtectData(
        in DataBlob pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        CryptProtectFlags dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true)]
    private static extern bool CryptUnprotectData(
        in DataBlob pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        CryptProtectFlags dwFlags,
        out DataBlob pDataOut);
}
