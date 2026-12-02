using System;
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.MediaFoundation;
using SpaceCG.Renderer;
using SpaceCG.Renderer.D3D11;

namespace SDX.MF
{
    /// <summary>
    /// 示例2：MediaEngine（IMFMediaEngine）帧服务器模式播放测试。
    /// <para>DXGIDeviceManager 绑定 D3D11 设备 → MediaEngine 加载媒体 →</para>
    /// <para>渲染线程 OnVideoStreamTick 轮询帧就绪 → TransferVideoFrame 直接写入渲染器的
    /// D3D11 共享纹理 → D3DImage 上屏。</para>
    /// </summary>
    /// <remarks>
    /// MF 帧服务器的目标必须是带 KMT 共享句柄的纹理：改用普通 Default 纹理时，首帧后
    /// TransferVideoFrame 会持续返回 E_INVALIDARG，或写入空内容导致白屏。共享纹理由
    /// D3DImageRenderer 统一管理，MF 写入后在本上下文补一次 Flush 再刷新显示。
    /// </remarks>
    public class Example02 : IDisposable
    {
        private readonly Image _image;

        private D3DImageRenderer _renderer;
        private DXGIDeviceManager _dxgiManager;
        private MediaEngine _mediaEngine;
        private MediaEngineEx _engineEx;

        private Task _renderTask;
        private CancellationTokenSource _renderCts;

        private const int IdleSleepMs = 4;

        public Example02(Image image)
        {
            _image = image;
        }

