using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using SharpDX.MediaFoundation;
using D3D9 = SharpDX.Direct3D9;
using D3D11 = SharpDX.Direct3D11;
using System.Threading;
using System.IO;
using System.Windows.Media;
using System.ComponentModel;
using SpaceCG.Extensions;
using System.Diagnostics;
using System.Windows.Threading;
using System.Windows.Media.Imaging;
using SharpDX;

// 注意这个类是要手写的，主要解决优化的问题
namespace SpaceCG.Media
{
    /// <summary>
    /// 基于 SharpDX.MediaFoundation.MediaEngine（帧服务器模式）的自包含视频播放控件。
    /// <para>单类实现：MediaEngine → BGRA8 共享纹理 → D3D9Ex A8R8G8B8 RenderTarget → D3DImage 上屏链路内联。</para>
    /// </summary>
    /// <remarks>
    /// 媒体路径使用 <see cref="MediaSource"/>（因为 Image.Source 已被 D3DImage 占用）。设计模式下会真实解码并显示媒体的第一帧（失败时回退占位图），使 WPF 设计器可直接预览画面。
    /// </remarks>
    public sealed class MFElement : Image
    {
        #region 依赖属性
        /// <summary> 标识 <see cref="MediaSource"/> 依赖属性。</summary>
        public static readonly DependencyProperty MediaSourceProperty = DependencyProperty.Register(nameof(MediaSource), typeof(Uri), typeof(MFElement), new PropertyMetadata(null, (d, e)=>
        {
            var element = (MFElement)d;
            element.OnMediaSourceChanged();
        }));
        /// <summary> 媒体文件路径、URL 或图片 Uri。</summary>
        public Uri MediaSource
        {
            get => (Uri)GetValue(MediaSourceProperty);
            set => SetValue(MediaSourceProperty, value);
        }

        /// <summary> 标识 <see cref="AutoPlay"/> 依赖属性。</summary> 
        public static readonly DependencyProperty AutoPlayProperty = DependencyProperty.Register(nameof(AutoPlay), typeof(bool), typeof(MFElement), new PropertyMetadata(true));
        /// <summary> 加载后是否自动播放，默认为 true。</summary>
        public bool AutoPlay
        {
            get => (bool)GetValue(AutoPlayProperty);
            set => SetValue(AutoPlayProperty, value);
        }

        /// <summary> 标识 <see cref="Loop"/> 依赖属性。</summary> 
        public static readonly DependencyProperty LoopProperty = DependencyProperty.Register(nameof(Loop), typeof(bool), typeof(MFElement), new PropertyMetadata(true, (d, e) =>
        {
            var element = (MFElement)d;
            var mediaEngine = element._mediaEngine;
            if (mediaEngine != null && !mediaEngine.IsDisposed)
                mediaEngine.Loop = (bool)e.NewValue;
        }));
        /// <summary> 是否自动循环播放。</summary>
        public bool Loop
        {
            get => (bool)GetValue(LoopProperty);
            set => SetValue(LoopProperty, value);
        }

        /// <summary> 标识 <see cref="IsMuted"/> 依赖属性。</summary> 
        public static readonly DependencyProperty IsMutedProperty = DependencyProperty.Register(nameof(IsMuted), typeof(bool), typeof(MFElement), new PropertyMetadata(false, (d, e)=>
        {
            var element = (MFElement)d;
            var mediaEngine = element._mediaEngine;
            if (mediaEngine != null && !mediaEngine.IsDisposed)
                mediaEngine.Muted = (bool)e.NewValue;
        }));
        /// <summary> 媒体是否静音。</summary>
        public bool IsMuted
        {
            get => (bool)GetValue(IsMutedProperty);
            set => SetValue(IsMutedProperty, value);
        }

