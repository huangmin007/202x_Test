// =====================================================================================
//  HapVideoRenderer.cs  ——  HAP 系列视频的「解码 + 上传 + 渲染」独立模块
// =====================================================================================
//
// 【这个文件解决什么问题】
//   MediaFoundation 的 SourceReader 对 HAP 编码是「native passthrough（原样透传）」：
//   它不会帮你解码，ReadSample 交出来的 Sample 里装的是一整帧 HAP 压缩数据
//   （HAP 帧头 + Snappy 压缩的 DXT/BC 块），不是 RGB/BGRA 像素，也不是 DXVA2 surface。
//   所以必须自己完成三步：
//       ① 按 HAP 规范解析帧头、把 Snappy 解压成 DXT/BC 块数据（纯 CPU，本文件 HapFrame）
//       ② 把块数据上传到 D3D9 的压缩纹理（DXT1 / DXT5 / ATI1），GPU 采样时自动解压块
//       ③ 用一个全屏 Quad + 像素着色器把纹理画到 RenderTarget，并处理 alpha / 预乘
//   PNG 帧走 SRMediaElement 里已有的 Texture.FromStream 分支，与这里无关。
//
// 【每帧数据流（一次 Render 调用）】
//
//   Sample (MF 内存)
//     │ GetBufferByIndex(0) + Lock  → 拿到帧内存指针，0 拷贝
//     ▼
//   HapFrame.Read       解析帧头/section header，找到 1~2 个 texture section，0 拷贝
//     ▼
//   HapFrame.Unpack     Snappy 解压 → 写入复用的一块普通系统内存 _cpuBuffer（唯一一次解压）
//     ▼
//   LockRectangle(Discard) → 顺序 memcpy 到纹理锁定内存（唯一一次写显存）
//     ▼
//   UnlockRectangle → D3D9Quad.Draw（GPU 采样 + shader）→ RenderTarget
//
// 【为什么不是「Snappy 直接解压进纹理锁定内存」】（重要，性能关键）
//   Usage.Dynamic + Pool.Default 的锁定内存是 write-combined / 显存映射的非缓存内存。
//   Snappy 的 backref 需要 d[q] = d[q-dist] 不断「读回」刚写过的输出缓冲，
//   逐字节读 uncached 内存会被放大 50 倍以上。
//   真机实测（1920x1080 Hap5 / Brain.mov，30 帧平均）：
//       直写纹理锁定内存  218~225 ms/帧   ← 就是你遇到的 200 多 ms
//       解压到普通内存      3.0~3.9 ms/帧
//       再 memcpy 2MB        0.13 ms
//       门面整体             4.5 ms/帧（30fps 预算 33.3ms，富余约 7 倍）
//   结论：多一次大块顺序拷贝，换 50 倍提速。「拷贝次数」不是指标，「内存类型」才是。
//
// 【怎么用（挂到 SRMediaElement.cs，共 3 处）】
//   1) 加字段：  private readonly HapVideoRenderer _hapRenderer = new HapVideoRenderer();
//   2) 渲染循环里，在 PNG 分支之后、DXVA2 分支之前加一行：
//        if (_hapRenderer.Render(sample, subType, width, height, _d3d9Device, _d3d9RTSurface)) continue;
//   3) DisposeD3DDevices() 里加： _hapRenderer.Dispose();
//   另外协商 switch 的 default 分支里，用 HapVideoRenderer.IsHap(sub) 判断，
//   HAP 要把 outputMediaType 置 null（native 直通）并 Set(DisableDxva, 1)，
//   绝对不要挂 D3DManager —— 实测挂了之后 SetCurrentMediaType 全失败、0 帧。
//
// 【编译要求】
//   C# 7.3；项目文件需要 <AllowUnsafeBlocks>true</AllowUnsafeBlocks>（用了指针）。
//   引用：SharpDX / SharpDX.Direct3D9 / SharpDX.MediaFoundation。
//   命名空间 SpaceCG.Controls，与 SRMediaElement.cs 同层，可直接放入 SpaceCG/Controls/。
//
// 【已知限制 / 待办】
//   - HapY(HAP Q) / HapM(HAP Q Alpha) 的 YCoCg→RGB 转换尚未实现（shader 里是空分支），
//     帧能画出来但颜色不对；系数需按 HAP Q 规范 / texturedsp.c 校准。
//   - ATI1(BC4_UNORM/RGTC1) 是 fourcc 格式，需要显卡驱动支持；不支持时 CreateTexture 抛
//     SharpDXException，由 SRMediaElement 现有 catch 跳过即可。
//   - 多实例/4 路同播：本类内部纹理按 (设备, 格式, 尺寸) 复用，一个实例只服务一路，
//     多路请一路一个 HapVideoRenderer 实例（D3D9Quad 倒是天然可跨实例复用）。
//
// 【HAP 规范常量速查】（依据 HAP 规范 + FFmpeg libavcodec/hap.h、hapdec.c、hap.c、texturedsp.c）
//   帧头 section_type 的低 4 位 = 纹理格式 tag：
//       0x0B RGBDXT1(Hap1) / 0x0E RGBADXT5(Hap5) / 0x0F YCOCGDXT5(HapY/HapM)
//       0x01 RGTC1/ATI1(HapA/HapM 的 alpha) / 0x0D 多纹理容器(HapM 外层)
//   帧头 section_type 的高 4 位 = 压缩方式：
//       0xA0 COMP_NONE(不压缩) / 0xB0 COMP_SNAPPY / 0xC0 COMP_COMPLEX(带 decode instructions)
//   COMPLEX 里的 section 类型：
//       0x01 DECODE_INSTRUCTIONS / 0x02 COMPRESSOR_TABLE / 0x03 SIZE_TABLE / 0x04 OFFSET_TABLE
//   DXT/BC 块统一 4x4 像素：DXT1、ATI1 = 8 字节/块；DXT5 = 16 字节/块。
// =====================================================================================