        /// <summary>
        /// 初始化 MediaEngine 并开始播放。
        /// </summary>
        /// <param name="url">媒体文件路径或 URL（要求 MF 可解码的编码格式）</param>
        public void Open(string url)
        {
            if (_engineEx != null) throw new InvalidOperationException("Example02 already opened.");

            D3D11Shared.EnsureInitialized();

            TraceMediaInfo(url);

            _renderer = new D3DImageRenderer();
            _image.Source = _renderer.Source;

            _dxgiManager = new DXGIDeviceManager();
            _dxgiManager.ResetDevice(D3D11Shared.Device);

            var attributes = new MediaEngineAttributes();
            attributes.DxgiManager = _dxgiManager;
            attributes.VideoOutputFormat = (int)Format.B8G8R8A8_UNorm;

            using (MediaEngineClassFactory factory = new MediaEngineClassFactory())
            {
                _mediaEngine = new MediaEngine(factory, attributes, MediaEngineCreateFlags.None, OnMediaEngineEvent);
            }

            _engineEx = _mediaEngine.QueryInterface<MediaEngineEx>();
            _engineEx.Loop = true;

            _engineEx.Source = url;
            _engineEx.Load();
            _engineEx.Play();

            _renderCts = new CancellationTokenSource();
            _renderTask = Task.Factory.StartNew(() => RenderLoop(_renderCts.Token), _renderCts.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private void OnMediaEngineEvent(MediaEngineEvent mediaEvent, long param1, int param2)
        {
            // TimeUpdate 每秒数十次，无需逐条记录
            if (mediaEvent == MediaEngineEvent.TimeUpdate) return;
            Trace.WriteLine($"Example02 MediaEngine Event: {mediaEvent}");
        }

        /// <summary>
        /// 用 SourceReader 读取并输出源文件的媒体/编码基本信息（宽高、帧率、码率、编码 FourCC、时长、音频参数）。
        /// </summary>
        private static void TraceMediaInfo(string url)
        {
            try
            {
                using (var attributes = new MediaAttributes())
                using (var reader = new SourceReader(url, attributes))
                {
                    try
                    {
                        long duration = reader.GetPresentationAttribute<long>(
                            SourceReaderIndex.MediaSource, PresentationDescriptionAttributeKeys.Duration);
                        Trace.WriteLine($"Example02 MediaInfo Duration: {duration / 10000000.0:F3}s");
                    }
                    catch (SharpDXException)
                    {
                        Trace.WriteLine("Example02 MediaInfo Duration: unavailable");
                    }

                    try
                    {
                        using (MediaType videoType = reader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0))
                        {
                            long frameSize = videoType.Get(MediaTypeAttributeKeys.FrameSize);
                            long frameRate = videoType.Get(MediaTypeAttributeKeys.FrameRate);
                            int width = (int)(frameSize >> 32);
                            int height = (int)(frameSize & 0xFFFFFFFF);
                            int fpsNumerator = (int)(frameRate >> 32);
                            int fpsDenominator = (int)(frameRate & 0xFFFFFFFF);
                            Guid subtype = videoType.Get(MediaTypeAttributeKeys.Subtype);
                            string fourCC = Encoding.ASCII.GetString(subtype.ToByteArray(), 0, 4);

                            int bitrate;
                            try { bitrate = videoType.Get(MediaTypeAttributeKeys.AvgBitrate); }
                            catch (SharpDXException) { bitrate = 0; }

                            Trace.WriteLine($"Example02 MediaInfo Video: Width={width}, Height={height}, " +
                                $"FrameRate={fpsNumerator}/{fpsDenominator} ({(fpsDenominator > 0 ? fpsNumerator / (double)fpsDenominator : 0):F3}fps), " +
                                $"Bitrate={bitrate} bps, Codec={fourCC} ({subtype})");
                        }
                    }
                    catch (SharpDXException ex)
                    {
                        Trace.WriteLine($"Example02 MediaInfo Video: unavailable ({ex.Message})");
                    }

                    try
                    {
                        using (MediaType audioType = reader.GetNativeMediaType(SourceReaderIndex.FirstAudioStream, 0))
                        {
                            int channels = audioType.Get(MediaTypeAttributeKeys.AudioNumChannels);
                            int sampleRate = audioType.Get(MediaTypeAttributeKeys.AudioSamplesPerSecond);
                            int bits = audioType.Get(MediaTypeAttributeKeys.AudioBitsPerSample);
                            Guid subtype = audioType.Get(MediaTypeAttributeKeys.Subtype);
                            string fourCC = Encoding.ASCII.GetString(subtype.ToByteArray(), 0, 4);
                            Trace.WriteLine($"Example02 MediaInfo Audio: Channels={channels}, SampleRate={sampleRate}Hz, " +
                                $"BitsPerSample={bits}, Codec={fourCC} ({subtype})");
                        }
                    }
                    catch (SharpDXException)
                    {
                        Trace.WriteLine("Example02 MediaInfo Audio: unavailable");
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"Example02 MediaInfo failed: {ex.Message}");
            }
        }

        private void RenderLoop(CancellationToken token)
        {
            try
            {
                RenderLoopCore(token);
            }
            catch (Exception ex)
            {
                Trace.TraceError("==== Example02 RenderLoop Exception ====\r\n{0}", ex);
            }
        }

        private void RenderLoopCore(CancellationToken token)
        {
            var sourceRect = new VideoNormalizedRect { Left = 0, Top = 0, Right = 1, Bottom = 1 };
            int frameCount = 0;

            // SharpDX 4.2.0 的 OnVideoStreamTick 返回 Result.Success，S_FALSE(1) 也会被判为 true，
            // 因此不能用 bool 判断新帧；只用 pts（100ns）去重。
            long lastPts = long.MinValue;

            while (!token.IsCancellationRequested)
            {
                MediaEngineEx engineEx = _engineEx;
                if (engineEx == null) break;

                long pts;
                try
                {
                    // 返回值不可信，只取 pts
                    engineEx.OnVideoStreamTick(out pts);
                }
                catch (SharpDX.SharpDXException ex)
                {
                    // 元数据就绪前可能抛 E_FAIL，仅告警不终止渲染线程
                    Trace.TraceWarning($"Example02 OnVideoStreamTick: {ex.Message}");
                    token.WaitHandle.WaitOne(16);
                    continue;
                }

                if (pts == lastPts)
                {
                    token.WaitHandle.WaitOne(IdleSleepMs);
                    continue;
                }
                lastPts = pts;

                // 元数据就绪前 pts 也可能变化，此时 GetNativeVideoSize 抛 E_FAIL，由下面兜底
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

                Texture2D target = _renderer.EnsureD3D11Renderer(width, height);
                if (target == null || target.IsDisposed) continue;

                try
                {
                    var destinationRect = new SharpDX.Mathematics.Interop.RawRectangle(0, 0, width, height);
                    // 官方示例传的是 DXGI Surface（从纹理 QueryInterface），不是 Texture2D 本身
                    using (var surface = target.QueryInterface<Surface>())
                    {
                        engineEx.TransferVideoFrame(surface, sourceRect, destinationRect, null);
                    }

                    // MF 使用自己的上下文写入，补一次 Flush 保证 D3D9/D3DImage 读到最新帧
                    lock (D3D11Shared.ContextLock)
                    {
                        D3D11Shared.Device.ImmediateContext.Flush();
                    }

                    // 共享纹理只是输入源，需同步到 D3DImage 绑定的独立 RenderTarget
                    _renderer.CommitSharedTexture();
                }
                catch (Exception ex)
                {
                    Trace.TraceError($"Example02 TransferVideoFrame {width}x{height}: {ex.Message}");
                    Thread.Sleep(16);
                    continue;
                }

                frameCount++;
                if (frameCount == 1)
                {
                    Texture2DDescription desc = target.Description;
                    long frameBytes = (long)desc.Width * desc.Height * 4;
                    Trace.WriteLine($"Example02 first frame: Width={desc.Width}, Height={desc.Height}, " +
                        $"FrameBytes={frameBytes}, RenderFormat={desc.Format} (D3D9 RT=A8R8G8B8)");
                }

                _image.Dispatcher.BeginInvoke(new Action(() => _renderer?.UpdateDisplay()));
            }
        }

        public void Dispose()
        {
            try { _renderCts?.Cancel(); } catch { }
            try { _renderTask?.Wait(1000); } catch { }
            try { _renderTask?.Dispose(); } catch { }
            try { _renderCts?.Dispose(); } catch { }
            _renderTask = null;
            _renderCts = null;

            // 引擎对象需在渲染线程停止后销毁
            try { _engineEx?.Shutdown(); } catch { }
            try { _engineEx?.Dispose(); } finally { _engineEx = null; }
            try { _mediaEngine?.Dispose(); } finally { _mediaEngine = null; }
            try { _dxgiManager?.Dispose(); } finally { _dxgiManager = null; }

            try { _renderer?.Dispose(); } finally { _renderer = null; }
        }
    }
}
