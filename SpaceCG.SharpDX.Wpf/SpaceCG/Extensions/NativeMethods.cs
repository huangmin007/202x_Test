using System;
using System.Runtime.InteropServices;
using System.Security;

namespace SpaceCG.Extensions
{
    /// <summary>
    /// 渲染相关平台原生函数声明（仅 Windows 平台）。
    /// <para>依赖：user32.dll、mfplat.dll（Media Foundation）、msvcrt.dll（MSVC C 运行库）。</para>
    /// </summary>
    /// <remarks>
    /// 线程安全级别：均为无状态平台 C API，遵循 MSDN 各函数自身的线程安全说明，
    /// 调用方对共享目标缓冲区的读写需自行同步。
    /// 使用 [SuppressUnmanagedCodeSecurity] 跳过 P/Invoke 的 CAS 栈检查以降低热路径开销，
    /// 因此本类方法仅用于受信任的渲染代码，不得暴露给不可信调用方。
    /// </remarks>
    [SecurityCritical, SuppressUnmanagedCodeSecurity]
    internal static partial class NativeMethods
    {
        /// <summary>获取桌面窗口句柄（D3D9 设备创建时的隐藏宿主窗口用）。</summary>
        /// <returns>桌面窗口的 HWND；失败返回 <see cref="IntPtr.Zero"/>。</returns>
        [DllImport("user32.dll", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
        public static extern IntPtr GetDesktopWindow();

        /// <summary>
        /// 将图像或图像平面从一个缓冲区复制到另一个缓冲区（支持不同步幅的行拷贝）。
        /// <para>对平面 YUV 格式，每个平面调用一次；pDest / pSrc 必须指向各自行起点。</para>
        /// <para>处理器支持 MMX/SSE/SSE2 时自动优化，执行非时态存储（不污染缓存）。</para>
        /// <para>参考：https://learn.microsoft.com/zh-cn/windows/win32/api/mfapi/nf-mfapi-mfcopyimage </para>
        /// </summary>
        /// <param name="pDest">目标缓冲区中第一行像素起点的指针</param>
        /// <param name="lDestStride">目标缓冲区的步幅（以字节为单位，可为负值表示自底向上）</param>
        /// <param name="pSrc">源图像中第一行像素起点的指针</param>
        /// <param name="lSrcStride">源图像的步幅（以字节为单位，可为负值表示自底向上）</param>
        /// <param name="dwWidthInBytes">图像宽度（以字节为单位）</param>
        /// <param name="dwLines">要复制的像素行数</param>
        /// <returns>S_OK 表示成功，否则返回 HRESULT 错误码</returns>
        // mfapi.h 中 MFCopyImage 由 STDAPI(STDAPICALLTYPE) 声明，x86 为 __stdcall；
        // 原先用 Cdecl 会在 32 位进程造成调用约定不匹配（栈破坏），此处必须显式 StdCall。
        [DllImport("mfplat.dll", EntryPoint = "MFCopyImage", CallingConvention = CallingConvention.StdCall)]
        public static unsafe extern int MFCopyImage(byte* pDest, int lDestStride, byte* pSrc, int lSrcStride, int dwWidthInBytes, int dwLines);

        /// <summary><see cref="MFCopyImage(byte*, int, byte*, int, int, int)"/> 的 IntPtr 重载，语义与调用约定相同。</summary>
        /// <param name="pDest">目标缓冲区中第一行像素起点的指针</param>
        /// <param name="lDestStride">目标缓冲区的步幅（字节，可为负值表示自底向上）</param>
        /// <param name="pSrc">源图像中第一行像素起点的指针</param>
        /// <param name="lSrcStride">源图像的步幅（字节，可为负值表示自底向上）</param>
        /// <param name="dwWidthInBytes">图像宽度（字节）</param>
        /// <param name="dwLines">要复制的像素行数</param>
        /// <returns>S_OK（0）表示成功，否则返回 HRESULT 错误码</returns>
        [DllImport("mfplat.dll", EntryPoint = "MFCopyImage", CallingConvention = CallingConvention.StdCall)]
        public static extern int MFCopyImage(IntPtr pDest, int lDestStride, IntPtr pSrc, int lSrcStride, int dwWidthInBytes, int dwLines);

        /// <summary>
        /// 从 src 向 dst 顺序复制 count 个字节（msvcrt memcpy，字节序/内容原样拷贝）。
        /// <para>源与目标区域不得重叠；重叠时必须改用 <see cref="Memmove(void*, void*, uint)"/>。</para>
        /// <para>msvcrt.dll 导出函数声明为 __cdecl，x86/x64 均需显式 Cdecl。</para>
        /// </summary>
        /// <param name="dst">目标内存首地址</param>
        /// <param name="src">源内存首地址</param>
        /// <param name="count">复制字节数</param>
        /// <returns>返回 dst 指针</returns>
        [DllImport("msvcrt.dll", EntryPoint = "memcpy", CallingConvention = CallingConvention.Cdecl)]
        public unsafe static extern void* Memcpy(void* dst, void* src, uint count);

        /// <summary>
        /// <see cref="Memcpy(void*, void*, uint)"/> 的 IntPtr 重载：顺序大块拷贝，对 write-combined 显存映射内存友好。
        /// </summary>
        /// <param name="dst">目标内存首地址</param>
        /// <param name="src">源内存首地址</param>
        /// <param name="count">复制字节数</param>
        /// <returns>返回 dst 指针</returns>
        [DllImport("msvcrt.dll", EntryPoint = "memcpy", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr Memcpy(IntPtr dst, IntPtr src, uint count);

        /// <summary>
        /// 从 src 向 dst 复制 count 个字节，允许源与目标区域重叠（msvcrt memmove）。
        /// <para>比 memcpy 多一次方向判断，重叠场景安全，非重叠场景性能略低。</para>
        /// </summary>
        /// <param name="dst">目标内存首地址</param>
        /// <param name="src">源内存首地址</param>
        /// <param name="count">复制字节数</param>
        /// <returns>返回 dst 指针</returns>
        [DllImport("msvcrt.dll", EntryPoint = "memmove", CallingConvention = CallingConvention.Cdecl)]
        public unsafe static extern void* Memmove(void* dst, void* src, uint count);

        /// <summary><see cref="Memmove(void*, void*, uint)"/> 的 IntPtr 重载，允许区域重叠。</summary>
        /// <param name="dst">目标内存首地址</param>
        /// <param name="src">源内存首地址</param>
        /// <param name="count">复制字节数</param>
        /// <returns>返回 dst 指针</returns>
        [DllImport("msvcrt.dll", EntryPoint = "memmove", CallingConvention = CallingConvention.Cdecl)]
        public unsafe static extern IntPtr Memmove(IntPtr dst, IntPtr src, uint count);
    }
}
