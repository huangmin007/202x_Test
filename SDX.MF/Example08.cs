using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Collections.Concurrent;
using SharpDX;
using SharpDX.MediaFoundation;
using SpaceCG.Renderer;

namespace SDX.MF
{
    /// <summary>
    /// 示例08：SourceReader 原生模式 + HapDecoder 自解 Hap 帧。
    /// 适用：MOV 容器内 Hap1/Hap5（FOURCC 'Hap1'/'Hap5'）编码，MF 无对应解码 MFT。
    /// 链路：SourceReader 只做容器解析（demux/时间戳/Seek），压缩样本原样吐出。
    /// <para>GPU 路径（定义 HAP_GPU_RENDER 编译常量）：TryExtractDxt 只做 Snappy 解压，
    /// DXT 块直传 D3D9 压缩纹理 → HapDxt9Renderer 硬件 BC 解压 + 预乘 alpha → D3DImage。</para>
    /// <para>CPU 路径（未定义常量，#else 保留）：TryDecodeFrame 解成 Bgra32 → WriteableBitmap。</para>
    /// </summary>
    public class Example08
    {
        /// <summary>解码后的帧（纯字节数据，无 Dispatcher 亲和性）</summary>
        private class HapFrame : IDisposable
        {
            public int Stride;
            public int Width;
            public int Height;

            /// <summary>ms；long.MinValue 表示循环"起点标记"</summary>
            public long Timestamp;

#if HAP_GPU_RENDER
            /// <summary>GPU 路径：Snappy 解压后的整帧 DXT 块数据（直传 D3D9 压缩纹理）</summary>
            public byte[] Dxt;
            public bool IsDxt1;
#else
            /// <summary>CPU 路径：解码后的 Bgra32 像素数据</summary>
            public byte[] Pixels;
            public PixelFormat Format;
#endif

            public void Dispose()
            {
#if HAP_GPU_RENDER
                Dxt = null;
#else
                Pixels = null;
#endif
            }
        }

        private readonly Image _image;

#if HAP_GPU_RENDER
        /// <summary>GPU 路径：D3DImage 渲染门面（内部按帧类型创建 HapDxt9Renderer）</summary>
        private readonly D3DImageRenderer _renderer;
#endif

        private SourceReader _sourceReader;
        private Int32Rect _rect;
#if !HAP_GPU_RENDER
        private WriteableBitmap _writeableBitmap;
#endif

        private Task _decodeTask;
        private CancellationTokenSource _decodeCts;

        private long _nextRenderTimestamp = -1;
        private readonly Stopwatch _mediaClock;
        private readonly ConcurrentQueue<HapFrame> _decodedFrames;

        /// <summary>持续时间，单位：秒</summary>
        public double Duration { get; private set; } = 0;

        public Example08(Image image)
        {
            _image = image;
#if HAP_GPU_RENDER
            _renderer = new D3DImageRenderer();
            _image.Source = _renderer.Source;
#endif
            _decodedFrames = new ConcurrentQueue<HapFrame>();
            _mediaClock = new Stopwatch();
            CompositionTarget.Rendering += CompositionTarget_Rendering;
        }

        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            if (_mediaClock.IsRunning && !_decodedFrames.IsEmpty)
            {
#if !HAP_GPU_RENDER
                // 首帧到达时在 UI 线程按队首帧的真实像素格式创建 WriteableBitmap
                if (_writeableBitmap == null)
                {
                    if (!_decodedFrames.TryPeek(out var first) || first.Timestamp == long.MinValue) return;

                    _writeableBitmap = new WriteableBitmap(first.Width, first.Height, 96.0, 96.0, first.Format, null);
                    _rect = new Int32Rect(0, 0, first.Width, first.Height);
                    _image.Source = _writeableBitmap;
                    Trace.WriteLine($"Example08 WriteableBitmap created: {first.Width}x{first.Height} format={first.Format}");
                }
#endif

                var elapsed = _mediaClock.ElapsedMilliseconds;
                if (_nextRenderTimestamp > 0 && elapsed < _nextRenderTimestamp) return;
            }
            else
            {
                return;
            }

