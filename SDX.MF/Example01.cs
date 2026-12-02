using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using SharpDX;
using SharpDX.MediaFoundation;
using System.Windows;
using System.Collections.Concurrent;
using System.Windows.Media.Animation;
using System.Runtime.Remoting.Messaging;

namespace SDX.MF
{
    class Frame : IDisposable
    {
        public MediaBuffer Buffer { get; set; }

        /// <summary>
        /// ms
        /// </summary>
        public long Timestamp { get; set; }

        public SourceReaderFlags SourceReaderFlags { get; set; }

        public int Index { get; set; }

        public void Dispose()
        {
            Buffer?.Dispose();
        }
    }

    /// <summary>
    /// 测试示例，学习
    /// </summary>
    public class Example01
    {
        private readonly Image _image;

        private SourceReader _sourceReader;
        private Int32Rect _rect;
        private WriteableBitmap _writeableBitmap;

        private Task _decodeTask;
        private CancellationTokenSource _decodeCts;

        private bool _isRealTimeStream = false;
        private long _nextRenderTimestamp = -1;

        private readonly Stopwatch _mediaClock;
        private readonly ConcurrentQueue<Frame> _mediaBuffers;

        /// <summary>
        /// 持续时间，单位：秒
        /// </summary>
        public double Duration { get; private set; } = 0;

        public Example01(Image image)
        {
            _image = image;
            _mediaBuffers = new ConcurrentQueue<Frame>();

            _mediaClock = new Stopwatch();
            CompositionTarget.Rendering += CompositionTarget_Rendering;
        }

        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            if (_writeableBitmap == null) return;
            if (!_mediaClock.IsRunning) return;

            if (_mediaBuffers.IsEmpty) return;

            if (!_isRealTimeStream)
            {
                var elapsed = _mediaClock.ElapsedMilliseconds;
                if (_nextRenderTimestamp > 0 && elapsed < _nextRenderTimestamp) return;
                Trace.WriteLine($"elapsed:{elapsed}ms  next:{_nextRenderTimestamp}ms");
            }

            if (_mediaBuffers.TryPeek(out var frame))
            {
                if (frame.Index == 0)
                {
                    frame.Index = -1;
                    _nextRenderTimestamp = frame.Timestamp;
                    _mediaClock.Restart();
                    return;
                }
                
                var dataPtr = frame.Buffer.Lock(out var maxLength, out var currentLength);
                try
                {
                    _writeableBitmap.WritePixels(_rect, dataPtr, currentLength, _rect.Width * 4);
                }
                finally
                {
                    frame.Buffer.Unlock();
                    frame.Dispose();
                }

                _mediaBuffers.TryDequeue(out var _);

                if (_mediaBuffers.TryPeek(out var _nextFrame))
                    _nextRenderTimestamp = _nextFrame.Timestamp;
            }
        }

        public void Open(Uri source)
        {
            if (_decodeCts != null || _decodeTask != null) return;

            var url = string.Empty;
            if (source.IsFile)
            {
                url = source.LocalPath;
                _isRealTimeStream = false;

                var attributes = new MediaAttributes();
                attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1);

                _sourceReader = new SourceReader(url, attributes);
                _sourceReader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

                long duration = 0;
                try
                {
                    duration = _sourceReader.GetPresentationAttribute<long>(SourceReaderIndex.MediaSource, PresentationDescriptionAttributeKeys.Duration);
                }
                catch (SharpDXException ex)
                {
                    // 源没有时长元数据（直播源、部分封装）——按"未知"处理
                    Trace.TraceWarning($"{ex.GetType().Name} {ex.Message}");
                }

                Duration = duration / 10000000.0;
                Trace.WriteLine($"Duration:{duration / 10000000.0:F2}s");
            }
            else if (source.Scheme.ToLower() == "device")
            {
                var deviceAttributes = new MediaAttributes();
                switch (source.Host.ToLower())
                {
                    case "camera":
                        deviceAttributes.Set(CaptureDeviceAttributeKeys.SourceType, CaptureDeviceAttributeKeys.SourceTypeVideoCapture.Guid);
                        break;
                }

                MediaSource mediaSource;
                Activate[] devices = MediaFactory.EnumDeviceSources(deviceAttributes);
                foreach (var device in devices)
                {
                    Trace.WriteLine($"Device:{device.Get(CaptureDeviceAttributeKeys.FriendlyName)}");
                }

                _isRealTimeStream = true;

                var index = int.Parse(source.Segments[1]);
                mediaSource = devices[index].ActivateObject<MediaSource>();

                var attributes = new MediaAttributes();
                attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1);

