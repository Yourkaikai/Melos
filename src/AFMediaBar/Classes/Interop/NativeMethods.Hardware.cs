// 显卡能力探测所需的最小 DXGI 1.1 原生互操作声明（仅启动时运行一次，零 WMI、零第三方包）。
// Minimal DXGI 1.1 native interop declarations for one-shot startup GPU capability probing (zero WMI, zero NuGet).
using System.Runtime.InteropServices;

namespace AFMediaBar.Classes.Interop;

/// <summary>
/// AFMediaBar 使用的硬件能力探测原生互操作常量、结构与 COM 接口。
/// Hardware-capability probing interop constants, structures, and COM interfaces used by AFMediaBar.
/// </summary>
public static partial class NativeMethods
{
    /// <summary>DXGI 远程显示适配器标志。/ DXGI remote display adapter flag.</summary>
    public const uint DxgiAdapterFlagRemote = 0x00000001;

    /// <summary>DXGI 软件渲染（WARP / Microsoft Basic Render Driver）适配器标志。/ DXGI software rendering (WARP / Microsoft Basic Render Driver) adapter flag.</summary>
    public const uint DxgiAdapterFlagSoftware = 0x00000002;

    /// <summary><c>DXGI_ERROR_NOT_FOUND</c>：已枚举完所有适配器。/ <c>DXGI_ERROR_NOT_FOUND</c>: no more adapters exist.</summary>
    public const int DxgiErrorNotFound = unchecked((int)0x887A0002);

    /// <summary><c>IDXGIFactory1</c> 接口标识。/ Interface identifier for <c>IDXGIFactory1</c>.</summary>
    public static readonly Guid IidIdxgifactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    /// <summary>创建 DXGI 1.1 工厂实例以枚举显卡适配器（仅探测专用/共享显存与软件渲染标志）。/ Creates a DXGI 1.1 factory to enumerate display adapters for VRAM and software-adapter probing.</summary>
    [DllImport("dxgi.dll", ExactSpelling = true)]
    internal static extern int CreateDXGIFactory1(
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IDXGIFactory1? ppFactory);

    /// <summary>
    /// 原生 <c>DXGI_ADAPTER_DESC1</c> 结构：描述显卡名称、厂商编号、专用显存、共享系统内存与软件标志。
    /// Native <c>DXGI_ADAPTER_DESC1</c> structure describing adapter name, vendor ID, dedicated VRAM, shared system memory, and flags.
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DxgiAdapterDesc1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        internal string Description;
        internal uint VendorId;
        internal uint DeviceId;
        internal uint SubSysId;
        internal uint Revision;
        internal nuint DedicatedVideoMemory;
        internal nuint DedicatedSystemMemory;
        internal nuint SharedSystemMemory;
        internal uint AdapterLuidLow;
        internal int AdapterLuidHigh;
        internal uint Flags;
    }

    // COM vtable 顺序严格对应 Windows SDK dxgi.h：IDXGIObject -> IDXGIFactory -> IDXGIFactory1。
    // COM vtable slots strictly match Windows SDK dxgi.h: IDXGIObject -> IDXGIFactory -> IDXGIFactory1.
    [ComImport]
    [Guid("770aae78-f26f-4dba-a829-253c83d1b387")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDXGIFactory1
    {
        // IDXGIObject
        [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, nint data);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name, nint unknown);
        [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, nint data);
        [PreserveSig] int GetParent(ref Guid riid, out nint parent);

        // IDXGIFactory
        [PreserveSig] int EnumAdapters(uint adapter, out nint ppAdapter);
        [PreserveSig] int MakeWindowAssociation(nint windowHandle, uint flags);
        [PreserveSig] int GetWindowAssociation(out nint windowHandle);
        [PreserveSig] int CreateSwapChain(nint device, nint desc, out nint swapChain);
        [PreserveSig] int CreateSoftwareAdapter(nint module, out nint adapter);

        // IDXGIFactory1
        [PreserveSig] int EnumAdapters1(uint adapter, [MarshalAs(UnmanagedType.Interface)] out IDXGIAdapter1? ppAdapter);
        [PreserveSig] [return: MarshalAs(UnmanagedType.Bool)] bool IsCurrent();
    }

    // COM vtable 顺序严格对应 Windows SDK dxgi.h：IDXGIObject -> IDXGIAdapter -> IDXGIAdapter1。
    // COM vtable slots strictly match Windows SDK dxgi.h: IDXGIObject -> IDXGIAdapter -> IDXGIAdapter1.
    [ComImport]
    [Guid("29038f61-3839-4626-91fd-086879011a05")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDXGIAdapter1
    {
        // IDXGIObject
        [PreserveSig] int SetPrivateData(ref Guid name, uint dataSize, nint data);
        [PreserveSig] int SetPrivateDataInterface(ref Guid name, nint unknown);
        [PreserveSig] int GetPrivateData(ref Guid name, ref uint dataSize, nint data);
        [PreserveSig] int GetParent(ref Guid riid, out nint parent);

        // IDXGIAdapter
        [PreserveSig] int EnumOutputs(uint output, out nint ppOutput);
        [PreserveSig] int GetDesc(nint desc);
        [PreserveSig] int CheckInterfaceSupport(ref Guid interfaceName, out long umdVersion);

        // IDXGIAdapter1
        [PreserveSig] int GetDesc1(out DxgiAdapterDesc1 desc);
    }
}
