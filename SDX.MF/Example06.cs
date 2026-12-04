using System;
using System.Diagnostics;
using System.Threading;
using System.Windows.Controls;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using SharpDX.MediaFoundation;
using SpaceCG.Renderer;
using SpaceCG.Renderer.D3D11;

namespace SDX.MF
{
    /// <summary>
    /// 示例6：SourceReader + D3D11VA 硬解 → D3D11 VideoProcessor(NV12→BGRA) → D3D9 共享纹理 → D3DImage 上屏。
    /// <para>与 Example05（D3D9 DXVA2）的区别：使用 IMFDXGIDeviceManager 绑定的 D3D11 设备，
    /// HEVC/H.265 在现代 Windows 上只有 D3D11VA 路径才会启用硬件解码 MFT。</para>
    /// <para>判定硬解的唯一可靠指标：GPU Engine \videodecode 计数器 > 0（不能只看 GetService 是否成功）。</para>
    /// </summary>
    /// <remarks>
    /// 线程模型：Open/Close 在 UI 线程；解码线程为后台 Thread；所有 D3D11 资源操作持有 D3D11Shared.ContextLock；
    /// UpdateDisplay 必须切回 UI 线程。
    /// </remarks>
    public sealed class Example06 : IDisposable
    {
        private readonly Image _image;

        private D3DImageRenderer _renderer;
        private DXGIDeviceManager _dxgiManager;
        private SourceReader _reader;

        private Thread _decodeThread;
        private CancellationTokenSource _cts;
        private int _disposed;
        private int _decodedFrames;

        public int DecodedFrames => Volatile.Read(ref _decodedFrames);

        // D3D11 VideoProcessor：把解码输出的 NV12 转为 BGRA 共享纹理
        private VideoDevice _videoDevice;
        private VideoContext _videoContext;
        private VideoProcessorEnumerator _vpEnumerator;
        private VideoProcessor _videoProcessor;
        private Texture2D _bgraTexture;
        private VideoProcessorOutputView _vpOutputView;
        private int _vpWidth, _vpHeight;

        /// <summary>必须在 UI 线程构造</summary>
        public Example06(Image image)
        {
            if (image == null) throw new ArgumentNullException(nameof(image));
            _image = image;
        }

        /// <summary>打开文件并开始解码渲染（UI 线程调用）</summary>
        public void Open(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentNullException(nameof(filePath));
            if (_cts != null || _decodeThread != null) throw new InvalidOperationException("Already opened. Call Close() first.");

            // ---------- 1) D3D11 设备 + D3DImage 渲染器 ----------
            D3D11Shared.EnsureInitialized();

            _renderer = new D3DImageRenderer();
            _image.Source = _renderer.Source;

            // ---------- 2) DXGI 设备管理器（D3D11VA 的关键）----------
            _dxgiManager = new DXGIDeviceManager();
            _dxgiManager.ResetDevice(D3D11Shared.Device);

            var attrs = new MediaAttributes();
            attrs.Set(SourceReaderAttributeKeys.D3DManager, _dxgiManager);
            // 官方示例要求：允许硬件 MFT + 不禁用 DXVA；不要 EnableVideoProcessing（会插入软件转换 MFT）
            attrs.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1);
            attrs.Set(SourceReaderAttributeKeys.DisableDxva, 0);

            _reader = new SourceReader(filePath, attrs);
            _reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

            // ---------- 3) 协商输出 NV12（D3D11VA 解码器的原生输出格式）----------
            using (var output = new MediaType())
            {
                output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                output.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
                _reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, output);
            }

            int width, height;
            using (var current = _reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
            {
                long frameSize = current.Get(MediaTypeAttributeKeys.FrameSize);
                width = (int)(frameSize >> 32);
                height = (int)(frameSize & 0xFFFFFFFF);
                Trace.WriteLine($"Example06 Decoder output: {width}x{height}, subtype={current.Get(MediaTypeAttributeKeys.Subtype)}");
            }

            // ---------- 4) 初始化 D3D11 VideoProcessor（NV12 → BGRA）----------
            EnsureVideoProcessor(width, height);

            // ---------- 5) 启动解码线程 ----------
            _decodedFrames = 0;
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _decodeThread = new Thread(() => DecodeLoop(token, width, height))
            {
                IsBackground = true,
                Name = "MF-D3D11VA-Decode"
            };
            _decodeThread.Start();
            Trace.WriteLine($"Example06 Opened: {filePath}");
        }

