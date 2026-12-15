using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Threading;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.MediaFoundation;
using SpaceCG.Rendering.Media;
using MfPixelFormat = SpaceCG.Rendering.Core.PixelFormat;
using MfMediaFrame = SpaceCG.Rendering.Core.MediaFrame;
using System.Windows.Media;
using SpaceCG.Rendering.Core;

namespace SDX.MF
{
    /// <summary>
    /// 示例11：MF SourceReader + D3D11VA 硬解 → SpaceCG.SharpDX.Wpf 的 D3DImageRenderer 渲染上屏。
    /// <para>与 Example06 的区别：NV12→BGRA 的 VideoProcessor、共享纹理、D3D9Ex 呈现设备
    /// 全部由渲染库内部的 D3D11SurfaceRenderer 创建并持有；本例只从 sample 取 D3D11 NV12 纹理，
    /// 包装成 D3D11 帧交给渲染库门面，UI 线程仅调用 UpdateDisplay。</para>
    /// <para>设备归属：D3D11 解码设备由本示例自己创建并独占持有（不依赖任何进程级共享设备单例）；
    /// 渲染器从帧纹理取同一设备自建 VideoProcessor/共享纹理；
    /// 呈现侧 D3D9Ex 设备由渲染器内部自建、自持有、自销毁。</para>
    /// </summary>
    public sealed class Example11 : IDisposable
    {
        private static readonly Guid IidTexture2D = Utilities.GetGuidFromType(typeof(Texture2D));

        private readonly Image _image;
        private readonly Dispatcher _dispatcher;
        private readonly D3DImageRenderer _renderer;

        private DXGIDeviceManager _dxgiManager;
        private SourceReader _reader;
        private int _width, _height;

        // 解码侧 D3D11 设备与上下文锁：本示例独占，不依赖外部共享设备单例
        private SharpDX.Direct3D11.Device _d3d11Device;
        private readonly object _contextLock = new object();

        private Thread _decodeThread;
        private CancellationTokenSource _cts;
        private int _disposed;
        private int _renderedFrames;
        private int _skippedFrames;

        public int RenderedFrames => Volatile.Read(ref _renderedFrames);
        public int SkippedFrames => Volatile.Read(ref _skippedFrames);

        /// <summary>必须在 UI 线程构造（D3DImage 是 DispatcherObject）。</summary>
        public Example11(Image image)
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

        /// <summary>创建解码侧 D3D11 设备（BgraSupport + VideoSupport，多级 feature level 降级）。</summary>
        private static SharpDX.Direct3D11.Device CreateDecodeDevice()
        {
            const DeviceCreationFlags flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
            FeatureLevel[][] levelGroups =
            {
                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                new[] { FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 },
                new[] { FeatureLevel.Level_9_3, FeatureLevel.Level_9_2, FeatureLevel.Level_9_1 },
            };

            SharpDX.Direct3D11.Device device = null;
            foreach (FeatureLevel[] levels in levelGroups)
            {
                try
                {
                    device = new SharpDX.Direct3D11.Device(DriverType.Hardware, flags, levels);
                    break;
                }
                catch (SharpDXException ex)
                {
                    Trace.TraceWarning($"Example11 D3D11 feature level {levels[0]} 不可用：{ex.Message}");
                }
            }
            if (device == null)
                throw new InvalidOperationException("Example11 无法创建任何可用 feature level 的 D3D11 硬件设备。");

            // MF 帧服务器会在解码线程写设备资源，打开多线程保护（与原 D3D11Shared 策略一致）
            using (var multithread = device.QueryInterface<Multithread>())
                multithread.SetMultithreadProtected(true);

            Trace.WriteLine($"Example11 D3D11 device ready: featureLevel={device.FeatureLevel}");
            return device;
        }

