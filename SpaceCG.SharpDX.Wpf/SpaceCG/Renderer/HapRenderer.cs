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
using SpaceCG.Controls;
using SpaceCG.Extensions;

namespace SpaceCG.Renderer
{
    /// <summary>
    /// HAP 系列帧渲染类型：Snappy 解压到 DXT/BC 纹理后由全屏 Quad 采样输出到 RT。
    /// 只借用外部设备与 RT，构造只接 (Surface, 可选子格式)，尺寸从 RT Description 读取。
    /// <para>线程安全级别与基类一致：线程不安全，Render / Dispose 由调用方串行执行。</para>
    /// </summary>
    public sealed class HapRenderer : D3D9QuadRenderer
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
        public HapVideoFormat HapFormat { get { return _format; } }

        /// <summary>由 MF subtype GUID 取 HAP 子格式（协商分支可用）；非 HAP 返回 Unknown。</summary>
        public static HapVideoFormat FormatFromSubtype(Guid subtype)
        {
            HapVideoFormat f;
            return HapFormatTable.TryGet(subtype, out f) ? f : HapVideoFormat.Unknown;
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
        /// 解码并绘制一帧 HAP。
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
