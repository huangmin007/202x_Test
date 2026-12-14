using System;
using System.Diagnostics;
using System.Windows.Media;
using SharpDX.Mathematics.Interop;
using SpaceCG.MediaFoundation.Rendering.Devices;
using D3D9 = SharpDX.Direct3D9;

namespace SpaceCG.MediaFoundation.Rendering.Renderers
{
    /// <summary>
    /// D3D9 渲染器基类：在设备对上创建 A8R8G8B8 RenderTarget 纹理，并把 Level0 Surface 作为 D3DImage 后台缓冲。
    /// <para>RenderTarget（Pool.Default 纹理）不能被 CPU Lock；CPU 写入须经 SystemMem staging + UpdateSurface，由子类负责。</para>
    /// </summary>
    public abstract class D3D9RenderTargetBase : IFrameRenderer
    {
        private bool _disposed;

        /// <summary>关联的设备对（渲染层内部持有，不负责其释放）。</summary>
        protected RenderDevicePair Devices { get; }
        /// <inheritdoc />
        public int Width { get; }
        /// <inheritdoc />
        public int Height { get; }
        /// <inheritdoc />
        public PixelFormat Format { get; }
        /// <summary>本渲染目标纹理。</summary>
        protected D3D9.Texture RenderTarget { get; private set; }

        /// <summary>本渲染目标 Surface（Level 0）。</summary>
        protected D3D9.Surface RenderSurface { get; private set; }

        /// <inheritdoc />
        public IntPtr BackBuffer => !_disposed && RenderSurface != null && !RenderSurface.IsDisposed ? RenderSurface.NativePointer : IntPtr.Zero;

        /// <inheritdoc />
        public bool IsBackBufferReady => BackBuffer != IntPtr.Zero;

        protected D3D9RenderTargetBase(RenderDevicePair devices, int width, int height, PixelFormat format)
        {
            if (devices == null) throw new ArgumentNullException(nameof(devices));
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));

            Devices = devices;
            Width = width;
            Height = height;
            Format = format;

            RenderTarget = new D3D9.Texture(Devices.Device9, width, height, 1, D3D9.Usage.RenderTarget, D3D9.Format.A8R8G8B8, D3D9.Pool.Default);
            RenderSurface = RenderTarget.GetSurfaceLevel(0);
        }

        /// <inheritdoc />
        public void RenderColor(Color color)
        {
            if (_disposed) return;
            lock (Devices.SyncRoot)
            {
                Devices.Device9.ColorFill(RenderSurface, new RawColorBGRA(color.B, color.G, color.R, color.A));
            }
        }

        /// <inheritdoc />
        public abstract void RenderFrame(MediaFrame frame);

        // 截帧专用 SystemMemory staging（延迟创建，供 CopyBackBufferTo 复用）
        private D3D9.Texture _captureTexture;
        private D3D9.Surface _captureSurface;

        /// <inheritdoc />
        public unsafe void CopyBackBufferTo(IntPtr dest, int destStride)
        {
            if (_disposed || RenderSurface == null || RenderSurface.IsDisposed)
                throw new InvalidOperationException("RenderTarget 尚未就绪或已释放，无法截帧。");
            if (dest == IntPtr.Zero) throw new ArgumentNullException(nameof(dest));
            if (destStride < Width * 4) throw new ArgumentException("目标步幅不足以容纳一行 BGRA 像素。", nameof(destStride));

            lock (Devices.SyncRoot)
            {
                if (_captureSurface == null || _captureSurface.IsDisposed)
                {
                    _captureTexture = new D3D9.Texture(
                        Devices.Device9, Width, Height, 1,
                        D3D9.Usage.None, D3D9.Format.A8R8G8B8, D3D9.Pool.SystemMemory);
                    _captureSurface = _captureTexture.GetSurfaceLevel(0);
                }

                // RT(Pool.Default, 不可 Lock) -> SystemMem surface（格式/尺寸必须一致）
                Devices.Device9.GetRenderTargetData(RenderSurface, _captureSurface);

                var locked = _captureSurface.LockRectangle(D3D9.LockFlags.ReadOnly);
                try
                {
                    byte* src = (byte*)locked.DataPointer;
                    byte* dst = (byte*)dest;
                    int srcPitch = locked.Pitch;
                    for (int y = 0; y < Height; y++)
                        NativeMethods.MFCopyImage(dst + y * destStride, destStride,
                            src + y * srcPitch, srcPitch, Width * 4, 1);
                }
                finally
                {
                    _captureSurface.UnlockRectangle();
                }
            }
        }

        /// <summary>校验帧尺寸与格式；不匹配抛异常。</summary>
        protected void EnsureFrame(MediaFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.IsDisposed) throw new ObjectDisposedException(nameof(MediaFrame));
            if (frame.Width != Width || frame.Height != Height)
                throw new InvalidOperationException($"帧尺寸 {frame.Width}x{frame.Height} 与渲染目标 {Width}x{Height} 不匹配。");
            if (frame.Format != Format)
                throw new InvalidOperationException($"帧格式 {frame.Format} 与渲染器格式 {Format} 不匹配。");
        }

        public virtual void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            lock (Devices.SyncRoot)
            {
                try { _captureSurface?.Dispose(); } catch { } finally { _captureSurface = null; }
                try { _captureTexture?.Dispose(); } catch { } finally { _captureTexture = null; }
            }
            try { RenderSurface?.Dispose(); } catch { } finally { RenderSurface = null; }
            try { RenderTarget?.Dispose(); } catch { } finally { RenderTarget = null; }
        }
    }
}
