using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using SpaceCG.Extensions;
using SharpDX;
using SharpDX.MediaFoundation;
using SharpDX.MediaFoundation.DirectX;
using SharpDX.Mathematics.Interop;
using D3D9 = SharpDX.Direct3D9;
using System.Windows.Media.Imaging;
using System.Collections.Generic;
using SpaceCG.Renderer;

namespace SpaceCG.Controls
{
    /// <summary>
    /// 基于 MediaFoundation <see cref="SharpDX.MediaFoundation.SourceReader"/> 解码模式的 WPF 多媒体播放控件。
    /// <para>定位：本地文件，无音频媒体，带 Alpha 通道的 MOV 视频(png、hap 编码)，本地摄像头，支持无缝循环的视频播放！！！</para>
    /// </summary>
    /// <remarks>
    /// <para>渲染链路：？？？(DXVA2/rgb32/argb) → D3D9Ex A8R8G8B8 RenderTarget → D3DImage。</para>
    /// <para>支持媒体：持本地图片、本地媒体文件、摄像头；实际解码能力取决于系统安装的 MediaFoundation 解码器。</para>
    /// <para>图片源使用 WPF 解码后写入 D3D9 RenderTarget；音视频源使用 SourceReader 解码，并通过独立渲染线程送帧。</para>
    /// </remarks>
    public sealed class SRMediaElement : Image
    {
        internal static readonly Guid PngVideoFormat = new Guid("706e6720-767a-494d-b478-f29d25dc9037");
        internal static readonly Guid Hap5VideoFormat = new Guid("48617035-767a-494d-b478-f29d25dc9037");
        internal static readonly Guid IID_IDirect3DSurface9 = typeof(D3D9.Surface).GUID;

        #region DependencyProperty.Register
        /// <summary>标识 <see cref="MFSource"/> 依赖属性。</summary>
        /// <remarks>控件已加载时，源变化会立即重新打开媒体；设计模式下会显示设计预览。 </remarks>
        public static readonly DependencyProperty MFSourceProperty = DependencyProperty.Register(nameof(MFSource), typeof(Uri), typeof(SRMediaElement), new PropertyMetadata(null, (d, e) =>
        {
            var mediaElement = (SRMediaElement)d;
            if (DesignerProperties.GetIsInDesignMode(mediaElement))
            {
                //mediaElement.UpdateDesignModePreview();
                return;
            }
            if (mediaElement.IsLoaded) mediaElement.OpenMediaSource();
        }));
        /// <summary>获取或设置媒体源。</summary>
        /// <remarks>
        /// <para>本地文件建议使用本地路径构造的 Uri；网络资源建议使用绝对 Uri。</para>
        /// <para>运行时修改该属性会重新打开媒体源；XAML 初始化期间设置的值会在控件 Loaded 后统一应用。</para>
        /// </remarks>
        public Uri MFSource
        {
            get => (Uri)GetValue(MFSourceProperty);
            set => SetValue(MFSourceProperty, value);
        }

        /// <summary>标识 <see cref="AutoPlay"/> 依赖属性。</summary>
        public static readonly DependencyProperty AutoPlayProperty = DependencyProperty.Register(nameof(AutoPlay), typeof(bool), typeof(SRMediaElement), new PropertyMetadata(true));
        /// <summary>获取或设置媒体加载完成后是否自动播放。默认值为 <c>true</c>。</summary>
        public bool AutoPlay
        {
            get => (bool)GetValue(AutoPlayProperty);
            set => SetValue(AutoPlayProperty, value);
        }
        /// <summary>标识 <see cref="Loop"/> 依赖属性。</summary>
        public static readonly DependencyProperty LoopProperty = DependencyProperty.Register(nameof(Loop), typeof(bool), typeof(SRMediaElement), new PropertyMetadata(true));
        /// <summary>获取或设置是否循环播放。</summary>
        /// <remarks>默认值为 <c>true</c>。循环播放时 MediaEngine 通常不会发送 <see cref="MediaEngineEvent.Ended"/> 事件。</remarks>
        public bool Loop
        {
            get => (bool)GetValue(LoopProperty);
            set => SetValue(LoopProperty, value);
        }
        /// <summary>标识 <see cref="AdapterSelection"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AdapterSelectionProperty = DependencyProperty.Register(nameof(AdapterSelection), typeof(AdapterSelectionMode), typeof(SRMediaElement), new PropertyMetadata(AdapterSelectionMode.Default));
        /// <summary>获取或设置 D3D 适配器选择策略。</summary>
        /// <remarks>该属性会在下一次打开媒体源或创建 D3D 设备时使用；运行时单独修改不会立即重建设备。</remarks>
        public AdapterSelectionMode AdapterSelection
        {
            get => (AdapterSelectionMode)GetValue(AdapterSelectionProperty);
            set => SetValue(AdapterSelectionProperty, value);
        }
        #endregion