using System;                       // Guid, IntPtr, IDisposable
using System.IO;                    // InvalidDataException
using System.Runtime.InteropServices;  // DllImport, Marshal, StructLayout
using System.Text;                 // Encoding.ASCII（解析 subtype GUID 前 4 字节）
using SharpDX;                     // DataRectangle
using SharpDX.MediaFoundation;     // Sample, MediaBuffer
using D3D9 = SharpDX.Direct3D9;    // 缩写，避免与 SharpDX.Direct3D11 等混淆

namespace SpaceCG.ControlsA
{
    /// <summary>
    /// HAP 系列视频编码格式。这个值只用来「查表」，真正决定怎么解码的是 HapFormatTable.GetDescriptions。
    /// 对应关系：格式名 / 底层纹理格式 / alpha 从哪来 / shader 用哪个 mode。
    /// </summary>
    public enum HapVideoFormat
    {
        /// <summary>Unknown</summary>
        Unknown = 0,
        /// <summary>RGB DXT1，无 alpha（DXT1 采样出的 a 恒为 1），Mode=0</summary>
        Hap1 = 1,
        /// <summary>RGBA DXT5，alpha 就在 DXT5 的 alpha 块里，Mode=0（实测通过的分支）</summary>
        Hap5 = 2,
        /// <summary>HAP Q：YCoCg 缩放 DXT5，无独立 alpha，需 shader 转 RGB，Mode=1（TODO）</summary>
        HapY = 3,
        /// <summary>仅 alpha：ATI1/RGTC1 单通道纹理，颜色按白色处理，Mode=2</summary>
        HapA = 4,
        /// <summary>HAP Q Alpha：YCoCg DXT5 + ATI1，双纹理双 section，Mode=3（YCoCg TODO）</summary>
        HapM = 5,
    }

    #region 格式表 —— 「格式名」到「纹理参数」的映射
    /// <summary>一张纹理需要哪些参数。由 HapFormatTable.GetDescriptions 填好，渲染时只读。</summary>
    internal struct HapTextureDesc
    {
        /// <summary>D3D9 纹理格式：Dxt1 / Dxt5 / ATI1(fourcc)。GPU 采样时才做块解压。</summary>
        public D3D9.Format Format;
        /// <summary>每个 4x4 块的字节数：DXT1/ATI1=8，DXT5=16。用来算一行/一帧的数据量。</summary>
        public int BytesPerBlock;
        /// <summary>帧头 section_type 的低 4 位，标识这段数据是什么纹理格式（0x0B/0x0E/0x0F/0x01）。</summary>
        public int FmtTag;
        /// <summary>传给像素着色器 g_Mode 的整数，决定 alpha 取哪里、是否要做 YCoCg 转换。</summary>
        public int Mode;
    }

    /// <summary>
    /// 静态格式表：subtype GUID → HapVideoFormat → 纹理描述数组。
    /// 纯查表、无状态，所以做成 internal static class。
    /// </summary>
    internal static class HapFormatTable
    {
        // D3D9 没有 DXGI 里的 BC4/BC5 枚举项，ATI1(=BC4_UNORM/RGTC1) / ATI2(=BC5) 只能以
        // FOURCC 数值形式塞进 D3D9.Format。D3DX.MakeFourCC 的返回值本身就是 Format 枚举，不需要强转；实测值 = 0x31495441
        private static readonly D3D9.Format Ati1 = D3D9.D3DX.MakeFourCC((byte)'A', (byte)'T', (byte)'I', (byte)'1');

        /// <summary>
        /// 从 MediaFoundation 的 subtype GUID 判断是哪一种 HAP。
        /// MF 的 fourcc subtype GUID 形如 {XXXXXXXX-0000-0010-8000-00AA00389B71}， 前 4 字节就是 fourcc 字符；
        /// 不同封装/工具写出来的字节序可能是正序或反序，所以下面同时匹配 "HAP5" 和 "5PAH" 这类镜像写法。
        /// </summary>
        /// <param name="subtype">SourceReader.GetCurrentMediaType 读出的 Subtype GUID。</param>
        /// <param name="format">命中时返回对应格式，未命中返回 Unknown。</param>
        /// <returns>true 表示这是 HAP，调用方应走本渲染器而不是 DXVA2/PNG 分支。</returns>
        internal static bool TryGet(Guid subtype, out HapVideoFormat format)
        {
            format = HapVideoFormat.Unknown;
            string cc = Encoding.ASCII.GetString(subtype.ToByteArray(), 0, 4).ToUpperInvariant();
            switch (cc)
            {
                case "HAP1": case "1PAH": format = HapVideoFormat.Hap1; break;
                case "HAP5": case "5PAH": format = HapVideoFormat.Hap5; break;
                case "HAPY": case "YPAH": format = HapVideoFormat.HapY; break;
                case "HAPA": case "APAH": format = HapVideoFormat.HapA; break;
                case "HAPM": case "MPAH": format = HapVideoFormat.HapM; break;
                default: return false;
            }
            return true;
        }

