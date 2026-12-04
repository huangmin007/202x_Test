using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using SharpDX;
using SharpDX.Direct3D9;
using SharpDX.Mathematics.Interop;
using SharpDX.MediaFoundation;
using SharpDX.MediaFoundation.DirectX;
using SpaceCG.Renderer.D3D9;

namespace SDX.MF
{
    /// <summary>
    /// 完整示例：MF SourceReader + DXVA2 硬解 → D3D9Ex 表面 → StretchRectangle → D3DImage 上屏。
    /// <para>链路：new SourceReader(url, {D3DManager}) → 协商输出 NV12 → ReadSample 拿 Sample
    /// → MediaFactory.GetService(MR_BUFFER_SERVICE, IID_IDirect3DSurface9) 取解码表面
    /// → LockDevice/UnlockDevice 内 StretchRectangle 到 A8R8G8B8 RT → Dispatcher 调度 AddDirtyRect。</para>
    /// <para>未走 DXVA2 的帧暂跳过并计数：输出类型为 NV12，ConvertToContiguousBuffer 拿到的是 YUV 平面
    /// 数据，不能按 RGB32 逐行拷贝；软解 NV12→BGRA 转换尚未实现。</para>
    /// </summary>
    /// <remarks>
    /// 线程模型：构造函数与 Open/Close 在 UI 线程调用；解码线程为后台 Thread，ReadSample 阻塞式拉帧；
    /// 所有 D3D9 设备操作持有 D3D9Shared.DeviceLock，DXVA2 表面访问额外包 LockDevice/UnlockDevice；
    /// D3DImage 的 Lock/SetBackBuffer/AddDirtyRect/Unlock 全部在 UI 线程。
    /// </remarks>
    public sealed class Example05 : IDisposable
    {
        // IID_IDirect3DSurface9：从 SharpDX 类型元数据取，避免硬编码 GUID 写错导致 GetService 恒返回 E_NOINTERFACE
        private static readonly Guid IID_IDirect3DSurface9 = Utilities.GetGuidFromType(typeof(Surface));

        private readonly Image _image;
        private readonly Dispatcher _dispatcher;
        private readonly D3DImage _imageSource;

        private Direct3DDeviceManager _deviceManager;
        private SourceReader _reader;
        private Texture _renderTargetTexture;
        private Surface _renderTargetSurface;
        private Int32Rect _dirtyRect;
        private int _width, _height;

        private Thread _decodeThread;
        private CancellationTokenSource _cts;
        private int _disposed;
        private int _hardwareDecodedFrames;
        private int _skippedFrames;

        /// <summary>本帧是否实际走了 DXVA2 硬解（首次成功后置 true）</summary>
        public bool IsHardwareDecoded => Volatile.Read(ref _hardwareDecodedFrames) > 0;
        public int HardwareDecodedFrames => Volatile.Read(ref _hardwareDecodedFrames);
        public int SkippedFrames => Volatile.Read(ref _skippedFrames);
        public double Duration { get; private set; }

