using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Threading;
using SharpDX;
using SharpDX.Direct3D9;
using SharpDX.Mathematics.Interop;
using SharpDX.MediaFoundation;
using SharpDX.MediaFoundation.DirectX;
using SpaceCG.Rendering.Core;
using SpaceCG.Rendering.Media;
using MfPixelFormat = SpaceCG.Rendering.Core.PixelFormat;
using MfMediaFrame = SpaceCG.Rendering.Core.MediaFrame;

namespace SDX.MF
{
    /// <summary>
    /// 示例10：MF SourceReader + DXVA2 硬解 → SpaceCG.SharpDX.Wpf 的 D3DImageRenderer 渲染上屏。
    /// <para>相比 Example05 自行管理 RT / StretchRectangle / D3DImage，本例把这些交给渲染库门面：
    /// 解码线程只负责取解码表面并包装成 DXVA2_VLD 帧，渲染库内部用帧自带 device 建 A8R8G8B8 RT
    /// 并 StretchRectangle，UI 线程仅调用 UpdateDisplay 标记脏矩形。</para>
    /// <para>设备归属：解码设备为本示例自建并独占持有的 D3D9Ex 设备（adapter 2，带 Video 标志），
    /// 不依赖任何进程级共享设备单例；渲染层从帧自带 surface.Device 取同一设备建 RT，
    /// 保证源 surface 与 RT 同设备、D3DImage 后台缓冲为 Ex 设备表面。</para>
    /// </summary>
    public sealed class Example10 : IDisposable
    {
        private static readonly Guid IidSurface = Utilities.GetGuidFromType(typeof(Surface));

        private readonly Image _image;
        private readonly Dispatcher _dispatcher;
        private readonly D3DImageRenderer _renderer;

        // 解码侧 D3D9Ex 设备与设备锁：本示例独占，不依赖外部共享设备单例
        private SharpDX.Direct3D9.Device _d3d9Device;
        private readonly object _deviceLock = new object();

        private Direct3DDeviceManager _deviceManager;
        private SourceReader _reader;
        private int _width, _height;

        private Thread _decodeThread;
        private CancellationTokenSource _cts;
        private int _disposed;
        private int _renderedFrames;
        private int _skippedFrames;

        public int RenderedFrames => Volatile.Read(ref _renderedFrames);
        public int SkippedFrames => Volatile.Read(ref _skippedFrames);

        /// <summary>必须在 UI 线程构造（D3DImage 是 DispatcherObject）。</summary>
        public Example10(Image image)
        {
            _image = image ?? throw new ArgumentNullException(nameof(image));

            // 解码侧 D3D9Ex 设备：本示例自建自持有（adapter 2，与老库 D3D9Shared 原参数一致）
            //_d3d9Device = CreateDecodeDevice(2);
            _d3d9Device = DxResourceExtensions.CreateD3D9Device(2);

            _dispatcher = Dispatcher.CurrentDispatcher;

            _renderer = new D3DImageRenderer();
            _image.Source = _renderer.Source;            
        }

        /// <summary>创建解码侧 D3D9Ex 设备：复用新库封装（Video 标志 + 软/硬顶点降级 + TestCooperativeLevel）。</summary>
        private static SharpDX.Direct3D9.Device CreateDecodeDevice(int adapterOrdinal)
        {
            var device = DxResourceExtensions.CreateD3D9Device(adapterOrdinal);
            Trace.WriteLine($"Example10 D3D9Ex device ready: adapter={adapterOrdinal}");
            return device;
        }

        /// <summary>打开文件并开始解码（UI 线程调用）。</summary>
        public void Open(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentNullException(nameof(filePath));
            if (_cts != null || _decodeThread != null) throw new InvalidOperationException("Already opened. Call Close() first.");

            // 1) DXVA2 设备管理器：解码表面与 RT 必须来自同一台 D3D9Ex 设备（本示例自建的那台）
            _deviceManager = new Direct3DDeviceManager();
            _deviceManager.ResetDevice(_d3d9Device, _deviceManager.CreationToken);

            // 2) SourceReader：D3DManager 是创建时属性；开启硬解，不开启 EnableVideoProcessing（避免软转换把 GPU 帧变 CPU 帧）
            var attrs = new MediaAttributes();
            attrs.Set(SourceReaderAttributeKeys.D3DManager, _deviceManager);
            attrs.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1);
            attrs.Set(SourceReaderAttributeKeys.DisableDxva, 0);
            _reader = new SourceReader(filePath, attrs);
            _reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

            // 3) 协商 NV12 输出并读回实际尺寸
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
                Trace.WriteLine($"Example10 Decoder output: {_width}x{_height}, subtype={current.Get(MediaTypeAttributeKeys.Subtype)}");
            }

