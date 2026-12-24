// ============================================================================
// D3D9QuadRenderer.cs  ——  可选中间层：全屏 Quad 绘制样板（抽象基类）
// ============================================================================
//
// 【按哪个文件写】
//   本地 D:\SpaceCG\...\SpaceCG.SharpDX.Wpf\SpaceCG\Renderer\D3D9RendererBase.cs
//   （namespace SpaceCG.Renderer，19:21 版本），不是 SDX.MF 下那份同名文件，
//   也不是 workspace 里 SpaceCG.Render 那套参考体系。
//   本文件应与 D3D9RendererBase.cs 放在同一目录、同一工程一起编译。
//
// 【定位：为什么是抽象类】
//   D3D9RendererBase 把"渲染一帧"留成 abstract void Render(IntPtr[] data, int[] values)，
//   帧从哪来、data/values 是什么语义，只有具体渲染类型知道。
//   本层只把"把一个贴满 RT 的四边形画出去"这套绘制样板集中起来
//   （顶点 / FVF / 纹理阶段 / BeginScene / Effect passes / EndScene），
//   **没有实现 Render、也没有实现 DisposeCore**，所以它自己不能 new：
//
//       D3D9RendererBase              (抽象，顶层契约)
//         └─ D3D9QuadRenderer        (抽象，本文件：可选的中间层)
//              ├─ Yuy2ShaderRenderer     具体：YUY2 半宽纹理 + shader 解包
//              ├─ HapRenderer            具体：HAP 解压后 DXT 纹理
//              └─ TextureQuadRenderer   具体：data[0] 直接是 IDirect3DTexture9*
//
//   不需要画 Quad 的类型（PngRenderer / SurfacePtrRenderer / RGB32 直送类）
//   直接继承 D3D9RendererBase 即可，本文件可整个从工程里剔除。
//
// 【提供什么】
//   - 构造时按 RT 尺寸（基类已从 Description 读到 Width / Height）生成一次全屏顶点，
//     之后每帧复用，不重复分配。FVF = D3DFVF_XYZRHW | D3DFVF_TEX1。
//   - DrawQuad：SetRenderTarget → 绑纹理到阶段 i → VertexFormat → BeginScene →
//     Effect.Begin/BeginPass/DrawUserPrimitives/EndPass/End（或固定管线直画）
//     → EndScene → 清纹理阶段。
//   - 纹理阶段只借用，不 Dispose；RT 只 SetRenderTarget，结束时不清空、不 Clear。
//
// 【实测过的坑，改动时别踩】
//   1. 是属性赋值 device.VertexFormat，SharpDX 没有 SetVertexFormat 方法。
//   2. DrawUserPrimitives 必须夹在 BeginScene / EndScene 之间，否则 INVALIDCALL。
//   3. Effect 的 HLSL 字符串必须纯 ASCII：D3DX 编译器遇中文/行尾注释报
//      X3000 unexpected end of file。
//   4. Effect.SetTexture("g_Tex0", tex) 对 sampler2D 会返回 INVALIDCALL，
//      正确做法是 device.SetTexture(阶段号, tex) 配合 HLSL 的 register(sN)。
//   5. 外部传入的纹理/表面指针只用 FromPointer 建托管包装，
//      **绝不能 using/Dispose**：那会对不属于自己的 COM 对象 Release。
//
// 【与本地基类 Dispose 的约定】
//   本地 D3D9RendererBase.Dispose() 先置 _disposed、把 D3d9Device/D3D9RTSurface
//   置 null，再调用派生 DisposeCore()。因此：
//     - 本层不持有任何 COM 资源（顶点是托管数组），**不 override DisposeCore**，
//       保持 abstract，由具体派生自己实现；
//     - DrawQuad 开头检查 IsDisposed，Dispose 之后不会被调用到已经置空的借用引用；
//     - 具体派生的 DisposeCore 里不要再读 D3d9Device / D3D9RTSurface。
//
// 【编译】C# 7.3 + <AllowUnsafeBlocks>true</AllowUnsafeBlocks>
//        命名空间 SpaceCG.Renderer；依赖 D3D9RendererBase.cs + SharpDX.Direct3D9
// ============================================================================
using System;
using System.Runtime.InteropServices;
using SharpDX.Direct3D9;

namespace SpaceCG.Renderer
{
    /// <summary>
    /// 带全屏 Quad 绘制能力的抽象中间基类。继承 <see cref="D3D9RendererBase"/>不改变顶层契约：只集中"画一个贴满 RT 的四边形"的样板，
    /// <see cref="D3D9RendererBase.Render"/> 与 DisposeCore 仍留给具体渲染类型实现。
    /// <para>线程安全级别与基类一致：线程不安全，Render / Dispose 由调用方串行执行。</para>
    /// </summary>
    public abstract class D3D9QuadRenderer : D3D9RendererBase
    {
        /// <summary>D3DFVF_XYZRHW | D3DFVF_TEX1 的顶点，字段顺序必须与 FVF 一致。</summary>
        [StructLayout(LayoutKind.Sequential)]
        protected struct Vertex
        {
            public float X, Y, Z, Rhw;
            public float U, V;
        }

