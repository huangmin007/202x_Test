using System;
using System.Diagnostics;
using SharpDX;
using SharpDX.Direct3D9;
using SharpDX.Mathematics.Interop;
using SpaceCG.Rendering.Core;
using Color = System.Windows.Media.Color;

namespace SpaceCG.Rendering.D3D9
{
    /// <summary>自行创建 D3D9 设备，并持有供 D3DImage 使用的 A8R8G8B8 RenderTarget。</summary>
    public abstract class D3D9RendererBase : IPixelRenderer, IDisposable
    {
        private volatile bool _disposed;

        /// <summary>是否已释放。</summary>
        public bool IsDisposed => _disposed;

        /// <summary>当前 RenderTarget 宽度，单位为像素。</summary>
        public int Width { get; }

        /// <summary>当前 RenderTarget 高度，单位为像素。</summary>
        public int Height { get; }

        /// <summary>当前帧像素格式。</summary>
        public PixelFormat Format { get; }

        /// <summary>D3D9 A8R8G8B8 RenderTarget 纹理。</summary>
        protected Texture D3D9RenderTargetTexture { get; private set; }

        /// <summary>D3D9 RenderTarget Surface（Level 0），也是 D3DImage 的后台缓冲区来源。</summary>
        protected Surface D3D9RenderTargetSurface { get; private set; }

        /// <summary>D3DImage 后台缓冲指针；RT 重建或释放后失效，不得缓存。</summary>
        public IntPtr BackBuffer => D3D9RenderTargetSurface != null && !D3D9RenderTargetSurface.IsDisposed ? D3D9RenderTargetSurface.NativePointer : IntPtr.Zero;

        private DeviceEx _deviceEx;
        private Direct3DEx _direct3DEx;

        /// <summary> 设备的适配器索引 </summary> 
        public int AdapterIndex { get; private set; } = -1;

