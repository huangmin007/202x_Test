using System;
using System.Windows.Media;
using SharpDX.Direct3D9;
using SharpDX.Mathematics.Interop;
using SpaceCG.Rendering.Core;
using SpaceCG.Rendering.Devices;
using Color = System.Windows.Media.Color;

namespace SpaceCG.Rendering.D3D9
{
    /// <summary>
    /// D3D9 渲染器基类，持有 A8R8G8B8 RenderTarget 供 WPF D3DImage 使用。
    /// </summary>
    /// <remarks>
    /// 所有 D3D9 设备操作必须持有 <see cref="D3D9SharedDevice.DeviceLock"/>。
    /// </remarks>
    public abstract class D3D9RendererBase : IPixelRenderer, IDisposable
    {
        private volatile bool _disposed;
        /// <summary>是否已释放。</summary>
        public bool IsDisposed => _disposed;

        /// <summary>当前渲染器接受的帧形态。</summary>
        public abstract FrameKind FrameKind { get; }

        /// <summary>当前渲染目标宽度。</summary>
        public int Width { get; }

        /// <summary>当前渲染目标高度。</summary>
        public int Height { get; }

        /// <summary>D3DImage 使用的后台缓冲区指针。</summary>
        public IntPtr BackBuffer => D3D9RenderTargetSurface != null && !D3D9RenderTargetSurface.IsDisposed ? D3D9RenderTargetSurface.NativePointer : IntPtr.Zero;

        /// <summary>当前设备上下文。</summary>
        protected DeviceContext Context { get; }

        /// <summary>D3D9 共享设备。</summary>
        protected D3D9SharedDevice D3D9 => Context.D3D9;

        /// <summary>D3D9 RenderTarget 纹理。</summary>
        protected Texture D3D9RenderTargetTexture { get; private set; }

        /// <summary>D3D9 RenderTarget Surface。</summary>
        protected Surface D3D9RenderTargetSurface { get; private set; }

        /// <summary>创建 D3D9 渲染器基类。</summary>
        protected D3D9RendererBase(DeviceContext deviceContext, int width, int height)
        {
            Context = deviceContext ?? throw new ArgumentNullException(nameof(deviceContext));

            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));

            Width = width;
            Height = height;

            CreateRenderTarget();
        }

        /// <summary>创建 D3D9 RenderTarget。</summary>
        protected void CreateRenderTarget()
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);

            lock (D3D9.DeviceLock)
            {
                DisposeRenderTargetCore();

                D3D9RenderTargetTexture = new Texture(D3D9.Device, Width, Height, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default);
                D3D9RenderTargetSurface = D3D9RenderTargetTexture.GetSurfaceLevel(0);
            }
        }

        /// <summary>释放 D3D9 RenderTarget。</summary>
        protected void DisposeRenderTarget()
        {
            lock (D3D9.DeviceLock)
            {
                DisposeRenderTargetCore();
            }
        }
        private void DisposeRenderTargetCore()
        {
            try { D3D9RenderTargetSurface?.Dispose(); } finally { D3D9RenderTargetSurface = null; }
            try { D3D9RenderTargetTexture?.Dispose(); } finally { D3D9RenderTargetTexture = null; }
        }

        /// <summary>判断当前渲染器是否可以渲染指定帧。</summary>
        public virtual bool CanRender(FrameView frame)
        {
            return frame != null && frame.Kind == FrameKind && frame.Width == Width && frame.Height == Height;
        }

        /// <summary>渲染一帧。</summary>
        public abstract void Render(FrameView frame);

        /// <summary>用纯色填充当前渲染目标。</summary>
        public virtual void RenderColor(Color color)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);

            lock (D3D9.DeviceLock)
            {
                Surface surface = D3D9RenderTargetSurface;
                if (surface == null || surface.IsDisposed) return;

                surface.Device.ColorFill(surface, new RawColorBGRA(color.B, color.G, color.R, color.A));
            }
        }

        /// <summary>清空当前渲染目标。</summary>
        public virtual void Clear()
        {
            RenderColor(Colors.Transparent);
        }

        /// <summary>释放渲染目标。</summary>
        public virtual void Dispose()
        {
            lock (D3D9.DeviceLock)
            {
                if (_disposed) return;
                DisposeRenderTargetCore();
                _disposed = true;
            }
        }

        /// <summary>把 CPU 像素行复制到已锁定的 D3D9 Surface。</summary>
        protected static unsafe void CopyPixelsToLockedSurface(IntPtr lockedPointer, int dstPitch, IntPtr source, int srcStride, int width, int height, int bytesPerPixel)
        {
            if (lockedPointer == IntPtr.Zero) throw new ArgumentException("目标指针不能为零。", nameof(lockedPointer));
            if (source == IntPtr.Zero) throw new ArgumentException("源指针不能为零。", nameof(source));
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (bytesPerPixel <= 0) throw new ArgumentOutOfRangeException(nameof(bytesPerPixel));

            int lineBytes = checked(width * bytesPerPixel);
            int absStride = srcStride == 0 ? lineBytes : Math.Abs(srcStride);
            if (absStride < lineBytes || dstPitch < lineBytes)
                throw new InvalidOperationException($"Stride 不足：srcStride={srcStride}, dstPitch={dstPitch}, lineBytes={lineBytes}。");

            int hr = NativeMethods.MFCopyImage((byte*)lockedPointer, dstPitch, (byte*)source, srcStride, lineBytes, height);
            if (hr == 0) return;

            byte* dst = (byte*)lockedPointer;
            byte* src = (byte*)source;
            bool bottomUp = srcStride < 0;

            for (int y = 0; y < height; y++)
            {
                byte* srcRow = bottomUp ? src + (height - 1 - y) * absStride : src + y * absStride;
                Buffer.MemoryCopy(srcRow, dst + y * dstPitch, lineBytes, lineBytes);
            }
        }

    }
}
