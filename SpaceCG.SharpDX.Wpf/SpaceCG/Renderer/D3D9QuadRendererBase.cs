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

using System;
using System.Runtime.InteropServices;
using SharpDX.Direct3D9;

namespace SpaceCG.Renderer
{
    /// <summary>
    /// 带全屏 Quad 绘制能力的抽象中间基类。继承 <see cref="D3D9RendererBase"/> 不改变顶层契约：只集中"画一个贴满 RT 的四边形"的样板。
    /// <para>线程安全级别与基类一致：线程不安全，Render / Dispose 由调用方串行执行。</para>
    /// </summary>
    public abstract class D3D9QuadRendererBase : D3D9RendererBase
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
        protected D3D9QuadRendererBase(Surface d3d9RTSurface) : base(d3d9RTSurface)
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

        /// <summary>把当前 Effect 的 technique 画满 RT。textures[i] 绑到采样阶段 i（只借用，不接管生命周期）。</summary>
        /// <param name="effect"> 由具体派生自持有并负责 Dispose 的 Effect；传 null 时走固定功能管线直画 （仅绑纹理，不做 Effect passes）。</param>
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
