using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SpaceCG.MediaFoundation.Rendering.Devices;
using SpaceCG.MediaFoundation.Rendering.Renderers;

namespace SpaceCG.MediaFoundation.Rendering
{
    /// <summary>
    /// D3DImage 渲染器门面：持有 WPF D3DImage 显示出口，管理有界帧队列与后台渲染线程。
    /// <para>线程模型：解码线程调用 <see cref="Submit"/> 入队；渲染线程消费帧并写入 RenderTarget；
    /// 所有 D3DImage 操作（SetBackBuffer/Lock/AddDirtyRect/Unlock）严格锁定 UI 线程。</para>
    /// <para>设备所有权：默认构造自建一对设备并持有；注入构造复用外部（会话层）创建的设备对，
    /// 使解码器与渲染器能共享同一 D3D11 Device，避免跨设备 CopyResource。</para>
    /// </summary>
    public sealed class D3DImageRenderer : IDisposable
    {
        private readonly D3DImage _d3dImage;
        private readonly FrameQueue _queue;
        private readonly RenderDevicePair _devices;
        private readonly bool _ownsDevices;
        private readonly ConcurrentQueue<CaptureRequest> _captureRequests = new ConcurrentQueue<CaptureRequest>();
        private CancellationTokenSource _cts;
        private Task _renderTask;
        private IFrameRenderer _renderer;
        private Int32Rect _dirtyRect;
        private PixelFormat _currentFormat = PixelFormat.None;
        private bool _disposed;

        private sealed class CaptureRequest
        {
            public readonly TaskCompletionSource<BitmapSource> Completion =
                new TaskCompletionSource<BitmapSource>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>可绑定到 WPF Image.Source 的图像源。</summary>
        public ImageSource Source => _d3dImage;
        /// <summary>本渲染器使用的设备对；解码层应复用它以产出同设备 GPU 帧。</summary>
        public RenderDevicePair Devices => _devices;
        /// <summary>当前渲染器类型名（诊断用）。</summary>
        public string RendererName => _renderer?.GetType().Name ?? "(none)";
        /// <summary>排队帧数（诊断用）。</summary>
        public int QueueCount => _queue.Count;

        /// <summary>
        /// 自建设备模式：按 adapterIndex 创建一对独占设备（-1 表示独显优先）。必须在 UI 线程构造。
        /// </summary>
        public D3DImageRenderer(int queueCapacity = 3, int adapterIndex = -1)
            : this(new RenderDevicePair(adapterIndex), queueCapacity, true)
        {
        }

        /// <summary>
        /// 注入设备模式：复用会话层创建的设备对，本渲染器不负责其释放。必须在 UI 线程构造。
        /// </summary>
        public D3DImageRenderer(RenderDevicePair devices, int queueCapacity = 3)
            : this(devices, queueCapacity, false)
        {
        }

        private D3DImageRenderer(RenderDevicePair devices, int queueCapacity, bool ownsDevices)
        {
            if (devices == null) throw new ArgumentNullException(nameof(devices));
            _d3dImage = new D3DImage();
            _d3dImage.IsFrontBufferAvailableChanged += OnFrontBufferChanged;
            _queue = new FrameQueue(queueCapacity);
            _devices = devices;
            _ownsDevices = ownsDevices;
        }

