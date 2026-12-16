using System;
using System.Diagnostics;
using SharpDX.Direct3D9;
using SharpDX.Mathematics.Interop;
using SpaceCG.Extensions;
using SpaceCG.Media;
using SpaceCG.Rendering;
using Color = System.Windows.Media.Color;

namespace SpaceCG.Rendering.D3D9
{
    /// <summary>基于外部 D3D9 设备创建并持有供 D3DImage 使用的 A8R8G8B8 RenderTarget。</summary>
    public abstract class D3D9RendererBase : IPixelRenderer, IDisposable
    {
        private volatile bool _disposed;

        /// <summary>是否已释放。</summary>
        public bool IsDisposed => _disposed;

        /// <summary>渲染目标宽度，单位为像素。</summary>
        public int Width { get; }

        /// <summary>渲染目标高度，单位为像素。</summary>
        public int Height { get; }

        /// <summary>渲染目标的像素格式；<see cref="RenderFrame"/> 按此校验输入帧。</summary>
        public PixelFormat Format { get; }

        private Texture _d3d9Texture;
        private Surface _d3d9Surface;

        /// <summary>D3D9 A8R8G8B8 RenderTarget Surface（Level 0），D3DImage 的后台缓冲来源；创建前为 null。</summary>
        protected Surface D3D9RenderTargetSurface => _d3d9Surface;

        /// <summary>D3DImage 后台缓冲指针；RT 未创建或已释放时返回 <see cref="IntPtr.Zero"/>，不得缓存。</summary>
        public IntPtr BackBuffer => _d3d9Surface != null && !_d3d9Surface.IsDisposed ? _d3d9Surface.NativePointer : IntPtr.Zero;

        /// <summary>创建渲染器；设备与 RenderTarget 由子类后续创建。</summary>
        /// <param name="width">渲染目标宽度，单位为像素。</param>
        /// <param name="height">渲染目标高度，单位为像素。</param>
        /// <param name="pixelFormat">渲染目标像素格式。</param>
        protected D3D9RendererBase(int width, int height, PixelFormat pixelFormat)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));

            Width = width;
            Height = height;
            Format = pixelFormat;
        }

        /// <summary>创建 RenderTarget 纹理及其 Level 0 Surface。</summary>
        /// <param name="device">用于创建纹理的 D3D9 设备。</param>
        /// <param name="sharedHandle">共享句柄；为零时创建独立纹理，非零时按该句柄创建共享纹理。</param>
        protected void CreateD3D9RenderTargetTexture(Device device, ref IntPtr sharedHandle)
        {
            if (device == null || device.IsDisposed) throw new ArgumentNullException(nameof(device));

            if (_d3d9Texture != null && !_d3d9Texture.IsDisposed)
            {
                Trace.TraceWarning($"请勿重复创建 D3D9 RenderTarget Texture.");
                return;
            }

            try { _d3d9Texture?.Dispose(); } finally { _d3d9Texture = null; }
            try { _d3d9Surface?.Dispose(); } finally { _d3d9Surface = null; }

            if (sharedHandle == null || sharedHandle == IntPtr.Zero)
                _d3d9Texture = new Texture(device, Width, Height, 1, Usage.RenderTarget, SharpDX.Direct3D9.Format.A8R8G8B8, Pool.Default);
            else
                _d3d9Texture = new Texture(device, Width, Height, 1, Usage.RenderTarget, SharpDX.Direct3D9.Format.A8R8G8B8, Pool.Default, ref sharedHandle);

            _d3d9Surface = _d3d9Texture.GetSurfaceLevel(0);

            Trace.WriteLine($"D3D9 Dveice Luid:0x{DxResourceExtensions.GetAdapterLuid(_d3d9Surface.Device):X2}");
        }
       
        /// <summary>用 WPF 测试 <see cref="Color"/> 填充当前 RenderTarget。</summary>
        public void RenderColor(Color color)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);

            if (_d3d9Surface == null || _d3d9Surface.IsDisposed)
            {
                throw new ObjectDisposedException(nameof(_d3d9Surface));
            }

            Surface surface = _d3d9Surface;
            surface.Device.ColorFill(surface, new RawColorBGRA(color.B, color.G, color.R, color.A));
        }

        /// <summary>校验帧尺寸与格式，并确认 RenderTarget 可用；实际绘制由子类重写实现。</summary>
        /// <param name="frame">待渲染帧。</param>
        public virtual void RenderFrame(MediaFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            if (frame.Width != Width || frame.Height != Height || frame.Format != Format)
            {
                Trace.TraceWarning($"D3D9Renderer RenderFrame {frame.Width}x{frame.Height} {frame.Format}");
                throw new InvalidOperationException("Frame size or format not match.");
            }

            if (_d3d9Surface == null || _d3d9Surface.IsDisposed)
            {
                throw new ObjectDisposedException(nameof(_d3d9Surface));
            }
        }

        /// <inheritdoc />
        /// <remarks>仅释放本类创建的 RenderTarget 资源，不释放外部传入的 D3D9 设备。</remarks>
        public virtual void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { _d3d9Texture?.Dispose(); } finally { _d3d9Texture = null; }
            try { _d3d9Surface?.Dispose(); } finally { _d3d9Surface = null; }
        }


    }
}
