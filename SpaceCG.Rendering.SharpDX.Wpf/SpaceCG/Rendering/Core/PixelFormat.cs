namespace SpaceCG.Rendering.Core
{    
    /// <summary> 像素格式；</summary>
    public enum PixelFormat : int
    {
        /// <summary>未指定；unspecified pixel format.</summary>
        NONE = -1,

        /// <summary>平面 YUV 4:2:0，12bpp，每 2x2 个 Y 样本共享一组 Cb/Cr；planar YUV 4:2:0, 12bpp, (1 Cr &amp; Cb sample per 2x2 Y samples)</summary>
        YUV420P = 0,

        /// <summary>打包 YUV 4:2:2，16bpp，Y0 Cb Y1 Cr；packed YUV 4:2:2, 16bpp, Y0 Cb Y1 Cr</summary>
        YUYV422 = 1,

        /// <summary>打包 RGB 8:8:8，24bpp，RGBRGB...；packed RGB 8:8:8, 24bpp, RGBRGB...</summary>
        RGB24 = 2,

        /// <summary>打包 RGB 8:8:8，24bpp，BGRBGR...；packed RGB 8:8:8, 24bpp, BGRBGR...</summary>
        BGR24 = 3,

        /// <summary>平面 YUV 4:2:2，16bpp，每 2x1 个 Y 样本共享一组 Cb/Cr；planar YUV 4:2:2, 16bpp</summary>
        YUV422P = 4,

        /// <summary>平面 YUV 4:4:4，24bpp，每 1x1 个 Y 样本对应一组 Cb/Cr；planar YUV 4:4:4, 24bpp</summary>
        YUV444P = 5,

        /// <summary>平面 YUV 4:1:0，9bpp，每 4x4 个 Y 样本共享一组 Cb/Cr；planar YUV 4:1:0, 9bpp</summary>
        YUV410P = 6,

        /// <summary>平面 YUV 4:1:1，12bpp，每 4x1 个 Y 样本共享一组 Cb/Cr；planar YUV 4:1:1, 12bpp</summary>
        YUV411P = 7,

        /// <summary>单平面灰度，8bpp；Y, 8bpp</summary>
        GRAY8 = 8,

        /// <summary>打包 YUV 4:2:2，16bpp，Cb Y0 Cr Y1；packed YUV 4:2:2, 16bpp, Cb Y0 Cr Y1</summary>
        UYVY422 = 15,

        /// <summary>平面 YUV 4:2:0，12bpp，Y 与交错的 UV 两个平面（U 在前 V 在后）；planar YUV 4:2:0, 12bpp, NV12</summary>
        NV12 = 23,

        /// <summary>同 NV12，但 U/V 字节顺序互换；as NV12, but U and V bytes are swapped</summary>
        NV21 = 24,

        /// <summary>打包 ARGB 8:8:8:8，32bpp，ARGBARGB...；packed ARGB 8:8:8:8, 32bpp</summary>
        ARGB = 25,

        /// <summary>打包 RGBA 8:8:8:8，32bpp，RGBARGBA...；packed RGBA 8:8:8:8, 32bpp</summary>
        RGBA = 26,

        /// <summary>打包 ABGR 8:8:8:8，32bpp，ABGRABGR...；packed ABGR 8:8:8:8, 32bpp</summary>
        ABGR = 27,

        /// <summary>打包 BGRA 8:8:8:8，32bpp，BGRABGRA...；packed BGRA 8:8:8:8, 32bpp</summary>
        BGRA = 28,

        /// <summary>单平面灰度，16bpp，大端；Y, 16bpp, big-endian</summary>
        GRAY16BE = 29,

        /// <summary>单平面灰度，16bpp，小端；Y, 16bpp, little-endian</summary>
        GRAY16LE = 30,

        /// <summary>平面 YUV 4:4:0，每 1x2 个 Y 样本共享一组 Cb/Cr；planar YUV 4:4:0</summary>
        YUV440P = 31,

        /// <summary>平面 YUVA 4:2:0，20bpp，含 Alpha；planar YUV 4:2:0, 20bpp, with alpha</summary>
        YUVA420P = 33,

        /// <summary>打包 RGB 16:16:16，48bpp，大端；packed RGB 16:16:16, 48bpp, big-endian</summary>
        RGB48BE = 34,

        /// <summary>打包 RGB 16:16:16，48bpp，小端；packed RGB 16:16:16, 48bpp, little-endian</summary>
        RGB48LE = 35,

        /// <summary>打包 RGB 5:6:5，16bpp，大端；packed RGB 5:6:5, 16bpp, big-endian</summary>
        RGB565BE = 36,

        /// <summary>打包 RGB 5:6:5，16bpp，小端；packed RGB 5:6:5, 16bpp, little-endian</summary>
        RGB565LE = 37,

        /// <summary>打包 RGB 5:5:5，16bpp，大端，最高位未使用；packed RGB 5:5:5, 16bpp, big-endian</summary>
        RGB555BE = 38,

        /// <summary>打包 RGB 5:5:5，16bpp，小端，最高位未使用；packed RGB 5:5:5, 16bpp, little-endian</summary>
        RGB555LE = 39,

        /// <summary>打包 BGR 5:6:5，16bpp，大端；packed BGR 5:6:5, 16bpp, big-endian</summary>
        BGR565BE = 40,

        /// <summary>打包 BGR 5:6:5，16bpp，小端；packed BGR 5:6:5, 16bpp, little-endian</summary>
        BGR565LE = 41,

        /// <summary>打包 BGR 5:5:5，16bpp，大端，最高位未使用；packed BGR 5:5:5, 16bpp, big-endian</summary>
        BGR555BE = 42,

        /// <summary>打包 BGR 5:5:5，16bpp，小端，最高位未使用；packed BGR 5:5:5, 16bpp, little-endian</summary>
        BGR555LE = 43,

        /// <summary>平面 YUV 4:2:0，24bpp，16 位分量，小端；planar YUV 4:2:0, 24bpp, little-endian</summary>
        YUV420P16LE = 45,

        /// <summary>平面 YUV 4:2:0，24bpp，16 位分量，大端；planar YUV 4:2:0, 24bpp, big-endian</summary>
        YUV420P16BE = 46,

        /// <summary>平面 YUV 4:2:2，32bpp，16 位分量，小端；planar YUV 4:2:2, 32bpp, little-endian</summary>
        YUV422P16LE = 47,

        /// <summary>平面 YUV 4:2:2，32bpp，16 位分量，大端；planar YUV 4:2:2, 32bpp, big-endian</summary>
        YUV422P16BE = 48,

        /// <summary>平面 YUV 4:4:4，48bpp，16 位分量，小端；planar YUV 4:4:4, 48bpp, little-endian</summary>
        YUV444P16LE = 49,

        /// <summary>平面 YUV 4:4:4，48bpp，16 位分量，大端；planar YUV 4:4:4, 48bpp, big-endian</summary>
        YUV444P16BE = 50,

        /// <summary>DXVA2 硬解表面，data[3] 为 LPDIRECT3DSURFACE9 指针；HW decoding through DXVA2</summary>
        DXVA2_VLD = 51,

        /// <summary>8 位灰度 + 8 位 Alpha；8 bits gray, 8 bits alpha</summary>
        YA8 = 56,

        /// <summary>打包 BGR 16:16:16，48bpp，大端；packed BGR 16:16:16, 48bpp, big-endian</summary>
        BGR48BE = 57,

        /// <summary>打包 BGR 16:16:16，48bpp，小端；packed BGR 16:16:16, 48bpp, little-endian</summary>
        BGR48LE = 58,

        /// <summary>平面 YUV 4:2:0，9 位分量，大端；planar YUV 4:2:0, 9bpp, big-endian</summary>
        YUV420P9BE = 59,

        /// <summary>平面 YUV 4:2:0，9 位分量，小端；planar YUV 4:2:0, 9bpp, little-endian</summary>
        YUV420P9LE = 60,

        /// <summary>平面 YUV 4:2:0，10 位分量，大端；planar YUV 4:2:0, 10bpp, big-endian</summary>
        YUV420P10BE = 61,

        /// <summary>平面 YUV 4:2:0，10 位分量，小端；planar YUV 4:2:0, 10bpp, little-endian</summary>
        YUV420P10LE = 62,

        /// <summary>平面 YUV 4:2:2，10 位分量，大端；planar YUV 4:2:2, 10bpp, big-endian</summary>
        YUV422P10BE = 63,

        /// <summary>平面 YUV 4:2:2，10 位分量，小端；planar YUV 4:2:2, 10bpp, little-endian</summary>
        YUV422P10LE = 64,

        /// <summary>平面 YUV 4:4:4，9 位分量，大端；planar YUV 4:4:4, 9bpp, big-endian</summary>
        YUV444P9BE = 65,

        /// <summary>平面 YUV 4:4:4，9 位分量，小端；planar YUV 4:4:4, 9bpp, little-endian</summary>
        YUV444P9LE = 66,

        /// <summary>平面 YUV 4:4:4，10 位分量，大端；planar YUV 4:4:4, 10bpp, big-endian</summary>
        YUV444P10BE = 67,

        /// <summary>平面 YUV 4:4:4，10 位分量，小端；planar YUV 4:4:4, 10bpp, little-endian</summary>
        YUV444P10LE = 68,

        /// <summary>平面 YUV 4:2:2，9 位分量，大端；planar YUV 4:2:2, 9bpp, big-endian</summary>
        YUV422P9BE = 69,

        /// <summary>平面 YUV 4:2:2，9 位分量，小端；planar YUV 4:2:2, 9bpp, little-endian</summary>
        YUV422P9LE = 70,

        /// <summary>平面 GBR 4:4:4，24bpp；planar GBR 4:4:4, 24bpp</summary>
        GBRP = 71,

        /// <summary>平面 GBR 4:4:4，27bpp，大端；planar GBR 4:4:4, 27bpp, big-endian</summary>
        GBRP9BE = 72,

        /// <summary>平面 GBR 4:4:4，27bpp，小端；planar GBR 4:4:4, 27bpp, little-endian</summary>
        GBRP9LE = 73,

        /// <summary>平面 GBR 4:4:4，30bpp，大端；planar GBR 4:4:4, 30bpp, big-endian</summary>
        GBRP10BE = 74,

        /// <summary>平面 GBR 4:4:4，30bpp，小端；planar GBR 4:4:4, 30bpp, little-endian</summary>
        GBRP10LE = 75,

        /// <summary>平面 GBR 4:4:4，48bpp，大端；planar GBR 4:4:4, 48bpp, big-endian</summary>
        GBRP16BE = 76,

        /// <summary>平面 GBR 4:4:4，48bpp，小端；planar GBR 4:4:4, 48bpp, little-endian</summary>
        GBRP16LE = 77,

        /// <summary>平面 YUVA 4:2:2，24bpp，含 Alpha；planar YUV 4:2:2, 24bpp, with alpha</summary>
        YUVA422P = 78,

        /// <summary>平面 YUVA 4:4:4，32bpp，含 Alpha；planar YUV 4:4:4, 32bpp, with alpha</summary>
        YUVA444P = 79,

        /// <summary>平面 YUVA 4:2:0，9 位分量，大端；planar YUVA 4:2:0, 9bpp, big-endian</summary>
        YUVA420P9BE = 80,

        /// <summary>平面 YUVA 4:2:0，9 位分量，小端；planar YUVA 4:2:0, 9bpp, little-endian</summary>
        YUVA420P9LE = 81,

        /// <summary>平面 YUVA 4:2:2，9 位分量，大端；planar YUVA 4:2:2, 9bpp, big-endian</summary>
        YUVA422P9BE = 82,

        /// <summary>平面 YUVA 4:2:2，9 位分量，小端；planar YUVA 4:2:2, 9bpp, little-endian</summary>
        YUVA422P9LE = 83,

        /// <summary>平面 YUVA 4:4:4，9 位分量，大端；planar YUVA 4:4:4, 9bpp, big-endian</summary>
        YUVA444P9BE = 84,

        /// <summary>平面 YUVA 4:4:4，9 位分量，小端；planar YUVA 4:4:4, 9bpp, little-endian</summary>
        YUVA444P9LE = 85,

        /// <summary>平面 YUVA 4:2:0，10 位分量，大端；planar YUVA 4:2:0, 10bpp, big-endian</summary>
        YUVA420P10BE = 86,

        /// <summary>平面 YUVA 4:2:0，10 位分量，小端；planar YUVA 4:2:0, 10bpp, little-endian</summary>
        YUVA420P10LE = 87,

        /// <summary>平面 YUVA 4:2:2，10 位分量，大端；planar YUVA 4:2:2, 10bpp, big-endian</summary>
        YUVA422P10BE = 88,

        /// <summary>平面 YUVA 4:2:2，10 位分量，小端；planar YUVA 4:2:2, 10bpp, little-endian</summary>
        YUVA422P10LE = 89,

        /// <summary>平面 YUVA 4:4:4，10 位分量，大端；planar YUVA 4:4:4, 10bpp, big-endian</summary>
        YUVA444P10BE = 90,

        /// <summary>平面 YUVA 4:4:4，10 位分量，小端；planar YUVA 4:4:4, 10bpp, little-endian</summary>
        YUVA444P10LE = 91,

        /// <summary>平面 YUVA 4:2:0，16 位分量，大端；planar YUVA 4:2:0, 16bpp, big-endian</summary>
        YUVA420P16BE = 92,

        /// <summary>平面 YUVA 4:2:0，16 位分量，小端；planar YUVA 4:2:0, 16bpp, little-endian</summary>
        YUVA420P16LE = 93,

        /// <summary>平面 YUVA 4:2:2，16 位分量，大端；planar YUVA 4:2:2, 16bpp, big-endian</summary>
        YUVA422P16BE = 94,

        /// <summary>平面 YUVA 4:2:2，16 位分量，小端；planar YUVA 4:2:2, 16bpp, little-endian</summary>
        YUVA422P16LE = 95,

        /// <summary>平面 YUVA 4:4:4，16 位分量，大端；planar YUVA 4:4:4, 16bpp, big-endian</summary>
        YUVA444P16BE = 96,

        /// <summary>平面 YUVA 4:4:4，16 位分量，小端；planar YUVA 4:4:4, 16bpp, little-endian</summary>
        YUVA444P16LE = 97,

        /// <summary>打包 XYZ 4:4:4，36bpp，12 位分量，小端；packed XYZ 4:4:4, 36bpp, little-endian</summary>
        XYZ12LE = 99,

        /// <summary>打包 XYZ 4:4:4，36bpp，12 位分量，大端；packed XYZ 4:4:4, 36bpp, big-endian</summary>
        XYZ12BE = 100,

        /// <summary>交错色度 YUV 4:2:2，16bpp；interleaved chroma YUV 4:2:2, 16bpp</summary>
        NV16 = 101,

        /// <summary>交错色度 YUV 4:2:2，20bpp，小端；interleaved chroma YUV 4:2:2, 20bpp, little-endian</summary>
        NV20LE = 102,

        /// <summary>交错色度 YUV 4:2:2，20bpp，大端；interleaved chroma YUV 4:2:2, 20bpp, big-endian</summary>
        NV20BE = 103,

        /// <summary>打包 RGBA 16:16:16:16，64bpp，大端；packed RGBA 16:16:16:16, 64bpp, big-endian</summary>
        RGBA64BE = 104,

        /// <summary>打包 RGBA 16:16:16:16，64bpp，小端；packed RGBA 16:16:16:16, 64bpp, little-endian</summary>
        RGBA64LE = 105,

        /// <summary>打包 BGRA 16:16:16:16，64bpp，大端；packed BGRA 16:16:16:16, 64bpp, big-endian</summary>
        BGRA64BE = 106,

        /// <summary>打包 BGRA 16:16:16:16，64bpp，小端；packed BGRA 16:16:16:16, 64bpp, little-endian</summary>
        BGRA64LE = 107,

        /// <summary>打包 YUV 4:2:2，16bpp，Y0 Cr Y1 Cb；packed YUV 4:2:2, 16bpp, Y0 Cr Y1 Cb</summary>
        YVYU422 = 108,

        /// <summary>16 位灰度 + 16 位 Alpha，大端；16 bits gray, 16 bits alpha (big-endian)</summary>
        YA16BE = 109,

        /// <summary>16 位灰度 + 16 位 Alpha，小端；16 bits gray, 16 bits alpha (little-endian)</summary>
        YA16LE = 110,

        /// <summary>平面 GBRA 4:4:4:4，32bpp；planar GBRA 4:4:4:4, 32bpp</summary>
        GBRAP = 111,

        /// <summary>平面 GBRA 4:4:4:4，64bpp，大端；planar GBRA 4:4:4:4, 64bpp, big-endian</summary>
        GBRAP16BE = 112,

        /// <summary>平面 GBRA 4:4:4:4，64bpp，小端；planar GBRA 4:4:4:4, 64bpp, little-endian</summary>
        GBRAP16LE = 113,

        /// <summary>Intel QSV 硬件加速，data[3] 为 mfxFrameSurface1 指针；HW acceleration through QSV</summary>
        QSV = 114,

        /// <summary>D3D11 旧版硬解表面，data[3] 为 ID3D11VideoDecoderOutputView；HW decoding through Direct3D11 via old API</summary>
        D3D11VA_VLD = 116,

        /// <summary>CUDA 硬件加速，data[i] 为 CUdeviceptr；HW acceleration through CUDA</summary>
        CUDA = 117,

        /// <summary>打包 RGB 8:8:8，32bpp，XRGB（X 未使用）；packed RGB 8:8:8, 32bpp, XRGB</summary>
        XRGB = 118,

        /// <summary>打包 RGB 8:8:8，32bpp，RGBX（X 未使用）；packed RGB 8:8:8, 32bpp, RGBX</summary>
        RGB0 = 119,

        /// <summary>打包 BGR 8:8:8，32bpp，XBGR（X 未使用）；packed BGR 8:8:8, 32bpp, XBGR</summary>
        XBGR = 120,

        /// <summary>打包 BGR 8:8:8，32bpp，BGRX（X 未使用）；packed BGR 8:8:8, 32bpp, BGRX</summary>
        BGR0 = 121,

        /// <summary>平面 YUV 4:2:0，12 位分量，大端；planar YUV 4:2:0, 12bpp, big-endian</summary>
        YUV420P12BE = 122,

        /// <summary>平面 YUV 4:2:0，12 位分量，小端；planar YUV 4:2:0, 12bpp, little-endian</summary>
        YUV420P12LE = 123,

        /// <summary>平面 YUV 4:2:0，14 位分量，大端；planar YUV 4:2:0, 14bpp, big-endian</summary>
        YUV420P14BE = 124,

        /// <summary>平面 YUV 4:2:0，14 位分量，小端；planar YUV 4:2:0, 14bpp, little-endian</summary>
        YUV420P14LE = 125,

        /// <summary>平面 YUV 4:2:2，12 位分量，大端；planar YUV 4:2:2, 12bpp, big-endian</summary>
        YUV422P12BE = 126,

        /// <summary>平面 YUV 4:2:2，12 位分量，小端；planar YUV 4:2:2, 12bpp, little-endian</summary>
        YUV422P12LE = 127,

        /// <summary>平面 YUV 4:2:2，14 位分量，大端；planar YUV 4:2:2, 14bpp, big-endian</summary>
        YUV422P14BE = 128,

        /// <summary>平面 YUV 4:2:2，14 位分量，小端；planar YUV 4:2:2, 14bpp, little-endian</summary>
        YUV422P14LE = 129,

        /// <summary>平面 YUV 4:4:4，12 位分量，大端；planar YUV 4:4:4, 12bpp, big-endian</summary>
        YUV444P12BE = 130,

        /// <summary>平面 YUV 4:4:4，12 位分量，小端；planar YUV 4:4:4, 12bpp, little-endian</summary>
        YUV444P12LE = 131,

        /// <summary>平面 YUV 4:4:4，14 位分量，大端；planar YUV 4:4:4, 14bpp, big-endian</summary>
        YUV444P14BE = 132,

        /// <summary>平面 YUV 4:4:4，14 位分量，小端；planar YUV 4:4:4, 14bpp, little-endian</summary>
        YUV444P14LE = 133,

        /// <summary>平面 GBR 4:4:4，36bpp，大端；planar GBR 4:4:4, 36bpp, big-endian</summary>
        GBRP12BE = 134,

        /// <summary>平面 GBR 4:4:4，36bpp，小端；planar GBR 4:4:4, 36bpp, little-endian</summary>
        GBRP12LE = 135,

        /// <summary>平面 GBR 4:4:4，42bpp，大端；planar GBR 4:4:4, 42bpp, big-endian</summary>
        GBRP14BE = 136,

        /// <summary>平面 GBR 4:4:4，42bpp，小端；planar GBR 4:4:4, 42bpp, little-endian</summary>
        GBRP14LE = 137,

        /// <summary>Bayer BGBG/GRGR 交替行，8 位；bayer, BGBG..(odd line), GRGR..(even line), 8-bit</summary>
        BAYER_BGGR8 = 139,

        /// <summary>Bayer RGRG/GBGB 交替行，8 位；bayer, RGRG..(odd line), GBGB..(even line), 8-bit</summary>
        BAYER_RGGB8 = 140,

        /// <summary>Bayer GBGB/RGRG 交替行，8 位；bayer, GBGB..(odd line), RGRG..(even line), 8-bit</summary>
        BAYER_GBRG8 = 141,

        /// <summary>Bayer GRGR/BGBG 交替行，8 位；bayer, GRGR..(odd line), BGBG..(even line), 8-bit</summary>
        BAYER_GRBG8 = 142,

        /// <summary>Bayer BGGR 交替行，16 位小端；bayer, BGGR, 16-bit, little-endian</summary>
        BAYER_BGGR16LE = 143,

        /// <summary>Bayer BGGR 交替行，16 位大端；bayer, BGGR, 16-bit, big-endian</summary>
        BAYER_BGGR16BE = 144,

        /// <summary>Bayer RGGB 交替行，16 位小端；bayer, RGGB, 16-bit, little-endian</summary>
        BAYER_RGGB16LE = 145,

        /// <summary>Bayer RGGB 交替行，16 位大端；bayer, RGGB, 16-bit, big-endian</summary>
        BAYER_RGGB16BE = 146,

        /// <summary>Bayer GBRG 交替行，16 位小端；bayer, GBRG, 16-bit, little-endian</summary>
        BAYER_GBRG16LE = 147,

        /// <summary>Bayer GBRG 交替行，16 位大端；bayer, GBRG, 16-bit, big-endian</summary>
        BAYER_GBRG16BE = 148,

        /// <summary>Bayer GRBG 交替行，16 位小端；bayer, GRBG, 16-bit, little-endian</summary>
        BAYER_GRBG16LE = 149,

        /// <summary>Bayer GRBG 交替行，16 位大端；bayer, GRBG, 16-bit, big-endian</summary>
        BAYER_GRBG16BE = 150,

        /// <summary>平面 YUV 4:4:0，10 位分量，小端；planar YUV 4:4:0, 10bpp, little-endian</summary>
        YUV440P10LE = 151,

        /// <summary>平面 YUV 4:4:0，10 位分量，大端；planar YUV 4:4:0, 10bpp, big-endian</summary>
        YUV440P10BE = 152,

        /// <summary>平面 YUV 4:4:0，12 位分量，小端；planar YUV 4:4:0, 12bpp, little-endian</summary>
        YUV440P12LE = 153,

        /// <summary>平面 YUV 4:4:0，12 位分量，大端；planar YUV 4:4:0, 12bpp, big-endian</summary>
        YUV440P12BE = 154,

        /// <summary>打包 AYUV 4:4:4，64bpp，小端；packed AYUV 4:4:4, 64bpp, little-endian</summary>
        AYUV64LE = 155,

        /// <summary>打包 AYUV 4:4:4，64bpp，大端；packed AYUV 4:4:4, 64bpp, big-endian</summary>
        AYUV64BE = 156,

        /// <summary>类 NV12，每分量 10 位，数据在高位，小端；like NV12, 10bpp per component, little-endian</summary>
        P010LE = 158,

        /// <summary>类 NV12，每分量 10 位，数据在高位，大端；like NV12, 10bpp per component, big-endian</summary>
        P010BE = 159,

        /// <summary>平面 GBRAP 4:4:4:4，48bpp，大端；planar GBRA 4:4:4:4, 48bpp, big-endian</summary>
        GBRAP12BE = 160,

        /// <summary>平面 GBRAP 4:4:4:4，48bpp，小端；planar GBRA 4:4:4:4, 48bpp, little-endian</summary>
        GBRAP12LE = 161,

        /// <summary>平面 GBRAP 4:4:4:4，40bpp，大端；planar GBRA 4:4:4:4, 40bpp, big-endian</summary>
        GBRAP10BE = 162,

        /// <summary>平面 GBRAP 4:4:4:4，40bpp，小端；planar GBRA 4:4:4:4, 40bpp, little-endian</summary>
        GBRAP10LE = 163,

        /// <summary>单平面灰度，12bpp，大端；Y, 12bpp, big-endian</summary>
        GRAY12BE = 165,

        /// <summary>单平面灰度，12bpp，小端；Y, 12bpp, little-endian</summary>
        GRAY12LE = 166,

        /// <summary>单平面灰度，10bpp，大端；Y, 10bpp, big-endian</summary>
        GRAY10BE = 167,

        /// <summary>单平面灰度，10bpp，小端；Y, 10bpp, little-endian</summary>
        GRAY10LE = 168,

        /// <summary>类 NV12，每分量 16 位，小端；like NV12, 16bpp per component, little-endian</summary>
        P016LE = 169,

        /// <summary>类 NV12，每分量 16 位，大端；like NV12, 16bpp per component, big-endian</summary>
        P016BE = 170,

        /// <summary>Direct3D11 硬件表面；Hardware surfaces for Direct3D11</summary>
        D3D11 = 171,

        /// <summary>单平面灰度，9bpp，大端；Y, 9bpp, big-endian</summary>
        GRAY9BE = 172,

        /// <summary>单平面灰度，9bpp，小端；Y, 9bpp, little-endian</summary>
        GRAY9LE = 173,

        /// <summary>IEEE-754 单精度平面 GBR 4:4:4，96bpp，大端；single precision planar GBR, big-endian</summary>
        GBRPF32BE = 174,

        /// <summary>IEEE-754 单精度平面 GBR 4:4:4，96bpp，小端；single precision planar GBR, little-endian</summary>
        GBRPF32LE = 175,

        /// <summary>IEEE-754 单精度平面 GBRA 4:4:4:4，128bpp，大端；single precision planar GBRA, big-endian</summary>
        GBRAPF32BE = 176,

        /// <summary>IEEE-754 单精度平面 GBRA 4:4:4:4，128bpp，小端；single precision planar GBRA, little-endian</summary>
        GBRAPF32LE = 177,

        /// <summary>OpenCL 硬件表面；Hardware surfaces for OpenCL</summary>
        OPENCL = 179,

        /// <summary>单平面灰度，14bpp，大端；Y, 14bpp, big-endian</summary>
        GRAY14BE = 180,

        /// <summary>单平面灰度，14bpp，小端；Y, 14bpp, little-endian</summary>
        GRAY14LE = 181,

        /// <summary>IEEE-754 单精度灰度，32bpp，大端；single precision Y, 32bpp, big-endian</summary>
        GRAYF32BE = 182,

        /// <summary>IEEE-754 单精度灰度，32bpp，小端；single precision Y, 32bpp, little-endian</summary>
        GRAYF32LE = 183,

        /// <summary>平面 YUVA 4:2:2，24bpp，12 位 Alpha，大端；planar YUVA 4:2:2, 12b alpha, big-endian</summary>
        YUVA422P12BE = 184,

        /// <summary>平面 YUVA 4:2:2，24bpp，12 位 Alpha，小端；planar YUVA 4:2:2, 12b alpha, little-endian</summary>
        YUVA422P12LE = 185,

        /// <summary>平面 YUVA 4:4:4，36bpp，12 位 Alpha，大端；planar YUVA 4:4:4, 12b alpha, big-endian</summary>
        YUVA444P12BE = 186,

        /// <summary>平面 YUVA 4:4:4，36bpp，12 位 Alpha，小端；planar YUVA 4:4:4, 12b alpha, little-endian</summary>
        YUVA444P12LE = 187,

        /// <summary>平面 YUV 4:4:4，24bpp，Y 平面 + 交错 UV 平面（U 在前）；planar YUV 4:4:4, NV24</summary>
        NV24 = 188,

        /// <summary>同 NV24，但 U/V 字节顺序互换；as NV24, but U and V bytes are swapped</summary>
        NV42 = 189,

        /// <summary>Vulkan 硬件图像；Vulkan hardware images</summary>
        VULKAN = 190,

        /// <summary>打包 YUV 4:2:2 类 YUYV422，20bpp，大端；packed YUV 4:2:2 like YUYV422, 20bpp, big-endian</summary>
        Y210BE = 191,

        /// <summary>打包 YUV 4:2:2 类 YUYV422，20bpp，小端；packed YUV 4:2:2 like YUYV422, 20bpp, little-endian</summary>
        Y210LE = 192,

        /// <summary>打包 RGB 10:10:10，30bpp，X2RGB10，小端；packed RGB 10:10:10, 30bpp, little-endian</summary>
        X2RGB10LE = 193,

        /// <summary>打包 RGB 10:10:10，30bpp，X2RGB10，大端；packed RGB 10:10:10, 30bpp, big-endian</summary>
        X2RGB10BE = 194,

        /// <summary>打包 BGR 10:10:10，30bpp，X2BGR10，小端；packed BGR 10:10:10, 30bpp, little-endian</summary>
        X2BGR10LE = 195,

        /// <summary>打包 BGR 10:10:10，30bpp，X2BGR10，大端；packed BGR 10:10:10, 30bpp, big-endian</summary>
        X2BGR10BE = 196,

        /// <summary>交错色度 YUV 4:2:2，20bpp，大端；interleaved chroma YUV 4:2:2, 20bpp, big-endian</summary>
        P210BE = 197,

        /// <summary>交错色度 YUV 4:2:2，20bpp，小端；interleaved chroma YUV 4:2:2, 20bpp, little-endian</summary>
        P210LE = 198,

        /// <summary>交错色度 YUV 4:4:4，30bpp，大端；interleaved chroma YUV 4:4:4, 30bpp, big-endian</summary>
        P410BE = 199,

        /// <summary>交错色度 YUV 4:4:4，30bpp，小端；interleaved chroma YUV 4:4:4, 30bpp, little-endian</summary>
        P410LE = 200,

        /// <summary>交错色度 YUV 4:2:2，32bpp，大端；interleaved chroma YUV 4:2:2, 32bpp, big-endian</summary>
        P216BE = 201,

        /// <summary>交错色度 YUV 4:2:2，32bpp，小端；interleaved chroma YUV 4:2:2, 32bpp, little-endian</summary>
        P216LE = 202,

        /// <summary>交错色度 YUV 4:4:4，48bpp，大端；interleaved chroma YUV 4:4:4, 48bpp, big-endian</summary>
        P416BE = 203,

        /// <summary>交错色度 YUV 4:4:4，48bpp，小端；interleaved chroma YUV 4:4:4, 48bpp, little-endian</summary>
        P416LE = 204,

        /// <summary>打包 VUYA 4:4:4，32bpp，VUYAVUYA...；packed VUYA 4:4:4, 32bpp</summary>
        VUYA = 205,

        /// <summary>IEEE-754 半精度打包 RGBA 16:16:16:16，64bpp，大端；half precision packed RGBA, big-endian</summary>
        RGBAF16BE = 206,

        /// <summary>IEEE-754 半精度打包 RGBA 16:16:16:16，64bpp，小端；half precision packed RGBA, little-endian</summary>
        RGBAF16LE = 207,

        /// <summary>打包 VUYX 4:4:4，32bpp，Alpha 未定义；packed VUYX 4:4:4, alpha undefined</summary>
        VUYX = 208,

        /// <summary>类 NV12，每分量 12 位，小端；like NV12, 12bpp per component, little-endian</summary>
        P012LE = 209,

        /// <summary>类 NV12，每分量 12 位，大端；like NV12, 12bpp per component, big-endian</summary>
        P012BE = 210,

        /// <summary>打包 YUV 4:2:2 类 YUYV422，24bpp，大端；packed YUV 4:2:2 like YUYV422, 24bpp, big-endian</summary>
        Y212BE = 211,

        /// <summary>打包 YUV 4:2:2 类 YUYV422，24bpp，小端；packed YUV 4:2:2 like YUYV422, 24bpp, little-endian</summary>
        Y212LE = 212,

        /// <summary>打包 XVYU 4:4:4，32bpp，X2V30，大端；packed XVYU 4:4:4, 32bpp, big-endian</summary>
        XV30BE = 213,

        /// <summary>打包 XVYU 4:4:4，32bpp，X2V30，小端；packed XVYU 4:4:4, 32bpp, little-endian</summary>
        XV30LE = 214,

        /// <summary>打包 XVYU 4:4:4，48bpp，X2V36，大端；packed XVYU 4:4:4, 48bpp, big-endian</summary>
        XV36BE = 215,

        /// <summary>打包 XVYU 4:4:4，48bpp，X2V36，小端；packed XVYU 4:4:4, 48bpp, little-endian</summary>
        XV36LE = 216,

        /// <summary>IEEE-754 单精度打包 RGB 32:32:32，96bpp，大端；single precision packed RGB, big-endian</summary>
        RGBF32BE = 217,

        /// <summary>IEEE-754 单精度打包 RGB 32:32:32，96bpp，小端；single precision packed RGB, little-endian</summary>
        RGBF32LE = 218,

        /// <summary>IEEE-754 单精度打包 RGBA 32:32:32:32，128bpp，大端；single precision packed RGBA, big-endian</summary>
        RGBAF32BE = 219,

        /// <summary>IEEE-754 单精度打包 RGBA 32:32:32:32，128bpp，小端；single precision packed RGBA, little-endian</summary>
        RGBAF32LE = 220,

        /// <summary>交错色度 YUV 4:2:2，24bpp，大端；interleaved chroma YUV 4:2:2, 24bpp, big-endian</summary>
        P212BE = 221,

        /// <summary>交错色度 YUV 4:2:2，24bpp，小端；interleaved chroma YUV 4:2:2, 24bpp, little-endian</summary>
        P212LE = 222,

        /// <summary>交错色度 YUV 4:4:4，36bpp，大端；interleaved chroma YUV 4:4:4, 36bpp, big-endian</summary>
        P412BE = 223,

        /// <summary>交错色度 YUV 4:4:4，36bpp，小端；interleaved chroma YUV 4:4:4, 36bpp, little-endian</summary>
        P412LE = 224,

        /// <summary>平面 GBRA 4:4:4:4，56bpp，大端；planar GBRA 4:4:4:4, 56bpp, big-endian</summary>
        GBRAP14BE = 225,

        /// <summary>平面 GBRA 4:4:4:4，56bpp，小端；planar GBRA 4:4:4:4, 56bpp, little-endian</summary>
        GBRAP14LE = 226,

        /// <summary>Direct3D12 硬件表面；Hardware surfaces for Direct3D 12</summary>
        D3D12 = 227,

        /// <summary>像素格式数量边界（FFmpeg 专用，跨版本链接时不可依赖）；number of pixel formats</summary>
        NB = 228,
    }

}