        /// <summary>打开文件并开始解码（UI 线程调用）。</summary>
        public void Open(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentNullException(nameof(filePath));
            if (_cts != null || _decodeThread != null) throw new InvalidOperationException("Already opened. Call Close() first.");

            // 1) 解码侧 D3D11 设备：本示例自己创建并持有；渲染器会从帧纹理取到同一设备
            //_d3d11Device = CreateDecodeDevice();
            _d3d11Device = DxResourceExtensions.CreateD3D11Device(0);

            // DXGI 设备管理器：D3D11VA 硬解的关键，绑定解码侧 D3D11 设备
            _dxgiManager = new DXGIDeviceManager();
            _dxgiManager.ResetDevice(_d3d11Device);

            var attrs = new MediaAttributes();
            attrs.Set(SourceReaderAttributeKeys.D3DManager, _dxgiManager);
            attrs.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1);
            attrs.Set(SourceReaderAttributeKeys.DisableDxva, 0);
            // 不要 EnableVideoProcessing：会插入软件 YUV→RGB 转换 MFT，把 GPU 帧变 CPU 帧
            _reader = new SourceReader(filePath, attrs);
            _reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

            // 2) 协商 NV12 输出（D3D11VA 解码器原生格式）并读回实际尺寸
            using (var output = new MediaType())
            {
                output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                output.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
                _reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, output);
            }
            using (var current = _reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
            {
                long frameSize = current.Get(MediaTypeAttributeKeys.FrameSize);
                _width = (int)(frameSize >> 32);
                _height = (int)(frameSize & 0xFFFFFFFF);
                Trace.WriteLine($"Example11 Decoder output: {_width}x{_height}, subtype={current.Get(MediaTypeAttributeKeys.Subtype)}");
            }

            // 3) 启动解码线程
            _renderedFrames = 0; _skippedFrames = 0;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _decodeThread = new Thread(() => DecodeLoop(token)) { IsBackground = true, Name = "MF-D3D11VA-Example11" };
            _decodeThread.Start();
            Trace.WriteLine($"Example11 Opened: {filePath}");
        }