        /// <summary>
        /// 查表得到该格式需要几张纹理、每张用什么格式/块大小/mode。
        /// descs 由调用方传入长度 ≥2 的数组（避免每帧分配）；返回值写到 descs[0..n-1]。
        /// HapM 固定顺序：descs[0]=YCoCg DXT5(颜色)，descs[1]=ATI1(alpha)，与规范里 section 顺序一致。
        /// </summary>
        /// <returns>纹理/section 数量：单纹理格式 1，HapM 2，未知格式 0。</returns>
        internal static int GetDescriptions(HapVideoFormat format, HapTextureDesc[] descs)
        {
            switch (format)
            {
                case HapVideoFormat.Hap1:
                    descs[0] = new HapTextureDesc { Format = D3D9.Format.Dxt1, BytesPerBlock = 8, FmtTag = 0x0B, Mode = 0 };
                    return 1;
                case HapVideoFormat.Hap5:
                    descs[0] = new HapTextureDesc { Format = D3D9.Format.Dxt5, BytesPerBlock = 16, FmtTag = 0x0E, Mode = 0 };
                    return 1;
                case HapVideoFormat.HapY:
                    descs[0] = new HapTextureDesc { Format = D3D9.Format.Dxt5, BytesPerBlock = 16, FmtTag = 0x0F, Mode = 1 };
                    return 1;
                case HapVideoFormat.HapA:
                    descs[0] = new HapTextureDesc { Format = Ati1, BytesPerBlock = 8, FmtTag = 0x01, Mode = 2 };
                    return 1;
                case HapVideoFormat.HapM:
                    descs[0] = new HapTextureDesc { Format = D3D9.Format.Dxt5, BytesPerBlock = 16, FmtTag = 0x0F, Mode = 3 };
                    descs[1] = new HapTextureDesc { Format = Ati1, BytesPerBlock = 8, FmtTag = 0x01, Mode = 3 };
                    return 2;
                default:
                    return 0;
            }
        }
    }
    #endregion

    #region HAP 帧解析 + Snappy 解压（无 D3D 依赖，纯指针，零中间大数组）
    /// <summary>
    /// 帧内一个 texture section 的定位信息（全部是「相对 Sample 帧内存基址」的偏移，不复制数据）。
    /// </summary>
    internal struct HapTextureSection
    {
        /// <summary>section 体（即压缩数据）的起始偏移。</summary>
        public int DataOffset;
        /// <summary>section 体的字节长度。</summary>
        public int DataLength;
        /// <summary>帧头 section_type 的高 4 位：0xA0 NONE / 0xB0 SNAPPY / 0xC0 COMPLEX。</summary>
        public int Compressor;
        /// <summary>帧头 section_type 的低 4 位：纹理格式 tag。</summary>
        public int FmtTag;
    }

    /// <summary>
    /// 纯 CPU 的 HAP 帧解析器 + Snappy raw block 解压器。
    /// 全部用 byte* 指针就地读取，不产生中间大数组；只做「解压到调用方给的目标内存」这一件事。
    ///
    /// 【HAP 帧结构】
    ///   普通帧（1 张纹理）：
    ///     [section header: 3B size(小端) + 1B type][texture data ...]
    ///     type 高 4 位=压缩方式，低 4 位=纹理格式
    ///     size == 0 时，header 后面紧跟 4 字节的 32 位扩展 size（共 8 字节头）
    ///   HapM / COMPLEX 帧（多纹理）：
    ///     [外层容器头 type 低 4 位=0x0D][texture section 1][texture section 2]...
    ///   COMPLEX(0xC0) section 体开头是 decode instructions：
    ///     [DECODE_INSTRUCTIONS 头][若干子 section：0x02 compressor 表 / 0x03 size 表 / 0x04 offset 表]
    ///     [按 size 表切分的 chunk0][chunk1]...
    ///     每个 chunk 按 compressor 表对应项决定是否 Snappy 解压，解压后顺序拼成完整纹理数据
    ///
    /// 【Snappy raw block 格式】（HAP 用的是 raw 格式，没有 stream identifier）
    ///   [varint: 解压后总长度][tag 序列：literal / copy1 / copy2 / copy4 ...]
    ///   tag 低 2 位 = 类型；literal 长度在 tag>>2（≥60 时后跟长度字节）；copy 带 offset(dist)
    ///   实测 Brain.mov 的 Hap5 帧：varint 2073600 = 1920/4 * 1080/4 * 16，正好一整张 DXT5。
    /// </summary>
    internal static unsafe class HapFrame
    {
        // 用 msvcrt 的 memcpy/memmove 做顺序大块拷贝，比 C# 循环快且对 write-combined 内存友好。
        [DllImport("msvcrt.dll", EntryPoint = "memcpy", CallingConvention = CallingConvention.Cdecl)]
        private static extern void* memcpy(void* dst, void* src, UIntPtr count);

        // memmove 用于「目标与源可能重叠」的原地重排（Repack）。
        [DllImport("msvcrt.dll", EntryPoint = "memmove", CallingConvention = CallingConvention.Cdecl)]
        private static extern void* memmove(void* dst, void* src, UIntPtr count);

        /// <summary>从 p+i 处读小端 32 位整数（HAP 的 size 表 / offset 表都是 4 字节小端）。</summary>
        private static int ReadI32(byte* p, int i)
        {
            return p[i] | p[i + 1] << 8 | p[i + 2] << 16 | p[i + 3] << 24;
        }

