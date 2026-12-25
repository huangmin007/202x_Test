// ============================================================================
// HapRenderer.cs  ——  HAP 系列压缩帧渲染类型（本地 SpaceCG.Renderer 体系）
// ============================================================================
//
// ============================ 使用示例 / 示例代码 ============================
//
// 场景：SourceReader 读出的 subtype 是 HAP1 / HAP5 / HapA / HapM 等时，用本类型
//       把每帧压缩帧解码并画到调用方持有的 A8R8G8B8 RenderTarget Surface。
//       一个 HapRenderer 实例 = 一路播放；4 路同播请一路一个实例。
//
// ---- 示例 A：配合 MediaFoundation 的 Sample（SRMediaElement 解码循环） ----
//
//   // 1) 协商：current media type 的 subtype 前 4 字节就是 fourcc（"HAP5" 等）
//   Guid subtype = /* 按你的取法从 current media type 拿 Subtype */;
//   HapVideoFormat format = HapRenderer.FormatFromSubtype(subtype);
//   if (format == HapVideoFormat.Unknown)
//   {
//       // 不是 HAP：改用 PngRenderer / D3D9SurfacePtrRenderer / Yuy2HardwareRenderer
//       return;
//   }
//
//   // 2) RT 由调用方创建并持有；尺寸必须等于视频显示尺寸
//   Surface rt = Surface.CreateRenderTarget(device, width, height, Format.A8R8G8B8, MultisampleType.None, 0, false);
//
//   // 3) 创建渲染器（format 也可不传，由每帧帧头 FmtTag 自动推断）
//   using (var hap = new HapRenderer(rt, format))
//   {
//       // 每帧：把 sample 转成连续缓冲，Lock 拿到 (帧指针, 有效长度)
//       using (MediaBuffer buffer = sample.ConvertToContiguousBuffer())
//       {
//           int maxLength, length;
//           IntPtr frame = buffer.Lock(out maxLength, out length);
//           try
//           {
//               // ★ data[0] = 帧内存首地址；values[0] = 有效字节长度（不是 stride）
//               hap.Render(new IntPtr[] { frame }, new int[] { length });
//           }
//           finally { buffer.Unlock(); }
//       }
//       // RT 内容已就绪，交给 D3DImage / 显示流程；本类不 Present、不清 RT
//   }   // Dispose 只释放自建纹理 / Effect / CPU 缓冲，rt 与 device 仍归调用方
//
// ---- 示例 B：外部库直接给裸缓冲（不依赖 MediaFoundation） ----
//
//   using (var hap = new HapRenderer(rt))       // 省略 format → 每帧自动推断
//       hap.Render(new IntPtr[] { framePtr }, new int[] { frameBytes });
//
// ---- 示例 C：查当前推断出的子格式 / 换 RT ----
//
//   Console.WriteLine(hap.HapFormat);            // Unknown → 首帧后变成 Hap5 等
//   // RT 换了就 Dispose 旧实例、new 一个新实例；RT 与设备始终由调用方管理。
//
// ================================ 顶层设计 ====================================
//
// 【按哪个体系写】
//   本地 D:\SpaceCG\...\SpaceCG.SharpDX.Wpf\SpaceCG\Renderer\ 下的
//   D3D9RendererBase.cs（19:36 版）与 D3D9QuadRenderer.cs（19:33 版），
//   namespace SpaceCG.Renderer。本文件应与它们同目录、同工程一起编译
//   （本地工程是 SDK 风格，自动包含目录下所有 .cs，占位 HapRenderer.cs 直接替换即可）。
//
//      D3D9RendererBase                 (抽象，顶层契约：借用 RT / 校验 / Dispose)
//        ├─ PngRenderer / D3D9SurfacePtrRenderer / Yuy2HardwareRenderer
//        └─ D3D9QuadRenderer           (抽象，可选中间层：全屏 Quad 绘制样板)
//             └─ HapRenderer           (本文件：HAP 解压后 DXT 纹理)
//
//   继承 Quad 中间层是因为 HAP 最终要靠 Effect 采样 DXT 纹理画全屏 Quad；
//   DrawQuad(Effect, params Texture[]) 已经把 SetRenderTarget / 绑纹理阶段 /
//   VertexFormat / BeginScene / Effect passes / EndScene 这套样板做完了。
//   本类型只持有自己的 Effect、DXT 纹理、CPU 解压缓冲，实现 Render + DisposeCore。
//
// 【依赖隔离】
//   HAP 帧解析层（HapFrame / HapFormatTable / HapTextureDesc / HapTextureSection /
//   HapVideoFormat）在同工程 SpaceCG\Controls\HapVideoRenderer.cs，均为 internal，
//   同程序集可直接 using SpaceCG.Controls; 复用，**不重复实现 Snappy / HAP 头解析**。
//   逐行拷贝用同工程 SpaceCG\Extensions\NativeMethods.cs 的 MFCopyImage。
//
// 【data / values 语义（由本类型自己定义）】
//   data[0]   = 一整帧 HAP 数据首地址（HAP 头 + Snappy/NONE 压缩的 DXT/BC 块）
//   values[0] = 该帧的**有效字节长度**（不是行跨距，不是 stride）
//   ★ 本地基类 Render 是 abstract void、无结构校验与缓冲长度钩子，
//     所以本类在 Render 开头自己校验 data/values 与 IsDisposed。
//
// ============================== 每帧流程与实测 ===============================
//
//   1. HapFrame.Read          解析 HAP 头，得到 1~2 个 texture section（0 拷贝）
//   2. 帧头 FmtTag 推断子格式（构造未指定时）→ HapFormatTable.GetDescriptions 查表
//   3. HapFrame.Unpack        Snappy 解压到**复用的普通系统内存** _cpuBuffer
//   4. NativeMethods.MFCopyImage 一次调用把块数据按 pitch 写进 DXT 纹理锁定内存
//   5. Effect 设 g_Mode / g_UMax / g_VMax → DrawQuad 采样输出，预乘 alpha
//
//   ★ 绝不把 Snappy 输出直接写进纹理锁定内存：那是 uncached/write-combined 内存，
//     backref 读回会被放大 50 倍（实测 220ms/帧）；先解到普通内存再一次顺序写，
//     实测 1920x1080 Hap5 约 4.5ms/帧，NONE 压缩约 0.94ms/帧。
//   ★ 纹理尺寸按 4 对齐（DXT/BC 以 4x4 为一块），非 4 倍数显示尺寸由
//     g_UMax / g_VMax 在 PS 里缩放 UV 裁掉补齐边，不改 Quad 顶点。
//
// ============================ 实测过的硬约束 ================================
//   - DXT 纹理必须 Usage.Dynamic + LockFlags.Discard 才能 LockRectangle；
//     Pool.Default + Usage.None 实测 D3DERR_INVALIDCALL。
//   - 是属性赋值 device.VertexFormat，SharpDX 没有 SetVertexFormat 方法（中间层已处理）。
//   - Effect 的 HLSL 字符串必须纯 ASCII，D3DX 编译器遇中文注释报 X3000。
//   - Effect.SetTexture("g_Tex0", tex) 对 sampler2D 返回 INVALIDCALL，
//     正确做法是 device.SetTexture(阶段号, tex) 配合 HLSL 的 register(sN)
//     （DrawQuad 已按 textures[i] → 阶段 i 处理）。
//   - 本地基类 Dispose() 先把 D3d9Device/D3D9RTSurface 置 null 再调 DisposeCore()，
//     所以 DisposeCore 里绝不能再读这两个借用引用；Dispose 后靠 IsDisposed 挡住误调。
//   - 只借用外部设备与 RT；Dispose 只释放本类型自建资源。
//
// ================================ 已知限制 ===================================
//   - HapY / HapM 的 YCoCg→RGB 仍是 shader 空分支（g_Mode=1/3），颜色会不对。
//   - HapA / HapM 的 ATI1(fourcc 0x31495441) 依赖驱动支持。
//   - 坏帧（HAP 头越界、section 数不足、解压长度不符）直接跳过本帧，不打断播放循环。
//
// 【编译】C# 7.3 + <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
//        命名空间 SpaceCG.Renderer；
//        依赖 D3D9RendererBase.cs / D3D9QuadRenderer.cs（同目录）、
//        SpaceCG\Controls\HapVideoRenderer.cs（解析层）、
//        SpaceCG\Extensions\NativeMethods.cs（MFCopyImage）、
//        SharpDX / SharpDX.Direct3D9 / SharpDX.MediaFoundation
// ============================================================================
using System;
using System.IO;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.Direct3D9;
using D3D9 = SharpDX.Direct3D9;
using SpaceCG.Extensions;
using System.Text;

