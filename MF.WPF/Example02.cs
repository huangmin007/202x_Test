using System;
#nullable disable
using System.Diagnostics;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using SharpDX;
using SharpDX.Direct3D11;
using D3D9 = SharpDX.Direct3D9;
using SharpDX.DXGI;
using SharpDX.MediaFoundation;
using Device = SharpDX.Direct3D11.Device;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using SharpDX.Direct3D;
using System.Windows.Media;

namespace MF.WPF
{
    /// <summary>
    /// 示例2：MediaEngine（IMFMediaEngine）帧服务器模式播放 + SpaceCG.Rendering.SharpDX.Wpf 库渲染测试。
    /// <para>DXGIDeviceManager 绑定自建 D3D11 设备 → MediaEngine 帧服务器模式加载媒体 →</para>
    /// <para>渲染线程 OnVideoStreamTick 轮询帧就绪 → TransferVideoFrame 写入 ping-pong BGRA 共享纹理 →</para>
    /// <para>以 FrameView(PixelFormat.BGRA) 投给库的 D3DImageRenderer → 库内 CopyResource 进共享纹理 →</para>
    /// <para>D3D9 RenderTarget → D3DImage 上屏。</para>
    /// </summary>
    /// <remarks>
    /// <para>MediaEngine 帧服务器的目标必须是带 KMT 共享句柄的纹理（ResourceOptionFlags.Shared），</para>
    /// <para>改用普通 Default 纹理时首帧后 TransferVideoFrame 会持续返回 E_INVALIDARG（SDX.MF 实测结论）。</para>
    /// <para>库的 D3DImageRenderer 原本只支持 DXVA2_VLD / D3D11(按 NV12 解释) / NV12(CPU) 三种帧；</para>
    /// <para>本次为库补充了 BGRA GPU 纹理直通渲染器（D3D11BGRASurfaceRenderer）。</para>
    /// <para>已知边界：库对 DXVA2_VLD/D3D11 帧每帧重建像素渲染器（BGRA 分支不受影响）；帧队列无上限。</para>
    /// </remarks>
    public class Example02 : IDisposable
    {
        private readonly Image _image;

        //private D3DImageRenderer _renderer;      // SpaceCG.Rendering.SharpDX.Wpf 库渲染器
        private Device _device;
        private DXGIDeviceManager _dxgiManager;
        private MediaEngine _mediaEngine;
        private MediaEngineEx _engineEx;

        private int _textureWidth;
        private int _textureHeight;

        private Texture2D _bgraTexture;

        private Task _renderTask;
        private CancellationTokenSource _renderCts;


        private const int IdleSleepMs = 4;

        private D3D9.Direct3DEx _direct3DEx;
        private D3D9.DeviceEx _deviceEx;

        private D3D9.Texture _d3d9Texture;
        private D3D9.Surface _d3d9Suface;

        private D3DImage _d3dImage;

        /// <summary>获取桌面窗口句柄（D3D9 设备创建时的隐藏宿主窗口用）。</summary>
        [DllImport("user32.dll")]
        public static extern IntPtr GetDesktopWindow();

        public Example02(Image image)
        {
            _image = image;
            CompositionTarget.Rendering += CompositionTarget_Rendering;
        }
        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            _d3dImage.Lock();
            try
            {
                var dirtyRect = new System.Windows.Int32Rect(0, 0, _textureWidth, _textureHeight);
                _d3dImage.AddDirtyRect(dirtyRect);
            }
            catch (Exception ex)
            {
                //isException = true;
                Trace.WriteLine($"UpdateDisplay Exception Message: {ex.Message}");
            }
            finally
            {
                _d3dImage.Unlock();
            }
        }