        /// <summary>
        /// 读一个 HAP section header，并把 pos 推进到 section 体起点。
        /// header 固定 4 字节：3 字节 size(小端) + 1 字节 type；
        /// size==0 表示后面还有 4 字节 32 位扩展 size，此时 header 共 8 字节。
        /// </summary>
        /// <param name="p">缓冲区基址（可以是整帧，也可以是某个 section 体）。</param>
        /// <param name="limit">本次可读的最大长度，防止越界。</param>
        /// <param name="pos">进/出参：当前位置 → 跳过 header 后的位置。</param>
        /// <param name="size">出参：section 体长度。</param>
        /// <param name="type">出参：section_type（高 4 位压缩方式、低 4 位格式）。</param>
        private static void ReadHeader(byte* p, int limit, ref int pos, out int size, out int type)
        {
            if (pos + 4 > limit) throw new InvalidDataException("HAP section 头越界");
            size = p[pos] | p[pos + 1] << 8 | p[pos + 2] << 16;
            type = p[pos + 3];
            pos += 4;
            if (size == 0)
            {
                if (pos + 4 > limit) throw new InvalidDataException("HAP 扩展长度越界");
                size = ReadI32(p, pos);
                pos += 4;
            }
        }

        /// <summary>
        /// 解析整帧，输出各 texture section 的位置信息。返回 section 数量（1 或 2，受 sections 长度限制）。
        /// 判断依据：第一个 header 的 type 低 4 位 == 0x0D 时是 HapM 多纹理容器，
        /// 否则整帧就只有一个 texture section（Hap1/Hap5/HapY/HapA 都走这里）。
        /// </summary>
        internal static int Read(byte* frame, int length, HapTextureSection[] sections)
        {
            int p = 0, size, type;
            ReadHeader(frame, length, ref p, out size, out type);

            if ((type & 0x0F) != 0x0D)
            {
                // 单纹理：header 之后到 size 结束就是压缩数据；end 截到 length 防止坏帧越界
                int end = p + size; if (end > length) end = length;
                sections[0] = new HapTextureSection
                {
                    DataOffset = p,
                    DataLength = end - p,
                    Compressor = type & 0xF0,
                    FmtTag = type & 0x0F
                };
                return 1;
            }

            // 多纹理模式（HapM）：外层容器头已跳过，从头 4 字节之后逐个读完整的 texture section
            // 注意：这里假设外层头是标准 4 字节头；若外层用 8 字节扩展头需改成 p = 8。
            p = 4;
            int count = 0;
            while (p + 4 <= length && count < sections.Length)
            {
                ReadHeader(frame, length, ref p, out size, out type);
                int body = p;
                int end = body + size;
                if (end > length) end = length;
                sections[count] = new HapTextureSection
                {
                    DataOffset = body,
                    DataLength = end - body,
                    Compressor = type & 0xF0,
                    FmtTag = type & 0x0F
                };
                count++;
                p = end;   // 跳到下一个 section 头
            }
            if (count == 0) throw new InvalidDataException("HAP 多纹理帧没有 texture section");
            return count;
        }

        /// <summary>
        /// 把一个 texture section 解压，输出到 dst（通常是复用的普通系统内存，绝不是纹理锁定内存）。
        /// 返回实际写出的字节数，调用方应拿它和 expected（整张纹理的块数据大小）核对。
        ///
        /// 两种压缩方式：
        ///   0xC0 COMPLEX：先读 decode instructions 拿到 compressor 表 / size 表 / offset 表，
        ///                 再逐个 chunk 决定是否 Snappy，解压结果顺序拼接（written 累加偏移）。
        ///   其它：整段 body 要么 NONE 直接 memcpy(0xA0)，要么整体一段 Snappy(0xB0)。
        /// </summary>
        /// <param name="frame">整帧内存基址。</param>
        /// <param name="section">Read() 给出的 section 定位信息。</param>
        /// <param name="dst">解压输出目标（cached 普通内存）。</param>
        /// <param name="capacity">dst 可用字节数，防止越界写。</param>
        internal static int Unpack(byte* frame, HapTextureSection section, byte* dst, int capacity)
        {
            byte* body = frame + section.DataOffset;   // 本 section 体的起点
            int len = section.DataLength;              // 本 section 体的长度
            int written = 0;                           // 已写入 dst 的字节数（多 chunk 时累加）

            if (section.Compressor == 0xC0)
            {
                // ---- COMPLEX：解析 decode instructions ----
                int q = 0, diSize, diType;
                ReadHeader(body, len, ref q, out diSize, out diType);   // 0x01 DECODE_INSTRUCTIONS 头
                int diEnd = q + diSize; if (diEnd > len) diEnd = len;

                byte[] comps = null;                  // 0x02：每 chunk 的压缩方式（高 4 位有效）
                int[] sizes = null, offsets = null;   // 0x03：每 chunk 长度；0x04：每 chunk 在体中的偏移
                while (q < diEnd)
                {
                    int sSize, sType;
                    ReadHeader(body, diEnd, ref q, out sSize, out sType);
                    int b = q, e = q + sSize; if (e > diEnd) e = diEnd;
                    if (sType == 0x02)
                    {
                        comps = new byte[sSize];
                        for (int i = 0; i < sSize; i++) comps[i] = body[b + i];
                    }
                    else if (sType == 0x03)
                    {
                        sizes = new int[sSize / 4];
                        for (int i = 0; i < sizes.Length; i++) sizes[i] = ReadI32(body, b + i * 4);
                    }
                    else if (sType == 0x04)
                    {
                        offsets = new int[sSize / 4];
                        for (int i = 0; i < offsets.Length; i++) offsets[i] = ReadI32(body, b + i * 4);
                    }
                    q = e;
                }
                if (sizes == null || sizes.Length == 0) throw new InvalidDataException("HAP 缺 chunk size 表");
                if (offsets == null)
                {
                    // 规范允许省略 offset 表：此时 chunk 紧跟 instructions 连续排列，累加 size 即得偏移
                    offsets = new int[sizes.Length];
                    for (int i = 1; i < offsets.Length; i++) offsets[i] = offsets[i - 1] + sizes[i - 1];
                }
                // ---- 逐 chunk 解压并顺序拼到 dst ----
                for (int i = 0; i < sizes.Length; i++)
                {
                    int off = diEnd + offsets[i];   // chunk 相对 section 体的偏移（基准是 instructions 结束处）
                    if (off < 0 || off + sizes[i] > len) throw new InvalidDataException("HAP chunk 偏移越界");
                    // compressor 表里每项是高 4 位（如 0x0B），左移 4 位还原成 0xB0 再比较
                    bool snappy = comps != null && i < comps.Length && (comps[i] << 4) == 0xB0;
                    written += CopyChunk(body + off, sizes[i], snappy, dst + written, capacity - written);
                }
            }
            else
            {
                // ---- 简单模式：整段 body 一次处理 ----
                written += CopyChunk(body, len, section.Compressor == 0xB0, dst, capacity);
            }
            return written;
        }

