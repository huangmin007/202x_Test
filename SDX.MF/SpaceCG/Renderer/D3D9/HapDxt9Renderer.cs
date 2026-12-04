#if HAP_GPU_RENDER
using System;
using System.Runtime.InteropServices;
using SharpDX;
using SharpDX.Direct3D9;

namespace SpaceCG.Renderer.D3D9
{
    /// <summary>
    /// Hap DXT 压缩纹理帧渲染器（Tier 2 GPU 路径）。
    /// <para>Snappy 解压后的 DXT1/DXT5 块数据直传 D3D9 压缩纹理（Pool.Default + Dynamic），
    /// 固定功能管线全屏 quad 采样（BC 块由 GPU 硬件解压，CPU 零像素处理），
    /// ColorArg2 = AlphaReplicate 逐像素预乘 alpha（D3DImage 要求预乘），
    /// 写入 A8R8G8B8 RenderTarget，由 D3DImage 门面显示。</para>
    /// </summary>
    /// <remarks>
    /// 线程安全级别：Render 可在任意线程调用（内部 lock (D3D9Shared.DeviceLock)）。
    /// 渲染会临时切换设备 RT/纹理阶段状态；本项目其它渲染器（StretchRectangle/ColorFill 路径）
    /// 不依赖设备当前管线状态，互不影响。
    /// </remarks>
    public sealed class HapDxt9Renderer : D3D9RendererBase
    {
        /// <inheritdoc />
        public override FrameKind FrameKind => FrameKind.HapDxt;

        private Texture _dxtTexture;
        private bool _dxtTextureIsDxt1;
        private readonly int _blocksX;
        private readonly int _blocksY;

        public HapDxt9Renderer(int width, int height) : base(width, height)
        {
            if ((width & 3) != 0 || (height & 3) != 0)
                throw new ArgumentOutOfRangeException(nameof(width), $"DXT 纹理尺寸需为 4 的倍数: {width}x{height}");

            _blocksX = width >> 2;
            _blocksY = height >> 2;

            lock (D3D9Shared.DeviceLock)
            {
                CreateD3D9RenderTexture();
            }
        }

        /// <inheritdoc />
        public override void Render(MediaFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Kind != FrameKind.HapDxt)
                throw new NotSupportedException($"{GetType().Name} 只接受 Hap DXT 纹理帧，收到：{frame.Kind}");
            if (frame.Width != Width || frame.Height != Height)
                throw new InvalidOperationException($"帧尺寸不匹配：{frame.Width}x{frame.Height}，渲染器：{Width}x{Height}");

            lock (D3D9Shared.DeviceLock)
            {
                EnsureDxtTexture(frame.IsDxt1);
                UploadDxt(frame.Dxt, frame.IsDxt1);
                DrawQuad();
            }
        }

        /// <summary>按帧的压缩格式惰性创建/重建 DXT 纹理（同一文件格式恒定，仅首帧触发）</summary>
        private void EnsureDxtTexture(bool isDxt1)
        {
            if (_dxtTexture != null && !_dxtTexture.IsDisposed && _dxtTextureIsDxt1 == isDxt1) return;

            _dxtTexture?.Dispose();
            _dxtTexture = new Texture(D3D9Shared.Device, Width, Height, 1,
                Usage.Dynamic, isDxt1 ? Format.Dxt1 : Format.Dxt5, Pool.Default);
            _dxtTextureIsDxt1 = isDxt1;
        }