        /// <summary>
        /// 初始化 MediaEngine 并开始播放。
        /// </summary>
        /// <param name="url">媒体文件路径或 URL（要求 MF 可解码的编码格式）</param>
        public void Open(string url)
        {
            if (_engineEx != null) throw new InvalidOperationException("Example02 already opened.");

            TraceMediaInfo(url);

            // 库渲染器：内部渲染线程按帧格式自动创建像素渲染器（BGRA → D3D11BGRASurfaceRenderer）
            //_renderer = new D3DImageRenderer();
            //_image.Source = _renderer.Source;

            var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
            FeatureLevel[][] levelGroups =
            {
                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                new[] { FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 },
                new[] { FeatureLevel.Level_9_3, FeatureLevel.Level_9_2, FeatureLevel.Level_9_1 },
            };
            var index = SelectAdapterIndex();
            var adapterLuid = GetAdapterLuid(index);
            using (var factory = new Factory4())
            using (var adapter = factory.GetAdapterByLuid(adapterLuid))
            {
                foreach (var levels in levelGroups)
                {
                    try
                    {
                        _device = new SharpDX.Direct3D11.Device(adapter, flags, levels);
                        break;
                    }
                    catch (SharpDXException ex)
                    {
                        Trace.TraceWarning($"D3D11Shared feature level {levels[0]} unavailable: {ex.Message}");
                    }
                }

                if (_device == null)
                    throw new InvalidOperationException("无法创建任何可用 feature level 的 D3D11 硬件设备。");

                using (var multithread = _device.QueryInterface<SharpDX.Direct3D11.Multithread>())
                {
                    multithread.SetMultithreadProtected(true);
                }
            }

            //_device = new Device(SharpDX.Direct3D.DriverType.Hardware, DeviceCreationFlags.BgraSupport);
            Trace.WriteLine($"Example02 D3D11 Device: FeatureLevel={_device.FeatureLevel}");

            _dxgiManager = new DXGIDeviceManager();
            _dxgiManager.ResetDevice(_device);

            CteateTexture();

            var attributes = new MediaEngineAttributes
            {
                DxgiManager = _dxgiManager,
                VideoOutputFormat = (int)Format.B8G8R8A8_UNorm,
            };

            using (MediaEngineClassFactory factory = new MediaEngineClassFactory())
            {
                _mediaEngine = new MediaEngine(factory, attributes, MediaEngineCreateFlags.None, OnMediaEngineEvent);
            }

            _engineEx = _mediaEngine.QueryInterface<MediaEngineEx>();
            // 帧服务器模式下不用引擎自带 Loop，改为收到 Ended 后手动 seek(0)+Play。
            _engineEx.Loop = true;

            _engineEx.Source = url;
            _engineEx.Load();
            _engineEx.Play();

            _renderCts = new CancellationTokenSource();
            _renderTask = Task.Factory.StartNew(() => RenderLoop(_renderCts.Token), _renderCts.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private void CteateTexture()
        {
            var description = new Texture2DDescription
            {
                Width = _textureWidth,
                Height = _textureHeight,
                Format = Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                OptionFlags = ResourceOptionFlags.Shared,
                SampleDescription = new SampleDescription(1, 0),
            };
            _bgraTexture = new Texture2D(_device, description);

            int adapterIndex = 0;
            long adapterLuid = 0;
            IntPtr sharedHandle = IntPtr.Zero;

            using (var dxgiDevice = _device.QueryInterface<SharpDX.DXGI.Device>())
            {
                using (var adapter = dxgiDevice.GetParent<Adapter>())
                {
                    adapterLuid = adapter.Description.Luid;
                }
            }
            using (var resource = _bgraTexture.QueryInterface<SharpDX.DXGI.Resource>())
            {
                sharedHandle = resource.SharedHandle;
            }

            _direct3DEx = new D3D9.Direct3DEx();
            var adapterCount = _direct3DEx.AdapterCount;
            for (var i = 0; i < adapterCount; i++)
            {
                if (_direct3DEx.GetAdapterLuid(i) == adapterLuid)
                {
                    adapterIndex = i;
                    break;
                }
            }

            var displayMode = _direct3DEx.GetAdapterDisplayMode(adapterIndex);
            var parameters = new D3D9.PresentParameters
            {
                Windowed = true,
                DeviceWindowHandle = GetDesktopWindow(),
                SwapEffect = D3D9.SwapEffect.Discard,
                PresentFlags = D3D9.PresentFlags.Video,
                PresentationInterval = D3D9.PresentInterval.Immediate,
                EnableAutoDepthStencil = false,
                BackBufferCount = 1,
                BackBufferWidth = displayMode.Width,
                BackBufferHeight = displayMode.Height,
                BackBufferFormat = displayMode.Format,
            };
            var flags = D3D9.CreateFlags.Multithreaded | D3D9.CreateFlags.FpuPreserve;
            _deviceEx = new D3D9.DeviceEx(_direct3DEx, adapterIndex, D3D9.DeviceType.Hardware, IntPtr.Zero, flags | D3D9.CreateFlags.HardwareVertexProcessing, parameters);

            _d3d9Texture = new D3D9.Texture(_deviceEx, _textureWidth, _textureHeight, 1, D3D9.Usage.RenderTarget, SharpDX.Direct3D9.Format.A8R8G8B8, D3D9.Pool.Default, ref sharedHandle);
            _d3d9Suface = _d3d9Texture.GetSurfaceLevel(0);

            _d3dImage = new D3DImage();
            _d3dImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;

            _d3dImage.Lock();
            _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _d3d9Suface.NativePointer);
            _d3dImage.Unlock();

            _image.Source = _d3dImage;
        }
        private void D3DImage_IsFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            Trace.TraceInformation($"D3DImage IsFrontBufferAvailable: {_d3dImage.IsFrontBufferAvailable}");

            _d3dImage.Lock();
            _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _d3d9Suface.NativePointer);
            _d3dImage.Unlock();
        }

        private void OnMediaEngineEvent(MediaEngineEvent mediaEvent, long param1, int param2)
        {
            // TimeUpdate 每秒数十次，无需逐条记录
            if (mediaEvent == MediaEngineEvent.TimeUpdate) return;

            // 只置标志，实际 seek/Play 放到渲染线程执行，避免回调线程重入 MediaEngine。
            //if (mediaEvent == MediaEngineEvent.Ended)

            Trace.WriteLine($"Example02 MediaEngine Event: {mediaEvent}");
        }

        /// <summary>
        /// 用 SourceReader 读取并输出源文件的媒体/编码基本信息（宽高、帧率、码率、编码 FourCC、时长、音频参数）。
        /// </summary>
        private void TraceMediaInfo(string url)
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

                            _textureWidth = width;
                            _textureHeight = height;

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
            int frameCount = 0;
            var sourceRect = new VideoNormalizedRect { Left = 0, Top = 0, Right = 1, Bottom = 1 };
            var destinationRect = new SharpDX.Mathematics.Interop.RawRectangle(0, 0, _textureWidth, _textureHeight);

            var surface = _bgraTexture.QueryInterface<Surface>();

            // SharpDX 4.2.0 的 OnVideoStreamTick 返回 Result.Success，S_FALSE(1) 也会被判为 true，
            // 因此不能用 bool 判断新帧；只用 pts（100ns）去重。
            long lastPts = long.MinValue;

            while (!token.IsCancellationRequested)
            {
                MediaEngineEx engineEx = _engineEx;
                if (engineEx == null) break;
                /*
                // 手动循环：Ended 后回到开头继续播放，重置 pts 去重基准。
                if (_loopRestartPending && Environment.TickCount64 - _lastLoopRestartTick > LoopRestartGuardMs)
                {
                    _loopRestartPending = false;
                    _lastLoopRestartTick = Environment.TickCount64;
                    try
                    {
                        // SharpDX 4.2 的 MediaEngineEx 只暴露 SetCurrentTimeEx，Normal=精确 seek
                        engineEx.SetCurrentTimeEx(0, MediaEngineSeekMode.Normal);
                        engineEx.Play();
                        lastPts = long.MinValue;
                        Trace.WriteLine("Example02 loop: seek to 0 and Play");
                    }
                    catch (SharpDXException ex)
                    {
                        Trace.TraceWarning($"Example02 loop restart failed: {ex.Message}");
                    }
                    //token.WaitHandle.WaitOne(IdleSleepMs);
                    Thread.Sleep(1);
                    continue;
                }
                */
                long pts;
                try
                {
                    // 返回值不可信，只取 pts
                    if (!engineEx.OnVideoStreamTick(out pts)) continue;
                }
                catch (SharpDXException ex)
                {
                    // 元数据就绪前可能抛 E_FAIL，仅告警不终止渲染线程
                    Trace.TraceWarning($"Example02 OnVideoStreamTick: {ex.Message}");
                    //token.WaitHandle.WaitOne(16);
                    Thread.Sleep(1);
                    continue;
                }

                if (pts == lastPts)
                {
                    //token.WaitHandle.WaitOne(IdleSleepMs);
                    Thread.Sleep(1);
                    continue;
                }
                lastPts = pts;
                /*
                // 元数据就绪前 pts 也可能变化，此时 GetNativeVideoSize 抛 E_FAIL，由下面兜底
                int width, height;
                try
                {
                    engineEx.GetNativeVideoSize(out width, out height);
                }
                catch (SharpDXException)
                {
                    Thread.Sleep(16);
                    continue;
                }
                if (width <= 0 || height <= 0)
                {
                    Thread.Sleep(16);
                    continue;
                }
                */
                Texture2D target = _bgraTexture;
                //Texture2D target = EnsureTextures(width, height);
                //Texture2D target = _renderer.T2D;
                if (target == null || target.IsDisposed) continue;
                //Trace.WriteLine($"decoder frame...");

                try
                {
                    // 官方示例传的是 DXGI Surface（从纹理 QueryInterface），不是 Texture2D 本身
                    //using (var surface = target.QueryInterface<Surface>())
                    //{
                        engineEx.TransferVideoFrame(surface, sourceRect, destinationRect, null);
                    //}

                    // MediaEngine 经设备管理器写入本设备，Flush 保证库内 CopyResource 读到最新帧
                    _device.ImmediateContext.Flush();

                    // 投递 GPU 纹理帧给库；纹理对象由本类管理，库只借用不释放（FrameView 无 Release 回调）
                    //var frame = FrameView.CreateGPUFrame(width, height, PixelFormat.BGRA, target, 0, pts / 10000000.0, frameCount);
                    //_renderer.RenderFrame(frame);
                }
                catch (Exception ex)
                {
                    Trace.TraceError($"Example02 TransferVideoFrame {_textureWidth}x{_textureHeight}: {ex.Message}");
                    Thread.Sleep(16);
                    continue;
                }

                frameCount++;
                if (frameCount == 1)
                {
                    Trace.WriteLine($"Example02 first frame: {_textureWidth}x{_textureHeight}, B8G8R8A8_UNorm -> D3DImageRenderer(PixelFormat.BGRA)");
                }

                Thread.Sleep(1);                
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

            //try { if (_textures != null) foreach (var t in _textures) t?.Dispose(); } finally { _textures = null; }
            try { _device?.Dispose(); } finally { _device = null; }

            //try { _renderer?.Dispose(); } finally { _renderer = null; }
        }


        /// <summary>选择适配器索引：NVIDIA → AMD → 其他非 Intel → 主适配器。</summary>
        public static int SelectAdapterIndex()
        {
            using (var direct3dEx = new D3D9.Direct3DEx())
            {
                var adadpterCount = direct3dEx.AdapterCount;

                for (int i = 0; i < adadpterCount; i++)
                {
                    var id = direct3dEx.GetAdapterIdentifier(i);
                    Trace.WriteLine($"Adapter[{i}] {id.Description}, VendorId=0x{id.VendorId:X4}");
                }

                for (int i = 0; i < adadpterCount; i++)
                    if (direct3dEx.GetAdapterIdentifier(i).VendorId == 0x10DE)
                        return i;

                for (int i = 0; i < adadpterCount; i++)
                    if (direct3dEx.GetAdapterIdentifier(i).VendorId == 0x1002)
                        return i;

                for (int i = 0; i < adadpterCount; i++)
                    if (direct3dEx.GetAdapterIdentifier(i).VendorId != 0x8086)
                        return i;

                return 0;
            }
        }


        /// <summary>获取适配器 LUID。</summary>
        public static long GetAdapterLuid(int adapterIndex)
        {
            using (var direct3DEx = new D3D9.Direct3DEx())
            {
                return direct3DEx.GetAdapterLuid(adapterIndex);
            }
        }

    }
}