        /// <summary>创建 NV12→BGRA 的 D3D11 VideoProcessor 及 BGRA 共享纹理</summary>
        private void EnsureVideoProcessor(int width, int height)
        {
            if (_videoProcessor != null && _vpWidth == width && _vpHeight == height) return;

            ReleaseVideoProcessor();

            lock (D3D11Shared.ContextLock)
            {
                _videoDevice = D3D11Shared.Device.QueryInterface<VideoDevice>();
                _videoContext = D3D11Shared.Device.ImmediateContext.QueryInterface<VideoContext>();

                var desc = new VideoProcessorContentDescription
                {
                    InputFrameFormat = VideoFrameFormat.Progressive,
                    InputFrameRate = new Rational(30, 1),
                    InputWidth = width,
                    InputHeight = height,
                    OutputFrameRate = new Rational(30, 1),
                    OutputWidth = width,
                    OutputHeight = height,
                    Usage = VideoUsage.PlaybackNormal,
                };
                _videoDevice.CreateVideoProcessorEnumerator(ref desc, out _vpEnumerator);

                // 确认 NV12 输入 / BGRA 输出被支持
                int nv12Caps = 0, bgraCaps = 0;
                _vpEnumerator.CheckVideoProcessorFormat(Format.NV12, out nv12Caps);
                _vpEnumerator.CheckVideoProcessorFormat(Format.B8G8R8A8_UNorm, out bgraCaps);
                Trace.WriteLine($"Example06 VP format caps: NV12=0x{nv12Caps:X8}, BGRA=0x{bgraCaps:X8}");
                if ((nv12Caps & (int)VideoProcessorFormatSupport.Input) == 0)
                    throw new InvalidOperationException("VideoProcessor 不支持 NV12 输入。");
                if ((bgraCaps & (int)VideoProcessorFormatSupport.Output) == 0)
                    throw new InvalidOperationException("VideoProcessor 不支持 BGRA 输出。");

                // 取第一个 processor 类型创建
                VideoProcessor processor;
                _videoDevice.CreateVideoProcessor(_vpEnumerator, 0, out processor);
                _videoProcessor = processor;
            }

            // BGRA 共享纹理由 D3DImageRenderer 创建并管理（D3D9 侧已打开为源纹理）
            lock (D3D11Shared.ContextLock)
                _bgraTexture = _renderer.EnsureD3D11Renderer(width, height);

            lock (D3D11Shared.ContextLock)
            {
                var outDesc = new VideoProcessorOutputViewDescription
                {
                    Dimension = VpovDimension.Texture2D,
                    Texture2D = new Texture2DVpov { MipSlice = 0 },
                };
                VideoProcessorOutputView outputView;
                _videoDevice.CreateVideoProcessorOutputView(_bgraTexture, _vpEnumerator, outDesc, out outputView);
                _vpOutputView = outputView;
            }

            _vpWidth = width;
            _vpHeight = height;
        }