        /// <summary> 标识 <see cref="Volume"/> 依赖属性。</summary> 
        public static readonly DependencyProperty VolumeProperty = DependencyProperty.Register(nameof(Volume), typeof(double), typeof(MFElement), new PropertyMetadata(1.0, (d, e) =>
        {
            var element = (MFElement)d;
            var mediaEngine = element._mediaEngine;
            if (mediaEngine != null && !mediaEngine.IsDisposed)
                mediaEngine.Volume = (double)e.NewValue;
        }, (d, bv) => Math.Min(0.0, Math.Max(1.0, (double)bv))));
        /// <summary> 媒体音量，范围 0~1。</summary>
        public double Volume
        {
            get => (double)GetValue(VolumeProperty);
            set => SetValue(VolumeProperty, value);
        }


        private static readonly DependencyPropertyKey IsPausedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsPaused), typeof(bool), typeof(MFElement), new PropertyMetadata(false));
        /// <summary> <see cref="IsPaused"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty IsPausedProperty = IsPausedPropertyKey.DependencyProperty;
        /// <summary> 媒体是否已暂停。</summary>
        public bool IsPaused
        {
            get => (bool)GetValue(IsPausedProperty);
            private set => SetValue(IsPausedPropertyKey, value);
        }

        private static readonly DependencyPropertyKey PositionPropertyKey = DependencyProperty.RegisterReadOnly(nameof(Position), typeof(TimeSpan), typeof(MFElement), new PropertyMetadata(TimeSpan.Zero));
        /// <summary> <see cref="Position"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty PositionProperty = PositionPropertyKey.DependencyProperty;
        /// <summary> 媒体当前的播放位置。</summary>
        public TimeSpan Position
        {
            get => (TimeSpan)GetValue(PositionProperty);
            private set => SetValue(PositionPropertyKey, value);
        }

        private static readonly DependencyPropertyKey DurationPropertyKey = DependencyProperty.RegisterReadOnly(nameof(Duration), typeof(TimeSpan), typeof(MFElement), new PropertyMetadata(TimeSpan.Zero));
        /// <summary> <see cref="Duration"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty DurationProperty = DurationPropertyKey.DependencyProperty;
        /// <summary> 媒体当前的播放位置。</summary>
        public TimeSpan Duration
        {
            get => (TimeSpan)GetValue(DurationProperty);
            private set => SetValue(DurationPropertyKey, value);
        }
        #endregion

        #region 事件
        /// <summary>媒体打开（首帧元数据就绪）后触发。</summary>
        public event EventHandler<EventArgs> MediaOpened;
        /// <summary>播放结束（非循环）后触发。</summary>
        public event EventHandler<EventArgs> MediaEnded;
        /// <summary>首帧成功送显后触发（每次打开仅一次）。</summary>
        public event EventHandler<EventArgs> MediaFirstFrame;
        /// <summary>打开或解码失败后触发，参数携带导致失败的异常与错误描述。</summary>
        public event EventHandler<MediaFailedEventArgs> MediaFailed;
        private void RaiseMediaFirstFrame()
        {
            if (_firstFrameRaised) return;

            _firstFrameRaised = true;
            if (MediaFirstFrame == null) return;

            if (this.Dispatcher.CheckAccess())
            {
                MediaFirstFrame.Invoke(this, EventArgs.Empty);
            }
            else
            {
                this.Dispatcher.BeginInvoke(new Action(() => MediaFirstFrame.Invoke(this, EventArgs.Empty)));
            }
        }
        #endregion

        #region private
        private D3DImage _d3dImage;
        private Int32Rect _dirtyRect = Int32Rect.Empty;
        private bool _firstFrameRaised = false;  // MediaFirstFrame 每次打开只触发一次

        private D3D9.Device _d3d9Device;
        private D3D11.Device _d3d11Device;
        private readonly object _deviceLock = new object();

        private D3D9.Texture _d3d9RTTexture;
        private D3D9.Surface _d3d9RTSurface;
        private D3D11.Texture2D _d3d11SharedTexture;
        private SharpDX.DXGI.Surface _targetSurface;

        private MediaEngine _mediaEngine;
        private MediaEngineEx _mediaEngineEx;
        private DXGIDeviceManager _dxgiManager;

        private Task _renderTask;
        private CancellationTokenSource _renderCts;

        #endregion

        static MFElement()
        {
            MediaManager.Startup();
            Application.Current.Exit += (s, e) =>
            {
                MediaManager.Shutdown();
            };
        }

        /// <summary>
        /// 构造函数
        /// </summary>
        public MFElement()
        {
            if (DesignerProperties.GetIsInDesignMode(this))
            {
                Source = CreateDesignPlaceholder();
                return;
            }

            //_d3dImage = new D3DImage();
            //_d3dImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;
            //Source = _d3dImage;

            Loaded += MFElement_Loaded;
            Unloaded += MFElement_Unloaded;
        }

        private void MFElement_Loaded(object sender, RoutedEventArgs e)
        {
            if (AutoPlay) Play();
        }
        private void MFElement_Unloaded(object sender, RoutedEventArgs e)
        {
            throw new NotImplementedException();
        }
        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            if (_dirtyRect != Int32Rect.Empty && _d3dImage.IsFrontBufferAvailable)
            {
                _d3dImage.Lock();
                try
                {
                    _d3dImage.AddDirtyRect(_dirtyRect);
                }
                finally
                {
                    _d3dImage.Unlock();
                }
            }
        }
        private void D3DImage_IsFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            Trace.TraceWarning($"D3DImage IsFrontBufferAvailable:{_d3dImage.IsFrontBufferAvailable} Changed.");
            if (_dirtyRect == Int32Rect.Empty) return;
            if (!_d3dImage.IsFrontBufferAvailable) return;
            if (_d3d9RTSurface == null || _d3d9RTSurface.IsDisposed) return;

            try
            {
                _d3dImage.Lock();
                _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _d3d9RTSurface.NativePointer);
            }
            finally
            {
                _d3dImage.Unlock();
            }
        }

        /// <summary> 创建 D3D9、 D3D11 设备与 MediaEngine 等对象。</summary>
        private void InitializeMediaEngine()
        {
            if (_mediaEngine != null && !_mediaEngine.IsDisposed) return;

            DisposeMediaEngine();

            // 两台设备使用同一独显适配器索引，保证 LUID 一致，跨 API 共享纹理可用
            var adapterIndex = DxResourceExtensions.GetDiscreteAdapterIndex();
            var adapterLuid = DxResourceExtensions.GetAdapterLuid(adapterIndex);

            _d3d11Device = DxResourceExtensions.CreateD3D11Device(adapterLuid);
            _d3d9Device = DxResourceExtensions.CreateD3D9Device(adapterIndex);
            Trace.TraceInformation($"MFElement adapter={adapterIndex}, LUID=0x{adapterLuid:X2}");

            _dxgiManager = new DXGIDeviceManager();
            _dxgiManager.ResetDevice(_d3d11Device);

            var attributes = new MediaEngineAttributes
            {
                DxgiManager = _dxgiManager,
                VideoOutputFormat = (int)SharpDX.DXGI.Format.B8G8R8A8_UNorm,
            };

            using (var factory = new MediaEngineClassFactory())
                _mediaEngine = new MediaEngine(factory, attributes, MediaEngineCreateFlags.None, OnMediaEngineEvent);

            _mediaEngineEx = _mediaEngine.QueryInterface<MediaEngineEx>();
            //_mediaEngineEx.PlaybackEvent +=;

            _mediaEngine.Loop = Loop;
            _mediaEngine.Volume = Volume;
            _mediaEngine.Muted = IsMuted;
        }
        /// <summary> 释放 D3D 设备与 MediaEngine 等对象。</summary>
        private void DisposeMediaEngine()
        {
            try { _mediaEngine?.Shutdown(); } catch { }
            try { _mediaEngineEx?.Shutdown(); } catch { }

            try { _mediaEngine?.Dispose(); } finally { _mediaEngine = null; }
            try { _mediaEngineEx?.Dispose(); } finally { _mediaEngineEx = null; }
            try { _dxgiManager?.Dispose(); } finally { _dxgiManager = null; }

            try { _d3d9Device?.Dispose(); } finally { _d3d9Device = null; }
            try { _d3d11Device?.Dispose(); } finally { _d3d11Device = null; }
        }
        /// <summary> 创建渲染纹理  </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <exception cref="ArgumentOutOfRangeException"></exception>
        /// <exception cref="InvalidOperationException"></exception>
        private void CreateRenderTexture(int width, int height)
        {
            if (width <= 1 || height <= 1) 
                throw new ArgumentOutOfRangeException("尺寸超出范围");
            if (_d3d9Device == null || _d3d9Device.IsDisposed)
                throw new InvalidOperationException("请先初使化 MediaEngine");
            if (_d3d11Device == null || _d3d11Device.IsDisposed)
                throw new InvalidOperationException("请先初使化 MediaEngine");

            if (_d3d9RTTexture != null && !_d3d9RTTexture.IsDisposed)
            {
                var description = _d3d9RTTexture.GetLevelDescription(0);
                if (description.Width == width && description.Height == height) return;                
            }

            if (_d3d11SharedTexture != null && !_d3d11SharedTexture.IsDisposed)
            {
                var description = _d3d11SharedTexture.Description;
                if (description.Width == width && description.Height == height) return;
            }

            DisposeRenderTexture();

            Trace.WriteLine($"CreateRenderTexture {width}x{height}");
            // 创建 D3D11 共享纹理
            var desc = new D3D11.Texture2DDescription
            {
                Width = width,
                Height = height,
                Format = SharpDX.DXGI.Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = D3D11.ResourceUsage.Default,
                BindFlags = D3D11.BindFlags.RenderTarget | D3D11.BindFlags.ShaderResource,
                CpuAccessFlags = D3D11.CpuAccessFlags.None,
                OptionFlags = D3D11.ResourceOptionFlags.Shared,
                SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
            };

            _d3d11SharedTexture = new D3D11.Texture2D(_d3d11Device, desc);
            _targetSurface = _d3d11SharedTexture.QueryInterface<SharpDX.DXGI.Surface>();

            IntPtr sharedHandle;
            using (var resource = _d3d11SharedTexture.QueryInterface<SharpDX.DXGI.Resource>())
                sharedHandle = resource.SharedHandle;

            // 创建 D3D9 RenderTarget 纹理
            _d3d9RTTexture = new D3D9.Texture(_d3d9Device, width, height, 1, D3D9.Usage.RenderTarget, D3D9.Format.A8R8G8B8, D3D9.Pool.Default, ref sharedHandle);
            _d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0);

            _dirtyRect = new Int32Rect(0, 0, width, height);
            try
            {
                _d3dImage.Lock();
                _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _d3d9RTSurface.NativePointer);
            }
            finally
            {
                _d3dImage.Unlock();
            }
        }
        /// <summary> 翻译纹理 </summary> 
        private void DisposeRenderTexture()
        {
            _dirtyRect = Int32Rect.Empty;
            _firstFrameRaised = false;
            Trace.WriteLine($"DisposeRenderTexture");

            //this.Dispatcher.Invoke(() =>
            //{
                if (_d3dImage != null)
                {
                    try
                    {
                        _d3dImage.Lock();
                        _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
                    }
                    finally
                    {
                        _d3dImage.Unlock();
                    }
                }
            //});

            

            try { _d3d9RTSurface?.Dispose(); } finally { _d3d9RTSurface = null; }
            try { _d3d9RTTexture?.Dispose(); } finally { _d3d9RTTexture = null; }

            try { _targetSurface?.Dispose(); } finally { _targetSurface = null; }
            try { _d3d11SharedTexture?.Dispose(); } finally { _d3d11SharedTexture = null; }
        }

        private void OnMediaEngineEvent(MediaEngineEvent mediaEvent, long param1, int param2)
        {
            if (mediaEvent == MediaEngineEvent.TimeUpdate) return;
            Trace.WriteLine($"MediaEngine Event: {mediaEvent} {param1} {param2}");

            switch (mediaEvent)
            {
                case MediaEngineEvent.Play:
                    //SetPausedFromEngine(false);
                    break;
                case MediaEngineEvent.Pause:
                    //SetPausedFromEngine(true);
                    break;
                case MediaEngineEvent.Ended:
                    //if (!Loop) SetPausedFromEngine(true);
                    //RaiseMediaEnded();
                    break;
                case MediaEngineEvent.Error:
                    //RaiseMediaFailed($"解码错误：HRESULT=0x{param1:X8}, param2={param2}");
                    break;
                case MediaEngineEvent.FirstFrameReady:
                    RaiseMediaFirstFrame();
                    break;
                case MediaEngineEvent.LoadedMetadata:
                    _mediaEngineEx.GetNativeVideoSize(out int width, out int height);
                    this.Dispatcher.Invoke(() => CreateRenderTexture(width, height));
                    break;
                case MediaEngineEvent.DurationChange:
                    //SyncDurationFromEngine();
                    break;
                case MediaEngineEvent.Seeked:
                    // Seek 完成后用引擎实际时间校正 Position
                    //try { SyncPositionFromEngine(_mediaEngine.CurrentTime); } catch { }
                    break;
            }
        }

        private void OnMediaSourceChanged()
        {
            if (MediaSource.IsFile && !File.Exists(MediaSource.LocalPath)) return;

            if (IsImageSource(MediaSource))
            {
                DisposeRenderTexture();

                IsPaused = true;
                Position = TimeSpan.Zero;
                Duration = TimeSpan.Zero;

                Source = LoadBitmap(MediaSource);
                RaiseMediaFirstFrame();
                return;
            }

            DisposeRenderTexture();

            if (_d3dImage == null)
            {
                _d3dImage = new D3DImage();
                _d3dImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;

                InitializeMediaEngine();
                CompositionTarget.Rendering += CompositionTarget_Rendering;
            }

            Source = _d3dImage;
            _mediaEngineEx.Source = ToEngineSource(MediaSource);
            _mediaEngineEx.Load();
            _mediaEngineEx.Loop = Loop;
            _mediaEngineEx.Volume = Volume;
            _mediaEngineEx.Muted = IsMuted;
        }

        private void RenderLoop(CancellationToken cancellationToken)
        {
            Trace.WriteLine($"Start Thread...");
            
            const int IdleSleepMs = 4;
            var lastPts = long.MinValue;
            var srcNorRect = new VideoNormalizedRect { Left = 0, Top = 0, Right = 1, Bottom = 1 };

            _mediaEngineEx.GetNativeVideoSize(out int width, out int height);
            var dstRawRect = new SharpDX.Mathematics.Interop.RawRectangle(0, 0, width, height);

            _mediaEngineEx.Play();
            Trace.WriteLine($"Rect:::{dstRawRect} {width}x{height}");

            while (!cancellationToken.IsCancellationRequested)
            {
                var device = _d3d11Device;
                var engine = _mediaEngineEx;
                if (device == null || device.IsDisposed) break;
                if (engine == null || engine.IsDisposed) break;

                long pts; //MFTIME 1s = pts / 10000000.0
                try
                {
                    engine.OnVideoStreamTick(out pts);
                }
                catch (SharpDXException ex)
                {
                    Trace.TraceWarning($"OnVideoStreamTick Exception:{ex.GetType().Name} Result:{ex.ResultCode} Message:{ex.Message} {ex}");
                    cancellationToken.WaitHandle.WaitOne(16);
                    continue;
                }

                if (pts == lastPts)
                {
                    cancellationToken.WaitHandle.WaitOne(IdleSleepMs);
                    continue;
                }
                lastPts = pts;
                Trace.WriteLine($"pts::{pts}");
                try
                {
                    engine.TransferVideoFrame(_targetSurface, srcNorRect, dstRawRect, null);
                    device.ImmediateContext.Flush();
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{nameof(MFElement)} TransferVideoFrame {width}x{height}: {ex.Message}");
                    cancellationToken.WaitHandle.WaitOne(16);
                    continue;
                }

                // 首帧成功送显 → 触发一次 MediaFirstFrame
                RaiseMediaFirstFrame();
            }

            Trace.WriteLine($"Thread Exit....");
        }


        #region Public Method
        public void Play()
        {
            if (_mediaEngine == null || _mediaEngine.IsDisposed) return;
            //if (_d3d11SharedTexture == null || _d3d11SharedTexture.IsDisposed) return;

            if (_renderCts == null && _renderTask == null)
            {
                _renderCts = new CancellationTokenSource();
                var cancellationToken = _renderCts.Token;
                _renderTask = Task.Factory.StartNew(() => RenderLoop(cancellationToken), cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            else
            {
                _mediaEngineEx.Play();
            }
        }

        public void Pause()
        {
            if (_mediaEngine == null || _mediaEngine.IsDisposed) return;

        }

        public void Stop()
        {
            if (_mediaEngine == null || _mediaEngine.IsDisposed) return;

            //try { _renderCts?.Cancel(); } catch { }
            //try { _renderTask?.Wait(100); _renderTask?.Dispose(); } finally { _renderTask = null; }
            //try { _renderCts?.Dispose(); } finally { _renderCts = null; }
        }

        public void Seek(TimeSpan position)
        {
            if (Duration <= TimeSpan.Zero) return;
            if (_mediaEngine == null || _mediaEngine.IsDisposed || !_mediaEngine.IsSeeking) return;
            
        }
        #endregion

        #region Static Method
        /// <summary>常见静态图片扩展名。命中者走 WPF 位图解码，不进入 MediaEngine/D3DImage 渲染链。</summary>
        private static readonly HashSet<string> ImageExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".ico", ".webp"
        };
        /// <summary>Uri → MediaEngine 源字符串：本地文件取 LocalPath（避开 file:// 转义），其余取 AbsoluteUri。</summary>
        private static string ToEngineSource(Uri uri)
        {
            if (uri == null) return null;
            if (!uri.IsAbsoluteUri) return uri.OriginalString;  // XAML 相对路径交给基 URI 解析
            return uri.IsFile ? uri.LocalPath : uri.AbsoluteUri;
        }
        /// <summary>是否为静态图片源。</summary>
        private static bool IsImageSource(Uri uri)
        {
            if (uri == null) return false;
            string ext = Path.GetExtension(ToEngineSource(uri) ?? string.Empty);
            return !string.IsNullOrEmpty(ext) && ImageExtensions.Contains(ext);
        }

        /// <summary>用 WPF 解码图片并冻结后返回，可用于运行时上屏与设计模式预览。</summary>
        private static BitmapImage LoadBitmap(Uri uri)
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = uri;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }

        private static ImageSource CreateDesignPlaceholder()
        {
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2B, 0x2B, 0x2B)), null,
                    new Rect(0, 0, 320, 180));

                var triangle = new StreamGeometry();
                using (var g = triangle.Open())
                {
                    g.BeginFigure(new System.Windows.Point(140, 65), true, true);
                    g.LineTo(new System.Windows.Point(140, 115), true, true);
                    g.LineTo(new System.Windows.Point(185, 90), true, true);
                }
                triangle.Freeze();
                dc.DrawGeometry(new SolidColorBrush(Colors.LightGray), null, triangle);

                var text = new FormattedText("MFPlayer", System.Globalization.CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, Brushes.Gray, 1.0);
                dc.DrawText(text, new System.Windows.Point(12, 150));
            }
            group.Freeze();
            return new DrawingImage(group);
        }
        #endregion
    }
}
