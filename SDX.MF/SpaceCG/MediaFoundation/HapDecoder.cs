using System;
using System.Diagnostics;

namespace SDX.MF
{
    /// <summary>
    /// Hap 帧解码器（依据 Vidvox Hap 规范 HapVideoDRAFT.md 实现）。
    /// 支持：Hap1（Hap5 同布局的 DXT1 变体）与 Hap5（RGBA DXT5/BC3，直通 alpha）。
    /// 帧结构：顶层节（0xAB/0xAE 原始，0xBB/0xBE 整帧 Snappy，0xCB/0xCE chunk 分片 + 解码指令）。
    /// 节头 4 字节（首三字节非零）或 8 字节（首三字节全零，64 位长度）。
    /// 解码产物：Bgra32 直通 alpha（DXT5 的 alpha 是 non-premultiplied）。
    /// </summary>
    public static class HapDecoder
    {
        // ---- 顶层节类型 ----
        private const byte TopRGB_DXT1_Raw = 0xAB;
        private const byte TopRGB_DXT1_Snappy = 0xBB;
        private const byte TopRGB_DXT1_Chunks = 0xCB;
        private const byte TopRGBA_DXT5_Raw = 0xAE;
        private const byte TopRGBA_DXT5_Snappy = 0xBE;
        private const byte TopRGBA_DXT5_Chunks = 0xCE;

        // ---- 解码指令子节类型 ----
        private const byte SecDecodeInstructions = 0x01;
        private const byte SecChunkCompressorTable = 0x02;
        private const byte SecChunkSizeTable = 0x03;
        private const byte SecChunkOffsetTable = 0x04;

        private const byte ChunkUncompressed = 0x0A;
        private const byte ChunkSnappy = 0x0B;