        /// <summary>搬一个 chunk：NONE 直接 memcpy；SNAPPY 交给 SnappyDecodeTo 解压。返回写出字节数。</summary>
        private static int CopyChunk(byte* src, int len, bool snappy, byte* dst, int capacity)
        {
            if (!snappy)
            {
                if (len > capacity) throw new InvalidDataException("HAP chunk 超容量");
                memcpy(dst, src, new UIntPtr((uint)len));
                return len;
            }
            return SnappyDecodeTo(src, len, dst, capacity);
        }

        /// <summary>
        /// Snappy raw block 解压。输入 s 开头是 varint 的「解压后长度」，之后是 tag 序列。
        /// 输出直接写 d，返回实际写出的字节数（正常应等于 varint 的 ulen）。
        ///
        /// tag 低 2 位 t：
        ///   t=0 literal：长度 = (tag>>2)+1；≥60 时后面跟 (tag>>2)-59 个字节作为真实长度-1
        ///   t=1 copy1：长度 = 4+((tag>>2)&amp;7)，偏移 11 位 = ((tag&amp;0xE0)&lt;&lt;3) | 下一字节
        ///   t=2 copy2：长度 = 1+(tag>>2)，偏移 16 位
        ///   t=3 copy4：长度 = 1+(tag>>2)，偏移 32 位
        /// copy 的偏移是「相对已输出位置」的回退距离，可以重叠（例如 dist=1 表示重复上一字节），
        /// 所以必须逐字节复制，不能换成 memcpy —— 这正是不能把输出直接放在 uncached 显存映射内存的原因。
        /// </summary>
        private static int SnappyDecodeTo(byte* s, int len, byte* d, int capacity)
        {
            int p = 0, shift = 0, ulen = 0;
            byte c;
            // varint：每字节低 7 位是数据，最高位为 1 表示还有后续字节
            do { c = s[p++]; ulen |= (c & 0x7F) << shift; shift += 7; } while ((c & 0x80) != 0 && p < len);
            if (ulen > capacity) throw new InvalidDataException("Snappy 输出超容量");
            int q = 0;   // 已输出到 d 的字节数
            while (p < len)
            {
                int tag = s[p++], t = tag & 3, L, dist;
                if (t == 0)
                {
                    // literal：整段原样拷贝
                    L = tag >> 2;
                    if (L >= 60) { int n = L - 59; L = 0; for (int i = 0; i < n; i++) L |= s[p++] << (8 * i); }
                    L++;
                    if (p + L > len || q + L > capacity) throw new InvalidDataException("Snappy literal 越界");
                    memcpy(d + q, s + p, new UIntPtr((uint)L));
                    p += L; q += L;
                }
                else
                {
                    // backref 允许与输出重叠（Snappy 语义），必须逐字节，不能用 memcpy
                    if (t == 1) { L = 4 + ((tag >> 2) & 7); dist = ((tag & 0xE0) << 3) | s[p++]; }
                    else if (t == 2) { L = 1 + (tag >> 2); dist = s[p++] | s[p++] << 8; }
                    else { L = 1 + (tag >> 2); dist = s[p++] | s[p++] << 8 | s[p++] << 16 | s[p++] << 24; }
                    if (dist <= 0 || dist > q || q + L > capacity) throw new InvalidDataException("Snappy copy 越界");
                    for (int i = 0; i < L; i++) { d[q] = d[q - dist]; q++; }
                }
            }
            return q;
        }

        /// <summary>顺序大块拷贝（write-combined 内存友好）。用于最后一步 CPU 内存 → 纹理锁定内存。</summary>
        internal static void Copy(byte* dst, byte* src, int len)
        {
            memcpy(dst, src, new UIntPtr((uint)len));
        }

        /// <summary>
        /// D3D9 的 DXT 纹理 Pitch 通常等于 rowBytes；不等时把「按 rowBytes 紧密排列」的数据
        /// 在锁定内存内原地逐行挪到「按 pitch 排列」（从最后一行往前挪，避免覆盖，用 memmove）。
        /// 主渲染路径已改为按 pitch 逐行 memcpy，此方法保留给其它调用方/测试用。
        /// </summary>
        internal static void Repack(byte* dst, int pitch, int rowBytes, int rows)
        {
            if (pitch < rowBytes) throw new InvalidDataException("DXT 纹理 Pitch 异常");
            for (int y = rows - 1; y > 0; y--)
                memmove(dst + y * pitch, dst + y * rowBytes, new UIntPtr((uint)rowBytes));
        }
    }

    #endregion

    #region 可复用全屏 Quad