        #region DependencyProperty.RegisterReadOnly
        private static readonly DependencyPropertyKey IsEndedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsEnded), typeof(bool), typeof(SRMediaElement), new PropertyMetadata(true));
        /// <summary>标识 <see cref="IsEnded"/> 只读依赖属性 </summary>
        public static readonly DependencyProperty IsEndedProperty = IsEndedPropertyKey.DependencyProperty;
        /// <summary>获取播放是否已到达媒体末尾。</summary>
        /// <remarks>循环播放时通常不会变为 <c>true</c>；重置或未打开媒体时为 <c>true</c>。</remarks>
        public bool IsEnded
        {
            get => (bool)GetValue(IsEndedProperty);
            private set => SetValue(IsEndedPropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsPausedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsPaused), typeof(bool), typeof(SRMediaElement), new PropertyMetadata(true));
        /// <summary>标识 <see cref="IsPaused"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty IsPausedProperty = IsPausedPropertyKey.DependencyProperty;
        /// <summary>获取媒体是否处于暂停状态。</summary>
        /// <remarks>未开始播放、暂停、停止或播放结束时通常为 <c>true</c>。</remarks>
        public bool IsPaused
        {
            get => (bool)GetValue(IsPausedProperty);
            private set => SetValue(IsPausedPropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsPlayingPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsPlaying), typeof(bool), typeof(SRMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="IsPlaying"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty IsPlayingProperty = IsPlayingPropertyKey.DependencyProperty;
        /// <summary>获取媒体是否正在播放。</summary>
        public bool IsPlaying
        {
            get => (bool)GetValue(IsPlayingProperty);
            private set => SetValue(IsPlayingPropertyKey, value);
        }

        private static readonly DependencyPropertyKey HasVideoPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasVideo), typeof(bool), typeof(SRMediaElement), new PropertyMetadata(true));
        /// <summary>标识 <see cref="HasVideo"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty HasVideoProperty = HasVideoPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否包含视频流。</summary>
        /// <remarks>仅在 <see cref="MediaEngineEvent.LoadedMetadata"/> 后能较准确确定。</remarks>
        public bool HasVideo
        {
            get => (bool)GetValue(HasVideoProperty);
            private set => SetValue(HasVideoPropertyKey, value);
        }
        private static readonly DependencyPropertyKey HasAudioPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasAudio), typeof(bool), typeof(SRMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="HasAudio"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty HasAudioProperty = HasAudioPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否包含音频流。</summary>
        /// <remarks>仅在 <see cref="MediaEngineEvent.LoadedMetadata"/> 后能较准确确定。</remarks>
        public bool HasAudio
        {
            get => (bool)GetValue(HasAudioProperty);
            private set => SetValue(HasAudioPropertyKey, value);
        }

        private static readonly DependencyPropertyKey CurrentTimePropertyKey = DependencyProperty.RegisterReadOnly(nameof(CurrentTime), typeof(TimeSpan), typeof(SRMediaElement), new PropertyMetadata(TimeSpan.Zero));
        /// <summary>标识 <see cref="CurrentTime"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty CurrentTimeProperty = CurrentTimePropertyKey.DependencyProperty;
        /// <summary>获取当前播放位置。</summary>
        public TimeSpan CurrentTime
        {
            get => (TimeSpan)GetValue(CurrentTimeProperty);
            private set => SetValue(CurrentTimePropertyKey, value);
        }
        private static readonly DependencyPropertyKey DurationPropertyKey = DependencyProperty.RegisterReadOnly(nameof(Duration), typeof(TimeSpan), typeof(SRMediaElement), new PropertyMetadata(TimeSpan.Zero));
        /// <summary>标识 <see cref="Duration"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty DurationProperty = DurationPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体时长。</summary>
        /// <remarks>元数据未加载或时长无效时为 <see cref="TimeSpan.Zero"/>。</remarks>
        public TimeSpan Duration
        {
            get => (TimeSpan)GetValue(DurationProperty);
            private set => SetValue(DurationPropertyKey, value);
        }

        private static readonly DependencyPropertyKey PixelWidthPropertyKey = DependencyProperty.RegisterReadOnly(nameof(PixelWidth), typeof(int), typeof(SRMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="PixelWidth"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty PixelWidthProperty = PixelWidthPropertyKey.DependencyProperty;
        /// <summary>获取媒体源或图片的像素宽度。</summary>
        public int PixelWidth
        {
            get => (int)GetValue(PixelWidthProperty);
            private set => SetValue(PixelWidthPropertyKey, value);
        }
        private static readonly DependencyPropertyKey PixelHeightPropertyKey = DependencyProperty.RegisterReadOnly(nameof(PixelHeight), typeof(int), typeof(SRMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="PixelHeight"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty PixelHeightProperty = PixelHeightPropertyKey.DependencyProperty;
        /// <summary>获取媒体源或图片的像素高度。</summary>
        public int PixelHeight
        {
            get => (int)GetValue(PixelHeightProperty);
            private set => SetValue(PixelHeightPropertyKey, value);
        }
        private static readonly DependencyPropertyKey FrameRatePropertyKey = DependencyProperty.RegisterReadOnly(nameof(FrameRate), typeof(double), typeof(SRMediaElement), new PropertyMetadata(0.0));
        /// <summary>标识 <see cref="FrameRate"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty FrameRateProperty = FrameRatePropertyKey.DependencyProperty;
        /// <summary>获取当前视频流的帧率。</summary>
        /// <remarks>无视频流或无法获取帧率时为 0。</remarks>
        public double FrameRate
        {
            get => (double)GetValue(FrameRateProperty);
            private set => SetValue(FrameRatePropertyKey, value);
        }

        private static readonly DependencyPropertyKey NumberOfStreamsPropertyKey = DependencyProperty.RegisterReadOnly(nameof(NumberOfStreams), typeof(int), typeof(SRMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="NumberOfStreams"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty NumberOfStreamsProperty = NumberOfStreamsPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体中的流数量。</summary>
        public int NumberOfStreams
        {
            get => (int)GetValue(NumberOfStreamsProperty);
            private set => SetValue(NumberOfStreamsPropertyKey, value);
        }

        private static readonly DependencyPropertyKey CanSeekPropertyKey = DependencyProperty.RegisterReadOnly(nameof(CanSeek), typeof(bool), typeof(SRMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="CanSeek"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty CanSeekProperty = CanSeekPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否支持定位。</summary>
        public bool CanSeek
        {
            get => (bool)GetValue(CanSeekProperty);
            private set => SetValue(CanSeekPropertyKey, value);
        }
        private static readonly DependencyPropertyKey CanPausePropertyKey = DependencyProperty.RegisterReadOnly(nameof(CanPause), typeof(bool), typeof(SRMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="CanPause"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty CanPauseProperty = CanPausePropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否支持暂停。</summary>
        public bool CanPause
        {
            get => (bool)GetValue(CanPauseProperty);
            private set => SetValue(CanPausePropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsLiveSourcePropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsLiveSource), typeof(bool), typeof(SRMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="IsLiveSource"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty IsLiveSourceProperty = IsLiveSourcePropertyKey.DependencyProperty;
        /// <summary>获取当前媒体源是否为实时源，例如直播流。</summary>
        public bool IsLiveSource
        {
            get => (bool)GetValue(IsLiveSourceProperty);
            private set => SetValue(IsLiveSourcePropertyKey, value);
        }
        private static readonly DependencyPropertyKey HasSlowSeekPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasSlowSeek), typeof(bool), typeof(SRMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="HasSlowSeek"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty HasSlowSeekProperty = HasSlowSeekPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否可能存在慢速定位。</summary>
        /// <remarks>边下边播时，定位到尚未下载的部分可能耗时较长。</remarks>
        public bool HasSlowSeek
        {
            get => (bool)GetValue(HasSlowSeekProperty);
            private set => SetValue(HasSlowSeekPropertyKey, value);
        }

        private static readonly DependencyPropertyKey ErrorCodePropertyKey = DependencyProperty.RegisterReadOnly(nameof(ErrorCode), typeof(MediaEngineErr), typeof(SRMediaElement), new PropertyMetadata(MediaEngineErr.Noerror));
        /// <summary>标识 <see cref="ErrorCode"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty ErrorCodeProperty = ErrorCodePropertyKey.DependencyProperty;
        /// <summary>获取最近一次 MediaEngine 错误事件对应的错误码。</summary>
        public MediaEngineErr ErrorCode
        {
            get => (MediaEngineErr)GetValue(ErrorCodeProperty);
            private set => SetValue(ErrorCodePropertyKey, value);
        }
        #endregion

        #region 事件        
        /// <summary>StateChanged 回调事件或控件合成的时间更新事件到达时发生。</summary>
        /// <remarks>
        /// <para>该事件由 UI 线程触发。参数中的事件码为 <see cref="SharpDX.MediaFoundation.MediaEngineEvent"/>。</para>
        /// <para><see cref="MediaEngineEvent.TimeUpdate"/> 频率较高，处理时建议做节流。</para>
        /// </remarks>
        public event EventHandler<MediaChangedEventArgs> MediaEventChanged;
        #endregion


        #region private
        private readonly D3DImage _d3dImage;
        private Int32Rect _dirtyRect = Int32Rect.Empty;

        private D3D9.Device _d3d9Device;
        private D3D9.Texture _d3d9RTTexture;
        private D3D9.Surface _d3d9RTSurface;
        private D3D9.Surface _d3d9OffscreenSurface;

        private SourceReader _sourceReader;
        private Direct3DDeviceManager _deviceManager;

        private Task _renderTask;
        private CancellationTokenSource _renderCts;

        //private HapVideoRenderer _hapRenderer;
        //private volatile bool _renderReady = false;


        #endregion

        /// <summary>类型初始化：确保 MediaFoundation 已启动，并在进程退出时清理。</summary>
        static SRMediaElement()
        {
            MediaManager.Startup();
            if (Application.Current != null)
            {
                Application.Current.Exit += (s, e) => { MediaManager.Shutdown(); };
            }
            else
            {
                AppDomain.CurrentDomain.ProcessExit += (s, e) => { MediaManager.Shutdown(); };
            }
        }

        public SRMediaElement()
        {
            _d3dImage = new D3DImage();
            _d3dImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;

            this.Source = _d3dImage;
            this.Loaded += SRMediaElement_Loaded;
            this.Unloaded += SRMediaElement_Unloaded;
        }
        /// <summary>D3DImage 前台缓冲可用状态变化时重新设置后台缓冲。</summary>
        /// <remarks>前台缓冲丢失后，原有纹理仍然有效；恢复可用时重新绑定同一个 D3D9 RenderTarget Surface。</remarks>
        private void D3DImage_IsFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            Trace.TraceWarning($"D3DImage IsFrontBufferAvailable:{_d3dImage.IsFrontBufferAvailable} Changed.");

            if (_dirtyRect == Int32Rect.Empty) return;
            if (!_d3dImage.IsFrontBufferAvailable) return;
            if (_d3d9RTSurface == null || _d3d9RTSurface.IsDisposed) return;

            SetBackBuffer(_d3d9RTSurface.NativePointer);
        }
        private void SRMediaElement_Loaded(object sender, RoutedEventArgs e)
        {
            this.Loaded -= SRMediaElement_Loaded;
            CompositionTarget.Rendering += CompositionTarget_Rendering;
            if (!DesignerProperties.GetIsInDesignMode(this))
            {
                CreateD3DDevices();
                OpenMediaSource();
            }
        }
        private void SRMediaElement_Unloaded(object sender, RoutedEventArgs e)
        {
            this.Unloaded -= SRMediaElement_Unloaded;
            CompositionTarget.Rendering -= CompositionTarget_Rendering;
            _d3dImage.IsFrontBufferAvailableChanged -= D3DImage_IsFrontBufferAvailableChanged;

        }
        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            //if (!_renderReady) return;
            if (ErrorCode != MediaEngineErr.Noerror) return;

            UpdateDisplay();

            //_renderReady = false;
        }

        #region UpdateDisplay/SetBackBuffer/BeginInvokeOnUIThread
        /// <summary>刷新渲染显示 </summary>
        /// <remarks>没有脏矩形或前台缓冲不可用时直接返回；若 Source 被外部改掉，会强制切回 D3DImage。</remarks>
        private void UpdateDisplay()
        {
            if (_dirtyRect == Int32Rect.Empty || !_d3dImage.IsFrontBufferAvailable) return;

            _d3dImage.Lock();
            try
            {
                _d3dImage.AddDirtyRect(_dirtyRect);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{nameof(SRMediaElement)} D3DImage.AddDirtyRect Exception: {ex.Message}");
            }
            finally
            {
                _d3dImage.Unlock();
            }
            // 为兼顾画面的无缝切换效果，以及从外部切换了源的情况
            if (Source != _d3dImage) Source = _d3dImage;
        }
        /// <summary>设置 D3DImage 的 IDirect3DSurface9 后台缓冲。</summary>
        /// <param name="backBuffer">D3D9 Surface 指针；传入 <see cref="IntPtr.Zero"/> 可清空后台缓冲。</param>
        private void SetBackBuffer(IntPtr backBuffer)
        {
            _d3dImage.Lock();
            try
            {
                _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, backBuffer);
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{nameof(SRMediaElement)} D3DImage.SetBackBuffer Exception: {ex.Message}");
            }
            finally
            {
                _d3dImage.Unlock();
            }
        }
        /// <summary>将回调切换到 UI 线程执行；已在 UI 线程时同步执行。</summary>
        /// <remarks>使用 BeginInvoke，避免 MF 回调线程或渲染线程阻塞等待 UI 线程。</remarks>
        private void BeginInvokeOnUIThread(Action callback)
        {
            if (this.Dispatcher.CheckAccess())
                callback.Invoke();
            else
                this.Dispatcher.BeginInvoke(callback);
        }
        #endregion

        #region CreateD3DDevices/CreateRenderTextures
        /// <summary>确保创建指定适配器上的 D3D9 设备、D3D 设备管理器。</summary>
        /// <remarks>如果当前设备已位于同一适配器，则直接返回；切换适配器时会先释放旧设备。</remarks>
        private void CreateD3DDevices()
        {
            if (!Enum.IsDefined(typeof(AdapterSelectionMode), AdapterSelection))
                AdapterSelection = AdapterSelectionMode.Default;

            int adapterIndex = AdapterSelection.GetAdapterIndex();
            if (_d3d9Device != null && !_d3d9Device.IsDisposed)
            {
                var d3d9AdapterIndex = _d3d9Device.CreationParameters.AdapterOrdinal;
                if (adapterIndex == d3d9AdapterIndex) return;

                DisposeD3DDevices();
            }

            _d3d9Device = MFExtensions.CreateD3D9Device(adapterIndex);
            var maxTextureWidth = _d3d9Device.Capabilities.MaxTextureWidth;
            var maxTextureHeight = _d3d9Device.Capabilities.MaxTextureHeight;
            Trace.TraceInformation($"{nameof(SRMediaElement)} {nameof(CreateD3DDevices)} Adapter={adapterIndex}, MaxTextureSize:{maxTextureWidth}x{maxTextureHeight}");

            _deviceManager = new Direct3DDeviceManager();
            _deviceManager.ResetDevice(_d3d9Device, _deviceManager.CreationToken);
        }
        /// <summary>释放纹理、SourceReader、D3D 管理器以及 D3D 设备。</summary>
        private void DisposeD3DDevices()
        {
            DisposeRenderTextures();
            
            //try { _hapRenderer?.Dispose(); } finally { _hapRenderer = null; }
            try { _sourceReader?.Dispose(); } finally { _sourceReader = null; }

            try { _deviceManager?.Dispose(); } finally { _deviceManager = null; }
            try { _d3d9Device?.Dispose(); } finally { _d3d9Device = null; }
        }
        /// <summary>创建 D3D9 RenderTarget 纹理。 </summary>
        private void CreateRenderTextures(int width, int height)
        {
            if (_d3d9Device == null || _d3d9Device.IsDisposed)
                throw new InvalidOperationException("操作错误，请先创建 D3D9.Device 对象。");

            var maxTextureWidth = _d3d9Device.Capabilities.MaxTextureWidth;
            var maxTextureHeight = _d3d9Device.Capabilities.MaxTextureHeight;
            if (width < 1 || height < 1 || width > maxTextureWidth || height > maxTextureHeight)
                throw new ArgumentOutOfRangeException("size", $"超出最大纹理尺寸 {maxTextureWidth}x{maxTextureHeight} 范围");

            if (_d3d9RTTexture != null && !_d3d9RTTexture.IsDisposed)
            {
                var description = _d3d9RTTexture.GetLevelDescription(0);
                if (description.Width == width && description.Height == height) return;
                DisposeRenderTextures();
            }
            Trace.TraceInformation($"{nameof(SRMediaElement)} {nameof(CreateRenderTextures)} TextureSize:{width}x{height}");

            _d3d9RTTexture = new D3D9.Texture(_d3d9Device, width, height, 1, D3D9.Usage.RenderTarget, D3D9.Format.A8R8G8B8, D3D9.Pool.Default);
            _d3d9OffscreenSurface = D3D9.Surface.CreateOffscreenPlainEx((D3D9.DeviceEx)_d3d9Device, width, height, D3D9.Format.A8R8G8B8, D3D9.Pool.SystemMemory, D3D9.Usage.None);

            _dirtyRect = new Int32Rect(0, 0, width, height);
            _d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0);

            SetBackBuffer(_d3d9RTSurface.NativePointer);
        }
        /// <summary>释放 D3D9 RenderTarget 纹理。</summary>
        private void DisposeRenderTextures()
        {
            _dirtyRect = Int32Rect.Empty;
            try { _d3d9RTSurface?.Dispose(); } finally { _d3d9RTSurface = null; }
            try { _d3d9RTTexture?.Dispose(); } finally { _d3d9RTTexture = null; }
            try { _d3d9OffscreenSurface?.Dispose(); } finally { _d3d9OffscreenSurface = null; }
        }
        /// <summary>启动视频渲染线程；若已有正在运行的线程则不重复创建。 </summary>
        private void StartRenderThread()
        {
            if (_renderTask != null && !_renderTask.IsCompleted) return;

            StopRenderThread();
            Trace.TraceInformation($"{nameof(SRMediaElement)} {nameof(StartRenderThread)} Ready.");

            _renderCts = new CancellationTokenSource();
            var cancellationToken = _renderCts.Token;
            _renderTask = Task.Factory.StartNew(() => RunVideoDecoderAndRenderLoop(cancellationToken), cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        /// <summary>请求取消视频渲染线程并清理任务对象。</summary>
        /// <remarks>当前实现会同步等待最多 100ms。若任务未能在等待时间内退出，强制释放任务对象可能导致异常，后续建议改为等待任务真正完成后再释放相关资源。</remarks>
        private void StopRenderThread()
        {
            try { _renderCts?.Cancel(); } catch { }
            try { _renderTask?.Wait(100); _renderTask?.Dispose(); } finally { _renderTask = null; }
            try { _renderCts?.Dispose(); } finally { _renderCts = null; }
        }
        #endregion

        #region ResetMediaState/
        /// <summary>将所有只读媒体状态重置为 “未加载/未播放” 状态。</summary>
        private void ResetMediaState()
        {
            FrameRate = 0.0;
            PixelWidth = 0;
            PixelHeight = 0;
            NumberOfStreams = 0;

            IsEnded = true;
            IsPaused = true;
            IsPlaying = false;

            HasAudio = false;
            HasVideo = false;

            Duration = TimeSpan.Zero;
            CurrentTime = TimeSpan.Zero;
            //TimelineMarkerTimer = double.NaN;

            CanSeek = false;
            CanPause = false;
            IsLiveSource = false;
            HasSlowSeek = false;

            ErrorCode = MediaEngineErr.Noerror;
        }
        #endregion

        private void OpenMediaSource()
        {
            if (MFSource == null || string.IsNullOrWhiteSpace(MFSource.OriginalString)) return;

            var source = MFSource.IsFile ? MFSource.LocalPath : MFSource.IsAbsoluteUri ? MFSource.AbsoluteUri : MFSource.OriginalString;
            Trace.TraceInformation($"{nameof(OpenMediaSource)}:\"{source}\"");

            CreateD3DDevices();

            if (MFSource.IsFile)
            {
#if true
                var filePath = Path.GetFullPath(source);
                if (!File.Exists(filePath)) return;

                ResetMediaState();

                if (filePath.IsImageExtension())
                {
                    using (var bitmapStream = File.OpenRead(filePath))
                    {
                        var decoder = BitmapDecoder.Create(bitmapStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                        var bitmapFrame = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Pbgra32, null, 0);
                        bitmapFrame.Freeze();

                        ResetMediaState();
                        PixelWidth = bitmapFrame.PixelWidth;
                        PixelHeight = bitmapFrame.PixelHeight;
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(MediaEngineEvent.LoadedMetadata, 0, 0));

                        RenderBitmapSource(bitmapFrame);
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(MediaEngineEvent.FirstFrameReady, 0, 0));
                    }
                    return;
                }
#endif
                #region SourceResolver-MediaSource
                MediaSourceEx mediaSource = null;
                using (MediaAttributes mediaAttributes = new MediaAttributes())
                {
                    var outputMediaType = new MediaType();
                    //mediaAttributes.Set(SourceReaderAttributeKeys.AsyncCallback, callback);
                    using (var resolver = new SourceResolver())
                    {
                        using (var obj = resolver.CreateObjectFromURL(source, SourceResolverFlags.MediaSource, out ObjectType objectType))
                        {
                            var guid = typeof(MediaSourceEx).GUID;
                            var result = obj.QueryInterface(ref guid, out var comObjectPtr);
                            if (!result.Success) throw new InvalidOperationException($"从 SourceResolver 获取 MediaSource 对象失败：{result}");

                            // 创建媒体源
                            mediaSource = new MediaSourceEx(comObjectPtr);
                            // 查看媒体源的特性（MFMEDIASOURCE_CAN_SEEK / CAN_PAUSE / IS_LIVE 等）
                            var characteristics = (MediaSourceCharacteristics)mediaSource.Characteristics;
                            CanSeek = (characteristics & MediaSourceCharacteristics.CanSeek) != 0;
                            CanPause = (characteristics & MediaSourceCharacteristics.CanPause) != 0;
                            HasSlowSeek = (characteristics & MediaSourceCharacteristics.HasSlowSeek) != 0;
                            IsLiveSource = (characteristics & MediaSourceCharacteristics.IsLive) != 0;

                            // 查看媒体源的演示描述符副本（选流、查时长/分辨率）
                            mediaSource.CreatePresentationDescriptor(out var pDescriptor);
                            NumberOfStreams = pDescriptor.StreamDescriptorCount;

                            try
                            {
                                var duration = pDescriptor.Get<long>(PresentationDescriptionAttributeKeys.Duration.Guid);  // 100 ns
                                Duration = duration > 0 ? TimeSpan.FromTicks(duration) : TimeSpan.Zero;
                            }
                            catch (SharpDXException)
                            {
                                Duration = TimeSpan.Zero;
                            }

                            using (pDescriptor)
                            {
                                for (var i = 0; i < pDescriptor.StreamDescriptorCount; i++)
                                {
                                    pDescriptor.GetStreamDescriptorByIndex(i, out RawBool selected, out StreamDescriptor sDescriptor);
                                    Trace.WriteLine($"Selected:{selected}");
                                    if (!selected) continue;

                                    using (sDescriptor)
                                    {
                                        var mtHandler = sDescriptor.MediaTypeHandler;
                                        using (var native = mtHandler.GetMediaTypeByIndex(0))
                                        {
                                            var sub = native.Get(MediaTypeAttributeKeys.Subtype);
                                            var major = native.Get(MediaTypeAttributeKeys.MajorType);

                                            if (major == MediaTypeGuids.Video && !HasVideo)
                                            {
                                                var frameSize = native.Get(MediaTypeAttributeKeys.FrameSize);
                                                var frameRate = native.Get(MediaTypeAttributeKeys.FrameRate);

                                                HasVideo = true;
                                                PixelWidth = (int)(frameSize >> 32);
                                                PixelHeight = (int)(frameSize & 0xFFFFFFFF);
                                                FrameRate = (double)(frameRate >> 32) / (double)(frameRate & 0xFFFFFFFF);
                                                Trace.WriteLine($"Video width:{PixelWidth} height:{PixelHeight} rate:{FrameRate} subType:{sub}");

                                                if (sub == VideoFormatGuids.Rgb32 || sub == VideoFormatGuids.Argb32)
                                                {
                                                    mediaAttributes.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1);

                                                    outputMediaType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                                                    outputMediaType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32);
                                                }
                                                else
                                                {
                                                    var fourcc = Encoding.UTF8.GetString(sub.ToByteArray(), 0, 4).Trim().ToUpperInvariant();
                                                    Trace.WriteLine($"Video Custom FourCC:{fourcc}");
                                                    switch (fourcc)
                                                    {
                                                        case "PNG":
                                                        case "GNP":  // png 编码 软解
                                                            outputMediaType.Dispose();
                                                            outputMediaType = null;
                                                            mediaAttributes.Set(SourceReaderAttributeKeys.DisableDxva, 1);
                                                            break;

                                                        default:
                                                            if (HapRenderer.IsHap(sub))    // Hap 编码 软解
                                                            {
                                                                outputMediaType.Dispose();
                                                                outputMediaType = null;
                                                                //_hapRenderer = new HapVideoRenderer();
                                                                mediaAttributes.Set(SourceReaderAttributeKeys.DisableDxva, 1);
                                                            }
                                                            else
                                                            {
                                                                // VideoFormatGuids 默认 GPU  DXVA2 硬解
                                                                mediaAttributes.Set(SourceReaderAttributeKeys.DisableDxva, 0);
                                                                mediaAttributes.Set(SourceReaderAttributeKeys.D3DManager, _deviceManager);

                                                                outputMediaType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                                                                outputMediaType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
                                                            }
                                                            break;
                                                    }
                                                }
                                            }
                                            else if (major == MediaTypeGuids.Audio && !HasAudio)
                                            {
                                                HasAudio = true;
                                                var bits = native.Get<int>(MediaTypeAttributeKeys.AudioBitsPerSample);
                                                var channels = native.Get<int>(MediaTypeAttributeKeys.AudioNumChannels);
                                                var sampleRate = native.Get<int>(MediaTypeAttributeKeys.AudioSamplesPerSecond);
                                                Trace.WriteLine($"Audio bits:{bits} sampleRate:{sampleRate} channels:{channels}");
                                            }
                                            else
                                            {
                                                Trace.WriteLine($"~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~~????????");
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }

                    _sourceReader = new SourceReader(mediaSource, mediaAttributes);
                    // 选视频流；不用的流应该取消，避免内存增长
                    _sourceReader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
                    _sourceReader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

                    if (outputMediaType != null && HasVideo)
                    {
                        using (outputMediaType)
                        {
                            try
                            {
                                _sourceReader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, outputMediaType);
                                ErrorCode = MediaEngineErr.Noerror;
                            }
                            catch (SharpDXException ex)
                            {
                                ErrorCode = MediaEngineErr.SourceNotSupported;
                                Trace.TraceError($"{nameof(SRMediaElement)} SetCurrentMediaType Exception: {ex.Message}");
                                return;
                            }
                        }
                    }
                }
                #endregion
            }

            if (MFSource.Scheme.ToLower() == "device")
            {
                var deviceAttributes = new MediaAttributes();
                switch (MFSource.Host.ToLower())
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

                var index = int.Parse(MFSource.Segments[1]);
                mediaSource = devices[index].ActivateObject<MediaSource>();

                var attributes = new MediaAttributes();
                attributes.Set(SourceReaderAttributeKeys.EnableVideoProcessing, 1);

                _sourceReader = new SourceReader(mediaSource, attributes);
                _sourceReader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);
                for (var i = 0; i < 32; i++)
                {
                    try
                    {
                        using (var native = _sourceReader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, i))
                        {
                            var subType = native.Get(MediaTypeAttributeKeys.Subtype);
                            var frameSize = native.Get(MediaTypeAttributeKeys.FrameSize);
                            var frameRate = native.Get(MediaTypeAttributeKeys.FrameRate);

                            var width = (int)(frameSize >> 32);
                            var height = (int)(frameSize & 0xFFFFFFFF);
                            var rate = (double)(frameRate >> 32) / (double)(frameRate & 0xFFFFFFFF);

                            Trace.WriteLine($"{i}. {width}x{height} {rate}fps SubType:{subType}({subType.GetGuidFourCC()})");

                            if (i == 0)
                            {
                                HasVideo = true;
                                HasAudio = false;
                                PixelWidth = (int)(frameSize >> 32);
                                PixelHeight = (int)(frameSize & 0xFFFFFFFF);
                                FrameRate = (double)(frameRate >> 32) / (double)(frameRate & 0xFFFFFFFF);

                                // 协商输出为 RGB32（无 alpha，MF Source Reader 的硬限制）
                                var outputType = new MediaType();
                                outputType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                                outputType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.Rgb32); // 常量是 Rgb32 不是 RGB32
                                outputType.Set(MediaTypeAttributeKeys.FrameSize, frameSize);
                                //_sourceReader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, outputType);
                            }
                        }
                    }
                    catch (SharpDXException) { break; }
                }
            }

            if (AutoPlay & HasVideo & _sourceReader != null) StartRenderThread();
        }

        class VideoFrame
        {
            public Sample sample { get;  }
            public long timestamp { get; }

            public long absPts { get; }

            public VideoFrame(Sample sample, long timestamp, long absPts)
            {
                this.sample = sample;
                this.timestamp = timestamp;
                this.absPts = absPts;
            }
        }
        
        private unsafe void RunVideoDecoderAndRenderLoop(CancellationToken cancellationToken)
        {
            var beginTime = DateTime.Now;
            Trace.TraceInformation($"{nameof(SRMediaElement)} Start Video Decoder & Rende Thread ({Thread.CurrentThread.ManagedThreadId}) BeginTime:{beginTime:yyyy-MM-dd hh:mm:ss.fff}");
            
            var subType = Guid.Empty;
            int width = 0, height = 0;
            using (var mediaType = _sourceReader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
            {
                subType = mediaType.Get(MediaTypeAttributeKeys.Subtype);
                if (subType == Guid.Empty) return;

                var frameSize = mediaType.Get(MediaTypeAttributeKeys.FrameSize);

                width = (int)(frameSize >> 32);
                height = (int)(frameSize & 0xFFFFFFFF);
                Trace.WriteLine($"Size:{width}x{height} Sub:{subType}");

                var d3d9RTSurface = _d3d9RTSurface;
                if (d3d9RTSurface == null || d3d9RTSurface.IsDisposed)
                {
                    this.Dispatcher.Invoke(() => CreateRenderTextures(width, height));
                }
                else
                {
                    var rtWidth = d3d9RTSurface.Description.Width;
                    var rtHeight = d3d9RTSurface.Description.Height;
                    if (width != rtWidth || height != rtHeight)
                    {
                        this.Dispatcher.Invoke(() => CreateRenderTextures(width, height));
                    }
                }
            }

            const int CacheCount = 2;
            var frames = new Queue<VideoFrame>(CacheCount * 2);

            const long MfPerSec = 10000000L;
            double swPerMf = Stopwatch.Frequency / (double)MfPerSec;   // 循环外算一次
            long baseTicks = 0, baseAbsPts = -1, loopOffset = 0, lastAbsPts = 0, delta = 0;

            var clock = Stopwatch.StartNew();

            //var d3d9Render = new Yuy2HardwareRenderer(_d3d9RTSurface, false);
            var d3d9Render = new HapRenderer(_d3d9RTSurface, HapVideoFormat.Hap5);

            while (!cancellationToken.IsCancellationRequested)
            {
                var sourceReader = _sourceReader;
                if (sourceReader == null || sourceReader.IsDisposed) break;
                
                #region 解码
                try
                {
                    while (frames.Count < CacheCount)
                    {
                        var _sample = sourceReader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlags.None, out var actualStreamIndex, out var streamFlags, out var _timestamp);
                        if (_sample != null)
                        {
                            frames.Enqueue(new VideoFrame(_sample, _timestamp, loopOffset + _timestamp));
                        }
                        Trace.WriteLine($"timestamp:{_timestamp},,,{frames.Count}");
                        if (streamFlags.HasFlag(SourceReaderFlags.Endofstream))
                        {
                            Trace.WriteLine($"EndofStram");
                            loopOffset = lastAbsPts + (delta > 0 ? delta : MfPerSec / 30);
                            sourceReader.SetCurrentPosition(0L);                    // 跳到开始位置
                            sourceReader.Flush(SourceReaderIndex.FirstVideoStream); // 丢弃 seek 前已缓冲的队列
                        }

                        if (baseTicks == 0) break;
                    }
                }
                catch (SharpDXException ex)
                {
                    Trace.TraceWarning($"{nameof(SRMediaElement)} Decoder Thread SharpDXException: {ex.Message}");
                }
                #endregion

                if (frames.Count == 0) continue;

                #region Peek一帧，计算处理时间
                var frame = frames.Peek();
                long absPts = frame.absPts;
                if (baseAbsPts < 0) { baseAbsPts = absPts; baseTicks = clock.ElapsedTicks; }
                if (lastAbsPts >= 0) delta = absPts - lastAbsPts;

                long target = baseTicks + (long)((absPts - baseAbsPts) * swPerMf);
                WaitUntil(clock, target, cancellationToken);
                lastAbsPts = absPts;
                #endregion

                #region 渲染
                Sample sample = null;
                try
                {
                    frame = frames.Dequeue();
                    sample = frame.sample;
                    //timestamp = frame.timestamp;
                    
                    // Png
                    if (subType == PngVideoFormat)
                    {
                        using (var mediaBuffer = sample.ConvertToContiguousBuffer())
                        {
                            var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                            try
                            {
                                // 使用 DataStream 可以减少一次内部的内存拷贝
                                using (var stream = new DataStream(bufferPtr, currentLength, true, false))
                                {
                                    using (var texture = D3D9.Texture.FromStream(_d3d9Device, stream, currentLength, width, height, 1, D3D9.Usage.None, D3D9.Format.A8R8G8B8, D3D9.Pool.Default, D3D9.Filter.None, D3D9.Filter.None, 0))
                                    {
                                        using (var srcSurface = texture.GetSurfaceLevel(0))
                                        {
                                            _d3d9Device.StretchRectangle(srcSurface, _d3d9RTSurface, D3D9.TextureFilter.None);
                                        }
                                    }
                                }
                            }
                            finally
                            {
                                mediaBuffer.Unlock();
                            }
                        }
                        continue;
                    }

                    // Hap5
                    if (subType == Hap5VideoFormat)
                    {
                        //if (_hapRenderer != null && _hapRenderer.Render(sample, subType, width, height, _d3d9Device, _d3d9RTSurface))
                        //{
                        //}

                        using (var mediaBuffer = sample.ConvertToContiguousBuffer())
                        {
                            var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                            try
                            {
                                d3d9Render.Render(new IntPtr[] { bufferPtr }, new int[] { currentLength });
                            }
                            finally
                            {
                                mediaBuffer.Unlock();
                            }
                        }

                        continue;
                    }

                    // YUY2
                    if (subType == VideoFormatGuids.YUY2)
                    {
                        using (var mediaBuffer = sample.ConvertToContiguousBuffer())
                        {
                            var bufferPtr = mediaBuffer.Lock(out var maxLength, out var currentLength);
                            try
                            {
                                d3d9Render.Render(new IntPtr[] { bufferPtr }, new int[] { width * 2 });
                            }
                            finally
                            {
                                mediaBuffer.Unlock();
                            }
                        }
                        continue;
                    }

                    // Rgb32
                    if (subType == VideoFormatGuids.Rgb32)
                    {
                        
                        continue;
                    }

                    IntPtr d3d9SurfacePtr = IntPtr.Zero;
                    try
                    {
                        using (var mediaBuffer = sample.GetBufferByIndex(0))
                        {
                            MediaFactory.GetService(mediaBuffer, MediaServiceKeys.Buffer, IID_IDirect3DSurface9, out d3d9SurfacePtr);
                        }
                    }
                    catch (SharpDXException ex)
                    {
                        d3d9SurfacePtr = IntPtr.Zero;
                        Trace.TraceWarning($"获取 D3D9.Surface Exception: {ex.Message}");
                        continue;
                    }
                    if (d3d9SurfacePtr != IntPtr.Zero)
                    {
                        using (var d3d9Surface = D3D9.Surface.FromPointer<D3D9.Surface>(d3d9SurfacePtr))
                        {
                            _d3d9Device.StretchRectangle(d3d9Surface, _d3d9RTSurface, D3D9.TextureFilter.None);
                        }
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{nameof(SRMediaElement)} Render Thread Exception: {ex.Message}");
                }
                finally
                {
                    sample?.Dispose();
                }
                #endregion
            }

            var useTime = DateTime.Now - beginTime;
            Trace.TraceInformation($"{nameof(SRMediaElement)} Exited Video Decoder & Render Thread ({Thread.CurrentThread.ManagedThreadId})，Running {useTime.TotalMinutes} minutes");
        }

        #region Public Method

        /// <summary>使用指定颜色填充当前 D3D9 RenderTarget 纹理并刷新显示。</summary>
        /// <param name="color">填充颜色（ARGB）；其 RGB 分量会按 <c>color.A</c> 预乘后写入纹理。</param>
        /// <param name="width">目标纹理宽度（像素）；小于 1 时回退到控件实际宽度，实际宽度仍无效时使用 1024。默认值为 0。</param>
        /// <param name="height">目标纹理高度（像素）；小于 1 时回退到控件实际高度，实际高度仍无效时使用 1024。默认值为 0。</param>
        /// <exception cref="InvalidOperationException">D3D9 设备尚未创建或已释放时抛出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">最终纹理尺寸超出 D3D9 设备支持的最大纹理尺寸时抛出。</exception>
        public void RenderColor(System.Windows.Media.Color color, int width = 0, int height = 0)
        {
            var d3d9Device = _d3d9Device;
            if (d3d9Device == null || d3d9Device.IsDisposed)
                throw new InvalidOperationException($"操作错误，请先创建 D3D9.Device 对象。");

            if (width < 1 || height < 1)
            {
                width = (int)this.ActualWidth;
                height = (int)this.ActualHeight;
                if (width < 1 || height < 1)
                {
                    width = 1024;
                    height = 1024;
                }
            }

            CreateRenderTextures(width, height);

            // 预乘 alpha（premultiplied）
            byte a = color.A;
            byte r = (byte)(color.R * a / 255.0);
            byte g = (byte)(color.G * a / 255.0);
            byte b = (byte)(color.B * a / 255.0);

            using (var d3d9Surface = _d3d9RTTexture.GetSurfaceLevel(0))
            {
                d3d9Device.ColorFill(d3d9Surface, new RawColorBGRA(b, g, r, a));
            }

            UpdateDisplay();
        }
        /// <summary>将冻结的 <see cref="BitmapSource"/> 像素写入 D3D9 RenderTarget 纹理并显示。</summary>
        /// <param name="bitmapSource">要渲染的位图源，必须是已冻结对象，且尺寸不能超过 D3D9 设备支持的最大纹理尺寸。</param>
        /// <exception cref="ArgumentNullException"><paramref name="bitmapSource"/> 为 <c>null</c> 时抛出。</exception>
        /// <exception cref="InvalidOperationException">D3D9 设备尚未创建或已释放时抛出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">位图尺寸无效或超过设备最大纹理尺寸时抛出。</exception>
        public void RenderBitmapSource(BitmapSource bitmapSource)
        {
            if (bitmapSource == null) throw new ArgumentNullException(nameof(bitmapSource));

            var d3d9Device = _d3d9Device;
            if (d3d9Device == null || d3d9Device.IsDisposed)
                throw new InvalidOperationException($"操作错误，请先创建 D3D9.Device 对象。");

            var width = bitmapSource.PixelWidth;
            var height = bitmapSource.PixelHeight;
            var maxWidth = d3d9Device.Capabilities.MaxTextureWidth;
            var maxHeight = d3d9Device.Capabilities.MaxTextureHeight;
            if (width < 1 || height < 1 || width > maxWidth || height > maxHeight)
                throw new ArgumentOutOfRangeException(nameof(bitmapSource), $"图像源尺寸超出纹理渲染的尺寸 {maxWidth}x{maxHeight}");

            CreateRenderTextures(width, height);

            // 临时可锁 surface 接 WIC 像素（SystemMemory 可 Lock）                    
            using (var offscreenSurface = D3D9.Surface.CreateOffscreenPlainEx((D3D9.DeviceEx)d3d9Device, width, height, D3D9.Format.A8R8G8B8, D3D9.Pool.SystemMemory, D3D9.Usage.None))
            {
                var lockRect = offscreenSurface.LockRectangle(D3D9.LockFlags.None);
                try
                {
                    bitmapSource.CopyPixels(Int32Rect.Empty, lockRect.DataPointer, lockRect.Pitch * height, lockRect.Pitch);
                }
                finally
                {
                    offscreenSurface.UnlockRectangle();
                }

                // 拷进 RenderTarget 后台缓冲（符合 D3DImage 要求）
                using (var d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0))
                {
                    d3d9Device.UpdateSurface(offscreenSurface, d3d9RTSurface);
                }
            }

            UpdateDisplay();
        }

        /// <summary>从当前 D3D9 RenderTarget 捕获一帧，并转换为冻结的 <see cref="BitmapSource"/>。</summary>
        /// <returns>捕获成功时返回冻结位图；无有效纹理或转换失败时返回 <c>null</c>。</returns>
        public BitmapSource CaptureCurrentFrame()
        {
            var d3dDevice = _d3d9Device;
            var d3d9RTTexture = _d3d9RTTexture;
            if (d3dDevice == null || d3dDevice.IsDisposed) return null;
            if (d3d9RTTexture == null || d3d9RTTexture.IsDisposed) return null;

            var des = d3d9RTTexture.GetLevelDescription(0);
            var width = des.Width;
            var height = des.Height;
            if (width < 1 || height < 1) return null;

            using (var d3d9RTSurface = d3d9RTTexture.GetSurfaceLevel(0))
            {
                using (var offscreenSurface = D3D9.Surface.CreateOffscreenPlainEx((D3D9.DeviceEx)d3dDevice, width, height, D3D9.Format.A8R8G8B8, D3D9.Pool.SystemMemory, D3D9.Usage.None))
                {
                    d3dDevice.GetRenderTargetData(d3d9RTSurface, offscreenSurface);   // RT → sysmem，同步等待
                    var lockRect = offscreenSurface.LockRectangle(D3D9.LockFlags.ReadOnly);
                    try
                    {
                        var bitmapSource = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, lockRect.DataPointer, lockRect.Pitch * height, lockRect.Pitch);
                        bitmapSource.Freeze();
                        return bitmapSource;
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                    finally
                    {
                        offscreenSurface.UnlockRectangle();
                    }
                }
            }
        }
        /// <summary>将当前画面保存为本地图片文件。</summary>
        /// <param name="fileName">目标文件路径。文件扩展名用于推断保存格式；无法识别或格式不支持时默认使用 PNG。</param>
        /// <returns>保存成功返回 <c>true</c>；本地纹理无效或保存失败返回 <c>false</c>。</returns>
        /// <exception cref="ArgumentNullException"><paramref name="fileName"/> 为 <c>null</c>、空字符串或空白时抛出。</exception>
        /// <exception cref="InvalidOperationException">D3D9 设备或 RenderTarget 纹理尚未创建、已释放时抛出。</exception>
        /// <remarks>调用方需要保证目标目录存在；已存在的同名文件会被覆盖。</remarks>
        public bool SaveCurrentFrame(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                throw new ArgumentNullException(nameof(fileName));

            var d3dDevice = _d3d9Device;
            var d3d9RTTexture = _d3d9RTTexture;
            if (d3dDevice == null || d3dDevice.IsDisposed) return false;
            if (d3d9RTTexture == null || d3d9RTTexture.IsDisposed) return false;

            var description = d3d9RTTexture.GetLevelDescription(0);
            var width = description.Width;
            var height = description.Height;
            if (width < 1 || height < 1) return false;

            var imageFormat = D3D9.ImageFileFormat.Png;
            var fileExtension = Path.GetExtension(fileName).TrimStart('.');
            if (Enum.TryParse(fileExtension, true, out D3D9.ImageFileFormat format) && Enum.IsDefined(typeof(D3D9.ImageFileFormat), format))
            {
                imageFormat = (format == D3D9.ImageFileFormat.Tga || format == D3D9.ImageFileFormat.Ppm) ? D3D9.ImageFileFormat.Png : format;  // ToFile 不支持几种保存格式
            }
            else
            {
                imageFormat = fileExtension.Equals("jpeg", StringComparison.OrdinalIgnoreCase) ? D3D9.ImageFileFormat.Jpg : D3D9.ImageFileFormat.Png;
            }

            using (var d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0))
            {
                using (var offscreenSurface = D3D9.Surface.CreateOffscreenPlainEx((D3D9.DeviceEx)d3dDevice, width, height, D3D9.Format.A8R8G8B8, D3D9.Pool.SystemMemory, D3D9.Usage.None))
                {
                    try
                    {
                        d3dDevice.GetRenderTargetData(d3d9RTSurface, offscreenSurface);
                        D3D9.Surface.ToFile(offscreenSurface, fileName, imageFormat);
                        return true;
                    }
                    catch (Exception)
                    {
                        return false;
                    }
                }
            }
        }
        #endregion

        #region Static
        private static void WaitUntil(Stopwatch clock, long targetTicks, CancellationToken ct)
        {
            const double SpinThresholdMs = 8.0;   // 纯用户态收尾，不碰系统时钟
            long freq = Stopwatch.Frequency;
            while (!ct.IsCancellationRequested)
            {
                long remain = targetTicks - clock.ElapsedTicks;
                if (remain <= 0) return;
                double ms = remain * 1000.0 / freq;
                if (ms > SpinThresholdMs)
                    ct.WaitHandle.WaitOne((int)Math.Max(1, Math.Min(ms - SpinThresholdMs, 100)));
                else
                    Thread.SpinWait(50);
            }
        }
        #endregion
    }

    internal sealed class ReaderCallback : SourceReaderCallback2
    {
        public ReaderCallback(IntPtr nativePtr) : base(nativePtr)
        {
        }

        public static explicit operator ReaderCallback(IntPtr nativePtr)
        {
            if (!(nativePtr == IntPtr.Zero))
            {
                return new ReaderCallback(nativePtr);
            }

            return null;
        }

        public ReaderCallback(SRMediaElement mediaElement):base(IntPtr.Zero)
        {
        }
    }
}