        /// <summary>解码循环：ReadSample → 取 D3D11 NV12 纹理 → VP 转 BGRA → D3D9 呈现</summary>
        private void DecodeLoop(CancellationToken token, int width, int height)
        {
            var clock = Stopwatch.StartNew();
            long firstTimestamp = -1; // 本轮播放首帧的媒体时间戳（100ns）
            long lastTimestamp = -1;  // 上一帧媒体时间戳（ms），用于检测回退
            try
            {
                while (!token.IsCancellationRequested)
                {
                    int actualStreamIndex;
                    SourceReaderFlags flags;
                    long timestamp;

                    using (var sample = _reader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlags.None, out actualStreamIndex, out flags, out timestamp))
                    {
                        if (sample == null)
                        {
                            if ((flags & SourceReaderFlags.Endofstream) != 0)
                            {
                                _reader.SetCurrentPosition(0L);
                                _reader.Flush(SourceReaderIndex.FirstVideoStream);
                                // 循环播放：重置时钟基准，否则下一轮 wait 会是巨大负数导致全速拉帧
                                clock.Restart();
                                firstTimestamp = -1;
                                lastTimestamp = -1;
                            }
                            continue;
                        }

                        // 按媒体时间戳节流：目标播放时刻 = 本轮首帧起的媒体时间差
                        // ReadSample 对文件源会尽快返回，不节流会全速解码（CPU 爆高、播放过快）
                        // 时间戳回退（seek/循环但源未报 EndOfStream）：重新建立基准
                        if (lastTimestamp >= 0 && timestamp / 10000 < lastTimestamp - 100)
                        {
                            clock.Restart();
                            firstTimestamp = -1;
                            lastTimestamp = -1;
                        }

                        if (firstTimestamp < 0) firstTimestamp = timestamp;
                        long mediaMs = (timestamp - firstTimestamp) / 10000;
                        long elapsed = clock.ElapsedMilliseconds;
                        long wait = mediaMs - elapsed;
                        if (wait > 2)
                            token.WaitHandle.WaitOne((int)Math.Min(wait, 200));
                        lastTimestamp = mediaMs;

                        // 从 sample 的 buffer 取 IMFDXGIBuffer → ID3D11Texture2D（NV12 解码表面）
                        Texture2D nv12Texture = null;
                        using (var buffer = sample.GetBufferByIndex(0))
                        using (var dxgiBuffer = buffer.QueryInterface<DXGIBuffer>())
                        {
                            IntPtr texPtr;
                            dxgiBuffer.GetResource(Utilities.GetGuidFromType(typeof(Texture2D)), out texPtr);
                            if (texPtr != IntPtr.Zero)
                                nv12Texture = Texture2D.FromPointer<Texture2D>(texPtr);
                        }

                        if (nv12Texture != null)
                        {
                            try
                            {
                                ConvertNv12ToBgra(nv12Texture, width, height);
                                Interlocked.Increment(ref _decodedFrames);
                            }
                            catch (SharpDXException ex)
                            {
                                if (_decodedFrames == 0)
                                    Trace.TraceWarning($"Example06 VP blt failed [0x{ex.ResultCode.Code:X8}] {ex.Message}");
                            }
                            finally { nv12Texture.Dispose(); }
                        }
                        else if (_decodedFrames == 0)
                        {
                            Trace.TraceWarning("Example06: 未能从 sample 获取 D3D11 纹理（非 D3D11VA 帧）。");
                        }

                        _image.Dispatcher.BeginInvoke(new Action(() => _renderer?.UpdateDisplay()));
                    }
                }
            }
            catch (SharpDXException ex)
            {
                if (!token.IsCancellationRequested)
                    Trace.TraceError($"Example06 DecodeLoop SharpDXException: [0x{ex.ResultCode.Code:X8}] {ex.Message}");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                if (!token.IsCancellationRequested)
                    Trace.TraceError($"Example06 DecodeLoop: {ex}");
            }
            finally
            {
                Trace.WriteLine($"Example06 DecodeLoop exit. Frames={_decodedFrames}");
            }
        }

        /// <summary>NV12 纹理 → BGRA 共享纹理（全程 GPU）</summary>
        private void ConvertNv12ToBgra(Texture2D nv12Texture, int width, int height)
        {
            lock (D3D11Shared.ContextLock)
            {
                // 解码表面是 NV12，按整个纹理建 input view
                var inDesc = new VideoProcessorInputViewDescription
                {
                    FourCC = 0,
                    Dimension = VpivDimension.Texture2D,
                    Texture2D = new Texture2DVpiv { MipSlice = 0, ArraySlice = 0 },
                };
                VideoProcessorInputView inputView;
                _videoDevice.CreateVideoProcessorInputView(nv12Texture, _vpEnumerator, inDesc, out inputView);
                using (inputView)
                {
                    var stream = new VideoProcessorStream
                    {
                        Enable = new RawBool(true),
                        OutputIndex = 0,
                        InputFrameOrField = 0,
                        PastFrames = 0,
                        FutureFrames = 0,
                        PInputSurface = inputView,
                    };

                    // 输出目标 rect = 全画面
                    _videoContext.VideoProcessorSetStreamDestRect(_videoProcessor, 0,
                        new RawBool(true), new RawRectangle(0, 0, width, height));
                    _videoContext.VideoProcessorSetOutputTargetRect(_videoProcessor,
                        new RawBool(true), new RawRectangle(0, 0, width, height));

                    _videoContext.VideoProcessorBlt(_videoProcessor, _vpOutputView, 0, 1,
                        new[] { stream });
                    D3D11Shared.Device.ImmediateContext.Flush();
                }
            }

            // 共享纹理 → D3D9 RenderTarget → D3DImage
            _renderer.CommitSharedTexture();
        }

        private void ReleaseVideoProcessor()
        {
            _vpOutputView?.Dispose(); _vpOutputView = null;
            _videoProcessor?.Dispose(); _videoProcessor = null;
            _vpEnumerator?.Dispose(); _vpEnumerator = null;
            _bgraTexture = null; // 由 renderer 管理
            _videoContext?.Dispose(); _videoContext = null;
            _videoDevice?.Dispose(); _videoDevice = null;
            _vpWidth = _vpHeight = 0;
        }

        /// <summary>停止解码线程并释放资源（UI 线程调用）</summary>
        public void Close()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;

            try { _cts?.Cancel(); } catch { }
            if (_decodeThread != null && _decodeThread.IsAlive)
            {
                try { _decodeThread.Join(1000); }
                catch (Exception ex) { Trace.TraceWarning($"Example06 Join: {ex.Message}"); }
            }
            _decodeThread = null;
            try { _cts?.Dispose(); } catch { }
            _cts = null;

            ReleaseVideoProcessor();
            try { _reader?.Dispose(); } catch { }
            _reader = null;
            try { _dxgiManager?.Dispose(); } catch { }
            _dxgiManager = null;
            try { _renderer?.Dispose(); } catch { }
            _renderer = null;

            _image.Source = null;
            Trace.WriteLine("Example06 Closed.");
        }

        public void Dispose() => Close();
    }
}