            if (_decodedFrames.TryPeek(out var frame))
            {
                if (frame.Timestamp == long.MinValue)
                {
                    // 队首是"起点标记"帧：重置媒体时钟，从这里开始计时，然后出队
                    _decodedFrames.TryDequeue(out _);
                    _nextRenderTimestamp = 0;
                    _mediaClock.Restart();
                    return;
                }

                try
                {
#if HAP_GPU_RENDER
                    // GPU 路径：DXT 块直传 D3D9 压缩纹理 → 硬件 BC 解压 + 预乘 alpha → D3DImage
                    _renderer.Render(MediaFrame.FromHapDxt(frame.Width, frame.Height, frame.Dxt, frame.IsDxt1));
                    _renderer.UpdateDisplay();
#else
                    _writeableBitmap.WritePixels(_rect, frame.Pixels, frame.Stride, 0);
#endif
                }
                finally
                {
                    _decodedFrames.TryDequeue(out _);
                    frame.Dispose();
                }

                if (_decodedFrames.TryPeek(out var next))
                    _nextRenderTimestamp = next.Timestamp;
            }
        }

        public void Open(Uri source)
        {
            if (_decodeCts != null || _decodeTask != null) return;
            if (!source.IsFile) throw new NotImplementedException("Example08 仅支持本地文件");

            var url = source.LocalPath;

            // 原生模式：不做解码协商，压缩样本原样输出
            var attributes = new MediaAttributes();
            _sourceReader = new SourceReader(url, attributes);
            _sourceReader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

            long duration = 0;
            try
            {
                duration = _sourceReader.GetPresentationAttribute<long>(SourceReaderIndex.MediaSource, PresentationDescriptionAttributeKeys.Duration);
            }
            catch (SharpDXException ex)
            {
                Trace.TraceWarning($"Example08 无时长元数据: {ex.Message}");
            }
            Duration = duration / 10000000.0;
            Trace.WriteLine($"Example08 Duration:{Duration:F2}s");

            using (var mediaType = _sourceReader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0))
            {
                var frameSize = mediaType.Get(MediaTypeAttributeKeys.FrameSize);
                var width = (int)(frameSize >> 32);
                var height = (int)(frameSize & 0xFFFFFFFF);
                Trace.WriteLine($"Example08 FrameSize:{width}x{height}");

                var frameRate = mediaType.Get(MediaTypeAttributeKeys.FrameRate);
                var num = (int)(frameRate >> 32);
                var den = (int)(frameRate & 0xFFFFFFFF);
                Trace.WriteLine($"Example08 FrameRate:{(double)num / den:F2}fps");

                var subtype = mediaType.Get(MediaTypeAttributeKeys.Subtype);
                // 'Hap5' 的 subtype 首双字为 0x35706148（小端 FOURCC），实测 Brain.mov 为 {35706148-767a-...}
                Trace.WriteLine($"Example08 Native SubType:{subtype}");

                // Hap 纹理尺寸需为 4 的倍数
                if ((width & 3) != 0 || (height & 3) != 0)
                    throw new InvalidOperationException($"Hap 纹理尺寸需为 4 的倍数: {width}x{height}");

                _rect = new Int32Rect(0, 0, width, height);
            }