        /// <summary>创建 D3D9 渲染器基类。</summary>
        protected D3D9RendererBase(int width, int height, PixelFormat format)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));

            Width = width;
            Height = height;
            Format = format;
        }

        #region Create D3D9 Device & Render Texture        
        /// <summary>创建 D3D9 设备。</summary>
        protected void CreateD3D9Device(int adapterIndex)
        {
            if (_direct3DEx != null || _deviceEx != null)
            {
                Trace.TraceWarning($"请勿重复创建 D3D9 Device。");
                return;
            }

            var adapterCount = -1;
            using (var direct3DEx = new Direct3DEx())
                adapterCount = direct3DEx.AdapterCount;
            
            if (adapterIndex < 0 || adapterIndex >= adapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            _direct3DEx = new Direct3DEx();
            var displayMode = _direct3DEx.GetAdapterDisplayMode(adapterIndex);

            var parameters = new PresentParameters
            {
                Windowed = true,
                DeviceWindowHandle = NativeMethods.GetDesktopWindow(),
                SwapEffect = SwapEffect.Discard,
                PresentFlags = PresentFlags.Video,
                PresentationInterval = PresentInterval.Immediate,
                EnableAutoDepthStencil = false,
                BackBufferCount = 1,
                BackBufferWidth = displayMode.Width,
                BackBufferHeight = displayMode.Height,
                BackBufferFormat = displayMode.Format,
            };
            var flags = CreateFlags.Multithreaded | CreateFlags.FpuPreserve;
            try
            {
                _deviceEx = new DeviceEx(_direct3DEx, adapterIndex, DeviceType.Hardware, IntPtr.Zero, flags | CreateFlags.HardwareVertexProcessing, parameters);
            }
            catch (SharpDXException ex)
            {
                Trace.TraceWarning($"D3D9 Device hardware vertex processing unavailable: {ex.Message}");
                _deviceEx = new DeviceEx(_direct3DEx, adapterIndex, DeviceType.Hardware, IntPtr.Zero, flags | CreateFlags.SoftwareVertexProcessing, parameters);
            }

            Result result = _deviceEx.TestCooperativeLevel();
            if (result.Failure)
                throw new InvalidOperationException($"D3D9 设备协作级别异常：{result}");

            AdapterIndex = adapterIndex;
        }
        /// <summary>在自有设备上创建 RenderTarget。</summary>
        protected void CreateD3D9RenderTexture() => CreateD3D9RenderTexture(_deviceEx);
        
        /// <summary>在指定设备上创建 RenderTarget。</summary>
        protected void CreateD3D9RenderTexture(Device device)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
            if (device == null || device.IsDisposed) throw new ArgumentNullException(nameof(device));

            try { D3D9RenderTargetTexture?.Dispose(); } finally { D3D9RenderTargetTexture = null; }
            try { D3D9RenderTargetSurface?.Dispose(); } finally { D3D9RenderTargetSurface = null; }

            D3D9RenderTargetTexture = new Texture(device, Width, Height, 1, Usage.RenderTarget, SharpDX.Direct3D9.Format.A8R8G8B8, Pool.Default);
            D3D9RenderTargetSurface = D3D9RenderTargetTexture.GetSurfaceLevel(0);
        }

        /// <summary>按适配器 LUID 找到适配器，在自有设备上用共享句柄创建 RenderTarget。</summary>
        protected void CreateD3D9RenderTexture(long adapterLuid, ref IntPtr sharedHandle)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);

            var adapterIndex = -1;
            using (var direct3DEx = new Direct3DEx())
            {
                var adapterCount = direct3DEx.AdapterCount;
                for (var i = 0; i < adapterCount; i++)
                {
                    if (direct3DEx.GetAdapterLuid(i) == adapterLuid)
                    {
                        adapterIndex = i;
                        break;
                    }
                }
            }

            if (adapterIndex < 0) throw new ArgumentOutOfRangeException(nameof(adapterIndex));
            if (sharedHandle == null || sharedHandle == IntPtr.Zero) throw new ArgumentNullException(nameof(sharedHandle));

            CreateD3D9Device(adapterIndex);
            CreateD3D9RenderTexture(_deviceEx, ref sharedHandle);
        }

        /// <summary>创建 RenderTarget 内部实现；sharedHandle 为零时创建独立纹理。</summary>
        private void CreateD3D9RenderTexture(Device device, ref IntPtr sharedHandle)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
            if (device == null || device.IsDisposed) throw new ArgumentNullException(nameof(device));
            if (sharedHandle == null || sharedHandle == IntPtr.Zero) throw new ArgumentNullException(nameof(sharedHandle));

            try { D3D9RenderTargetTexture?.Dispose(); } finally { D3D9RenderTargetTexture = null; }
            try { D3D9RenderTargetSurface?.Dispose(); } finally { D3D9RenderTargetSurface = null; }

            D3D9RenderTargetTexture = new Texture(device, Width, Height, 1, Usage.RenderTarget, SharpDX.Direct3D9.Format.A8R8G8B8, Pool.Default, ref sharedHandle);
            D3D9RenderTargetSurface = D3D9RenderTargetTexture.GetSurfaceLevel(0);
        }
        #endregion

        /// <summary>用 WPF <see cref="Color"/> 填充当前 RenderTarget。</summary>
        public void RenderColor(Color color)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);

            Surface surface = D3D9RenderTargetSurface;
            if (surface == null || surface.IsDisposed) return;

            surface.Device.ColorFill(surface, new RawColorBGRA(color.B, color.G, color.R, color.A));
        }

        /// <summary>渲染一帧到当前 RenderTarget。</summary>
        public virtual void RenderFrame(FrameView frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));
            if (frame.Width != Width || frame.Height != Height || frame.Format != Format)
            {
                Trace.TraceWarning($"D3D9Renderer RenderFrame {frame.Width}x{frame.Height} {frame.Format}");
                throw new InvalidOperationException("Frame size or format not match.");
            }
        }

        /// <inheritdoc /> 
        public virtual void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { D3D9RenderTargetTexture?.Dispose(); } finally { D3D9RenderTargetTexture = null; }
            try { D3D9RenderTargetSurface?.Dispose(); } finally { D3D9RenderTargetSurface = null; }

            try { _deviceEx?.Dispose(); } finally { _deviceEx = null; }
            try { _direct3DEx?.Dispose(); } finally { _direct3DEx = null; }
        }


    }
}