                _sourceReader = new SourceReader(mediaSource, attributes);
                _sourceReader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
            }
            else
            {
                throw new NotImplementedException();
            }

            using (var mediaType = _sourceReader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0))
            {
                var frameSize = mediaType.Get(MediaTypeAttributeKeys.FrameSize);
                var width = (int)(frameSize >> 32);
                var height = (int)(frameSize & 0xFFFFFFFF);
                Trace.WriteLine($"FrameSize:{width}x{height}");

                var frameRate = mediaType.Get(MediaTypeAttributeKeys.FrameRate);
                var num = (int)(frameRate >> 32);
                var den = (int)(frameRate & 0xFFFFFFFF);
                Trace.WriteLine($"FrameRate:{(double)num / den:F2}fps");

                var subtype = mediaType.Get(MediaTypeAttributeKeys.Subtype);  // 编码格式 GUID
                Trace.WriteLine($"SubType:{subtype}");

                // 协商输出为 RGB32（无 alpha，MF Source Reader 的硬限制）
                var outputType = new MediaType();
                outputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                outputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32); // 常量是 Rgb32 不是 RGB32
                outputType.Set(MediaTypeAttributeKeys.FrameSize, frameSize);

                _sourceReader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, outputType);

                _rect = new Int32Rect(0, 0, width, height);
                _writeableBitmap = new WriteableBitmap(width, height, 96.0, 96.0, PixelFormats.Bgr32, null);
                _image.Source = _writeableBitmap;
            }

            _mediaClock.Start();
            _decodeCts = new CancellationTokenSource();
            _decodeTask = Task.Run(() => LoopDecode(_decodeCts.Token), _decodeCts.Token);
        }

        private async Task LoopDecode(CancellationToken cancellationToken)
        {
            var frameCount = 0;
            var clock = Stopwatch.StartNew();

            while (!cancellationToken.IsCancellationRequested)
            {
                if (_sourceReader == null) break;

                if (_mediaBuffers.Count > 3)
                {
                    Trace.WriteLine($"Buffer Queue isFull.");
                    await Task.Delay(2, cancellationToken);
                    continue;
                }

                using (var sample = _sourceReader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlags.None, out var actualStreamIndex, out var sourceReaderFlags, out var timestamp))
                {
                    Trace.WriteLine($"ActualStreamIndex:{actualStreamIndex} SourceReaderFlags:{sourceReaderFlags} Timestamp:{timestamp}");

                    if (sample == null)
                    {
                        if (sourceReaderFlags.HasFlag(SourceReaderFlags.Endofstream))
                        {
                            Trace.WriteLine($"EndofStram");
                            frameCount = 0;
                            _sourceReader.SetCurrentPosition(0L);          // 跳到开始位置
                            _sourceReader.Flush(SourceReaderIndex.FirstVideoStream); // 丢弃 seek 前已缓冲的队列
                            continue;
                        }
                        continue; // 格式变化等非致命标志，读下一帧
                    }

                    var buffer = sample.ConvertToContiguousBuffer();
                    _mediaBuffers.Enqueue(new Frame() { Buffer = buffer, Index = frameCount, Timestamp = timestamp / 10000, SourceReaderFlags = sourceReaderFlags });

                    frameCount++;
                    Trace.WriteLine($"#{frameCount} t={timestamp / 10000000.0:F3}s flags={sourceReaderFlags}");
                }                
            }
        }

        public void Close()
        {
            _mediaClock.Stop();
            try { _decodeCts?.Cancel(); }
            catch { }

            try
            {
                _decodeTask?.Wait(100);
                _decodeTask?.Dispose();
            }
            finally
            {
                _decodeTask = null;
            }

            try { _decodeCts?.Dispose(); }
            finally { _decodeTask = null; }

            while (!_mediaBuffers.IsEmpty)
            {
                if (_mediaBuffers.TryDequeue(out var mediaBuffer))
                {
                    mediaBuffer.Dispose();
                }
            }

            _sourceReader?.Dispose();
        }

        public void Seek(long milliseconds)
        {
            if (_isRealTimeStream) return;
            //reader.SetCurrentPosition(2_000_000L);          // 跳到 200ms
            //reader.Flush(SourceReaderIndex.FirstVideoStream); // 丢弃 seek 前已缓冲的队列
        }
    }
}
