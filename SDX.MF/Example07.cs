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

namespace SDX.MF
{
    /// <summary>
    /// 解码后的帧（PNG 解码产物，纯字节数据，无 Dispatcher 亲和性）
    /// </summary>
    class DecodedFrame : IDisposable
    {
        public byte[] Pixels;
        public int Stride;
        public int Width;
        public int Height;
        public PixelFormat Format;

        /// <summary>ms</summary>
        public long Timestamp;

        public void Dispose()
        {
            Pixels = null;
        }
    }

    /// <summary>
    /// 示例07：SourceReader 原生模式（不做解码协商）+ WPF PngBitmapDecoder 逐帧解码 + WriteableBitmap 渲染。
    /// 适用：MOV 容器内封装 PNG 视频（FOURCC 'png '）的文件，如 1.mov / 4K_Alpha.mov —— MF 无对应解码 MFT，
    /// SetCurrentMediaType(Rgb32) 会以 MF_E_TOPO_CODEC_NOT_FOUND 失败；因此本示例完全跳过解码协商，
    /// 由 SourceReader 只做容器解析（demux/时间戳/Seek），压缩样本原样吐出，用 WIC 逐帧解成 Bgra32。
    /// 验证点：MF 的 MPEG-4 Source 对 'png ' sample description 能否正常建立流并吐样本（本示例的核心 spike）。
    /// </summary>
    public class Example07
    {
        private readonly Image _image;

        private SourceReader _sourceReader;
        private Int32Rect _rect;
        private WriteableBitmap _writeableBitmap;

        private Task _decodeTask;
        private CancellationTokenSource _decodeCts;

        private long _nextRenderTimestamp = -1;
        private readonly Stopwatch _mediaClock;
        private readonly ConcurrentQueue<DecodedFrame> _decodedFrames;

        /// <summary>持续时间，单位：秒</summary>
        public double Duration { get; private set; } = 0;

        public Example07(Image image)
        {
            _image = image;
            _decodedFrames = new ConcurrentQueue<DecodedFrame>();
            _mediaClock = new Stopwatch();
            CompositionTarget.Rendering += CompositionTarget_Rendering;
        }

        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            if (_mediaClock.IsRunning && !_decodedFrames.IsEmpty)
            {
                // 首帧到达时在 UI 线程按队首帧的真实像素格式创建 WriteableBitmap
                if (_writeableBitmap == null)
                {
                    if (!_decodedFrames.TryPeek(out var first) || first.Timestamp == long.MinValue) return;

                    _writeableBitmap = new WriteableBitmap(first.Width, first.Height, 96.0, 96.0, first.Format, null);
                    _rect = new Int32Rect(0, 0, first.Width, first.Height);
                    _image.Source = _writeableBitmap;
                    Trace.WriteLine($"Example07 WriteableBitmap created: {first.Width}x{first.Height} format={first.Format}");
                }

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
                    _writeableBitmap.WritePixels(_rect, frame.Pixels, frame.Stride, 0);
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
            if (!source.IsFile) throw new NotImplementedException("Example07 仅支持本地文件");

            var url = source.LocalPath;

            // 原生模式：不给解码相关属性（EnableVideoProcessing 只做格式转换，对无解码器的编码毫无意义）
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
                Trace.TraceWarning($"Example07 无时长元数据: {ex.Message}");
            }
            Duration = duration / 10000000.0;
            Trace.WriteLine($"Example07 Duration:{Duration:F2}s");

            // 读取原生（压缩）媒体类型 —— 不调用 SetCurrentMediaType，保持压缩样本输出
            using (var mediaType = _sourceReader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0))
            {
                var frameSize = mediaType.Get(MediaTypeAttributeKeys.FrameSize);
                var width = (int)(frameSize >> 32);
                var height = (int)(frameSize & 0xFFFFFFFF);
                Trace.WriteLine($"Example07 FrameSize:{width}x{height}");

                var frameRate = mediaType.Get(MediaTypeAttributeKeys.FrameRate);
                var num = (int)(frameRate >> 32);
                var den = (int)(frameRate & 0xFFFFFFFF);
                Trace.WriteLine($"Example07 FrameRate:{(double)num / den:F2}fps");

                var subtype = mediaType.Get(MediaTypeAttributeKeys.Subtype);
                // 'png ' 的 MF subtype 应为 {20676E70-0000-0010-8000-00AA00389B71}（FOURCC 型 GUID）
                Trace.WriteLine($"Example07 Native SubType:{subtype}");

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

            while (!cancellationToken.IsCancellationRequested)
            {
                if (_sourceReader == null) break;

                if (_decodedFrames.Count > 4)
                {
                    await Task.Delay(2, cancellationToken);
                    continue;
                }

                using (var sample = _sourceReader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlags.None, out var actualStreamIndex, out var sourceReaderFlags, out var timestamp))
                {
                    if (sample == null)
                    {
                        if (sourceReaderFlags.HasFlag(SourceReaderFlags.Endofstream))
                        {
                            Trace.WriteLine($"Example07 EndOfStream，共 {frameCount} 帧，循环播放");
                            frameCount = 0;
                            _sourceReader.SetCurrentPosition(0L);
                            _sourceReader.Flush(SourceReaderIndex.FirstVideoStream);

                            // 入队一个"起点标记"，让渲染线程把媒体时钟归零后重新起步
                            _decodedFrames.Enqueue(new DecodedFrame { Timestamp = long.MinValue });
                            continue;
                        }
                        continue; // 格式变化等非致命标志，读下一帧
                    }

                    decodeWatch.Restart();

                    byte[] pngData = null;

                    using (var buffer = sample.ConvertToContiguousBuffer())
                    {
                        var ptr = buffer.Lock(out var maxLength, out var currentLength);
                        try
                        {
                            pngData = new byte[currentLength];
                            Marshal.Copy(ptr, pngData, 0, currentLength);
                        }
                        finally
                        {
                            buffer.Unlock();
                        }

                        // WIC 解码：MOV 里的 PNG 样本就是一帧完整的 PNG 图片
                        using (var ms = new MemoryStream(pngData))
                        {
                            var decoder = new PngBitmapDecoder(ms, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                            var pngFrame = decoder.Frames[0];

                            int stride = (pngFrame.PixelWidth * pngFrame.Format.BitsPerPixel + 7) / 8;
                            var pixels = new byte[stride * pngFrame.PixelHeight];
                            pngFrame.CopyPixels(pixels, stride, 0);

                            _decodedFrames.Enqueue(new DecodedFrame
                            {
                                Pixels = pixels,
                                Stride = stride,
                                Width = pngFrame.PixelWidth,
                                Height = pngFrame.PixelHeight,
                                Format = pngFrame.Format,
                                Timestamp = timestamp / 10000,
                            });
                        }
                    }

                    frameCount++;
                    if (frameCount % 10 == 0 || frameCount <= 3)
                        Trace.WriteLine($"Example07 #{frameCount} t={timestamp / 10000000.0:F3}s decode={decodeWatch.ElapsedMilliseconds}ms bytes={pngData.Length}");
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
            _writeableBitmap = null;
            _image.Source = null;
        }
    }
}
