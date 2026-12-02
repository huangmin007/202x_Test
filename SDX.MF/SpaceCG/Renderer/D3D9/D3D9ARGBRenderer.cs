using System;
using System.Diagnostics;
using SharpDX;
using SharpDX.Direct3D9;

namespace SpaceCG.Renderer.D3D9
{
    /// <summary>
    /// D3D9 BGRA32（A8R8G8B8）CPU 内存帧渲染器。
    /// <para>路径：系统内存 Surface（UpdateSurface 上传）→ RenderTarget 纹理 → D3DImage。</para>
    /// </summary>
    /// <remarks>线程安全级别：Render 可在任意工作线程调用（内部 lock (D3D9Shared.DeviceLock)）。</remarks>
    public sealed class D3D9ARGBRenderer : D3D9RendererBase
    {
        private const int BytesPerPixel = 4;

        /// <summary>A8R8G8B8 系统内存暂存 Surface（UpdateSurface 的源）</summary>
        private Surface _sysmemSurface;

        public D3D9ARGBRenderer(int width, int height) : base(width, height)
        {
            lock (D3D9Shared.DeviceLock)
            {
                CreateD3D9RenderTexture();

                // UpdateSurface 要求源为 SystemMemory 的 OffscreenPlain 表面，且尺寸与目标一致
                _sysmemSurface = Surface.CreateOffscreenPlainEx(D3D9Shared.Device, Width, Height,
                    Format.A8R8G8B8, Pool.SystemMemory, Usage.None);
            }
        }

        /// <inheritdoc />
        public override FrameKind FrameKind => FrameKind.Cpu;

        /// <inheritdoc />
        public override void Render(MediaFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Kind != FrameKind.Cpu)
                throw new NotSupportedException($"{GetType().Name} 只接受 CPU 帧，收到：{frame.Kind}");
            if (frame.Width != Width || frame.Height != Height)
                throw new InvalidOperationException($"帧尺寸不匹配：{frame.Width}x{frame.Height}，渲染器：{Width}x{Height}");
            if (frame.Format != SharpDX.DXGI.Format.B8G8R8A8_UNorm)
                throw new NotSupportedException($"仅支持 B8G8R8A8_UNorm，收到：{frame.Format}");

            RenderBgra(frame.Data, frame.Stride);
        }

        /// <summary>直接渲染 BGRA32 内存帧（兼容旧调用方式）</summary>
        public void RenderFrame(IntPtr data, int stride)
        {
            Render(MediaFrame.FromBgra32(Width, Height, data, stride));
        }

        private unsafe void RenderBgra(IntPtr data, int stride)
        {
            lock (D3D9Shared.DeviceLock)
            {
                Surface sysmem = _sysmemSurface;
                Surface target = D3D9RenderTargetSurface;
                if (sysmem == null || sysmem.IsDisposed || target == null || target.IsDisposed) return;

                Stopwatch.Restart();

                // ① CPU 数据 → 系统内存 Surface
                DataRectangle rect = sysmem.LockRectangle(LockFlags.None);
                try
                {
                    CopyPixelsToLockedSurface(rect.DataPointer, rect.Pitch, data, stride, Width, Height, BytesPerPixel);
                }
                finally
                {
                    sysmem.UnlockRectangle();
                }

                // ② 系统内存 Surface → RenderTarget Surface（同尺寸同格式，驱动内快速路径）
                D3D9Shared.Device.UpdateSurface(sysmem, target);

                Stopwatch.Stop();
                if (Stopwatch.ElapsedMilliseconds > 10)
                    Trace.TraceWarning($"D3D9ARGBRenderer Render slow: {Stopwatch.ElapsedMilliseconds}ms ({Width}x{Height})");
            }
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            lock (D3D9Shared.DeviceLock)
            {
                base.Dispose();
                try { _sysmemSurface?.Dispose(); } finally { _sysmemSurface = null; }
            }
        }
    }
}
