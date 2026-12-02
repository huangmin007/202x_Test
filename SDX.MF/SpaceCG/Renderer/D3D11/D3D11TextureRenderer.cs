using System;
using System.Diagnostics;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;

namespace SpaceCG.Renderer.D3D11
{
    /// <summary>
    /// D3D11 GPU 纹理渲染器：把同设备的 BGRA Texture2D 拷贝进共享纹理（零 CPU 拷贝路径）。
    /// <para>同时保留 CPU 内存帧 → Staging → 共享纹理的低频测试路径。</para>
    /// </summary>
    /// <remarks>线程安全级别：Render 可在任意工作线程调用（所有 ImmediateContext 操作均持 ContextLock）。</remarks>
    public sealed class D3D11TextureRenderer : D3D11RendererBase
    {
        private bool _disposed;

        public D3D11TextureRenderer(int width, int height) : base(width, height)
        {
            CreateD3D11SharedTexture();
        }

        /// <inheritdoc />
        public override FrameKind FrameKind => FrameKind.D3D11Texture;

        /// <summary>D3D11 BGRA 共享纹理（MediaEngine.TransferVideoFrame 等外部管线可直接写入的目标纹理）</summary>
        public Texture2D SharedTexture => D3D11BGRASharedTexture;

        /// <inheritdoc />
        public override void Render(MediaFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            Trace.WriteLine($"D3D11 Frame Kind:{frame.Kind}");

            switch (frame.Kind)
            {
                case FrameKind.D3D11Texture:
                    RenderTextureCore(frame.Texture11);
                    break;

                case FrameKind.Cpu:
                    RenderCpuCore(frame);
                    break;

                default:
                    throw new NotSupportedException($"{GetType().Name} 不接受 {frame.Kind}，请使用对应渲染器。");
            }
        }

        /// <summary>直接渲染 D3D11 纹理帧（兼容旧调用方式）</summary>
        public void RenderTexture(Texture2D texture)
        {
            Render(MediaFrame.FromD3D11Texture(texture));
        }

        /// <summary>直接渲染 CPU BGRA 帧（兼容旧调用方式）</summary>
        public void RenderFrame(IntPtr data, int stride)
        {
            Render(MediaFrame.FromBgra32(Width, Height, data, stride));
        }

        private void RenderTextureCore(Texture2D texture)
        {
            if (_disposed || D3D11BGRASharedTexture == null || D3D11BGRASharedTexture.IsDisposed) return;
            if (texture == null || texture.IsDisposed) throw new ArgumentNullException(nameof(texture));

            Texture2DDescription desc = texture.Description;
            if (desc.Format != Format.B8G8R8A8_UNorm)
                throw new InvalidOperationException($"仅支持 B8G8R8A8_UNorm 输入纹理，当前：{desc.Format}");
            if (desc.Width != Width || desc.Height != Height)
                throw new InvalidOperationException($"纹理尺寸不匹配：{desc.Width}x{desc.Height}，渲染器：{Width}x{Height}");

            lock (D3D11Shared.ContextLock)
            {
                if (texture != D3D11BGRASharedTexture)
                {
                    // GPU 侧整帧拷贝（同设备同格式同尺寸 → CopyResource 单指令完成）
                    // SharpDX 托管签名为 CopyResource(source, destination)
                    DeviceContext context = D3D11Shared.Device.ImmediateContext;
                    context.CopyResource(texture, D3D11BGRASharedTexture);
                }
                // 提交命令：保证 D3D9 侧读取共享纹理时数据已就绪
                D3D11Shared.Device.ImmediateContext.Flush();
            }

            // 把共享纹理内容同步到独立 RenderTarget（D3DImage 实际绑定的是它）
            BlitSharedToRenderTarget();
        }

        private unsafe void RenderCpuCore(MediaFrame frame)
        {
            if (_disposed || D3D11BGRASharedTexture == null || D3D11BGRASharedTexture.IsDisposed) return;
            if (frame.Width != Width || frame.Height != Height)
                throw new InvalidOperationException($"帧尺寸不匹配：{frame.Width}x{frame.Height}，渲染器：{Width}x{Height}");

            var stagingDesc = new Texture2DDescription
            {
                Width = Width,
                Height = Height,
                Format = Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CpuAccessFlags = CpuAccessFlags.Write,
                SampleDescription = new SampleDescription(1, 0),
            };

            // Map/Unmap 与 CopyResource 同属 ImmediateContext，必须一并加锁
            lock (D3D11Shared.ContextLock)
            {
                using (Texture2D staging = new Texture2D(D3D11Shared.Device, stagingDesc))
                {
                    DeviceContext context = D3D11Shared.Device.ImmediateContext;
                    DataBox box = context.MapSubresource(staging, 0, MapMode.Write, SharpDX.Direct3D11.MapFlags.None);
                    try
                    {
                        bool bottomUp = frame.Stride < 0;
                        int absStride = Math.Abs(frame.Stride);
                        int lineBytes = Width * 4;
                        byte* src = (byte*)frame.Data;
                        byte* dst = (byte*)box.DataPointer;

                        for (int y = 0; y < Height; y++)
                        {
                            byte* srcRow = bottomUp ? src + (Height - 1 - y) * absStride : src + y * absStride;
                            System.Buffer.MemoryCopy(srcRow, dst + y * box.RowPitch, lineBytes, lineBytes);
                        }
                    }
                    finally
                    {
                        context.UnmapSubresource(staging, 0);
                    }

                    context.CopyResource(staging, D3D11BGRASharedTexture);
                    context.Flush();
                }
            }

            BlitSharedToRenderTarget();
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            lock (D3D11Shared.ContextLock)
            {
                _disposed = true;
                base.Dispose();
            }
        }
    }
}
