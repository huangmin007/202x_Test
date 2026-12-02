using System;
using System.Runtime.InteropServices;
using System.Security;

namespace SpaceCG.Renderer
{
    /// <summary>
    /// 渲染相关平台原生函数声明。
    /// 线程安全级别：均为平台 API，遵循 MSDN 各函数自身的线程安全说明。
    /// </summary>
    [SecurityCritical, SuppressUnmanagedCodeSecurity]
    internal static partial class NativeMethods
    {
        /// <summary>获取桌面窗口句柄（D3D9 设备创建时的隐藏宿主窗口用）。</summary>
        [DllImport("user32.dll")]
        public static extern IntPtr GetDesktopWindow();

        /// <summary>
        /// 将图像或图像平面从一个缓冲区复制到另一个缓冲区（支持不同步幅的行拷贝）。
        /// <para>对平面 YUV 格式，每个平面调用一次；pDest / pSrc 必须指向各自行起点。</para>
        /// <para>处理器支持 MMX/SSE/SSE2 时自动优化，执行非时态存储（不污染缓存）。</para>
        /// <para>参考：https://learn.microsoft.com/zh-cn/windows/win32/api/mfapi/nf-mfapi-mfcopyimage </para>
        /// </summary>
        /// <param name="pDest">目标缓冲区中第一行像素起点的指针</param>
        /// <param name="lDestStride">目标缓冲区的步幅（字节，可为负值表示自底向上）</param>
        /// <param name="pSrc">源图像中第一行像素起点的指针</param>
        /// <param name="lSrcStride">源图像的步幅（字节，可为负值表示自底向上）</param>
        /// <param name="dwWidthInBytes">图像宽度（字节）</param>
        /// <param name="dwLines">要复制的像素行数</param>
        /// <returns>S_OK 表示成功，否则返回 HRESULT 错误码</returns>
        // mfapi.h 中 MFCopyImage 由 STDAPI(STDAPICALLTYPE) 声明，x86 为 __stdcall；
        // 原先用 Cdecl 会在 32 位进程造成调用约定不匹配（栈破坏），此处必须显式 StdCall。
        [DllImport("mfplat.dll", EntryPoint = "MFCopyImage", CallingConvention = CallingConvention.StdCall)]
        public static unsafe extern int MFCopyImage(byte* pDest, int lDestStride, byte* pSrc, int lSrcStride, int dwWidthInBytes, int dwLines);
    }
}