        /// <summary>启动渲染线程。</summary>
        public void Start()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(D3DImageRenderer));
            if (_renderTask != null) return;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _renderTask = Task.Factory.StartNew(() => RenderLoop(token), token,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>提交一帧到渲染队列。队列满时背压等待；返回是否成功入队。</summary>
        public bool Submit(MediaFrame frame, int timeoutMs = Timeout.Infinite)
        {
            if (_disposed) return false;
            return _queue.TryEnqueue(frame, timeoutMs, _cts?.Token ?? default);
        }

        /// <summary>用纯色填充当前 RenderTarget（测试/占位用）。先确保渲染器已按尺寸/格式创建。</summary>
        public void FillColor(int width, int height, PixelFormat format, Color color)
        {
            EnsureRenderer(width, height, format);
            _renderer?.RenderColor(color);
            RequestUpdate();
        }

        /// <summary>
        /// 截取当前画面的异步请求。渲染线程在渲染帧后从 RenderTarget 回读 BGRA，
        /// UI 线程构造并冻结 BitmapSource。返回冻结的 96 DPI Bgra32 位图。
        /// </summary>
        public Task<BitmapSource> CaptureAsync()
        {
            if (_disposed)
                return Task.FromException<BitmapSource>(new ObjectDisposedException(nameof(D3DImageRenderer)));

            var request = new CaptureRequest();
            _captureRequests.Enqueue(request);
            return request.Completion.Task;
        }

        private void RenderLoop(CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    // 截帧请求优先处理，拿到的是最近一次渲染后的 RenderTarget 内容
                    ProcessCaptureRequests();

                    if (!_queue.TryDequeue(out var frame, 50, token)) continue;
                    try
                    {
                        EnsureRenderer(frame.Width, frame.Height, frame.Format);
                        _renderer?.RenderFrame(frame);
                        RequestUpdate();
                        // 一帧渲染完成后再处理一次，保证截帧取到的是刚渲染的画面
                        ProcessCaptureRequests();
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceError($"D3DImageRenderer RenderFrame: {ex}");
                    }
                    finally
                    {
                        frame.Dispose();
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Trace.TraceError($"D3DImageRenderer RenderLoop: {ex}");
            }
            finally
            {
                FailPendingCaptures(new ObjectDisposedException(nameof(D3DImageRenderer)));
            }
        }

        private void ProcessCaptureRequests()
        {
            while (_captureRequests.TryDequeue(out var request))
            {
                IntPtr buffer = IntPtr.Zero;
                try
                {
                    var renderer = _renderer;
                    if (renderer == null || !renderer.IsBackBufferReady)
                    {
                        request.Completion.TrySetException(new InvalidOperationException("渲染目标尚未就绪，无法截帧。"));
                        continue;
                    }

                    int width = renderer.Width, height = renderer.Height;
                    int stride = width * 4;
                    buffer = Marshal.AllocHGlobal(stride * height);

                    // 渲染线程 + 设备锁内完成 GPU->CPU 回读
                    renderer.CopyBackBufferTo(buffer, stride);

                    // UI 线程构造 BitmapSource 并冻结，之后缓冲可安全释放
                    int w = width, h = height, s = stride;
                    IntPtr captured = buffer;
                    RunOnUi(() =>
                    {
                        try
                        {
                            var bitmap = new WriteableBitmap(w, h, 96, 96, PixelFormats.Bgra32, null);
                            bitmap.WritePixels(new Int32Rect(0, 0, w, h), captured, s * h, s);
                            bitmap.Freeze();
                            request.Completion.TrySetResult(bitmap);
                        }
                        catch (Exception ex)
                        {
                            request.Completion.TrySetException(ex);
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(captured);
                        }
                    });
                    buffer = IntPtr.Zero; // 所有权已转移给 UI 回调
                }
                catch (Exception ex)
                {
                    if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
                    request.Completion.TrySetException(ex);
                }
            }
        }

        private void FailPendingCaptures(Exception ex)
        {
            while (_captureRequests.TryDequeue(out var request))
                request.Completion.TrySetException(ex);
        }

        private void EnsureRenderer(int width, int height, PixelFormat format)
        {
            if (_renderer != null && width == _dirtyRect.Width && height == _dirtyRect.Height && format == _currentFormat)
                return;

            // 尺寸/格式变化：先释放旧渲染器（幂等）
            _renderer?.Dispose();
            _renderer = CreateRenderer(width, height, format);
            _currentFormat = format;
            _dirtyRect = new Int32Rect(0, 0, width, height);

            Trace.WriteLine($"D3DImageRenderer renderer: {_renderer?.GetType().Name} {width}x{height} {format}");
            SetBackBuffer(_renderer?.BackBuffer ?? IntPtr.Zero);
        }

        private IFrameRenderer CreateRenderer(int width, int height, PixelFormat format)
        {
            switch (format)
            {
                case PixelFormat.Bgra32:
                case PixelFormat.Rgba32:
                case PixelFormat.Rgb24:
                case PixelFormat.Bgr24:
                case PixelFormat.Gray8:
                    return new CpuFrameRenderer(_devices, width, height, format);
                case PixelFormat.D3D9Surface:
                    return new D3D9SurfaceRenderer(_devices, width, height);
                case PixelFormat.D3D11Bgra:
                case PixelFormat.D3D11Nv12:
                case PixelFormat.D3D11P010:
                    return new D3D11FrameRenderer(_devices, width, height, format);
                default:
                    Trace.TraceWarning($"D3DImageRenderer: 暂不支持渲染格式 {format}。");
                    return null;
            }
        }

        private void OnFrontBufferChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!_d3dImage.IsFrontBufferAvailable) return;
            SetBackBuffer(_renderer?.BackBuffer ?? IntPtr.Zero);
        }

