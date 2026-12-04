using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SharpDX.Direct3D11;

namespace SpaceCG.Renderer
{
    /// <summary>
    /// D3DImage 渲染器门面（WPF 视频渲染出口）。
    /// <para>按 <see cref="FrameKind"/> + 尺寸选择渲染器：CPU → D3D9ARGBRenderer，
    /// D3D9 图面 → D3D9SurfaceRenderer，D3D11 纹理 → D3D11TextureRenderer。</para>
    /// </summary>
    /// <remarks>
    /// 线程安全：渲染器创建/切换/销毁与帧提交均由 _renderLock 串行；SetBackBuffer 切换到 UI 线程
    /// 异步执行，并用 _boundBackBuffer 做握手，避免 UI 线程在后台缓冲尚未绑定时 AddDirtyRect。
    /// UpdateDisplay 必须在 UI 线程调用。
    /// </remarks>
    public sealed class D3DImageRenderer : IMediaRenderer
    {
        /// <inheritdoc />
        public ImageSource Source => d3DImage;

        /// <inheritdoc />
        public IntPtr BackBuffer
        {
            get
            {
                lock (_renderLock)
                {
                    return pixelRenderer?.BackBuffer ?? IntPtr.Zero;
                }
            }
        }

        private readonly D3DImage d3DImage;
        private readonly object _renderLock = new object();

        private IPixelRenderer pixelRenderer;
        private FrameKind _frameKind;
        private Int32Rect dirtyRect = Int32Rect.Empty;
        private int pixelWidth;
        private int pixelHeight;

        /// <summary>UI 线程已绑定到 D3DImage 的后台缓冲指针（与 _renderLock 内当前指针做握手）</summary>
        private IntPtr _boundBackBuffer;

        private bool _disposed;

        public D3DImageRenderer()
        {
            d3DImage = new D3DImage();
            d3DImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;

            int tier = RenderCapability.Tier >> 16;
            Trace.TraceInformation($"D3DImageRenderer ctor: Tier={tier}, IsFrontBufferAvailable={d3DImage.IsFrontBufferAvailable}");
        }

        private void D3DImage_IsFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            Trace.TraceInformation($"D3DImageRenderer IsFrontBufferAvailable: {d3DImage.IsFrontBufferAvailable}");

            if (d3DImage.IsFrontBufferAvailable)
            {
                IntPtr backBuffer;
                lock (_renderLock)
                {
                    backBuffer = pixelRenderer?.BackBuffer ?? IntPtr.Zero;
                }
                _boundBackBuffer = IntPtr.Zero;
                SetBackBuffer(backBuffer);
            }
            else
            {
                _boundBackBuffer = IntPtr.Zero;
            }
        }

        /// <summary>
        /// 将后台缓冲绑定到 D3DImage（任意线程调用，内部切到 UI 线程；不阻塞调用方）。
        /// </summary>
        private void SetBackBuffer(IntPtr backBuffer)
        {
            Dispatcher dispatcher = Application.Current != null ? Application.Current.Dispatcher : d3DImage.Dispatcher;

            // 已在 UI 线程时同步绑定，避免回调排队期间渲染器被释放导致传入失效 Surface 指针
            if (dispatcher.CheckAccess())
            {
                ApplyBackBuffer(backBuffer);
                return;
            }

            dispatcher.BeginInvoke(new Action(() =>
            {
                IntPtr current;
                lock (_renderLock)
                {
                    current = pixelRenderer?.BackBuffer ?? IntPtr.Zero;
                }

                // 过期的后台缓冲指针（渲染器已切换或已释放）不得再交给 D3DImage
                if (backBuffer != IntPtr.Zero && (backBuffer != current || _disposed)) return;
                ApplyBackBuffer(backBuffer);
            }));
        }

