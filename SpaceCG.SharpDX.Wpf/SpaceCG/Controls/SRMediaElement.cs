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
using D3D9 = SharpDX.Direct3D9;
using SharpDX.DXGI;
using SharpDX.Multimedia;
using SharpDX.Mathematics.Interop;
using SharpDX.Direct3D11;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using SharpDX.Direct3D9;

namespace SpaceCG.Controls
{
    /// <summary>
    /// 基于 MediaFoundation <see cref="SharpDX.MediaFoundation.SourceReader"/> 解码模式的 WPF 多媒体播放控件。
    /// <para>主要解决：带 Alpha 通道的 MOV 视频(png、hap 编码)，本地摄像头，以及无缝循环的视频及序列动画！！！</para>
    /// </summary>
    /// <remarks>
    /// <para>渲染链路：？？？(DXVA2/rgb32/argb) → D3D9Ex A8R8G8B8 RenderTarget → D3DImage。</para>
    /// <para>支持媒体：持本地图片、本地媒体文件、摄像头；实际解码能力取决于系统安装的 MediaFoundation 解码器。</para>
    /// <para>图片源使用 WPF 解码后写入 D3D9 RenderTarget；音视频源使用 SourceReader 解码，并通过独立渲染线程送帧。</para>
    /// </remarks>
    public sealed class SRMediaElement : Image
    {
        private static readonly Guid IID_IDirect3DSurface9 = Utilities.GetGuidFromType(typeof(D3D9.Surface));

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
            if (ErrorCode != MediaEngineErr.Noerror) return;

            UpdateDisplay();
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
            _renderTask = Task.Factory.StartNew(() => RunVideoRenderLoop(cancellationToken), cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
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
                var filePath = Path.GetFullPath(source);
                if (!File.Exists(filePath)) return;

                if (filePath.IsImageExtension())
                {
                    ResetMediaState();

                    return;
                }
            }

            ResetMediaState();

            #region SourceResolver-MediaSource
            MediaSourceEx mediaSource = null;
            using (MediaAttributes mediaAttributes = new MediaAttributes())
            {
                //mediaAttributes.Set(SourceReaderAttributeKeys.AsyncCallback, callback);

                var outputMediaType = new MediaType();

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
                                                        if (HapVideoRenderer.IsHap(sub))    // Hap 编码 软解
                                                        {
                                                            outputMediaType.Dispose();
                                                            outputMediaType = null;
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

            var hevc = VideoFormatGuids.Hevc;

#if DEBUG && false
            // 1. 先枚举，打印源能力（调试用，也能据此挑分辨率）
            for (int i = 0; i < 32; i++)
            {
                try
                {
                    using (var native = _sourceReader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, i))
                    {
                        var sz = native.Get(MediaTypeAttributeKeys.FrameSize);
                        var sub = native.Get(MediaTypeAttributeKeys.Subtype);
                        Trace.WriteLine($"native[{i}] sub={sub}({sub.GetGuidFourCC()}) {(int)(sz >> 32)}x{(int)(sz & 0xFFFFFFFF)}");

                        var major = native.Get<Guid>(MediaTypeAttributeKeys.MajorType);
                        //var sub = native.Get<Guid>(MediaTypeAttributeKeys.Subtype);
                    }
                }
                catch (SharpDXException e) when (e.HResult == unchecked((int)0xC00D36B9))
                {
                    break;
                }
            }


            using (var nativeType = _sourceReader.GetNativeMediaType(SourceReaderIndex.FirstVideoStream, 0))
            {
                var major = nativeType.Get<Guid>(MediaTypeAttributeKeys.MajorType);
                var sub = nativeType.Get<Guid>(MediaTypeAttributeKeys.Subtype);
                var subBytes = sub.ToByteArray();
                var fourcc = Encoding.UTF8.GetString(subBytes, 0, 4).Trim().ToUpperInvariant();
                Trace.WriteLine($"FirstVideoStream: Major:{major} sub:{sub}  header:{sub.GetGuidFourCC()}  {major.GetGuidFourCC()}");

                switch (fourcc)
                {
                    case "GNP":
                    case "PNG":
                        _sourceReader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, nativeType);
                        break;

                    default:
                        try
                        {
                            // 协商输出 NV12（D3D9 解码器的原生输出格式）
                            using (var output = new MediaType())
                            {
                                output.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
                                output.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
                                _sourceReader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, output);
                            }
                        }
                        catch (SharpDXException ex)
                        {
                            ErrorCode = MediaEngineErr.SourceNotSupported;
                            Trace.TraceError($"{nameof(SRMediaElement)} SetCurrentMediaType Exception: {ex.Message}");
                            return;
                        }
                        break;
                }
            }
#endif
            using (var currentType = _sourceReader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
            {
                var frameSize = currentType.Get(MediaTypeAttributeKeys.FrameSize);
                var width = (int)(frameSize >> 32);
                var height = (int)(frameSize & 0xFFFFFFFF);
                Trace.WriteLine($"Width:{width} Height:{height}");

                var frameRate = currentType.Get(MediaTypeAttributeKeys.FrameRate);
                var num = (int)(frameRate >> 32);
                var den = (int)(frameRate & 0xFFFFFFFF);
                Trace.WriteLine($"FrameRate:{(double)num / den:F2}fps");

                PixelWidth = width;
                PixelHeight = height;
                FrameRate = (double)num / den;
                ErrorCode = MediaEngineErr.Noerror;
            }

            if (AutoPlay) StartRenderThread();
        }