        /// <summary>在 UI 线程设置后台缓冲。</summary>
        private void SetBackBuffer(IntPtr backBuffer)
        {
            RunOnUi(() =>
            {
                try
                {
                    _d3dImage.Lock();
                    _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, backBuffer);
                    _d3dImage.Unlock();
                }
                catch (Exception ex)
                {
                    Trace.TraceError($"D3DImageRenderer SetBackBuffer: {ex.Message}");
                }
            });
        }

        /// <summary>请求一次显示更新；有限重试，杜绝无限递归。</summary>
        private void RequestUpdate()
        {
            RunOnUi(() =>
            {
                if (_d3dImage == null || !_d3dImage.IsFrontBufferAvailable) return;
                if (_dirtyRect.Width <= 0 || _dirtyRect.Height <= 0) return;

                for (int attempt = 0; attempt < 2; attempt++)
                {
                    try
                    {
                        _d3dImage.Lock();
                        _d3dImage.AddDirtyRect(_dirtyRect);
                        _d3dImage.Unlock();
                        return;
                    }
                    catch (Exception ex)
                    {
                        try { _d3dImage.Unlock(); } catch { }
                        Trace.TraceWarning($"D3DImageRenderer AddDirtyRect (attempt {attempt}): {ex.Message}");
                        // 首帧 RT 延迟创建导致 BackBuffer 失效时，重设一次再试
                        if (attempt == 0 && _renderer != null)
                        {
                            try
                            {
                                _d3dImage.Lock();
                                _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _renderer.BackBuffer);
                                _d3dImage.Unlock();
                            }
                            catch { }
                        }
                    }
                }
            });
        }

        private static void RunOnUi(Action action)
        {
            var app = Application.Current;
            if (app != null && !app.Dispatcher.CheckAccess())
                app.Dispatcher.BeginInvoke(action);
            else
                action();
        }

        /// <summary>清空队列并释放当前渲染器。</summary>
        public void Clear()
        {
            _queue.Clear();
            _renderer?.Dispose();
            _renderer = null;
            _currentFormat = PixelFormat.None;
            _dirtyRect = default;
            SetBackBuffer(IntPtr.Zero);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { _cts?.Cancel(); } catch { }
            if (_renderTask != null)
            {
                try { _renderTask.Wait(500); } catch { }
                try { _renderTask.Dispose(); } catch { }
                _renderTask = null;
            }
            try { _cts?.Dispose(); } catch { } finally { _cts = null; }

            FailPendingCaptures(new ObjectDisposedException(nameof(D3DImageRenderer)));
            _d3dImage.IsFrontBufferAvailableChanged -= OnFrontBufferChanged;
            _queue.Dispose();
            _renderer?.Dispose();
            _renderer = null;
            if (_ownsDevices) _devices.Dispose();
        }
    }
}
