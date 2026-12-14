using System;

namespace SpaceCG.MediaFoundation.Rendering
{
    /// <summary>
    /// 渲染层中立的像素格式。刻意不绑定 FFmpeg 的 AVPixelFormat 数值，也不绑定 Media Foundation 的 GUID，
    /// 任何解码器（MF SourceReader、FFmpeg、WIC、Hap 自解）都需把输出映射到此枚举。
    /// </summary>
    /// <remarks>
    /// 命名与取值稳定，作为渲染层与外部解码层的契约。CPU 格式由 Cpu 系列表示，
    /// GPU 格式由 Gpu 系列表示，通过 <see cref="MediaFrame.Kind"/> 区分数据载体。
    /// </remarks>
    public enum PixelFormat : int
    {
        /// <summary>未指定。</summary>
        None = 0,

        // ---- CPU 内存帧（数据为托管/非托管的系统内存指针） ----

        /// <summary>打包 BGRA 8:8:8:8，32bpp，内存序 B,G,R,A。</summary>
        Bgra32 = 1,

        /// <summary>打包 RGBA 8:8:8:8，32bpp，内存序 R,G,B,A。</summary>
        Rgba32 = 2,

        /// <summary>打包 RGB 8:8:8，24bpp。</summary>
        Rgb24 = 3,

        /// <summary>打包 BGR 8:8:8，24bpp。</summary>
        Bgr24 = 4,

        /// <summary>单平面灰度，8bpp。</summary>
        Gray8 = 5,

        /// <summary>平面 NV12（Y 平面 + 交错 UV 平面），CPU 内存。</summary>
        Nv12Cpu = 6,

        /// <summary>平面 I420/YUV420P（Y + U + V 三平面），CPU 内存。</summary>
        Yuv420pCpu = 7,

        /// <summary>Hap/Hap Alpha 的 DXT 压缩块（BC1/BC3），交由专门的压缩纹理渲染器处理。</summary>
        HapDxt = 8,

        // ---- GPU 纹理帧（数据为 D3D 资源，绝不回读 CPU） ----

        /// <summary>D3D9 IDirect3DSurface9，纹理格式通常为 A8R8G8B8。</summary>
        D3D9Surface = 100,

        /// <summary>D3D11 NV12 纹理（解码器硬解输出）。</summary>
        D3D11Nv12 = 101,

        /// <summary>D3D11 B8G8R8A8_UNorm 纹理（MediaEngine / 转换后输出）。</summary>
        D3D11Bgra = 102,

        /// <summary>D3D11 P010 纹理（10bit NV12）。</summary>
        D3D11P010 = 103,
    }

    /// <summary>像素格式辅助扩展。</summary>
    public static class PixelFormatExtensions
    {
        /// <summary>是否为 CPU 内存帧格式。</summary>
        public static bool IsCpu(this PixelFormat format)
        {
            return format >= PixelFormat.Bgra32 && format <= PixelFormat.HapDxt;
        }

        /// <summary>是否为 GPU 资源帧格式。</summary>
        public static bool IsGpu(this PixelFormat format)
        {
            return format >= PixelFormat.D3D9Surface;
        }

        /// <summary>每像素字节数；仅对打包的 CPU 格式有意义，其余返回 0。</summary>
        public static int BytesPerPixel(this PixelFormat format)
        {
            switch (format)
            {
                case PixelFormat.Bgra32:
                case PixelFormat.Rgba32:
                    return 4;
                case PixelFormat.Rgb24:
                case PixelFormat.Bgr24:
                    return 3;
                case PixelFormat.Gray8:
                    return 1;
                default:
                    return 0;
            }
        }
    }
}