    /// <summary>
    /// 全屏 quad 渲染器。只缓存「顶点」和「按设备缓存的 Effect」；
    /// 设备、纹理、RenderTarget、尺寸全部由 Draw 参数传入，因此同一个实例可以服务
    /// 不同的 device / 纹理 / RT / 尺寸，也可以被多个 HapVideoRenderer 共用。
    ///
    /// 顶点用 D3DFVF_XYZRHW | D3DFVF_TEX1（已变换坐标 + 1 组 UV），
    /// 所以 VertexShader = null，靠固定功能管线直接送 4 个顶点画 TriangleFan。
    /// </summary>
    public sealed class D3D9Quad : IDisposable
    {
        /// <summary>对应 D3DFVF_XYZRHW | D3DFVF_TEX1，字段顺序必须与 FVF 一致，故要求 Sequential。</summary>
        [StructLayout(LayoutKind.Sequential)]
        private struct Vertex { public float X, Y, Z, Rhw, U, V; }

        // ★ 重要实测结论：D3DX 的 effect 编译器不是 UTF-8 安全的，HLSL 里出现中文注释
        //   会让 Effect.FromString 报 X3000 "unexpected end of file"。
        //   所以下面这段 HLSL 必须保持纯 ASCII（包括注释），中文解释全部写在 C# 注释里。
        //
        // g_Tex0 / g_Tex1 绑定到采样器寄存器 s0 / s1；g_Mode 由 format 查表得到：
        //   Mode=0  Hap1/Hap5：alpha 取 DXT5 的 a（DXT1 恒为 1）
        //   Mode=1  HapY：YCoCg DXT5，TODO 转 RGB（当前空分支，颜色会不对）
        //   Mode=2  HapA：ATI1 单通道即 alpha，颜色置白
        //   Mode=3  HapM：tex1(ATI1) 给 alpha，tex0 是 YCoCg DXT5，TODO 转 RGB
        // 最后统一输出 float4(c.rgb * a, a)：预乘 alpha，匹配 D3DImage/WPF 的期望。
        private const string Hlsl = @"
sampler2D g_Tex0 : register(s0);
sampler2D g_Tex1 : register(s1);
int g_Mode = 0;

float4 PS(float2 uv : TEXCOORD0) : COLOR0
{
    float4 c = tex2D(g_Tex0, uv);
    float a = 1.0;

    if (g_Mode == 2)              // HapA: ATI1/RGTC1 single channel is alpha
    {
        a = c.r;
        c = float4(1, 1, 1, 1);
    }
    else if (g_Mode == 3)         // HapM: tex1 = ATI1 alpha, tex0 = YCoCg DXT5
    {
        a = tex2D(g_Tex1, uv).r;
    }
    else if (g_Mode == 1)         // HapY: YCoCg DXT5, no separate alpha
    {
    }
    else                          // Hap1 / Hap5: alpha from DXT5 (DXT1 is always 1)
    {
        a = c.a;
    }

    return float4(c.rgb * a, a);
}

technique T
{
    pass P0
    {
        VertexShader = null;
        PixelShader = compile ps_3_0 PS();
        AlphaBlendEnable = false;
        ZEnable = false;
        CullMode = None;
    }
}";

        private Vertex[] _vertices;        // 缓存的 4 个顶点，尺寸不变就不重建
        private int _quadWidth, _quadHeight; // 顶点缓存对应的尺寸
        private D3D9.Effect _effect;        // 按 device 缓存的编译后 effect
        private IntPtr _effectDevice;       // _effect 属于哪个 device 的 NativePointer

        /// <summary>Effect 与 device 绑定，换设备必须重新编译；同设备则复用。</summary>
        private void EnsureEffect(D3D9.Device device)
        {
            if (_effect != null && _effectDevice == device.NativePointer) return;
            if (_effect != null) { _effect.Dispose(); _effect = null; }
            _effect = D3D9.Effect.FromString(device, Hlsl, D3D9.ShaderFlags.None);
            _effectDevice = device.NativePointer;
        }

        /// <summary>
        /// 生成覆盖 [0,width]x[0,height] 的 4 个顶点。
        /// -0.5 偏移是 D3D9 的「像素中心对齐」惯例，避免半像素错位。
        /// uMax/vMax 是 UV 上限：纹理按 4 的倍数建（codedWidth/Height），
        /// 非 4 倍数尺寸要裁掉右侧/下侧补齐的那部分，防止画面被拉伸。
        /// 注意：缓存 key 只比较 width/height，同一尺寸下 uMax/vMax 不变，所以够用。
        /// </summary>
        private void EnsureVertices(int width, int height, float uMax, float vMax)
        {
            if (_vertices != null && _quadWidth == width && _quadHeight == height) return;
            _vertices = new Vertex[4];
            _vertices[0] = new Vertex { X = -0.5f, Y = -0.5f, Z = 0, Rhw = 1, U = 0, V = 0 };
            _vertices[1] = new Vertex { X = width - 0.5f, Y = -0.5f, Z = 0, Rhw = 1, U = uMax, V = 0 };
            _vertices[2] = new Vertex { X = width - 0.5f, Y = height - 0.5f, Z = 0, Rhw = 1, U = uMax, V = vMax };
            _vertices[3] = new Vertex { X = -0.5f, Y = height - 0.5f, Z = 0, Rhw = 1, U = 0, V = vMax };
            _quadWidth = width; _quadHeight = height;
        }