        /// <summary>必须在 UI 线程构造（D3DImage 是 DispatcherObject）</summary>
        public Example05(Image image)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));

            _image = image;
            _dispatcher = Dispatcher.CurrentDispatcher;

            _imageSource = new D3DImage();
            _image.Source = _imageSource;
            D3D9Shared.EnsureInitialized();
        }

        /// <summary>打开文件并开始循环播放（UI 线程调用）</summary>
        public void Open(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentNullException(nameof(filePath));
            if (_cts != null || _decodeThread != null) throw new InvalidOperationException("Already opened. Call Close() first.");

            // ---------- 1) DXVA2 设备管理器 ----------
            // 关键：解码表面与 RT（D3DImage 后台缓冲）必须来自同一个 D3D9 设备，
            // 否则 StretchRectangle 跨设备调用非法（D3DERR_INVALIDCALL）。
            // D3D9Shared.Device 已带 PresentFlags.Video + Multithreaded（见 D3D9Shared.cs），
            // 满足 DXVA2 解码设备要求，故直接复用；不可再单独建解码设备。
            _deviceManager = new Direct3DDeviceManager();
            _deviceManager.ResetDevice(D3D9Shared.Device, _deviceManager.CreationToken);

            // ---------- 2) 创建 SourceReader：D3DManager 是创建时属性，必须在 new 之前设置 ----------
            var attrs = new MediaAttributes();
            attrs.Set(SourceReaderAttributeKeys.D3DManager, _deviceManager);
            // 解码端 DXVA 的真正开关是 D3DManager + DisableDxva=FALSE（默认即 FALSE，此处显式声明）。
            // ReadwriteEnableHardwareTransforms 只控制硬件 MFT，官方文档明确它不影响 DXVA 解码；
            // 一并开启以允许解码管线中的其它硬件 MFT。SharpDX 4.2 将其放在 SinkWriterAttributeKeys（同一 GUID）。
            attrs.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1);
            attrs.Set(SourceReaderAttributeKeys.DisableDxva, 0);
            // 关键：不要 EnableVideoProcessing —— 那会插入软件 YUV→RGB 转换 MFT，把 GPU 帧变成 CPU 帧

            _reader = new SourceReader(filePath, attrs);
            _reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

            long duration = 0;
            try
            {
                duration = _reader.GetPresentationAttribute<long>(SourceReaderIndex.MediaSource, PresentationDescriptionAttributeKeys.Duration);
            }
            catch (SharpDXException ex)
            {
                Trace.TraceWarning($"Duration 不可用（直播源/未写入元数据）：{ex.Message}");
            }
            Duration = duration / 10000000.0;

            // ---------- 3) 媒体类型协商：按官方示例只指定 MajorType + Subtype，不设 FrameSize ----------
            // 设 FrameSize 会干扰解码器的输出协商（日志中的 Currentmediatypechanged），
            // 且解码器可能因对齐需要调整实际尺寸；应在 SetCurrentMediaType 后读回协商结果。
            using (var output = new MediaType())
            {
                output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                output.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
                _reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, output);
            }

            // 读回解码器实际协商的输出尺寸（可能带对齐 padding）
            using (var current = _reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
            {
                long frameSize = current.Get(MediaTypeAttributeKeys.FrameSize);
                _width = (int)(frameSize >> 32);
                _height = (int)(frameSize & 0xFFFFFFFF);
                Trace.WriteLine($"Decoder output: {_width}x{_height}, subtype={current.Get(MediaTypeAttributeKeys.Subtype)}");
            }

            // ---------- 4) 创建 RT 表面（D3DImage 背板）并绑定 ----------
            _dirtyRect = new Int32Rect(0, 0, _width, _height);
            lock (D3D9Shared.DeviceLock)
            {
                _renderTargetTexture = new Texture(D3D9Shared.Device, _width, _height, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default);
                _renderTargetSurface = _renderTargetTexture.GetSurfaceLevel(0);
            }
            BindBackBuffer(_renderTargetSurface.NativePointer);

            // ---------- 5) 启动解码线程 ----------
            _hardwareDecodedFrames = 0;
            _skippedFrames = 0;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _decodeThread = new Thread(() => DecodeLoop(token)) { IsBackground = true, Name = "MF-DXVA2-Decode" };
            _decodeThread.Start();
            Trace.WriteLine($"Example05 Opened: {filePath}, Duration={Duration:F2}s");
        }

        /// <summary>解码循环：ReadSample 拉帧 → GPU 表面 StretchRect → 通知 UI 刷新</summary>
        private void DecodeLoop(CancellationToken token)
        {
            var clock = Stopwatch.StartNew();
            long lastTimestamp = -1;
            int frameCounter = 0;

            try
            {
                while (!token.IsCancellationRequested)
                {
                    int actualStreamIndex;
                    SourceReaderFlags sourceReaderFlags;
                    long timestamp;

                    using (var sample = _reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlags.None, out actualStreamIndex, out sourceReaderFlags, out timestamp))
                    {
                        if (sample == null)
                        {
                            if ((sourceReaderFlags & SourceReaderFlags.Endofstream) != 0)
                            {
                                // 循环播放：seek 回起点 + Flush 丢弃缓冲队列
                                _reader.SetCurrentPosition(0L);
                                _reader.Flush(SourceReaderIndex.FirstVideoStream);
                                clock.Restart();
                                lastTimestamp = -1;
                            }
                            continue;
                        }

                        // 每帧 Trace 会在高帧率下产生大量字符串分配，仅首帧/每 100 帧输出
                        if (frameCounter++ % 100 == 0)
                            Trace.WriteLine($"ActualStreamIndex:{actualStreamIndex} SourceReaderFlags:{sourceReaderFlags} Timestamp:{timestamp}");

                        // 按媒体时间戳节流（ReadSample 在源速率下已基本按节奏返回，这里防止缓冲 burst）
                        long mediaMs = timestamp / 10000;
                        if (lastTimestamp >= 0 && mediaMs > lastTimestamp)
                        {
                            long elapsed = clock.ElapsedMilliseconds;
                            long wait = mediaMs - elapsed;
                            if (wait > 2) Thread.Sleep((int)Math.Min(wait, 100));
                        }
                        lastTimestamp = mediaMs;

                        // 优先尝试 DXVA2 GPU 帧；失败则只计数跳过（NV12 软解尚未实现）
                        // MSDN: 必须 sample.GetBufferByIndex(0) 后对 buffer 调 MFGetService(MR_BUFFER_SERVICE)，
                        //       直接在 IMFSample 上调 GetService 会返回 E_NOINTERFACE。
                        IntPtr surfacePtr;
                        try
                        {
                            using (var buffer = sample.GetBufferByIndex(0))
                            {
                                MediaFactory.GetService(buffer, MediaServiceKeys.Buffer, IID_IDirect3DSurface9, out surfacePtr);
                            }
                        }
                        catch (SharpDXException ex)
                        {
                            // 首帧记录具体 HRESULT：E_NOINTERFACE 表示 buffer 是 CPU 内存（软解）
                            if (_skippedFrames == 0)
                            {
                                Trace.TraceWarning($"Example05 GetService(IDirect3DSurface9) failed: [0x{ex.ResultCode.Code:X8}] {ex.Message}");
                            }
                            surfacePtr = IntPtr.Zero;
                        }

                        if (surfacePtr != IntPtr.Zero)
                        {
                            if (RenderGpuFrame(surfacePtr))
                            {
                                Interlocked.Increment(ref _hardwareDecodedFrames);
                            }
                            else
                            {
                                int skipped = Interlocked.Increment(ref _skippedFrames);
                                if (skipped == 1 || skipped % 100 == 0)
                                    Trace.TraceWarning($"Example05: GPU 帧拷贝失败（累计跳过 {skipped} 帧）");
                            }
                        }
                        else
                        {
                            // 输出类型为 NV12：ConvertToContiguousBuffer 返回 Y+UV 平面数据，
                            // 不能按 RGB32 逐行拷贝（会越界读触发 AccessViolationException）。
                            int skipped = Interlocked.Increment(ref _skippedFrames);
                            if (skipped == 1 || skipped % 100 == 0)
                            {
                                Trace.TraceWarning($"Example05: 帧未走 DXVA2，NV12 软解未实现（累计跳过 {skipped} 帧）");
                            }
                        }

                        // 通知 UI 线程 AddDirtyRect（不阻塞解码线程）
                        _dispatcher.BeginInvoke(new Action(Invalidate));
                    }
                }
            }
            catch (SharpDXException ex)
            {
                if (!token.IsCancellationRequested)
                    Trace.TraceError($"Example05 DecodeLoop SharpDXException: [0x{ex.ResultCode.Code:X8}] {ex.Message}");
            }
            catch (OperationCanceledException) { /* 正常退出 */ }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    Trace.TraceError($"Example05 DecodeLoop: {ex}");
            }
            finally
            {
                Trace.WriteLine($"Example05 DecodeLoop exit. HW={_hardwareDecodedFrames}, Skipped={_skippedFrames}");
            }
        }

        /// <summary>GPU 路径：DXVA2 解码表面 → StretchRectangle → RT。返回本帧是否拷贝成功。</summary>
        private bool RenderGpuFrame(IntPtr surfacePtr)
        {
            IntPtr deviceHandle;
            _deviceManager.OpenDeviceHandle(out deviceHandle);
            try
            {
                Device lockedDevice;
                _deviceManager.LockDevice(deviceHandle, out lockedDevice, new RawBool(true));
                try
                {
                    // GetService 返回的接口已 AddRef；SharpDX Surface 包装器 Dispose 时 Release —— 严格配对
                    using (var source = Surface.FromPointer<Surface>(surfacePtr))
                    {
                        // 同设备拷贝用 None（不要求驱动支持滤波，与 D3D9SurfaceRenderer 一致）。
                        // SharpDX 将 HRESULT 方法包装为 void，失败抛 SharpDXException；此处就地捕获，
                        // 单帧失败不应终止整个解码循环，但必须记录 HRESULT 以便定位黑屏根因。
                        lock (D3D9Shared.DeviceLock)
                        {
                            lockedDevice.StretchRectangle(source, _renderTargetSurface, TextureFilter.None);
                        }
                        return true;
                    }
                }
                catch (SharpDXException ex)
                {
                    if (_skippedFrames == 0)
                    {
                        Trace.TraceWarning($"Example05 StretchRectangle failed [0x{ex.ResultCode.Code:X8}] {ex.Message}" +
                            "（源/目标必须同设备，且驱动需支持 NV12→A8R8G8B8 转换）。");
                    }
                    return false;
                }
                finally
                {
                    _deviceManager.UnlockDevice(deviceHandle, new RawBool(false));
                }
            }
            finally
            {
                _deviceManager.CloseDeviceHandle(deviceHandle);
            }
        }

        /// <summary>UI 线程：绑定 D3DImage 后台缓冲（供首次绑定与设备恢复时重绑）</summary>
        private void BindBackBuffer(IntPtr backBufferPtr)
        {
            Action action = () =>
            {
                try
                {
                    _imageSource.Lock();
                    _imageSource.SetBackBuffer(D3DResourceType.IDirect3DSurface9, backBufferPtr);
                    _imageSource.Unlock();
                }
                catch (Exception ex)
                {
                    Trace.TraceError($"Example05 BindBackBuffer: {ex.Message}");
                }
            };
            if (_dispatcher.CheckAccess()) action();
            else _dispatcher.Invoke(action);
        }

        /// <summary>UI 线程：标记脏矩形，触发 WPF 呈现</summary>
        private void Invalidate()
        {
            if (_disposed != 0 || !_imageSource.IsFrontBufferAvailable) return;
            try
            {
                _imageSource.Lock();
                _imageSource.AddDirtyRect(_dirtyRect);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"Example05 Invalidate: {ex.Message}");
            }
            finally
            {
                try { _imageSource.Unlock(); } catch { /* 设备丢失 */ }
            }
        }

        /// <summary>停止解码线程并释放所有资源（UI 线程调用）</summary>
        public void Close()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            // 先取消并等待线程，确保不再触碰即将释放的 Reader/Surface
            try { _cts?.Cancel(); } catch { }
            if (_decodeThread != null && _decodeThread.IsAlive)
            {
                try { _decodeThread.Join(1000); }
                catch (Exception ex) { Trace.TraceWarning($"Example05 Join: {ex.Message}"); }
            }
            _decodeThread = null;
            try { _cts?.Dispose(); } catch { }
            _cts = null;

            // UI 线程解绑背板（D3DImage 亲和性）
            try
            {
                if (_dispatcher.CheckAccess())
                {
                    _imageSource.Lock();
                    _imageSource.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
                    _imageSource.Unlock();
                }
                else
                {
                    _dispatcher.Invoke(new Action(() =>
                    {
                        try
                        {
                            _imageSource.Lock();
                            _imageSource.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
                            _imageSource.Unlock();
                        }
                        catch { }
                    }));
                }
            }
            catch { }

            // GPU 资源释放必须在 DeviceLock 内
            lock (D3D9Shared.DeviceLock)
            {
                _renderTargetSurface?.Dispose(); _renderTargetSurface = null;
                _renderTargetTexture?.Dispose(); _renderTargetTexture = null;
            }

            // Reader → DeviceManager 顺序释放（设备管理器持有对 D3D9 设备的引用）
            try { _reader?.Dispose(); } catch { }
            _reader = null;
            try { _deviceManager?.Dispose(); } catch { }
            _deviceManager = null;
            // D3D9Shared.Device 是进程级共享设备，本类不负责释放。

            _image.Source = null;
            Trace.WriteLine("Example05 Closed.");
        }

        public void Dispose() => Close();
    }
}
