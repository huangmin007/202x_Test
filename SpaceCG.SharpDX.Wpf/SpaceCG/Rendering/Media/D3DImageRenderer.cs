using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Windows;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using SpaceCG.Rendering.Core;
using System.Windows.Media;
using SpaceCG.Rendering.D3D9;
using SpaceCG.Rendering.D3D11;
using SharpDX.Direct3D11;

namespace SpaceCG.Rendering.Media
{
    /// <summary>把帧渲染到 D3D9 RenderTarget，并作为 WPF ImageSource 呈现。</summary>
    public sealed class D3DImageRenderer : IMediaRenderer
    {
        /// <inheritdoc />
        public ImageSource Source => d3dImage;

        private Int32Rect dirtyRect = Int32Rect.Empty;

        private readonly D3DImage d3dImage;

        private IPixelRenderer pixelRenderer;
        /// <summary>保留字段；当前渲染器选择不受该属性影响。</summary>
        public bool UseD3D11Renderer { get; set; } = false;

        private readonly ConcurrentQueue<MediaFrame> Frames;
        private Core.PixelFormat pixelFormat = Core.PixelFormat.NONE;

        private Task renderTask;
        private CancellationTokenSource cancellationTokenSource;

        /// <summary>
        /// 构造函数
        /// </summary>
        public D3DImageRenderer()
        {
            d3dImage = new D3DImage();
            d3dImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;

            Frames = new ConcurrentQueue<MediaFrame>();
            cancellationTokenSource = new CancellationTokenSource();
            renderTask = Task.Factory.StartNew(() => RenderVideoFrameThread(cancellationTokenSource.Token), TaskCreationOptions.LongRunning);
        }

        private void D3DImage_IsFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            Trace.TraceInformation($"D3DImage IsFrontBufferAvailable: {d3dImage.IsFrontBufferAvailable}");
            if (!d3dImage.IsFrontBufferAvailable || pixelRenderer == null) return;

            SetBackBuffer(pixelRenderer.BackBuffer);
        }
        
        /// <summary>设置 D3DImage 后台缓冲区。</summary>
        /// <param name="backBuffer">D3D9 Surface 指针。</param>
        private void SetBackBuffer(IntPtr backBuffer)
        {
            if (backBuffer == null) backBuffer = IntPtr.Zero;
            
            Action setBackBuffer = () =>
            {
                try
                {
                    d3dImage.Lock();
                    try
                    {
                        d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, backBuffer);
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceError($"SetBackBuffer(0x{backBuffer.ToInt64():X}) 失败: {ex.GetType().Name}: {ex.Message}");
                    }
                    finally
                    {
                        d3dImage.Unlock();
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceError($"SetBackBuffer(0x{backBuffer.ToInt64():X}) 失败: {ex.GetType().Name}: {ex.Message}");
                }
            };

            if (Application.Current != null && !Application.Current.Dispatcher.CheckAccess())
                Application.Current.Dispatcher.Invoke(setBackBuffer);
            else
                setBackBuffer();
        }
        /// <inheritdoc /> 
        public void UpdateDisplay()
        {
            if (d3dImage == null || !d3dImage.IsFrontBufferAvailable) return;
            if (pixelRenderer == null || pixelRenderer.BackBuffer == IntPtr.Zero) return;
            if (dirtyRect.Width <= 1 || dirtyRect.Height <= 1 || pixelRenderer.Format == Core.PixelFormat.NONE) return;
            
            d3dImage.Lock();
            var isException = false;

            try
            {
                d3dImage.AddDirtyRect(dirtyRect);
            }
            catch (Exception ex)
            {
                isException = true;
                Trace.WriteLine($"UpdateDisplay Exception Message: {ex.Message}");
            }
            finally
            {
                d3dImage.Unlock();
            }

            // 重新设置后台缓冲，并更新显示
            if (isException)
            {
                SetBackBuffer(pixelRenderer.BackBuffer);
                //UpdateDisplay();
            }
        }

        /// <inheritdoc /> 
        public void RenderColor(Color color) => pixelRenderer?.RenderColor(color);

        /// <inheritdoc /> 
        public void RenderFrame(MediaFrame frame) => Frames.Enqueue(frame);

        /// <summary>消费帧队列并按格式切换渲染器。</summary>
        private void RenderVideoFrameThread(CancellationToken cancellationToken)
        {
            while (true)
            {
                if (cancellationToken == null || cancellationToken.IsCancellationRequested) break;

                if (Frames.IsEmpty || !Frames.TryDequeue(out var frame))
                {
                    Thread.Sleep(2);
                    continue;
                }

                if (pixelRenderer == null || frame.Width != dirtyRect.Width || frame.Height != dirtyRect.Height || frame.Format != pixelFormat)
                {
                    pixelRenderer?.Dispose();
                    pixelRenderer = null;
                    Trace.WriteLine($"pixelRenderer Dispose");

                    switch (frame.Format)
                    {
                        case Core.PixelFormat.DXVA2_VLD:
                            pixelRenderer = new D3D9SurfaceRenderer(frame.Width, frame.Height);
                            break;

                        case Core.PixelFormat.D3D11:
                            pixelRenderer = new D3D11SurfaceRenderer(frame.Width, frame.Height);
                            break;

                        case Core.PixelFormat.NV12:
                            pixelRenderer = new D3D11NV12Renderer(frame.Width, frame.Height);
                            break;

                        case Core.PixelFormat.BGRA:
                            // BGRA8 纹理无需色彩转换，直接复制进共享纹理。
                            pixelRenderer = new D3D11BGRASurfaceRenderer(frame.Width, frame.Height);
                            break;
                    }

                    Trace.WriteLine($"PixelRenderer Create: {pixelRenderer?.GetType().Name}");

                    dirtyRect.Width = frame.Width;
                    dirtyRect.Height = frame.Height;
                    pixelFormat = frame.Format;
                    SetBackBuffer(pixelRenderer.BackBuffer);
                }

                try
                {
                    if (pixelRenderer != null)
                    {
                        pixelRenderer.RenderFrame(frame);
                        if (frame.Sequence == 0) SetBackBuffer(pixelRenderer.BackBuffer);
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"D3DImageRenderer RenderVideoFrame Exception: {ex.Message}");
                }
                finally
                {
                    frame?.Dispose();
                }
            }
            ClearRenderer();
        }

        /// <inheritdoc /> 
        public void ClearRenderer()
        {
            while (!Frames.IsEmpty)
            {
                if (Frames.TryDequeue(out var frame) && frame is IDisposable resource)
                    resource.Dispose();
            }

            dirtyRect = Int32Rect.Empty;
            pixelFormat = Core.PixelFormat.NONE;

            SetBackBuffer(IntPtr.Zero);

            pixelRenderer?.Dispose();
            pixelRenderer = null;
        }

        /// <inheritdoc /> 
        public void Dispose()
        {
            try { cancellationTokenSource?.Cancel(); } catch { }
            try { renderTask?.Wait(200); renderTask?.Dispose(); } finally { renderTask = null; }
            try { cancellationTokenSource?.Dispose(); } finally { cancellationTokenSource = null; }

            ClearRenderer();
        }
    }
}