        /// <summary>
        /// 把 tex0（可选 tex1）全屏采样画到 renderTarget。
        /// tex1 传 null 表示单纹理格式；g_Mode 由 format 内部推导，调用方无需关心。
        /// </summary>
        /// <param name="uMax,vMax">UV 上限，处理纹理尺寸按 4 对齐后的裁剪（默认 1）。</param>
        /// <param name="beginScene">是否由本方法管理 BeginScene/EndScene；调用方自己开 scene 时传 false。</param>
        public void Draw(D3D9.Device device, D3D9.BaseTexture tex0, D3D9.BaseTexture tex1, D3D9.Surface renderTarget, int width, int height, HapVideoFormat format, float uMax = 1f, float vMax = 1f, bool beginScene = true)
        {
            if (device == null || tex0 == null || renderTarget == null) return;

            // 查表只为了拿 Mode（格式 → shader 分支）；这里每次 new 的是 2 个元素的小数组，开销可忽略
            var descs = new HapTextureDesc[2];
            HapFormatTable.GetDescriptions(format, descs);
            int mode = descs[0].Mode;

            EnsureEffect(device);
            EnsureVertices(width, height, uMax, vMax);

            // D3D9 的 Draw* 必须在 BeginScene/EndScene 之间，否则 D3DERR_INVALIDCALL（实测）。
            // SRMediaElement 原渲染循环只有 StretchRectangle，没有 scene，所以默认由这里管理；
            // 若调用方自己开 scene，传 beginScene:false。
            if (beginScene) device.BeginScene();
            try
            {
                _effect.SetValue("g_Mode", mode);
                // 不能用 Effect.SetTexture：FX 里 sampler2D 参数类型是 Sampler2D，
                // ID3DXEffect::SetTexture 对它会返回 D3DERR_INVALIDCALL（实测）。
                // HLSL 已把 sampler 绑定到 register(s0)/(s1)，直接设 device 的纹理阶段即可。
                device.SetTexture(0, tex0);
                if (tex1 != null) device.SetTexture(1, tex1);

                device.SetRenderTarget(0, renderTarget);
                // 注意是属性赋值 device.VertexFormat，不是 SetVertexFormat 方法（SharpDX 4.2.0 暴露的是属性）
                device.VertexFormat = D3D9.VertexFormat.PositionRhw | D3D9.VertexFormat.Texture1;

                int passes = _effect.Begin();
                try
                {
                    for (int i = 0; i < passes; i++)
                    {
                        _effect.BeginPass(i);
                        try { device.DrawUserPrimitives(D3D9.PrimitiveType.TriangleFan, 2, _vertices); }
                        finally { _effect.EndPass(); }
                    }
                }
                finally { _effect.End(); }
            }
            finally
            {
                // 解绑纹理，避免把本渲染器的纹理误留给后续渲染步骤
                device.SetTexture(0, null);
                if (tex1 != null) device.SetTexture(1, null);
                if (beginScene) device.EndScene();
            }
        }

        /// <summary>释放 Effect 与顶点缓存。纹理由 HapVideoRenderer 管理，不在这里释放。</summary>
        public void Dispose()
        {
            if (_effect != null) { _effect.Dispose(); _effect = null; }
            _effectDevice = IntPtr.Zero;
            _vertices = null;
        }
    }
    #endregion

    #region HAP 渲染门面
    /// <summary>
    /// HAP 系列解码 + 渲染门面。SRMediaElement 只需持有一个实例，并在渲染循环里调一次 Render。
    ///
    /// 复用策略：
    ///   - 纹理按 (设备 NativePointer, 格式, 宽, 高) 复用，只有这些信息变了才重建；
    ///   - _descs / _sections 是固定长度 2 的复用数组，避免每帧分配；
    ///   - _cpuBuffer 是一块复用的普通系统内存，只在需要更大容量时重分配；
    ///   - _quad 内部还缓存了顶点和 Effect。
    /// 因此稳态每帧几乎没有托管堆分配（COMPLEX 帧的小表除外）。
    ///
    /// 一个实例 = 一路播放。4 路同播请一路一个实例，避免纹理被互相抢占。
    /// </summary>
    public sealed class HapVideoRenderer : IDisposable
    {
        private readonly D3D9Quad _quad = new D3D9Quad();
        private readonly D3D9.Texture[] _textures = new D3D9.Texture[2];          // HapM 需要 2 张
        private readonly HapTextureDesc[] _descs = new HapTextureDesc[2];          // 复用的查表输出
        private readonly HapTextureSection[] _sections = new HapTextureSection[2];  // 复用的帧解析输出

        private IntPtr _devicePtr;                          // 当前纹理属于哪个 device
        private HapVideoFormat _format = HapVideoFormat.Unknown;
        private int _width, _height;
        private IntPtr _cpuBuffer = IntPtr.Zero;            // 复用的普通系统内存，Snappy 解压目标
        private int _cpuCapacity;

        /// <summary>判断 subtype 是否属于 HAP 系列（供 SRMediaElement 的协商分支使用）。</summary>
        public static bool IsHap(Guid subtype)
        {
            HapVideoFormat f;
            return HapFormatTable.TryGet(subtype, out f);
        }

