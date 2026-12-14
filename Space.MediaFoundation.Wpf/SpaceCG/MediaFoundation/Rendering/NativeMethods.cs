using System;
using System.Runtime.InteropServices;

namespace SpaceCG.MediaFoundation.Rendering
{
    /// <summary>渲染层平台原生函数声明。</summary>
    internal static class NativeMethods
    {
        /// <summary>获取桌面窗口句柄（D3D9 设备创建时的隐藏宿主窗口用）。</summary>
        [DllImport("user32.dll")]
        public static extern IntPtr GetDesktopWindow();

        /// <summary>MFCopyImage：跨步幅行拷贝（mfplat.dll，StdCall）。</summary>
        [DllImport("mfplat.dll", EntryPoint = "MFCopyImage", CallingConvention = CallingConvention.StdCall)]
        public static unsafe extern int MFCopyImage(byte* pDest, int lDestStride, byte* pSrc, int lSrcStride, int dwWidthInBytes, int dwLines);
    }
}