        /// <summary>
        /// 解码一帧 Hap 数据为 Bgra32。
        /// width/height 来自容器媒体类型（Hap 纹理尺寸需为 4 的倍数）。
        /// </summary>
        public static bool TryDecodeFrame(byte[] frame, int width, int height, out byte[] bgra, out string error)
        {
            bgra = null;
            error = null;

            try
            {
                if (width <= 0 || height <= 0 || (width & 3) != 0 || (height & 3) != 0)
                {
                    error = $"尺寸不是 4 的倍数: {width}x{height}";
                    return false;
                }

                int pos = 0;
                if (!TryReadSectionHeader(frame, ref pos, out int sectionSize, out byte sectionType))
                {
                    error = "帧头部非法";
                    return false;
                }

                bool isDxt1 = sectionType == TopRGB_DXT1_Raw || sectionType == TopRGB_DXT1_Snappy || sectionType == TopRGB_DXT1_Chunks;
                bool isDxt5 = sectionType == TopRGBA_DXT5_Raw || sectionType == TopRGBA_DXT5_Snappy || sectionType == TopRGBA_DXT5_Chunks;
                if (!isDxt1 && !isDxt5)
                {
                    error = $"不支持的顶层节类型: 0x{sectionType:X2}";
                    return false;
                }

                int bytesPerBlock = isDxt1 ? 8 : 16;
                int expectedSize = (width >> 2) * (height >> 2) * bytesPerBlock;

                byte[] dxt;
                switch (sectionType)
                {
                    case TopRGB_DXT1_Raw:
                    case TopRGBA_DXT5_Raw:
                        dxt = new byte[sectionSize];
                        Buffer.BlockCopy(frame, pos, dxt, 0, sectionSize);
                        break;

                    case TopRGB_DXT1_Snappy:
                    case TopRGBA_DXT5_Snappy:
                        dxt = SnappyDecompressor.Decompress(frame, pos, sectionSize);
                        break;

                    case TopRGB_DXT1_Chunks:
                    case TopRGBA_DXT5_Chunks:
                        dxt = DecodeChunked(frame, ref pos, sectionSize, out error);
                        if (dxt == null) return false;
                        break;

                    default:
                        error = $"不支持的顶层节类型: 0x{sectionType:X2}";
                        return false;
                }

                if (dxt.Length != expectedSize)
                {
                    error = $"DXT 数据大小不符: 实际 {dxt.Length}，期望 {expectedSize}（{width}x{height}）";
                    return false;
                }

                bgra = new byte[width * height * 4];
                DecodeDxtToBgra(dxt, width, height, isDxt1, bgra);
                return true;
            }
            catch (Exception ex)
            {
                error = $"{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }

        // ===================== Tier 2 GPU 路径：只解容器，不解像素 =====================

#if HAP_GPU_RENDER
        /// <summary>
        /// GPU 路径专用：只做节/chunk 解析 + Snappy 解压，返回原始 DXT 块数据（不解像素）。
        /// DXT 块直传 D3D9 压缩纹理（HapDxt9Renderer），BC 解压由 GPU 采样时完成。
        /// </summary>
        /// <param name="frame">SourceReader 吐出的整帧 Hap 数据</param>
        /// <param name="width">视频宽（媒体类型，需为 4 的倍数）</param>
        /// <param name="height">视频高</param>
        /// <param name="dxt">输出的 DXT 块数据（行步幅 = (width/4) × bytesPerBlock）</param>
        /// <param name="isDxt1">true = DXT1（Hap1），false = DXT5（Hap5）</param>
        /// <param name="error">失败原因</param>
        public static bool TryExtractDxt(byte[] frame, int width, int height, out byte[] dxt, out bool isDxt1, out string error)
        {
            dxt = null;
            isDxt1 = false;
            error = null;

            try
            {
                if (width <= 0 || height <= 0 || (width & 3) != 0 || (height & 3) != 0)
                {
                    error = $"尺寸不是 4 的倍数: {width}x{height}";
                    return false;
                }

                int pos = 0;
                if (!TryReadSectionHeader(frame, ref pos, out int sectionSize, out byte sectionType))
                {
                    error = "帧头部非法";
                    return false;
                }

                bool dxt1 = sectionType == TopRGB_DXT1_Raw || sectionType == TopRGB_DXT1_Snappy || sectionType == TopRGB_DXT1_Chunks;
                bool dxt5 = sectionType == TopRGBA_DXT5_Raw || sectionType == TopRGBA_DXT5_Snappy || sectionType == TopRGBA_DXT5_Chunks;
                if (!dxt1 && !dxt5)
                {
                    error = $"不支持的顶层节类型: 0x{sectionType:X2}";
                    return false;
                }

                int bytesPerBlock = dxt1 ? 8 : 16;
                int expectedSize = (width >> 2) * (height >> 2) * bytesPerBlock;

                switch (sectionType)
                {
                    case TopRGB_DXT1_Raw:
                    case TopRGBA_DXT5_Raw:
                        dxt = new byte[sectionSize];
                        Buffer.BlockCopy(frame, pos, dxt, 0, sectionSize);
                        break;

                    case TopRGB_DXT1_Snappy:
                    case TopRGBA_DXT5_Snappy:
                        dxt = SnappyDecompressor.Decompress(frame, pos, sectionSize);
                        break;

                    case TopRGB_DXT1_Chunks:
                    case TopRGBA_DXT5_Chunks:
                        dxt = DecodeChunked(frame, ref pos, sectionSize, out error);
                        if (dxt == null) return false;
                        break;

                    default:
                        error = $"不支持的顶层节类型: 0x{sectionType:X2}";
                        return false;
                }

                if (dxt.Length != expectedSize)
                {
                    error = $"DXT 数据大小不符: 实际 {dxt.Length}，期望 {expectedSize}（{width}x{height}）";
                    return false;
                }

                isDxt1 = dxt1;
                return true;
            }
            catch (Exception ex)
            {
                error = $"{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }
#endif

        /// <summary>解析 chunk 分片变体（0xCB/0xCE）：解码指令容器 + 逐 chunk 解压拼接</summary>
        private static byte[] DecodeChunked(byte[] frame, ref int pos, int sectionSize, out string error)
        {
            error = null;

            int sectionEnd = pos + sectionSize;

            // 解码指令容器（节类型 0x01）
            if (!TryReadSectionHeader(frame, ref pos, out int containerSize, out byte containerType) || containerType != SecDecodeInstructions)
            {
                error = $"chunk 帧缺少解码指令容器（实际类型 0x{containerType:X2}）";
                return null;
            }

            int containerEnd = pos + containerSize;
            byte[] compressors = null;
            uint[] chunkSizes = null;
            uint[] chunkOffsets = null;

            while (pos < containerEnd)
            {
                if (!TryReadSectionHeader(frame, ref pos, out int size, out byte type))
                {
                    error = "指令容器子节头非法";
                    return null;
                }

                switch (type)
                {
                    case SecChunkCompressorTable:
                        compressors = new byte[size];
                        Buffer.BlockCopy(frame, pos, compressors, 0, size);
                        break;

                    case SecChunkSizeTable:
                        chunkSizes = new uint[size / 4];
                        for (int i = 0; i < chunkSizes.Length; i++)
                            chunkSizes[i] = (uint)(frame[pos + i * 4] | (frame[pos + i * 4 + 1] << 8) | (frame[pos + i * 4 + 2] << 16) | (frame[pos + i * 4 + 3] << 24));
                        break;

                    case SecChunkOffsetTable:
                        chunkOffsets = new uint[size / 4];
                        for (int i = 0; i < chunkOffsets.Length; i++)
                            chunkOffsets[i] = (uint)(frame[pos + i * 4] | (frame[pos + i * 4 + 1] << 8) | (frame[pos + i * 4 + 2] << 16) | (frame[pos + i * 4 + 3] << 24));
                        break;
                }

                pos += size;
            }

            if (compressors == null || chunkSizes == null || compressors.Length != chunkSizes.Length)
            {
                error = "chunk 表不完整或不一致";
                return null;
            }

            int frameDataStart = containerEnd;
            int decompressedTotal = 0;
            int[][] chunkBounds = new int[chunkSizes.Length][];
            int cursor = frameDataStart;
            for (int i = 0; i < chunkSizes.Length; i++)
            {
                int start = chunkOffsets != null ? frameDataStart + (int)chunkOffsets[i] : cursor;
                int length = (int)chunkSizes[i];
                chunkBounds[i] = new[] { start, length };
                cursor = start + length;
                decompressedTotal = Math.Max(decompressedTotal, start + length - frameDataStart);
            }

            // 逐 chunk 解压并拼接
            var chunks = new byte[chunkSizes.Length][];
            int total = 0;
            for (int i = 0; i < chunkSizes.Length; i++)
            {
                int start = chunkBounds[i][0];
                int length = chunkBounds[i][1];
                if (compressors[i] == ChunkSnappy)
                {
                    chunks[i] = SnappyDecompressor.Decompress(frame, start, length);
                }
                else if (compressors[i] == ChunkUncompressed)
                {
                    chunks[i] = new byte[length];
                    Buffer.BlockCopy(frame, start, chunks[i], 0, length);
                }
                else
                {
                    error = $"未知的 chunk 压缩器: 0x{compressors[i]:X2}";
                    return null;
                }
                total += chunks[i].Length;
            }

            var result = new byte[total];
            int dst = 0;
            foreach (var chunk in chunks)
            {
                Buffer.BlockCopy(chunk, 0, result, dst, chunk.Length);
                dst += chunk.Length;
            }
            return result;
        }

        /// <summary>节头：首三字节全零 → 8 字节头（64 位长度）；否则 4 字节头</summary>
        private static bool TryReadSectionHeader(byte[] data, ref int pos, out int size, out byte type)
        {
            size = 0;
            type = 0;
            if (pos + 4 > data.Length) return false;

            if (data[pos] == 0 && data[pos + 1] == 0 && data[pos + 2] == 0)
            {
                if (pos + 8 > data.Length) return false;
                // 第五至八字节为小端长度
                size = (int)((uint)data[pos + 4] | (uint)(data[pos + 5] << 8) | (uint)(data[pos + 6] << 16) | (uint)(data[pos + 7] << 24));
                type = data[pos + 3];
                pos += 8;
            }
            else
            {
                size = data[pos] | (data[pos + 1] << 8) | (data[pos + 2] << 16);
                type = data[pos + 3];
                pos += 4;
            }
            return true;
        }

        // ===================== DXT → Bgra32 =====================

        /// <summary>
        /// DXT1（8 字节/块）或 DXT5（16 字节/块）解码为 Bgra32（直通 alpha）。
        /// 调色板按块预计算，逐像素展开。
        /// </summary>
        private static void DecodeDxtToBgra(byte[] dxt, int width, int height, bool isDxt1, byte[] bgra)
        {
            int blocksX = width >> 2;
            int blocksY = height >> 2;
            int stride = width * 4;
            int bytesPerBlock = isDxt1 ? 8 : 16;

            var colorPalette = new int[4]; // 0xRRGGBB
            var alphaPalette = new int[16]; // 0..255

            for (int by = 0; by < blocksY; by++)
            {
                for (int bx = 0; bx < blocksX; bx++)
                {
                    int blockIndex = by * blocksX + bx;
                    int p = blockIndex * bytesPerBlock;

                    // ---- 颜色调色板（DXT1/DXT5 通用，块内偏移 0 或 8）----
                    int colorOffset = isDxt1 ? 0 : 8;
                    int c0 = dxt[p + colorOffset] | (dxt[p + colorOffset + 1] << 8);
                    int c1 = dxt[p + colorOffset + 2] | (dxt[p + colorOffset + 3] << 8);

                    int r0 = ((c0 >> 11) & 0x1F), g0 = ((c0 >> 5) & 0x3F), b0 = (c0 & 0x1F);
                    int r1 = ((c1 >> 11) & 0x1F), g1 = ((c1 >> 5) & 0x3F), b1 = (c1 & 0x1F);

                    // 5/6/5 → 8 位（高位复制低位）
                    int R0 = (r0 << 3) | (r0 >> 2), G0 = (g0 << 2) | (g0 >> 4), B0 = (b0 << 3) | (b0 >> 2);
                    int R1 = (r1 << 3) | (r1 >> 2), G1 = (g1 << 2) | (g1 >> 4), B1 = (b1 << 3) | (b1 >> 2);

                    bool fourColor = c0 > c1;
                    colorPalette[0] = (R0 << 16) | (G0 << 8) | B0;
                    colorPalette[1] = (R1 << 16) | (G1 << 8) | B1;
                    if (fourColor)
                    {
                        colorPalette[2] = ((((2 * R0 + R1) / 3)) << 16) | ((((2 * G0 + G1) / 3)) << 8) | ((2 * B0 + B1) / 3);
                        colorPalette[3] = ((((R0 + 2 * R1) / 3)) << 16) | ((((G0 + 2 * G1) / 3)) << 8) | ((B0 + 2 * B1) / 3);
                    }
                    else
                    {
                        colorPalette[2] = ((((R0 + R1) >> 1)) << 16) | ((((G0 + G1) >> 1)) << 8) | ((B0 + B1) >> 1);
                        colorPalette[3] = 0; // DXT1 透明黑（DXT5 中颜色码 3 亦为透明黑）
                    }

                    // ---- Alpha 调色板（仅 DXT5）----
                    if (!isDxt1)
                    {
                        int a0 = dxt[p], a1 = dxt[p + 1];
                        alphaPalette[0] = a0;
                        alphaPalette[1] = a1;
                        if (a0 > a1)
                        {
                            alphaPalette[2] = (6 * a0 + a1) / 7;
                            alphaPalette[3] = (5 * a0 + 2 * a1) / 7;
                            alphaPalette[4] = (4 * a0 + 3 * a1) / 7;
                            alphaPalette[5] = (3 * a0 + 4 * a1) / 7;
                            alphaPalette[6] = (2 * a0 + 5 * a1) / 7;
                            alphaPalette[7] = (a0 + 6 * a1) / 7;
                        }
                        else
                        {
                            alphaPalette[2] = (4 * a0 + a1) / 5;
                            alphaPalette[3] = (3 * a0 + 2 * a1) / 5;
                            alphaPalette[4] = (2 * a0 + 3 * a1) / 5;
                            alphaPalette[5] = (a0 + 4 * a1) / 5;
                            alphaPalette[6] = 0;
                            alphaPalette[7] = 255;
                        }
                    }
                    else
                    {
                        alphaPalette[0] = 255; alphaPalette[1] = 255; alphaPalette[2] = 255; alphaPalette[3] = 255;
                    }

                    // ---- 展开像素 ----
                    int baseX = bx << 2;
                    int baseY = by << 2;
                    int alphaBitsOffset = isDxt1 ? 0 : 2; // alpha 索引从 p+2 起的 48 位
                    int colorBitsOffset = colorOffset + 4;  // 颜色索引 4 字节

                    for (int py = 0; py < 4; py++)
                    {
                        int dstY = baseY + py;
                        if (dstY >= height) break;
                        int rowStart = dstY * stride + baseX * 4;

                        for (int px = 0; px < 4; px++)
                        {
                            int dstX = baseX + px;
                            if (dstX >= width) break;

                            int pixelIndex = (py << 2) | px;
                            int rgb = colorPalette[(dxt[p + colorBitsOffset + (pixelIndex >> 2)] >> ((pixelIndex & 3) << 1)) & 3];

                            int a;
                            if (isDxt1)
                            {
                                a = rgb == 0 ? 0 : 255; // DXT1 code3 透明
                            }
                            else
                            {
                                int bitPos = pixelIndex * 3;
                                int bytePos = alphaBitsOffset + (bitPos >> 3);
                                int bitShift = bitPos & 7;
                                int code = (dxt[p + bytePos] | (dxt[p + bytePos + 1] << 8)) >> bitShift & 7;
                                a = alphaPalette[code];
                            }

                            int dst = rowStart + px * 4;
                            bgra[dst] = (byte)rgb;          // B
                            bgra[dst + 1] = (byte)(rgb >> 8);  // G
                            bgra[dst + 2] = (byte)(rgb >> 16); // R
                            bgra[dst + 3] = (byte)a;           // A
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Snappy 原始块格式解压器（纯 C#，仅解压，参考 Google Snappy format_description.txt）。
    /// Hap 使用的是原始块格式（非 framing format）。
    /// </summary>
    internal static class SnappyDecompressor
    {
        public static byte[] Decompress(byte[] input, int offset, int length)
        {
            int pos = offset;
            int end = offset + length;

            // varint 未压缩长度
            int uncompressedLength = 0;
            int shift = 0;
            while (true)
            {
                if (pos >= end) throw new InvalidOperationException("Snappy 数据不完整（长度头）");
                int b = input[pos++];
                uncompressedLength |= (b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }

            var output = new byte[uncompressedLength];
            int dst = 0;

            while (pos < end)
            {
                int tag = input[pos++];
                switch (tag & 0x03)
                {
                    case 0: // 字面量
                    {
                        int len = (tag >> 2) + 1;
                        if (len > 60)
                        {
                            int extra = len - 60;
                            len = 0;
                            for (int i = 0; i < extra; i++)
                                len |= input[pos++] << (8 * i);
                            len += 1;
                        }
                        if (pos + len > end || dst + len > uncompressedLength)
                            throw new InvalidOperationException("Snappy 字面量越界");
                        Buffer.BlockCopy(input, pos, output, dst, len);
                        pos += len;
                        dst += len;
                        break;
                    }
                    case 1: // 1 字节偏移拷贝
                    {
                        int len = 4 + ((tag >> 2) & 0x07);
                        int back = ((tag >> 5) << 8) | input[pos++];
                        CopyMatch(output, dst, back, len);
                        dst += len;
                        break;
                    }
                    case 2: // 2 字节偏移拷贝
                    {
                        int len = (tag >> 2) + 1;
                        int back = input[pos] | (input[pos + 1] << 8);
                        pos += 2;
                        CopyMatch(output, dst, back, len);
                        dst += len;
                        break;
                    }
                    default: // 3：4 字节偏移拷贝
                    {
                        int len = (tag >> 2) + 1;
                        int back = input[pos] | (input[pos + 1] << 8) | (input[pos + 2] << 16) | (input[pos + 3] << 24);
                        pos += 4;
                        CopyMatch(output, dst, back, len);
                        dst += len;
                        break;
                    }
                }
            }

            if (dst != uncompressedLength)
                throw new InvalidOperationException($"Snappy 解压长度不符: {dst}/{uncompressedLength}");

            return output;
        }

        private static void CopyMatch(byte[] output, int dst, int back, int len)
        {
            int src = dst - back;
            if (src < 0 || dst + len > output.Length)
                throw new InvalidOperationException("Snappy 拷贝引用越界");

            if (back >= len)
            {
                Buffer.BlockCopy(output, src, output, dst, len);
            }
            else
            {
                // 重叠拷贝（如 RLE 模式），逐字节
                for (int i = 0; i < len; i++)
                    output[dst + i] = output[src + i];
            }
        }
    }
}