        /// <summary>解码循环：ReadSample → 取 D3D11 NV12 纹理 → 包装 D3D11 帧 → 渲染库渲染 → 通知 UI 刷新。</summary>
        private void DecodeLoop(CancellationToken token)
        {
            long lastPts = -1;
            var clock = Stopwatch.StartNew();
            try
            {
                while (!token.IsCancellationRequested)
                {
                    int streamIndex;
                    SourceReaderFlags flags;
                    long timestamp;
                    using (var sample = _reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlags.None, out streamIndex, out flags, out timestamp))
                    {
                        if (sample == null)
                        {
                            if ((flags & SourceReaderFlags.Endofstream) != 0)
                            {
                                _reader.SetCurrentPosition(0L);
                                _reader.Flush(SourceReaderIndex.FirstVideoStream);
                                clock.Restart(); 
                                lastPts = -1;
                            }
                            continue;
                        }

                        // 按媒体时间戳轻量节流，防止缓冲 burst
                        long mediaMs = timestamp / 10000;
                        if (lastPts >= 0 && mediaMs > lastPts)
                        {
                            long wait = mediaMs - clock.ElapsedMilliseconds;
                            if (wait > 2) token.WaitHandle.WaitOne((int)Math.Min(wait, 100));
                        }
                        lastPts = mediaMs;

                        // 从 sample 的 buffer 取 IMFDXGIBuffer → ID3D11Texture2D（NV12 解码表面）
                        Texture2D nv12Texture = null;
                        int subResourceIndex = 0;
                        try
                        {
                            using (var buffer = sample.GetBufferByIndex(0))
                            using (var dxgiBuffer = buffer.QueryInterface<DXGIBuffer>())
                            {
                                IntPtr texPtr;
                                dxgiBuffer.GetResource(IidTexture2D, out texPtr);
                                if (texPtr != IntPtr.Zero)
                                {
                                    nv12Texture = Texture2D.FromPointer<Texture2D>(texPtr);
                                    subResourceIndex = dxgiBuffer.SubresourceIndex;
                                }
                            }
                        }
                        catch (SharpDXException ex)
                        {
                            if (_skippedFrames == 0)
                                Trace.TraceWarning($"Example11 GetResource(ID3D11Texture2D) failed: [0x{ex.ResultCode.Code:X8}] {ex.Message}");
                        }
                        if (nv12Texture != null)
                        {
                            Trace.WriteLine($">>timestamp:{timestamp} clock:{clock.ElapsedMilliseconds}ms ArraySize:{nv12Texture.Description.ArraySize}  {subResourceIndex}");
                            try
                            {
                                // 包成 D3D11 帧；渲染库从纹理取本示例创建的设备，自建 VideoProcessor/共享纹理，
                                // 并自建 D3D9Ex 呈现设备。同设备 ImmediateContext 操作用私有锁串行化。
                                var frame = MfMediaFrame.CreateGPUFrame(_width, _height, MfPixelFormat.D3D11, nv12Texture, subresourceIndex: subResourceIndex, pts: timestamp / 10000000.0, sequence: _renderedFrames);
                                lock (_contextLock)
                                    _renderer.RenderFrame(frame);
                                Interlocked.Increment(ref _renderedFrames);
                            }
                            catch (Exception ex)
                            {
                                int skipped = Interlocked.Increment(ref _skippedFrames);
                                if (skipped == 1 || skipped % 100 == 0)
                                    Trace.TraceWarning($"Example11 RenderFrame failed（累计跳过 {skipped} 帧）: {ex.Message}");
                            }
                            finally { nv12Texture.Dispose(); }
                        }
                        else
                        {
                            int skipped = Interlocked.Increment(ref _skippedFrames);
                            if (skipped == 1 || skipped % 100 == 0)
                                Trace.TraceWarning($"Example11: 未能从 sample 获取 D3D11 纹理（非 D3D11VA 帧，累计 {skipped}）。");
                        }

                        // UI 线程标记脏矩形（不阻塞解码线程）
                        //_dispatcher.BeginInvoke(new Action(_renderer.UpdateDisplay));
                    }
                }
            }
            catch (SharpDXException ex)
            {
                if (!token.IsCancellationRequested)
                    Trace.TraceError($"Example11 DecodeLoop SharpDXException: [0x{ex.ResultCode.Code:X8}] {ex.Message}");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    Trace.TraceError($"Example11 DecodeLoop: {ex}");
            }
            finally
            {
                Trace.WriteLine($"Example11 DecodeLoop exit. Rendered={_renderedFrames}, Skipped={_skippedFrames}");
            }
        }

        /// <summary>停止解码线程并释放资源（UI 线程调用）。</summary>
        public void Close()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            try { _cts?.Cancel(); } catch { }
            if (_decodeThread != null && _decodeThread.IsAlive)
            {
                try { _decodeThread.Join(1000); } catch (Exception ex) { Trace.TraceWarning($"Example11 Join: {ex.Message}"); }
            }
            _decodeThread = null;
            try { _cts?.Dispose(); } catch { }
            _cts = null;

            // 渲染库门面在 UI 线程销毁（D3DImage 亲和性；内部释放自建的 D3D9Ex 设备）
            try { _renderer?.Dispose(); } catch (Exception ex) { Trace.TraceWarning($"Example11 Renderer Dispose: {ex.Message}"); }

            try { _reader?.Dispose(); } catch { }
            _reader = null;
            try { _dxgiManager?.Dispose(); } catch { }
            _dxgiManager = null;
            // 解码侧 D3D11 设备由本示例独占，随播放关闭一起释放。
            try { _d3d11Device?.Dispose(); } catch { }
            _d3d11Device = null;

            _image.Source = null;
            Trace.WriteLine("Example11 Closed.");
        }

        public void Dispose() => Close();
    }
}