        private void ApplyBackBuffer(IntPtr backBuffer)
        {
            try
            {
                d3DImage.Lock();
                d3DImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, backBuffer);
                d3DImage.Unlock();
                _boundBackBuffer = backBuffer;
            }
            catch (Exception ex)
            {
                _boundBackBuffer = IntPtr.Zero;
                Trace.TraceError($"D3DImageRenderer SetBackBuffer(0x{backBuffer:X}): {ex.Message}");
            }
        }

        /// <summary>
        /// 确保当前渲染器匹配帧类型与尺寸。必须在 lock (_renderLock) 内调用。
        /// </summary>
        private IPixelRenderer EnsureRendererLocked(FrameKind kind, int width, int height, Func<IPixelRenderer> factory)
        {
            if (pixelRenderer != null && _frameKind == kind && pixelWidth == width && pixelHeight == height)
                return pixelRenderer;

            // 类型/尺寸变化：先解绑后台缓冲，再销毁旧渲染器，避免 D3DImage 持有已释放的 Surface
            _boundBackBuffer = IntPtr.Zero;
            SetBackBuffer(IntPtr.Zero);
            pixelRenderer?.Dispose();
            pixelRenderer = null;
            _frameKind = default(FrameKind);

            pixelRenderer = factory();
            _frameKind = kind;
            pixelWidth = width;
            pixelHeight = height;
            dirtyRect = new Int32Rect(0, 0, width, height);

            Trace.WriteLine($"D3DImageRenderer Create: {pixelRenderer.GetType().Name} {kind} {width}x{height}");
            SetBackBuffer(pixelRenderer.BackBuffer);
            return pixelRenderer;
        }

        /// <inheritdoc />
        public void Render(MediaFrame frame)
        {
            if (frame == null) throw new ArgumentNullException(nameof(frame));

            Func<IPixelRenderer> factory;
            switch (frame.Kind)
            {
                case FrameKind.Cpu:
                    factory = () => new D3D9.D3D9ARGBRenderer(frame.Width, frame.Height);
                    break;
                case FrameKind.D3D9Surface:
                    factory = () => new D3D9.D3D9SurfaceRenderer(frame.Width, frame.Height);
                    break;
                case FrameKind.D3D11Texture:
                    factory = () => new D3D11.D3D11TextureRenderer(frame.Width, frame.Height);
                    break;
#if HAP_GPU_RENDER
                case FrameKind.HapDxt:
                    factory = () => new D3D9.HapDxt9Renderer(frame.Width, frame.Height);
                    break;
#endif
                default:
                    throw new NotSupportedException($"未知帧类型：{frame.Kind}");
            }

            lock (_renderLock)
            {
                IPixelRenderer renderer = EnsureRendererLocked(frame.Kind, frame.Width, frame.Height, factory);
                renderer.Render(frame);
            }
        }

        /// <inheritdoc />
        public void RenderColor(Color color)
        {
            lock (_renderLock)
            {
                pixelRenderer?.RenderColor(color);
            }
        }

        /// <inheritdoc />
        public void RenderFrame(int width, int height, IntPtr data, int stride, SharpDX.DXGI.Format format)
        {
            Render(MediaFrame.FromCpu(width, height, data, stride, format));
        }

        /// <inheritdoc />
        public void RenderTexture(Texture2D texture)
        {
            Render(MediaFrame.FromD3D11Texture(texture));
        }

        /// <summary>
        /// 获取当前共享纹理（供 MediaEngine.TransferVideoFrame 等外部管线直接写入）。
        /// 仅当已使用 D3D11 GPU 路径时返回有效值，否则返回 null。
        /// </summary>
        public Texture2D GetSharedTexture()
        {
            lock (_renderLock)
            {
                return (pixelRenderer as D3D11.D3D11TextureRenderer)?.SharedTexture;
            }
        }

        /// <inheritdoc />
        public void UpdateDisplay()
        {
            // D3DImage 只能在 UI 线程 Lock/Unlock
            if (!d3DImage.CheckAccess())
            {
                Trace.TraceWarning("D3DImageRenderer UpdateDisplay: wrong thread!");
                return;
            }
            if (!d3DImage.IsFrontBufferAvailable) return;

            IntPtr currentBackBuffer;
            Int32Rect rect;
            lock (_renderLock)
            {
                currentBackBuffer = pixelRenderer?.BackBuffer ?? IntPtr.Zero;
                rect = dirtyRect;
            }
            if (currentBackBuffer == IntPtr.Zero || rect.Width <= 0 || rect.Height <= 0) return;

            // 后台缓冲尚未在 UI 线程完成绑定：本帧跳过，待下一次 Rendering 回调
            if (_boundBackBuffer != currentBackBuffer)
            {
                SetBackBuffer(currentBackBuffer);
                return;
            }

            try
            {
                d3DImage.Lock();
                d3DImage.AddDirtyRect(rect);
            }
            catch (Exception ex)
            {
                // 后台缓冲失效（设备丢失等）：重新绑定，由下一次 UpdateDisplay 恢复，不递归调用自身
                Trace.TraceError($"D3DImageRenderer UpdateDisplay: {ex.Message}");
                _boundBackBuffer = IntPtr.Zero;
                SetBackBuffer(currentBackBuffer);
            }
            finally
            {
                try { d3DImage.Unlock(); } catch (Exception ex) { Trace.TraceWarning($"D3DImageRenderer Unlock: {ex.Message}"); }
            }
        }

        /// <summary>
        /// 确保 D3D11 共享纹理存在并返回它（供 MediaEngine.TransferVideoFrame 直接写入）。
        /// <para>MF 帧服务器只允许把视频帧传到带 KMT 共享句柄的目标纹理，普通 Default 纹理
        /// 会在首帧后返回 E_INVALIDARG 或写入空内容，因此必须复用渲染器的共享纹理。</para>
        /// </summary>
        public Texture2D EnsureD3D11Renderer(int width, int height)
        {
            lock (_renderLock)
            {
                EnsureRendererLocked(FrameKind.D3D11Texture, width, height, () => new D3D11.D3D11TextureRenderer(width, height));
                return (pixelRenderer as D3D11.D3D11TextureRenderer)?.SharedTexture;
            }
        }

        /// <summary>
        /// 外部管线（MediaEngine 等）直接写入共享纹理后，调用本方法把内容 Blit 到 D3DImage 绑定的独立 RT。
        /// </summary>
        public void CommitSharedTexture()
        {
            lock (_renderLock)
            {
                (pixelRenderer as D3D11.D3D11TextureRenderer)?.BlitSharedToRenderTarget();
            }
        }

        /// <inheritdoc />
        public void ClearRenderer()
        {
            lock (_renderLock)
            {
                _boundBackBuffer = IntPtr.Zero;
                SetBackBuffer(IntPtr.Zero);
                pixelRenderer?.Dispose();
                pixelRenderer = null;
                _frameKind = default(FrameKind);
                pixelWidth = 0;
                pixelHeight = 0;
                dirtyRect = Int32Rect.Empty;
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            _disposed = true;
            d3DImage.IsFrontBufferAvailableChanged -= D3DImage_IsFrontBufferAvailableChanged;
            ClearRenderer();
        }
    }
}
