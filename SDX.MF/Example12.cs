using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.MediaFoundation;
using SpaceCG.Extensions;
using SpaceCG.Media;
using MfMediaFrame = SpaceCG.Media.MediaFrame;
using MfPixelFormat = SpaceCG.Rendering.PixelFormat;

namespace SDX.MF
{
    /// <summary>
    /// 示例12：MediaEngine（IMFMediaEngine）帧服务器模式输出 BGRA Surface，
    /// 经新库 SpaceCG.SharpDX.Wpf 的 D3DImageRenderer BGRA 分支渲染上屏。
    /// <para>与 Example02 的区别：渲染出口换成新库（SpaceCG.Rendering.*），不再使用被禁用的
    /// SpaceCG.Renderer.* 老库；D3D11 设备由本示例自建自持有，不依赖任何进程级共享设备单例。</para>
    /// <para>流程：自建 D3D11 设备 → DXGIDeviceManager → MediaEngine(VideoOutputFormat=BGRA)
    /// → TransferVideoFrame 写入 BGRA8 共享纹理 → 包装成 MediaFrame(BGRA)
    /// → 门面 RenderFrame → D3D11BGRASurfaceRenderer 直拷到内部共享纹理 → D3DImage 上屏。</para>
    /// </summary>
    public sealed class Example12 : IDisposable
    {
        private readonly Image _image;
        private readonly Dispatcher _dispatcher;
        private readonly D3DImageRenderer _renderer;

        private DXGIDeviceManager _dxgiManager;
        private MediaEngine _mediaEngine;
        private MediaEngineEx _engineEx;

        // 解码/呈现侧 D3D11 设备与上下文锁：本示例独占，不依赖外部共享设备单例
        private SharpDX.Direct3D11.Device _d3d11Device;
        private readonly object _contextLock = new object();
        private Texture2D _sourceTexture;      // BGRA8 共享纹理，MediaEngine 直接写入
        private int _width, _height;

        private Task _renderTask;
        private CancellationTokenSource _renderCts;
        private int _disposed;
        private int _renderedFrames;
        private int _skippedFrames;

        private const int IdleSleepMs = 4;

        public int RenderedFrames => Volatile.Read(ref _renderedFrames);
        public int SkippedFrames => Volatile.Read(ref _skippedFrames);

        /// <summary>必须在 UI 线程构造（D3DImage 是 DispatcherObject）。</summary>
        public Example12(Image image)
        {
            _image = image ?? throw new ArgumentNullException(nameof(image));
            _dispatcher = Dispatcher.CurrentDispatcher;
            _renderer = new D3DImageRenderer();
            _image.Source = _renderer.Source;
            CompositionTarget.Rendering += CompositionTarget_Rendering;
        }

        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            _renderer?.UpdateDisplay();
        }

