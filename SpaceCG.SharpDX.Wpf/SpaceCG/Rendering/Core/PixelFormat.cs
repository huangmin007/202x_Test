namespace SpaceCG.Rendering.Core
{
    /// <summary>
    /// 渲染层常用像素 / 帧格式。
    /// </summary>
    /// <remarks>
    /// <para>枚举数值沿用 FFmpeg <c>AVPixelFormat</c> 的原始数值，便于与解码层直接映射；只保留播放、渲染常用的格式。</para>
    /// <para>布局说明：packed = 打包格式（全部分量交错存放在同一平面）；planar = 平面格式（各分量分别存放在独立平面）；semi-planar = 半平面格式（Y 单独一个平面，UV 交错存放在第二个平面）。</para>
    /// </remarks>
    public enum PixelFormat : int
    {
        /// <summary>未指定；unspecified pixel format.</summary>
        NONE = -1,

        // ===================== YUV 4:2:0 =====================

        /// <summary>平面 YUV 4:2:0，8 位分量，12bpp，planar（Y、U、V 三个平面）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_YUV420P；
        /// MF: MFVideoFormat_IYUV（内存布局相同）；
        /// DXGI: 无对应（GPU 侧 8-bit 4:2:0 使用 NV12）。
        /// </remarks>
        YUV420P = 0,

        /// <summary>半平面 YUV 4:2:0，8 位分量，12bpp，semi-planar（Y 平面 + UV 交错平面，U 在前）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_NV12；
        /// MF: MFVideoFormat_NV12；
        /// DXGI: DXGI_FORMAT_NV12。
        /// </remarks>
        NV12 = 23,

        /// <summary>半平面 YUV 4:2:0，8 位分量，12bpp，semi-planar（同 NV12，但 V/U 字节顺序互换）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_NV21（Android / 部分摄像头输出常见）；
        /// MF: 无对应；
        /// DXGI: 无对应（需转换为 NV12）。
        /// </remarks>
        NV21 = 24,

        /// <summary>平面 YUV 4:2:0，每分量 10 位（存放在 16 位容器中，低位对齐），planar。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_YUV420P10LE；
        /// MF: 无直接对应（10-bit GPU 路径通常用 P010）；
        /// DXGI: 无对应。
        /// </remarks>
        YUV420P10LE = 62,

        // ===================== YUV 4:2:2 =====================

        /// <summary>打包 YUV 4:2:2，8 位分量，16bpp，packed（Y0 U Y1 V）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_YUYV422；
        /// MF: MFVideoFormat_YUY2；
        /// DXGI: DXGI_FORMAT_YUY2。
        /// </remarks>
        YUYV422 = 1,

        /// <summary>打包 YUV 4:2:2，8 位分量，16bpp，packed（U Y0 V Y1）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_UYVY422；
        /// MF: MFVideoFormat_UYVY；
        /// DXGI: 无对应。
        /// </remarks>
        UYVY422 = 15,

        /// <summary>平面 YUV 4:2:2，8 位分量，16bpp，planar（Y、U、V 三个平面，色度水平方向半采样）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_YUV422P；
        /// MF: 无直接对应；
        /// DXGI: 无对应。
        /// </remarks>
        YUV422P = 4,

        /// <summary>平面 YUV 4:2:2，每分量 10 位（存放在 16 位容器中，低位对齐），planar。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_YUV422P10LE；
        /// MF: 无直接对应；
        /// DXGI: 无对应（10-bit 4:2:2 半平面可用 P210 / Y210，未列入本层）。
        /// </remarks>
        YUV422P10LE = 64,

        // ===================== YUV 4:4:4 =====================

        /// <summary>平面 YUV 4:4:4，8 位分量，24bpp，planar（Y、U、V 三个平面，无 chroma 抽样）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_YUV444P；
        /// MF: 无直接对应；
        /// DXGI: 无对应。
        /// </remarks>
        YUV444P = 5,

        // ===================== 10 / 16-bit 半平面（HDR、10-bit 硬解输出） =====================

        /// <summary>半平面类 NV12，每分量 10 位（存放在 16 位容器的高 10 位），semi-planar（Y 平面 + UV 交错平面）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_P010LE；
        /// MF: MFVideoFormat_P010；
        /// DXGI: DXGI_FORMAT_P010。
        /// </remarks>
        P010LE = 158,

        /// <summary>半平面类 NV12，每分量 16 位，semi-planar（Y 平面 + UV 交错平面）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_P016LE；
        /// MF: MFVideoFormat_P016；
        /// DXGI: DXGI_FORMAT_P016。
        /// </remarks>
        P016LE = 169,

        // ===================== 灰度 =====================

        /// <summary>单平面 8 位灰度，8bpp，planar（仅 Y 平面）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_GRAY8；
        /// MF: 无常用标准对应；
        /// DXGI: DXGI_FORMAT_R8_UNORM（GPU 单通道 8 位，可作为近似对应）。
        /// </remarks>
        GRAY8 = 8,

        // ===================== 打包 RGB =====================

        /// <summary>打包 RGB 8:8:8，24bpp，packed（内存字节序 R,G,B）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_RGB24；
        /// MF: 无直接对应（MFVideoFormat_RGB24 的内存字节序为 B,G,R）；
        /// DXGI: 无 24bpp 格式。
        /// </remarks>
        RGB24 = 2,

        /// <summary>打包 RGB 8:8:8，24bpp，packed（内存字节序 B,G,R）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_BGR24；
        /// MF: MFVideoFormat_RGB24（内存字节序 B,G,R）；
        /// DXGI: 无 24bpp 格式。
        /// </remarks>
        BGR24 = 3,

        /// <summary>打包 RGBA 8:8:8:8，32bpp，packed（内存字节序 R,G,B,A）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_RGBA；
        /// MF: 无直接对应（MFVideoFormat_ARGB32 / RGB32 的内存字节序为 B,G,R,A）；
        /// DXGI: DXGI_FORMAT_R8G8B8A8_UNORM。
        /// </remarks>
        RGBA = 26,

        /// <summary>打包 BGRA 8:8:8:8，32bpp，packed（内存字节序 B,G,R,A；WPF / D3D9 / D3D11 共享纹理的原生显示格式）。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_BGRA；
        /// MF: MFVideoFormat_ARGB32（D3DFMT_A8R8G8B8，内存字节序 B,G,R,A）；
        /// DXGI: DXGI_FORMAT_B8G8R8A8_UNORM。
        /// </remarks>
        BGRA = 28,

        // ===================== 硬件帧标记（描述帧资源载体，不是像素内存布局） =====================

        /// <summary>DXVA2 硬解帧：D3D9 NV12 解码表面，帧资源为 IDirect3DSurface9。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_DXVA2_VLD（data[3] 为 IDirect3DSurface9*）；
        /// MF: DXVA2 解码器输出，IDirect3DSurface9 / IMF2DBuffer，内容格式 MFVideoFormat_NV12。
        /// </remarks>
        DXVA2_VLD = 51,

        /// <summary>D3D11 硬件帧：帧资源为 ID3D11Texture2D（通常为 NV12 纹理），可带数组纹理子资源索引。</summary>
        /// <remarks>
        /// FFmpeg: AV_PIX_FMT_D3D11（data[0] 为 ID3D11Texture2D*，data[1] 为子资源索引）；
        /// MF: IMFDXGIBuffer 提供的 ID3D11Texture2D，纹理格式 DXGI_FORMAT_NV12。
        /// </remarks>
        D3D11 = 171,
    }
}