        /// <summary>整帧 DXT 块数据上传（按块行拷贝，兼容驱动返回的任意 Pitch）</summary>
        private unsafe void UploadDxt(byte[] dxt, bool isDxt1)
        {
            int srcRowBytes = _blocksX * (isDxt1 ? 8 : 16);
            long totalBytes = (long)srcRowBytes * _blocksY;
            if (dxt == null || dxt.Length != totalBytes)
                throw new InvalidOperationException($"DXT 数据大小不符：实际 {dxt?.Length ?? 0}，期望 {totalBytes}。");

            DataRectangle rect = _dxtTexture.LockRectangle(0, LockFlags.Discard);
            try
            {
                fixed (byte* src = dxt)
                {
                    byte* dst = (byte*)rect.DataPointer;
                    if (rect.Pitch == srcRowBytes)
                    {
                        Buffer.MemoryCopy(src, dst, totalBytes, totalBytes);
                    }
                    else
                    {
                        for (int y = 0; y < _blocksY; y++)
                            Buffer.MemoryCopy(src + (long)y * srcRowBytes, dst + (long)y * rect.Pitch, srcRowBytes, srcRowBytes);
                    }
                }
            }
            finally
            {
                _dxtTexture.UnlockRectangle(0);
            }
        }

        /// <summary>全屏 quad 绘制：硬件 BC 解压采样 + 逐像素预乘 alpha → A8R8G8B8 RT</summary>
        private void DrawQuad()
        {
            Device device = D3D9Shared.Device;
            device.SetRenderTarget(0, D3D9RenderTargetSurface);
            device.BeginScene();
            try
            {
                // D3DImage 要求预乘 alpha：RGB = tex.rgb × tex.a（Modulate + AlphaReplicate），A = tex.a
                device.SetTexture(0, _dxtTexture);
                device.SetTextureStageState(0, TextureStage.ColorOperation, TextureOperation.Modulate);
                device.SetTextureStageState(0, TextureStage.ColorArg1, TextureArgument.Texture);
                device.SetTextureStageState(0, TextureStage.ColorArg2, TextureArgument.Texture | TextureArgument.AlphaReplicate);
                device.SetTextureStageState(0, TextureStage.AlphaOperation, TextureOperation.SelectArg1);
                device.SetTextureStageState(0, TextureStage.AlphaArg1, TextureArgument.Texture);

                // 1:1 映射用 Point 滤波（不引入插值），越界采样用 Clamp
                device.SetSamplerState(0, SamplerState.MinFilter, TextureFilter.Point);
                device.SetSamplerState(0, SamplerState.MagFilter, TextureFilter.Point);
                device.SetSamplerState(0, SamplerState.AddressU, TextureAddress.Clamp);
                device.SetSamplerState(0, SamplerState.AddressV, TextureAddress.Clamp);

                device.SetRenderState(RenderState.Lighting, false);
                device.SetRenderState(RenderState.CullMode, Cull.None);
                device.SetRenderState(RenderState.ZEnable, false);

                // 半像素偏移（D3D9 像素中心约定）：屏幕像素中心精确对齐纹素中心
                float w = Width, h = Height;
                var vertices = new[]
                {
                    new TransformedTexturedVertex { X = -0.5f,   Y = -0.5f,   Z = 0f, Rhw = 1f, U = 0f, V = 0f },
                    new TransformedTexturedVertex { X = w-0.5f,  Y = -0.5f,   Z = 0f, Rhw = 1f, U = 1f, V = 0f },
                    new TransformedTexturedVertex { X = -0.5f,   Y = h-0.5f,  Z = 0f, Rhw = 1f, U = 0f, V = 1f },
                    new TransformedTexturedVertex { X = w-0.5f,  Y = h-0.5f,  Z = 0f, Rhw = 1f, U = 1f, V = 1f },
                };
                device.VertexFormat = VertexFormat.PositionRhw | VertexFormat.Texture1;
                device.DrawUserPrimitives(PrimitiveType.TriangleStrip, 2, vertices);
            }
            finally
            {
                device.EndScene();
            }
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            lock (D3D9Shared.DeviceLock)
            {
                try { _dxtTexture?.Dispose(); } finally { _dxtTexture = null; }
                base.Dispose();
            }
        }
    }

    /// <summary>FVF = XyzRhw | Texture1 的预变换纹理顶点</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct TransformedTexturedVertex
    {
        public float X;
        public float Y;
        public float Z;
        public float Rhw;
        public float U;
        public float V;
    }
}
#endif