namespace SpaceCG.Renderer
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
        //[DllImport("msvcrt.dll", EntryPoint = "memcpy", CallingConvention = CallingConvention.Cdecl)]
        //private static extern void* memcpy(void* dst, void* src, UIntPtr count);

        // memmove 用于「目标与源可能重叠」的原地重排（Repack）。
        //[DllImport("msvcrt.dll", EntryPoint = "memmove", CallingConvention = CallingConvention.Cdecl)]
        //private static extern void* memmove(void* dst, void* src, UIntPtr count);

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
                //memcpy(dst, src, new UIntPtr((uint)len));
                NativeMethods.Memcpy(dst, src, (uint)len);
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
                    //memcpy(d + q, s + p, new UIntPtr((uint)L));
                    NativeMethods.Memcpy(d + q, s + p, (uint)L);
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
        #if false
        /// <summary>顺序大块拷贝（write-combined 内存友好）。用于最后一步 CPU 内存 → 纹理锁定内存。</summary>
        internal static void Copy(byte* dst, byte* src, int len)
        {
            //memcpy(dst, src, new UIntPtr((uint)len));
            NativeMethods.Memcpy(dst, src, (uint)len);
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
            {
                //memmove(dst + y * pitch, dst + y * rowBytes, new UIntPtr((uint)rowBytes));
                NativeMethods.Memmove(dst + y * pitch, dst + y * rowBytes, (uint)rowBytes);
            }
        }
        #endif
    }

    #endregion

    /// <summary>
    /// HAP 系列帧渲染类型：Snappy 解压到 DXT/BC 纹理后由全屏 Quad 采样输出到 RT。
    /// <para>线程安全级别与基类一致：线程不安全，Render / Dispose 由调用方串行执行。</para>
    /// </summary>
    public sealed class HapRenderer : D3D9QuadRendererBase
    {
        // HLSL 必须保持纯 ASCII（含注释）：D3DX 编译器遇中文报 X3000。
        // g_Mode：0=Hap1/Hap5 取 DXT5 的 a；1=HapY(TODO YCoCg)；
        //         2=HapA 取 ATI1 作为 alpha、颜色置白；3=HapM 取 tex1(ATI1) 作为 alpha。
        // g_UMax/g_VMax：把 UV 缩到 [0, 显示尺寸/4 对齐尺寸]，裁掉补齐边。
        // 输出 float4(c.rgb * a, a) 是预乘 alpha，匹配 D3DImage / WPF 的期望。
        private const string Hlsl = @"
sampler2D g_Tex0 : register(s0);
sampler2D g_Tex1 : register(s1);
int g_Mode = 0;
float g_UMax = 1.0;
float g_VMax = 1.0;

float4 PS(float2 uv : TEXCOORD0) : COLOR0
{
    float2 tuv = float2(uv.x * g_UMax, uv.y * g_VMax);
    float4 c = tex2D(g_Tex0, tuv);
    float a = 1.0;

    if (g_Mode == 2)
    {
        a = c.r;
        c = float4(1, 1, 1, 1);
    }
    else if (g_Mode == 3)
    {
        a = tex2D(g_Tex1, tuv).r;
    }
    else if (g_Mode == 1)
    {
    }
    else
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

        private readonly Texture[] _textures = new Texture[2];             // HapM 需要 2 张
        private readonly Texture[] _drawTextures = new Texture[2];         // 传给 DrawQuad 的复用数组
        private readonly HapTextureDesc[] _descs = new HapTextureDesc[2];   // 查表输出（复用）
        private readonly HapTextureSection[] _sections = new HapTextureSection[2]; // 帧解析输出（复用）

        private Effect _effect;
        private HapVideoFormat _format;
        private HapVideoFormat _texFormat = HapVideoFormat.Unknown;
        private IntPtr _devicePtr;
        private int _texWidth, _texHeight;
        private IntPtr _cpuBuffer = IntPtr.Zero;   // 复用的普通系统内存，Snappy 解压目标
        private int _cpuCapacity;

        /// <summary>当前/推断出的 HAP 子格式；构造传 Unknown 时首帧后确定。</summary>
        public HapVideoFormat HapFormat => _format;


        /// <summary>判断 subtype 是否属于 HAP 系列（供 SRMediaElement 的协商分支使用）。</summary>
        public static bool IsHap(Guid subtype)
        {
            HapVideoFormat f;
            return HapFormatTable.TryGet(subtype, out f);
        }

        /// <summary>由 MF subtype GUID 取 HAP 子格式（协商分支可用）；非 HAP 返回 Unknown。</summary>
        public static HapVideoFormat FormatFromSubtype(Guid subtype)
        {
            HapVideoFormat f;
            return HapFormatTable.TryGet(subtype, out f) ? f : HapVideoFormat.Unknown;
        }

        /// <summary>帧头 FmtTag → HAP 子格式；双 section 的 0x0F 判为 HapM。</summary>
        private static HapVideoFormat InferFormat(HapTextureSection[] sections, int count)
        {
            switch (sections[0].FmtTag)
            {
                case 0x0B: return HapVideoFormat.Hap1;
                case 0x0E: return HapVideoFormat.Hap5;
                case 0x0F: return count >= 2 ? HapVideoFormat.HapM : HapVideoFormat.HapY;
                case 0x01: return HapVideoFormat.HapA;
                default: return HapVideoFormat.Unknown;
            }
        }

        /// <summary>
        /// 以外部 RT 初始化。设备由基类从 RT 反推，尺寸/格式从 RT Description 读取。
        /// </summary>
        /// <param name="d3d9RTSurface">外部持有的 A8R8G8B8 / Usage.RenderTarget Surface，尺寸须等于视频显示尺寸</param>
        /// <param name="hapFormat">HAP 子格式；传 Unknown 时由每帧帧头 FmtTag 自动推断</param>
        public HapRenderer(Surface d3d9RTSurface, HapVideoFormat hapFormat = HapVideoFormat.Unknown) : base(d3d9RTSurface)
        {
            _format = hapFormat;
            _devicePtr = D3d9Device.NativePointer;
            _effect = Effect.FromString(D3d9Device, Hlsl, ShaderFlags.None);
        }

        /// <summary>
        /// 解码并绘制一帧 HAP。values[0] 为该帧有效字节长度。
        /// </summary>
        /// <param name="data"><c>data[0]</c> 为整帧 HAP 数据内存首地址；至少 1 块</param>
        /// <param name="values"><c>values[0]</c> 为该帧有效字节长度（不是行跨距）</param>
        public override unsafe void Render(IntPtr[] data, int[] values)
        {
            // 本地基类 Render 是 abstract void，没有模板方法做结构校验，本类自己挡：
            // Dispose 之后基类会把 D3d9Device / D3D9RTSurface 置 null，必须先用 IsDisposed 拦住。
            if (IsDisposed) return;
            if (data == null || values == null || data.Length < 1 || values.Length < 1) return;

            IntPtr src = data[0];
            int length = values[0];
            if (src == IntPtr.Zero || length <= 0) return;

            try
            {
                byte* frame = (byte*)src.ToPointer();
                int sectionCount = HapFrame.Read(frame, length, _sections);

                HapVideoFormat format = _format;
                if (format == HapVideoFormat.Unknown)
                {
                    format = InferFormat(_sections, sectionCount);
                    if (format == HapVideoFormat.Unknown) return;
                    _format = format;
                }

                int count = HapFormatTable.GetDescriptions(format, _descs);
                if (count == 0 || sectionCount < count) return;   // 坏帧：跳过，不打断播放循环
                EnsureTextures(format, count);

                // DXT/BC 以 4x4 像素为一块，纹理尺寸向上按 4 对齐
                int codedWidth = (Width + 3) & ~3;
                int codedHeight = (Height + 3) & ~3;
                int blockRows = codedHeight / 4;

                for (int i = 0; i < count; i++)
                {
                    int rowBytes = (codedWidth / 4) * _descs[i].BytesPerBlock;
                    int expected = rowBytes * blockRows;   // 整张纹理应有的块数据字节数

                    // 1) Snappy 解压到普通系统内存（cached，backref 读回很快）
                    EnsureCpuBuffer(expected);
                    byte* cpu = (byte*)_cpuBuffer.ToPointer();
                    int written = HapFrame.Unpack(frame, _sections[i], cpu, expected);
                    if (written != expected) return;

                    // 2) 只在最后做一次顺序写：CPU 内存 -> 纹理锁定内存。
                    //    MFCopyImage 一次调用处理不同 pitch（SSE2 非时态存储），
                    //    比 C# 逐行循环快；同 pitch 下与整帧 memcpy 持平。
                    DataRectangle dr = _textures[i].LockRectangle(0, LockFlags.Discard);
                    try
                    {
                        if (NativeMethods.MFCopyImage(dr.DataPointer, dr.Pitch, new IntPtr(cpu), rowBytes, rowBytes, blockRows) != 0) return;
                    }
                    finally { _textures[i].UnlockRectangle(0); }
                }

                // 3) 纹理已填好，交给中间层的 Quad 采样输出。
                //    非 4 倍数尺寸由 PS 里的 UV 缩放裁掉按 4 对齐补出来的边。
                _effect.SetValue("g_Mode", _descs[0].Mode);
                _effect.SetValue("g_UMax", Width / (float)codedWidth);
                _effect.SetValue("g_VMax", Height / (float)codedHeight);

                _drawTextures[0] = _textures[0];
                _drawTextures[1] = count > 1 ? _textures[1] : null;
                DrawQuad(_effect, _drawTextures);
            }
            catch (InvalidDataException)
            {
                // 坏帧（头越界 / chunk 偏移越界 / Snappy 数据非法）：跳过本帧
            }
        }

        /// <summary>纹理按 (设备, 格式, 宽, 高) 惰性复用；变化时才重建。</summary>
        private void EnsureTextures(HapVideoFormat format, int count)
        {
            IntPtr ptr = D3d9Device.NativePointer;
            if (_devicePtr == ptr && _texFormat == format &&  _texWidth == Width && _texHeight == Height && _textures[0] != null && !_textures[0].IsDisposed)
            {
                if (count < 2 || _textures[1] != null) return;
            }

            DisposeTextures();
            _devicePtr = ptr;
            _texFormat = format; _texWidth = Width; _texHeight = Height;

            int codedWidth = (Width + 3) & ~3;
            int codedHeight = (Height + 3) & ~3;
            // ★ Pool.Default + Usage.None 的 DXT 纹理不允许 LockRectangle；
            //   CPU 直写锁定内存必须 Usage.Dynamic + LockFlags.Discard
            for (int i = 0; i < count; i++)
                _textures[i] = new Texture(D3d9Device, codedWidth, codedHeight, 1, Usage.Dynamic, _descs[i].Format, Pool.Default);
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
                if (_textures[i] != null) 
                { 
                    _textures[i].Dispose(); 
                    _textures[i] = null; 
                }
                _drawTextures[i] = null;
            }
        }

        /// <summary>只释放本类型自建的纹理 / Effect / CPU 缓冲；不得释放借用的设备与 RT。</summary>
        protected override void DisposeCore()
        {
            DisposeTextures();
            if (_effect != null) { _effect.Dispose(); _effect = null; }
            if (_cpuBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(_cpuBuffer); _cpuBuffer = IntPtr.Zero; }
            _cpuCapacity = 0;
            // 本地基类 Dispose() 已把 D3d9Device / D3D9RTSurface 置 null，此处不要再读
        }
    }
}
