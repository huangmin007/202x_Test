using System;
using SharpDX;
using SharpDX.Direct3D9;

namespace SpaceCG.Renderer.D3D9
{
    /// <summary>
    /// D3D9 GPU 图面帧渲染器：把同设备的 IDirect3DSurface9（如 DXVA2 解码表面）
    /// 经 StretchRectangle GPU 拷贝进 RenderTarget，再由 D3DImage 显示。
    /// <para>全程不经过 CPU 内存，是 D3D9 侧的基本 GPU 帧路径。</para>
    /// </summary>
    /// <remarks>线程安全级别：Render 可在任意工作线程调用（内部 lock (D3D9Shared.DeviceLock)）。</remarks>
    public sealed class D3D9SurfaceRenderer : D3D9RendererBase
    {
        public D3D9SurfaceRenderer(int width, int height) : base(width, height)
        {
            lock (D3D9Shared.DeviceLock)
            {
                CreateD3D9RenderTexture();
            }
        }

        /// <inheritdoc />
        public override FrameKind FrameKind => FrameKind.D3D9Surface;

        /// <inheritdoc />
        public override void Render(MediaFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Kind != FrameKind.D3D9Surface)
                throw new NotSupportedException($"{GetType().Name} 只接受 D3D9 GPU 图面帧，收到：{frame.Kind}");
            if (frame.Width != Width || frame.Height != Height)
                throw new InvalidOperationException($"帧尺寸不匹配：{frame.Width}x{frame.Height}，渲染器：{Width}x{Height}");

            Surface source = frame.Surface9;
            if (source == null || source.IsDisposed) throw new ArgumentException("GPU 图面已释放。", nameof(frame));
            if (source.Device.NativePointer != D3D9Shared.Device.NativePointer)
                throw new ArgumentException("图面不属于 D3D9Shared.Device，StretchRectangle 跨设备调用非法。", nameof(frame));

            lock (D3D9Shared.DeviceLock)
            {
                Surface target = D3D9RenderTargetSurface;
                if (target == null || target.IsDisposed) return;

                // 同尺寸 A8R8G8B8 拷贝，None 不要求驱动支持滤波能力
                source.Device.StretchRectangle(source, target, TextureFilter.None);
            }
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            lock (D3D9Shared.DeviceLock)
            {
                base.Dispose();
            }
        }
    }
}