        static readonly Guid PngVideoFormat = new Guid("706e6720-767a-494d-b478-f29d25dc9037");
        static readonly Guid Hap5VideoFormat = new Guid("48617035-767a-494d-b478-f29d25dc9037");
        private readonly HapVideoRenderer _hapRenderer = new HapVideoRenderer();
        private unsafe void RunVideoRenderLoop(CancellationToken cancellationToken)
        {
            var beginTime = DateTime.Now;
            Trace.TraceInformation($"{nameof(SRMediaElement)} Start Video Render Thread ({Thread.CurrentThread.ManagedThreadId}) BeginTime:{beginTime:yyyy-MM-dd hh:mm:ss.fff}");

            const int WaitMilliseconds = 4;

            var frameCount = 0;
            var lastTimestamp = -1L;
            var clock = Stopwatch.StartNew();
            var stopwatch = Stopwatch.StartNew();

            while (!cancellationToken.IsCancellationRequested)
            {
                var sourceReader = _sourceReader;
                if (sourceReader == null || sourceReader.IsDisposed)
                {
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                    continue;
                }

                Sample sample = null;

                try
                {
                    sample = sourceReader.ReadSample(SourceReaderIndex.FirstVideoStream, SourceReaderControlFlags.None, out var actualStreamIndex, out var streamFlags, out var timestamp);

                    Trace.WriteLine($"ActualStreamIndex:{actualStreamIndex} SourceReaderFlags:{streamFlags} Timestamp:{timestamp}");                    
                    if (streamFlags.HasFlag(SourceReaderFlags.Endofstream))
                    {
                        Trace.WriteLine($"EndofStram");
                        //frameCount = 0;
                        _sourceReader.SetCurrentPosition(0L);          // 跳到开始位置
                        _sourceReader.Flush(SourceReaderIndex.FirstVideoStream); // 丢弃 seek 前已缓冲的队列
                        continue;
                    }
                    if (sample == null) continue;

                    long mediaMs = timestamp / 10000;
                    if (lastTimestamp >= 0 && mediaMs > lastTimestamp)
                    {
                        long elapsed = clock.ElapsedMilliseconds;
                        long wait = mediaMs - elapsed;
                        if (wait > 2) Thread.Sleep((int)Math.Min(wait, 100));
                    }
                    lastTimestamp = mediaMs;

                    var subType = Guid.Empty;
                    int width = 0, height = 0;
                    using (var mediaType = sourceReader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
                    {
                        subType = mediaType.Get(MediaTypeAttributeKeys.Subtype);
                        var frameSize = mediaType.Get(MediaTypeAttributeKeys.FrameSize);

                        width = (int)(frameSize >> 32);
                        height = (int)(frameSize & 0xFFFFFFFF);
                        Trace.WriteLine($"Size:{width}x{height}");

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

                    if (subType == Guid.Empty) continue;

                    Trace.WriteLine($"SubType:{subType},,{subType.GetGuidFourCC()}");

                    if (subType == PngVideoFormat)
                    {
                        Trace.WriteLine($"png...");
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
                    if (subType == Hap5VideoFormat)
                    {
                        Trace.WriteLine($"hap5...");
                        stopwatch.Restart();
                        if (_hapRenderer.Render(sample, subType, width, height, _d3d9Device, _d3d9RTSurface))
                        {
                            var ms = stopwatch.ElapsedMilliseconds;
                            Trace.WriteLine($"ms::{ms}");
                        }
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
                catch (SharpDXException ex)
                {
                    Trace.TraceWarning($"{nameof(SRMediaElement)} Decoder Thread SharpDXException: {ex.Message}");
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{nameof(SRMediaElement)} Decoder Thread Exception: {ex.Message}");
                }
                finally
                {
                    sample?.Dispose();
                }
            }

            var useTime = DateTime.Now - beginTime;
            Trace.TraceInformation($"{nameof(SRMediaElement)} Exited Video Render Thread ({Thread.CurrentThread.ManagedThreadId})，Running {useTime.TotalMinutes} minutes");
        }


        #region Static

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