        /// <summary>按 RT 尺寸生成一次的全屏四边形（TriangleFan，4 顶点 → 2 三角形）。</summary>
        private readonly Vertex[] _vertices;

        /// <summary>校验并借用 RT（交给基类），随后按 RT 尺寸准备全屏顶点。</summary>
        /// <param name="d3d9RTSurface">外部持有的 A8R8G8B8 / Usage.RenderTarget Surface</param>
        protected D3D9QuadRenderer(Surface d3d9RTSurface) : base(d3d9RTSurface)
        {
            // 屏幕空间坐标减 0.5 是 D3D9 的半像素偏移约定，保证 texel 与像素对齐；
            // 尺寸直接取基类的 Width / Height，调用方无需再传。
            _vertices = new Vertex[]
            {
                new Vertex { X = -0.5f,         Y = -0.5f,          Z = 0f, Rhw = 1f, U = 0f, V = 0f },
                new Vertex { X = Width - 0.5f,  Y = -0.5f,          Z = 0f, Rhw = 1f, U = 1f, V = 0f },
                new Vertex { X = Width - 0.5f,  Y = Height - 0.5f,  Z = 0f, Rhw = 1f, U = 1f, V = 1f },
                new Vertex { X = -0.5f,         Y = Height - 0.5f,  Z = 0f, Rhw = 1f, U = 0f, V = 1f },
            };
        }

        /// <summary>
        /// 把当前 Effect 的 technique 画满 RT。textures[i] 绑到采样阶段 i（只借用，不接管生命周期）。
        /// </summary>
        /// <param name="effect">
        /// 由具体派生自持有并负责 Dispose 的 Effect；传 null 时走固定功能管线直画 （仅绑纹理，不做 Effect passes）。
        /// </param>
        /// <param name="textures">按采样阶段顺序排列的纹理；可为 null 或空数组。</param>
        protected void DrawQuad(Effect effect, params Texture[] textures)
        {
            // 本地基类 Dispose 后会把 D3d9Device / D3D9RTSurface 置 null，必须先挡住
            if (IsDisposed) return;

            int stages = textures == null ? 0 : textures.Length;

            D3d9Device.SetRenderTarget(0, D3D9RTSurface);
            for (int i = 0; i < stages; i++)
                D3d9Device.SetTexture(i, textures[i]);

            // 注意是属性赋值，不是 SetVertexFormat 方法
            D3d9Device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;

            D3d9Device.BeginScene();
            try
            {
                if (effect == null)
                {
                    D3d9Device.DrawUserPrimitives(PrimitiveType.TriangleFan, 2, _vertices);
                }
                else
                {
                    int passes = effect.Begin();
                    try
                    {
                        for (int i = 0; i < passes; i++)
                        {
                            effect.BeginPass(i);
                            try
                            {
                                D3d9Device.DrawUserPrimitives(PrimitiveType.TriangleFan, 2, _vertices);
                            }
                            finally { effect.EndPass(); }
                        }
                    }
                    finally { effect.End(); }
                }
            }
            finally
            {
                D3d9Device.EndScene();
                // 清的是纹理阶段，不是 RT；RT 内容保留给调用方显示
                for (int i = 0; i < stages; i++)
                    D3d9Device.SetTexture(i, null);
            }
        }

    }
}

// ============================================================================
// 最小派生示例（说明本层为什么必须是抽象：Render / DisposeCore 由具体类给）
//
//   public sealed class TextureQuadRenderer : D3D9QuadRenderer
//   {
//       // HLSL 必须纯 ASCII
//       private const string Hlsl = @"
//   sampler2D g_Tex0 : register(s0) = sampler_state { MinFilter = Linear; MagFilter = Linear; };
//   float4 PS(float2 uv : TEXCOORD0) : COLOR0 { return tex2D(g_Tex0, uv); }
//   technique T { pass P0 {
//       VertexShader = null; PixelShader = compile ps_3_0 PS();
//       AlphaBlendEnable = false; ZEnable = false; CullMode = None;
//   } }";
//       private Effect _effect;
//
//       public TextureQuadRenderer(Surface rt) : base(rt)
//       {
//           _effect = Effect.FromString(D3d9Device, Hlsl, ShaderFlags.None);
//       }
//
//       // data[0] = 调用方的 IDirect3DTexture9*；values 未使用
//       public override void Render(IntPtr[] data, int[] values)
//       {
//           // 只借用，绝不 using/Dispose 外部 COM 对象
//           Texture tex = Texture.FromPointer<Texture>(data[0]);
//           DrawQuad(_effect, tex);
//       }
//
//       protected override void DisposeCore()
//       {
//           if (_effect != null) { _effect.Dispose(); _effect = null; }
//           // 本地基类 Dispose() 已把 D3d9Device / D3D9RTSurface 置 null，此处不要再读
//       }
//   }
//
// 调用方：
//   using (var r = new TextureQuadRenderer(rt))
//       r.Render(new IntPtr[] { texturePtr }, new int[] { 0 });
// ============================================================================