        /// <summary>打开文件并开始播放（UI 线程调用）。</summary>
        public void Open(string url)
        {
            if (string.IsNullOrEmpty(url)) throw new ArgumentNullException(nameof(url));
            if (_engineEx != null) throw new InvalidOperationException("Example12 already opened. Call Close() first.");

            // 1) 解码侧 D3D11 设备：本示例自建自持有；渲染器从帧纹理取同一设备直拷 BGRA
            _d3d11Device = DxResourceExtensions.CreateD3D11Device(0);
            Trace.WriteLine($"Example12 D3D11 Device Luid: 0x{DxResourceExtensions.GetAdapterLuid(_d3d11Device):X2}");

            // 2) DXGI 设备管理器：MediaEngine 帧服务器要求绑定 D3D11 设备
            _dxgiManager = new DXGIDeviceManager();
            _dxgiManager.ResetDevice(_d3d11Device);

            var attributes = new MediaEngineAttributes();
            attributes.DxgiManager = _dxgiManager;
            attributes.VideoOutputFormat = (int)Format.B8G8R8A8_UNorm;   // 请求 BGRA 输出（帧服务器目标）

            using (var factory = new MediaEngineClassFactory())
                _mediaEngine = new MediaEngine(factory, attributes, MediaEngineCreateFlags.None, OnMediaEngineEvent);

            _engineEx = _mediaEngine.QueryInterface<MediaEngineEx>();
            _engineEx.Loop = true;
            _engineEx.Source = url;
            _engineEx.Load();
            _engineEx.Play();

            _renderedFrames = 0;
            _skippedFrames = 0;
            _renderCts = new CancellationTokenSource();
            _renderTask = Task.Factory.StartNew(() => RenderLoop(_renderCts.Token), _renderCts.Token,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Trace.WriteLine($"Example12 Opened: {url}");
        }

        private void OnMediaEngineEvent(MediaEngineEvent mediaEvent, long param1, int param2)
        {
            // TimeUpdate 每秒数十次，无需逐条记录
            if (mediaEvent == MediaEngineEvent.TimeUpdate) return;
            Trace.WriteLine($"Example12 MediaEngine Event: {mediaEvent} {Thread.CurrentThread.ManagedThreadId}");
        }

        /// <summary>创建 BGRA8 共享纹理，作为 MediaEngine.TransferVideoFrame 的帧服务器目标。</summary>
        /// <remarks>MF 帧服务器只接受带 KMT 共享句柄的目标纹理，故必须带 ResourceOptionFlags.Shared。</remarks>
        private Texture2D CreateSourceTexture(int width, int height)
        {
            var desc = new Texture2DDescription
            {
                Width = width,
                Height = height,
                Format = Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                CpuAccessFlags = CpuAccessFlags.None,
                OptionFlags = ResourceOptionFlags.Shared,
                SampleDescription = new SampleDescription(1, 0),
            };
            return new Texture2D(_d3d11Device, desc);
        }

        private void RenderLoop(CancellationToken token)
        {
            try
            {
                RenderLoopCore(token);
            }
            catch (Exception ex)
            {
                Trace.TraceError("==== Example12 RenderLoop Exception ====\r\n{0}", ex);
            }
        }

        private void RenderLoopCore(CancellationToken token)
        {
            var sourceRect = new VideoNormalizedRect { Left = 0, Top = 0, Right = 1, Bottom = 1 };

            // SharpDX 4.2 的 OnVideoStreamTick 返回值不可信（S_FALSE 也判 true），只用 pts 去重
            long lastPts = long.MinValue;

            while (!token.IsCancellationRequested)
            {
                MediaEngineEx engineEx = _engineEx;
                if (engineEx == null) break;

                long pts;
                try
                {
                    engineEx.OnVideoStreamTick(out pts);
                }
                catch (SharpDX.SharpDXException ex)
                {
                    Trace.TraceWarning($"Example12 OnVideoStreamTick: {ex.Message}");
                    token.WaitHandle.WaitOne(16);
                    continue;
                }

                if (pts == lastPts)
                {
                    token.WaitHandle.WaitOne(IdleSleepMs);
                    continue;
                }
                lastPts = pts;

                int width, height;
                try
                {
                    engineEx.GetNativeVideoSize(out width, out height);
                }
                catch (SharpDX.SharpDXException)
                {
                    Thread.Sleep(16);
                    continue;
                }
                if (width <= 0 || height <= 0)
                {
                    Thread.Sleep(16);
                    continue;
                }

                try
                {
                    lock (_contextLock)
                    {
                        if (_sourceTexture == null || _sourceTexture.IsDisposed || width != _width || height != _height)
                        {
                            SafeDispose(ref _sourceTexture);
                            _width = width;
                            _height = height;
                            _sourceTexture = CreateSourceTexture(width, height);
                            Trace.WriteLine($"Example12 BGRA source texture: {width}x{height}, shared handle ready.");
                        }

                        var dst = new SharpDX.Mathematics.Interop.RawRectangle(0, 0, width, height);
                        // 官方示例传 DXGI Surface（从纹理 QueryInterface），不是 Texture2D 本身
                        using (var surface = _sourceTexture.QueryInterface<Surface>())
                        {
                            engineEx.TransferVideoFrame(surface, sourceRect, dst, null);
                        }

                        // MF 用自己的上下文写入，Flush 后渲染器 CopyResource 才能读到最新帧
                        _d3d11Device.ImmediateContext.Flush();

                        // 包装成 BGRA GPU 帧交给门面：走 D3DImageRenderer 的 case BGRA 分支
                        var frame = MfMediaFrame.CreateGPUFrame(width, height, MfPixelFormat.BGRA,
                            _sourceTexture, pts: pts / 10000000.0, sequence: _renderedFrames);
                        _renderer.RenderFrame(frame);
                    }

                    int n = Interlocked.Increment(ref _renderedFrames);
                    if (n == 1)
                        Trace.WriteLine($"Example12 first frame rendered: {_width}x{_height}, BGRA → BGRA8 shared → A8R8G8B8 D3DImage");
                }
                catch (Exception ex)
                {
                    int skipped = Interlocked.Increment(ref _skippedFrames);
                    if (skipped == 1 || skipped % 60 == 0)
                        Trace.TraceError($"Example12 RenderFrame {width}x{height}: {ex.Message}");
                    Thread.Sleep(16);
                }
            }

            Trace.WriteLine($"Example12 RenderLoop exit. Rendered={_renderedFrames}, Skipped={_skippedFrames}");
        }

        private static void SafeDispose<T>(ref T obj) where T : class, IDisposable
        {
            try { obj?.Dispose(); } catch { } finally { obj = null; }
        }

        /// <summary>停止渲染线程并释放资源（UI 线程调用）。</summary>
        public void Close()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            CompositionTarget.Rendering -= CompositionTarget_Rendering;

            try { _renderCts?.Cancel(); } catch { }
            if (_renderTask != null && !_renderTask.IsCompleted)
            {
                try { _renderTask.Wait(1000); } catch { }
            }
            try { _renderTask?.Dispose(); } catch { }
            _renderTask = null;
            try { _renderCts?.Dispose(); } catch { }
            _renderCts = null;

            // 引擎对象需在渲染线程停止后销毁
            try { _engineEx?.Shutdown(); } catch { }
            try { _engineEx?.Dispose(); } catch { } finally { _engineEx = null; }
            try { _mediaEngine?.Dispose(); } catch { } finally { _mediaEngine = null; }
            try { _dxgiManager?.Dispose(); } catch { } finally { _dxgiManager = null; }

            lock (_contextLock)
            {
                SafeDispose(ref _sourceTexture);
            }

            // 门面在 UI 线程销毁（D3DImage 亲和性；内部释放自建的 D3D9Ex 设备）
            try { _renderer?.Dispose(); } catch (Exception ex) { Trace.TraceWarning($"Example12 Renderer Dispose: {ex.Message}"); }

            // 解码侧 D3D11 设备由本示例独占，随播放关闭一起释放
            SafeDispose(ref _d3d11Device);

            _image.Source = null;
            Trace.WriteLine("Example12 Closed.");
        }

        public void Dispose() => Close();
    }
}