            _mediaClock.Start();
            _decodeCts = new CancellationTokenSource();
            _decodeTask = Task.Run(() => LoopDecode(_decodeCts.Token), _decodeCts.Token);
        }

        private async Task LoopDecode(CancellationToken cancellationToken)
        {
            var frameCount = 0;
            var decodeWatch = new Stopwatch();
            var totalDecodeMs = 0L;

            while (!cancellationToken.IsCancellationRequested)
            {
                if (_sourceReader == null) break;

                if (_decodedFrames.Count > 4)
                {
                    await Task.Delay(2, cancellationToken);
                    continue;
                }

                using (var sample = _sourceReader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlags.None,
                    out var actualStreamIndex, out var sourceReaderFlags, out var timestamp))
                {
                    if (sample == null)
                    {
                        if (sourceReaderFlags.HasFlag(SourceReaderFlags.Endofstream))
                        {
                            Trace.WriteLine($"Example08 EndOfStream，共 {frameCount} 帧，平均解码 {totalDecodeMs / Math.Max(1, frameCount)}ms/帧，循环播放");
                            frameCount = 0;
                            _sourceReader.SetCurrentPosition(0L);
                            _sourceReader.Flush(SourceReaderIndex.FirstVideoStream);

                            // 入队一个"起点标记"，让渲染线程把媒体时钟归零后重新起步
                            _decodedFrames.Enqueue(new HapFrame { Timestamp = long.MinValue });

                            totalDecodeMs = 0;
                            continue;
                        }
                        continue; // 格式变化等非致命标志，读下一帧
                    }

                    decodeWatch.Restart();

                    using (var buffer = sample.ConvertToContiguousBuffer())
                    {
                        var ptr = buffer.Lock(out var maxLength, out var currentLength);
                        byte[] hapData;
                        try
                        {
                            hapData = new byte[currentLength];
                            Marshal.Copy(ptr, hapData, 0, currentLength);
                        }
                        finally
                        {
                            buffer.Unlock();
                        }

#if HAP_GPU_RENDER
                        // GPU 路径：只做节/chunk 解析 + Snappy 解压，不解像素（DXT 块直传 GPU）
                        if (!HapDecoder.TryExtractDxt(hapData, _rect.Width, _rect.Height, out var dxt, out var isDxt1, out var error))
                        {
                            Trace.TraceError($"Example08 Hap 解压失败（第 {frameCount + 1} 帧）: {error}");
                            continue; // 单帧失败不终止循环，便于诊断
                        }

                        _decodedFrames.Enqueue(new HapFrame
                        {
                            Dxt = dxt,
                            IsDxt1 = isDxt1,
                            Stride = _rect.Width * 4,
                            Width = _rect.Width,
                            Height = _rect.Height,
                            Timestamp = timestamp / 10000,
                        });
#else
                        // CPU 路径：Hap 自解：节/chunk 解析 + Snappy 解压 + DXT → Bgra32
                        if (!HapDecoder.TryDecodeFrame(hapData, _rect.Width, _rect.Height, out var bgra, out var error))
                        {
                            Trace.TraceError($"Example08 Hap 解码失败（第 {frameCount + 1} 帧）: {error}");
                            continue; // 单帧失败不终止循环，便于诊断
                        }

                        _decodedFrames.Enqueue(new HapFrame
                        {
                            Pixels = bgra,
                            Stride = _rect.Width * 4,
                            Width = _rect.Width,
                            Height = _rect.Height,
                            Format = PixelFormats.Bgra32,
                            Timestamp = timestamp / 10000,
                        });
#endif
                    }

                    totalDecodeMs += decodeWatch.ElapsedMilliseconds;
                    frameCount++;
                    if (frameCount % 25 == 0 || frameCount <= 3)
                        Trace.WriteLine($"Example08 #{frameCount} t={timestamp / 10000000.0:F3}s decode={decodeWatch.ElapsedMilliseconds}ms");
                }
            }
        }

        public void Close()
        {
            _mediaClock.Stop();
            CompositionTarget.Rendering -= CompositionTarget_Rendering;

            try { _decodeCts?.Cancel(); }
            catch { }

            try
            {
                _decodeTask?.Wait(200);
                _decodeTask?.Dispose();
            }
            catch { }
            finally
            {
                _decodeTask = null;
                _decodeCts?.Dispose();
                _decodeCts = null;
            }

            while (!_decodedFrames.IsEmpty)
            {
                if (_decodedFrames.TryDequeue(out var frame))
                    frame.Dispose();
            }

            _sourceReader?.Dispose();
            _sourceReader = null;
#if !HAP_GPU_RENDER
            _writeableBitmap = null;
#endif
#if HAP_GPU_RENDER
            try { _renderer?.Dispose(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
#endif
            _image.Source = null;
        }
    }
}