        /// <summary>
        /// 渲染一帧。
        /// 返回 false = 不是 HAP 格式，调用方应继续走原有 DXVA2 / PNG 分支；
        /// 返回 true  = 是 HAP 且已处理（含 sample/device/rt 为空时静默跳过，避免误落其它分支）。
        /// </summary>
        /// <param name="sample">SourceReader.ReadSample 得到的 Sample，内部只含 HAP 压缩帧。</param>
        /// <param name="subtype">当前流 Subtype GUID，用来判格式。</param>
        /// <param name="width,height">显示宽高（可能不是 4 的倍数）。</param>
        /// <param name="device">D3D9 设备，由 SRMediaElement 持有并传入。</param>
        /// <param name="renderTarget">离屏 RT surface，通常最终交给 D3DImage 显示。</param>
        public unsafe bool Render(Sample sample, Guid subtype, int width, int height, D3D9.Device device, D3D9.Surface renderTarget)
        {
            HapVideoFormat format;
            if (!HapFormatTable.TryGet(subtype, out format)) return false;
            if (sample == null || device == null || renderTarget == null) return true;

            // 查表 → 确保纹理存在且尺寸/格式匹配
            int count = HapFormatTable.GetDescriptions(format, _descs);
            EnsureTextures(device, format, width, height, count);

            // DXT/BC 以 4x4 像素为一块，纹理尺寸必须向上按 4 对齐（coded*），
            // blockRows 是块行数，rowBytes 是一行块数据占多少字节。
            int codedWidth = (width + 3) & ~3;
            int codedHeight = (height + 3) & ~3;
            int blockRows = codedHeight / 4;

            using (MediaBuffer buffer = sample.GetBufferByIndex(0))
            {
                int maxLength, length;
                // Lock 直接返回帧内存指针，0 拷贝；maxLength 是缓冲容量，length 是有效数据长度
                byte* frame = (byte*)buffer.Lock(out maxLength, out length).ToPointer();
                try
                {
                    int sectionCount = HapFrame.Read(frame, length, _sections);
                    if (sectionCount < count)
                        throw new InvalidDataException("HAP texture section 数量不足");

                    for (int i = 0; i < count; i++)
                    {
                        int rowBytes = (codedWidth / 4) * _descs[i].BytesPerBlock;
                        int expected = rowBytes * blockRows;   // 整张纹理应有的块数据字节数

                        // 1) Snappy 解压到普通系统内存（cached，backref 读回很快）
                        EnsureCpuBuffer(expected);
                        byte* cpu = (byte*)_cpuBuffer.ToPointer();
                        int written = HapFrame.Unpack(frame, _sections[i], cpu, expected);
                        if (written != expected)
                            throw new InvalidDataException("HAP 纹理数据长度不符");

                        // 2) 只在最后做一次顺序大块写：CPU 内存 -> 纹理锁定内存
                        //    Dynamic 纹理用 Discard 锁，每帧全量覆盖，丢弃旧内容安全，
                        //    也能避免与 GPU 采样互相等待。
                        DataRectangle dr = _textures[i].LockRectangle(0, D3D9.LockFlags.Discard);
                        byte* dst = (byte*)dr.DataPointer.ToPointer();
                        try
                        {
                            // pitch 正常等于 rowBytes；不等时按 pitch 逐行顺序写（不能原地 Repack，
                            // 那样又要读回 uncached 内存）
                            if (dr.Pitch == rowBytes)
                                HapFrame.Copy(dst, cpu, expected);
                            else
                                for (int y = 0; y < blockRows; y++)
                                    HapFrame.Copy(dst + y * dr.Pitch, cpu + y * rowBytes, rowBytes);
                        }
                        finally { _textures[i].UnlockRectangle(0); }
                    }
                }
                finally { buffer.Unlock(); }
            }

            // 纹理已经填好，交给 quad 采样输出；UV 上限裁掉按 4 对齐补出来的边
            _quad.Draw(device, _textures[0], count > 1 ? _textures[1] : null, renderTarget, width, height, format, width / (float)codedWidth, height / (float)codedHeight);
            return true;
        }

        /// <summary>
        /// 纹理惰性创建/复用：只有 (设备, 格式, 宽, 高) 变化，或纹理被释放，或 HapM 缺第 2 张时才重建。
        /// </summary>
        private void EnsureTextures(D3D9.Device device, HapVideoFormat format, int width, int height, int count)
        {
            IntPtr ptr = device.NativePointer;
            if (_devicePtr == ptr && _format == format && _width == width && _height == height && _textures[0] != null && !_textures[0].IsDisposed)
            {
                if (count < 2 || _textures[1] != null) return;
            }

            DisposeTextures();
            _devicePtr = ptr; _format = format; _width = width; _height = height;

            int codedWidth = (width + 3) & ~3;
            int codedHeight = (height + 3) & ~3;
            // 注意：D3D9 中 Pool.Default + Usage.None 的 DXT 纹理**不允许** LockRectangle
            // （实测 D3DERR_INVALIDCALL）；要 CPU 直写锁定内存必须带 Usage.Dynamic，
            // 且锁的时候用 LockFlags.Discard。
            for (int i = 0; i < count; i++)
                _textures[i] = new D3D9.Texture(device, codedWidth, codedHeight, 1, D3D9.Usage.Dynamic, _descs[i].Format, D3D9.Pool.Default);
        }

        /// <summary>确保普通系统内存够大；只增不减，避免每帧 Alloc/Free。</summary>
        private void EnsureCpuBuffer(int capacity)
        {
            if (_cpuBuffer != IntPtr.Zero && _cpuCapacity >= capacity) return;
            if (_cpuBuffer != IntPtr.Zero) Marshal.FreeHGlobal(_cpuBuffer);
            _cpuBuffer = Marshal.AllocHGlobal(capacity);
            _cpuCapacity = capacity;
        }

        private void DisposeTextures()
        {
            for (int i = 0; i < _textures.Length; i++)
            {
                if (_textures[i] != null) { _textures[i].Dispose(); _textures[i] = null; }
            }
        }

        /// <summary>释放纹理、Effect、CPU 缓冲。设备本身由 SRMediaElement 管理，不在这里释放。</summary>
        public void Dispose()
        {
            DisposeTextures();
            _quad.Dispose();
            if (_cpuBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(_cpuBuffer); _cpuBuffer = IntPtr.Zero; }
            _cpuCapacity = 0;
        }
    }
    #endregion
}