            // 4) 启动解码线程
            _renderedFrames = 0; _skippedFrames = 0;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _decodeThread = new Thread(() => DecodeLoop(token)) { IsBackground = true, Name = "MF-DXVA2-Example10" };
            _decodeThread.Start();
            Trace.WriteLine($"Example10 Opened: {filePath}");
        }

        /// <summary>解码循环：ReadSample → 取解码表面 → 包装 DXVA2 帧 → 渲染库渲染 → 通知 UI 刷新。</summary>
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
                                clock.Restart(); lastPts = -1;
                            }
                            continue;
                        }

                        // 按媒体时间戳轻量节流，防止缓冲 burst
                        long mediaMs = timestamp / 10000;
                        if (lastPts >= 0 && mediaMs > lastPts)
                        {
                            long wait = mediaMs - clock.ElapsedMilliseconds;
                            if (wait > 2) Thread.Sleep((int)Math.Min(wait, 100));
                        }
                        lastPts = mediaMs;

                        // 取 DXVA2 解码表面：必须对 buffer 调 GetService，不能对 sample 调
                        IntPtr surfacePtr = IntPtr.Zero;
                        try
                        {
                            using (var buffer = sample.GetBufferByIndex(0))
                                MediaFactory.GetService(buffer, MediaServiceKeys.Buffer, IidSurface, out surfacePtr);
                        }
                        catch (SharpDXException ex)
                        {
                            if (Interlocked.Increment(ref _skippedFrames) == 1)
                                Trace.TraceWarning($"Example10 GetService(IDirect3DSurface9) failed: [0x{ex.ResultCode.Code:X8}] {ex.Message}（该帧未走 DXVA2）");
                        }

                        if (surfacePtr != IntPtr.Zero && RenderSurface(surfacePtr, timestamp))
                            Interlocked.Increment(ref _renderedFrames);

                        // UI 线程只做 AddDirtyRect，不触碰 GPU 命令
                        _dispatcher.BeginInvoke(new Action(_renderer.UpdateDisplay));
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (SharpDXException ex)
            {
                if (!token.IsCancellationRequested)
                    Trace.TraceError($"Example10 DecodeLoop SharpDXException: [0x{ex.ResultCode.Code:X8}] {ex.Message}");
            }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    Trace.TraceError($"Example10 DecodeLoop: {ex}");
            }
            finally
            {
                Trace.WriteLine($"Example10 DecodeLoop exit. Rendered={_renderedFrames}, Skipped={_skippedFrames}");
            }
        }

        /// <summary>在设备锁 + LockDevice 内，把解码表面包装成 DXVA2 帧交给渲染库。</summary>
        private bool RenderSurface(IntPtr surfacePtr, long timestamp)
        {
            IntPtr deviceHandle;
            _deviceManager.OpenDeviceHandle(out deviceHandle);
            try
            {
                Device lockedDevice;
                _deviceManager.LockDevice(deviceHandle, out lockedDevice, new RawBool(true));
                try
                {
                    lock (_deviceLock)
                    {
                        // GetService 返回的接口已 AddRef；Surface 包装器 Dispose 时 Release —— 严格配对
                        using (var surface = Surface.FromPointer<Surface>(surfacePtr))
                        {
                            if (surface == null || surface.IsDisposed) return false;

                            var frame = MfMediaFrame.CreateGPUFrame(_width, _height, MfPixelFormat.DXVA2_VLD, surface, pts: timestamp / 10000000.0, sequence: _renderedFrames);
                            // 渲染库 RenderFrame 内部同步执行 StretchRectangle，并在 finally 归还帧租约；
                            // 本例不设 Release，surface 由 using 释放（借用语义，渲染库不释放帧资源）。
                            _renderer.RenderFrame(frame);
                            return true;
                        }
                    }
                }
                finally { _deviceManager.UnlockDevice(deviceHandle, new RawBool(false)); }
            }
            finally { _deviceManager.CloseDeviceHandle(deviceHandle); }
        }

        /// <summary>停止解码线程并释放资源（UI 线程调用）。</summary>
        public void Close()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            try { _cts?.Cancel(); } catch { }
            if (_decodeThread != null && _decodeThread.IsAlive)
            {
                try { _decodeThread.Join(1000); } catch (Exception ex) { Trace.TraceWarning($"Example10 Join: {ex.Message}"); }
            }
            _decodeThread = null;
            try { _cts?.Dispose(); } catch { }
            _cts = null;

            // 渲染库门面在 UI 线程销毁（D3DImage 亲和性）
            try { _renderer?.Dispose(); } catch (Exception ex) { Trace.TraceWarning($"Example10 Renderer Dispose: {ex.Message}"); }

            try { _reader?.Dispose(); } catch { }
            _reader = null;
            try { _deviceManager?.Dispose(); } catch { }
            _deviceManager = null;
            // 解码侧 D3D9Ex 设备由本示例独占，随播放关闭一起释放。
            try { _d3d9Device?.Dispose(); } catch { }
            _d3d9Device = null;

            _image.Source = null;
            Trace.WriteLine("Example10 Closed.");
        }

        public void Dispose() => Close();
    }
}
