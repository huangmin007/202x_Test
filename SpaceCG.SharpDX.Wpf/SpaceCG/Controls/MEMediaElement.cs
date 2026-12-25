using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.ComponentModel;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SharpDX.Win32;
using SharpDX.MediaFoundation;
using SharpDX.Mathematics.Interop;
using D3D9 = SharpDX.Direct3D9;
using D3D11 = SharpDX.Direct3D11;
using SpaceCG.Extensions;
using SharpDX.Multimedia;

namespace SpaceCG.Controls
{
    /// <summary>
    /// 基于 MediaFoundation <see cref="SharpDX.MediaFoundation.MediaEngine"/> 帧服务器模式的 WPF 多媒体播放控件。(注意：网络媒体资源暂时还没有测试完善！！！)
    /// </summary>
    /// <remarks>
    /// <para>渲染链路：MediaEngine → D3D11 BGRA8 共享纹理 → D3D9Ex A8R8G8B8 RenderTarget → D3DImage。</para>
    /// <para>支持媒体：持本地图片、本地媒体文件和网络媒体源；实际解码能力取决于系统安装的 MediaFoundation 解码器。</para>
    /// <para>图片源使用 WPF 解码后写入 D3D9 RenderTarget；音视频源使用 MediaEngine 解码，并通过独立渲染线程送帧。</para>
    /// <para>注意：<see cref="MediaEngineEvent.TimeUpdate"/> 事件频率较高，建议通过 <see cref="EnableTimeUpdate"/> 控制，并在事件处理中做节流。</para>
    /// </remarks>
    public sealed class MEMediaElement : Image
    {
        #region DependencyProperty.Register
        /// <summary>标识 <see cref="MFSource"/> 依赖属性。</summary>
        /// <remarks>控件已加载时，源变化会立即重新打开媒体；设计模式下会显示设计预览。 </remarks>
        public static readonly DependencyProperty MFSourceProperty = DependencyProperty.Register(nameof(MFSource), typeof(Uri), typeof(MEMediaElement), new PropertyMetadata(null, (d, e) =>
        {
            var mediaElement = (MEMediaElement)d;
            if (DesignerProperties.GetIsInDesignMode(mediaElement))
            {
                mediaElement.UpdateDesignModePreview();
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
        public static readonly DependencyProperty AutoPlayProperty = DependencyProperty.Register(nameof(AutoPlay), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(true));
        /// <summary>获取或设置媒体加载完成后是否自动播放。默认值为 <c>true</c>。</summary>
        /// <remarks>只对下一次设置 <see cref="MFSource"/> 或加载媒体时生效。</remarks>
        public bool AutoPlay
        {
            get => (bool)GetValue(AutoPlayProperty);
            set => SetValue(AutoPlayProperty, value);
        }
        /// <summary>标识 <see cref="Loop"/> 依赖属性。</summary>
        public static readonly DependencyProperty LoopProperty = DependencyProperty.Register(nameof(Loop), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(true, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngine = element._mediaEngineEx;
            if (mediaEngine != null && !mediaEngine.IsDisposed)
                mediaEngine.Loop = (bool)e.NewValue;
        }));
        /// <summary>获取或设置是否循环播放。</summary>
        /// <remarks>默认值为 <c>true</c>。循环播放时 MediaEngine 通常不会发送 <see cref="MediaEngineEvent.Ended"/> 事件。</remarks>
        public bool Loop
        {
            get => (bool)GetValue(LoopProperty);
            set => SetValue(LoopProperty, value);
        }
        /// <summary>标识 <see cref="Muted"/> 依赖属性。</summary>
        public static readonly DependencyProperty MutedProperty = DependencyProperty.Register(nameof(Muted), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngine = element._mediaEngineEx;
            if (mediaEngine != null && !mediaEngine.IsDisposed)
                mediaEngine.Muted = (bool)e.NewValue;
        }));
        /// <summary>获取或设置媒体是否静音。</summary>
        public bool Muted
        {
            get => (bool)GetValue(MutedProperty);
            set => SetValue(MutedProperty, value);
        }

        /// <summary>标识 <see cref="Volume"/> 依赖属性。</summary>
        public static readonly DependencyProperty VolumeProperty = DependencyProperty.Register(nameof(Volume), typeof(double), typeof(MEMediaElement), new PropertyMetadata(1.0, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngine = element._mediaEngineEx;
            if (mediaEngine != null && !mediaEngine.IsDisposed)
                mediaEngine.Volume = (double)e.NewValue;
        }, (d, bv) => Math.Max(0.0, Math.Min(1.0, (double)bv))));
        /// <summary>获取或设置媒体音量。</summary>
        /// <remarks>有效范围为 0.0~1.0；赋值时会被自动限制到该范围内。</remarks>
        public double Volume
        {
            get => (double)GetValue(VolumeProperty);
            set => SetValue(VolumeProperty, value);
        }
        /// <summary>标识 <see cref="PlaybackRate"/> 依赖属性。</summary>
        public static readonly DependencyProperty PlaybackRateProperty = DependencyProperty.Register(nameof(PlaybackRate), typeof(double), typeof(MEMediaElement), new PropertyMetadata(1.0, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngine = element._mediaEngineEx;
            if (mediaEngine != null && !mediaEngine.IsDisposed)
                mediaEngine.PlaybackRate = (double)e.NewValue;
        }, (d, bv) => Math.Max(-3.0, Math.Min(3.0, (double)bv))));
        /// <summary>获取或设置播放速率。</summary>
        /// <remarks>
        /// <para>默认值为 1.0，有效范围为 -3.0~3.0。</para>
        /// <para>负值表示倒放，但是否真正支持倒放取决于媒体格式和系统解码器。</para>
        /// </remarks>
        public double PlaybackRate
        {
            get => (double)GetValue(PlaybackRateProperty);
            set => SetValue(PlaybackRateProperty, value);
        }
        /// <summary>标识 <see cref="Balance"/> 依赖属性。</summary>
        public static readonly DependencyProperty BalanceProperty = DependencyProperty.Register(nameof(Balance), typeof(double), typeof(MEMediaElement), new PropertyMetadata(0.0, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngine = element._mediaEngineEx;
            if (mediaEngine != null && !mediaEngine.IsDisposed)
                mediaEngine.Balance = (double)e.NewValue;
        }, (d, bv) => Math.Max(-1.0, Math.Min(1.0, (double)bv))));
        /// <summary>获取或设置左右声道平衡。</summary>
        /// <remarks>-1 表示左声道满、右声道静音；1 表示右声道满、左声道静音；0 表示均衡。</remarks>
        public double Balance
        {
            get => (double)GetValue(BalanceProperty);
            set => SetValue(BalanceProperty, value);
        }
        /// <summary>标识 <see cref="TimelineMarkerTimer"/> 依赖属性。</summary>
        public static readonly DependencyProperty TimelineMarkerTimerProperty = DependencyProperty.Register(nameof(TimelineMarkerTimer), typeof(double), typeof(MEMediaElement), new PropertyMetadata(double.NaN, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngine = element._mediaEngineEx;
            if (mediaEngine != null && !mediaEngine.IsDisposed)
            {
                var markerTimer = (double)e.NewValue;
                try
                {
                    if (element.Duration > TimeSpan.Zero && !double.IsNaN(markerTimer) && markerTimer > 0)
                        mediaEngine.TimelineMarkerTimer = (double)e.NewValue;
                    else
                        mediaEngine.CancelTimelineMarkerTimer();
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{nameof(MEMediaElement)} TimelineMarkerTimer Exception: {ex.Message}");
                }
            }
        }));
        /// <summary>获取或设置时间线下一个标记的触发时间。</summary>
        /// <remarks>
        /// <para>单位为秒；<see cref="double.NaN"/> 表示未设置标记。</para>
        /// <para>播放位置到达标记时间时，MediaEngine 会发送 <see cref="MediaEngineEvent.TimelineMarker"/> 事件。</para>
        /// </remarks>
        public double TimelineMarkerTimer
        {
            get => (double)GetValue(TimelineMarkerTimerProperty);
            set => SetValue(TimelineMarkerTimerProperty, value);
        }

        /// <summary>标识 <see cref="RealTimeMode"/> 依赖属性。</summary>
        public static readonly DependencyProperty RealTimeModeProperty = DependencyProperty.Register(nameof(RealTimeMode), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary>获取或设置媒体引擎是否使用实时模式。</summary>
        /// <remarks>
        /// <para>该属性主要面向低延迟网络流。</para>
        /// <para>只对下一次设置 <see cref="MFSource"/> 或加载媒体时生效。</para>
        /// </remarks>
        public bool RealTimeMode
        {
            get => (bool)GetValue(RealTimeModeProperty);
            set => SetValue(RealTimeModeProperty, value);
        }
        /// <summary>标识 <see cref="EnableTimeUpdate"/> 依赖属性。</summary>
        public static readonly DependencyProperty EnableTimeUpdateProperty = DependencyProperty.Register(nameof(EnableTimeUpdate), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngine = element._mediaEngineEx;
            if (mediaEngine != null && !mediaEngine.IsDisposed)
                mediaEngine.EnableTimeUpdateTimer(new RawBool((bool)e.NewValue));
        }));
        /// <summary>获取或设置是否启用 MediaEngine 的 TimeUpdate 定时器。默认值为 <c>false</c>。</summary>
        /// <remarks>为 <c>false</c> 时，控件仍会在 UI 合成周期中合成 TimeUpdate 通知。</remarks>
        public bool EnableTimeUpdate
        {
            get => (bool)GetValue(EnableTimeUpdateProperty);
            set => SetValue(EnableTimeUpdateProperty, value);
        }

        /// <summary>标识 <see cref="AdapterSelection"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AdapterSelectionProperty = DependencyProperty.Register(nameof(AdapterSelection), typeof(AdapterSelectionMode), typeof(MEMediaElement), new PropertyMetadata(AdapterSelectionMode.Default));
        /// <summary>获取或设置 D3D 适配器选择策略。</summary>
        /// <remarks>该属性会在下一次打开媒体源或创建 D3D 设备时使用；运行时单独修改不会立即重建设备。</remarks>
        public AdapterSelectionMode AdapterSelection
        {
            get => (AdapterSelectionMode)GetValue(AdapterSelectionProperty);
            set => SetValue(AdapterSelectionProperty, value);
        }

#if false
        /// <summary>标识 <see cref="AudioEndpointId"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AudioEndpointIdProperty = DependencyProperty.Register(nameof(AudioEndpointId), typeof(int), typeof(MEMediaElement), new PropertyMetadata(0));
        /// <summary>获取或设备音频输出设备Id。</summary>
        /// <remarks>只对下一次设置 <see cref="MFSource"/> 或加载媒体时生效。</remarks>
        public int AudioEndpointId
        {
            get => (int)GetValue(AudioEndpointIdProperty);
            set => SetValue(AudioEndpointIdProperty, value);
        }
#endif
        /// <summary>标识 <see cref="AudioEndpointRole"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AudioEndpointRoleProperty = DependencyProperty.Register(nameof(AudioEndpointRole), typeof(AudioEndpointRole), typeof(MEMediaElement), new PropertyMetadata(AudioEndpointRole.Multimedia));
        /// <summary>获取或设备音频设备终端角色。</summary>
        /// <remarks>只对下一次设置 <see cref="MFSource"/> 或加载媒体时生效。</remarks>
        public AudioEndpointRole AudioEndpointRole
        {
            get => (AudioEndpointRole)GetValue(AudioEndpointRoleProperty);
            set => SetValue(AudioEndpointRoleProperty, value);
        }
        /// <summary>标识 <see cref="AudioStreamCategory"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AudioStreamCategoryProperty = DependencyProperty.Register(nameof(AudioStreamCategory), typeof(AudioStreamCategory), typeof(MEMediaElement), new PropertyMetadata(AudioStreamCategory.Movie));
        /// <summary>获取或设置音频流类别。</summary>
        /// <remarks>只对下一次设置 <see cref="MFSource"/> 或加载媒体时生效。</remarks>
        public AudioStreamCategory AudioStreamCategory
        {
            get => (AudioStreamCategory)GetValue(AudioStreamCategoryProperty);
            set => SetValue(AudioStreamCategoryProperty, value);
        }
        #endregion

        #region DependencyProperty.RegisterReadOnly
        private static readonly DependencyPropertyKey IsEndedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsEnded), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(true));
        /// <summary>标识 <see cref="IsEnded"/> 只读依赖属性 </summary>
        public static readonly DependencyProperty IsEndedProperty = IsEndedPropertyKey.DependencyProperty;
        /// <summary>获取播放是否已到达媒体末尾。</summary>
        /// <remarks>循环播放时通常不会变为 <c>true</c>；重置或未打开媒体时为 <c>true</c>。</remarks>
        public bool IsEnded
        {
            get => (bool)GetValue(IsEndedProperty);
            private set => SetValue(IsEndedPropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsPausedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsPaused), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(true));
        /// <summary>标识 <see cref="IsPaused"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty IsPausedProperty = IsPausedPropertyKey.DependencyProperty;
        /// <summary>获取媒体是否处于暂停状态。</summary>
        /// <remarks>未开始播放、暂停、停止或播放结束时通常为 <c>true</c>。</remarks>
        public bool IsPaused
        {
            get => (bool)GetValue(IsPausedProperty);
            private set => SetValue(IsPausedPropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsPlayingPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsPlaying), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="IsPlaying"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty IsPlayingProperty = IsPlayingPropertyKey.DependencyProperty;
        /// <summary>获取媒体是否正在播放。</summary>
        public bool IsPlaying
        {
            get => (bool)GetValue(IsPlayingProperty);
            private set => SetValue(IsPlayingPropertyKey, value);
        }

        private static readonly DependencyPropertyKey HasVideoPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasVideo), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(true));
        /// <summary>标识 <see cref="HasVideo"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty HasVideoProperty = HasVideoPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否包含视频流。</summary>
        /// <remarks>仅在 <see cref="MediaEngineEvent.LoadedMetadata"/> 后能较准确确定。</remarks>
        public bool HasVideo
        {
            get => (bool)GetValue(HasVideoProperty);
            private set => SetValue(HasVideoPropertyKey, value);
        }
        private static readonly DependencyPropertyKey HasAudioPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasAudio), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="HasAudio"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty HasAudioProperty = HasAudioPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否包含音频流。</summary>
        /// <remarks>仅在 <see cref="MediaEngineEvent.LoadedMetadata"/> 后能较准确确定。</remarks>
        public bool HasAudio
        {
            get => (bool)GetValue(HasAudioProperty);
            private set => SetValue(HasAudioPropertyKey, value);
        }

        private static readonly DependencyPropertyKey CurrentTimePropertyKey = DependencyProperty.RegisterReadOnly(nameof(CurrentTime), typeof(TimeSpan), typeof(MEMediaElement), new PropertyMetadata(TimeSpan.Zero));
        /// <summary>标识 <see cref="CurrentTime"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty CurrentTimeProperty = CurrentTimePropertyKey.DependencyProperty;
        /// <summary>获取当前播放位置。</summary>
        public TimeSpan CurrentTime
        {
            get => (TimeSpan)GetValue(CurrentTimeProperty);
            private set => SetValue(CurrentTimePropertyKey, value);
        }
        private static readonly DependencyPropertyKey DurationPropertyKey = DependencyProperty.RegisterReadOnly(nameof(Duration), typeof(TimeSpan), typeof(MEMediaElement), new PropertyMetadata(TimeSpan.Zero));
        /// <summary>标识 <see cref="Duration"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty DurationProperty = DurationPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体时长。</summary>
        /// <remarks>元数据未加载或时长无效时为 <see cref="TimeSpan.Zero"/>。</remarks>
        public TimeSpan Duration
        {
            get => (TimeSpan)GetValue(DurationProperty);
            private set => SetValue(DurationPropertyKey, value);
        }

        private static readonly DependencyPropertyKey PixelWidthPropertyKey = DependencyProperty.RegisterReadOnly(nameof(PixelWidth), typeof(int), typeof(MEMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="PixelWidth"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty PixelWidthProperty = PixelWidthPropertyKey.DependencyProperty;
        /// <summary>获取媒体源或图片的像素宽度。</summary>
        public int PixelWidth
        {
            get => (int)GetValue(PixelWidthProperty);
            private set => SetValue(PixelWidthPropertyKey, value);
        }
        private static readonly DependencyPropertyKey PixelHeightPropertyKey = DependencyProperty.RegisterReadOnly(nameof(PixelHeight), typeof(int), typeof(MEMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="PixelHeight"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty PixelHeightProperty = PixelHeightPropertyKey.DependencyProperty;
        /// <summary>获取媒体源或图片的像素高度。</summary>
        public int PixelHeight
        {
            get => (int)GetValue(PixelHeightProperty);
            private set => SetValue(PixelHeightPropertyKey, value);
        }
        private static readonly DependencyPropertyKey FrameRatePropertyKey = DependencyProperty.RegisterReadOnly(nameof(FrameRate), typeof(double), typeof(MEMediaElement), new PropertyMetadata(0.0));
        /// <summary>标识 <see cref="FrameRate"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty FrameRateProperty = FrameRatePropertyKey.DependencyProperty;
        /// <summary>获取当前视频流的帧率。</summary>
        /// <remarks>无视频流或无法获取帧率时为 0。</remarks>
        public double FrameRate
        {
            get => (double)GetValue(FrameRateProperty);
            private set => SetValue(FrameRatePropertyKey, value);
        }

        private static readonly DependencyPropertyKey NumberOfStreamsPropertyKey = DependencyProperty.RegisterReadOnly(nameof(NumberOfStreams), typeof(int), typeof(MEMediaElement), new PropertyMetadata(0));
        /// <summary>标识 <see cref="NumberOfStreams"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty NumberOfStreamsProperty = NumberOfStreamsPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体中的流数量。</summary>
        public int NumberOfStreams
        {
            get => (int)GetValue(NumberOfStreamsProperty);
            private set => SetValue(NumberOfStreamsPropertyKey, value);
        }

        // MediaSourceCharacteristics、ResourceCharacteristics
        private static readonly DependencyPropertyKey CanSeekPropertyKey = DependencyProperty.RegisterReadOnly(nameof(CanSeek), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="CanSeek"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty CanSeekProperty = CanSeekPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否支持定位。</summary>
        public bool CanSeek
        {
            get => (bool)GetValue(CanSeekProperty);
            private set => SetValue(CanSeekPropertyKey, value);
        }
        private static readonly DependencyPropertyKey CanPausePropertyKey = DependencyProperty.RegisterReadOnly(nameof(CanPause), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="CanPause"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty CanPauseProperty = CanPausePropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否支持暂停。</summary>
        public bool CanPause
        {
            get => (bool)GetValue(CanPauseProperty);
            private set => SetValue(CanPausePropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsLiveSourcePropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsLiveSource), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="IsLiveSource"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty IsLiveSourceProperty = IsLiveSourcePropertyKey.DependencyProperty;
        /// <summary>获取当前媒体源是否为实时源，例如直播流。</summary>
        public bool IsLiveSource
        {
            get => (bool)GetValue(IsLiveSourceProperty);
            private set => SetValue(IsLiveSourcePropertyKey, value);
        }        
        private static readonly DependencyPropertyKey HasSlowSeekPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasSlowSeek), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary>标识 <see cref="HasSlowSeek"/> 只读依赖属性。 </summary>
        public static readonly DependencyProperty HasSlowSeekProperty = HasSlowSeekPropertyKey.DependencyProperty;
        /// <summary>获取当前媒体是否可能存在慢速定位。</summary>
        /// <remarks>边下边播时，定位到尚未下载的部分可能耗时较长。</remarks>
        public bool HasSlowSeek
        {
            get => (bool)GetValue(HasSlowSeekProperty);
            private set => SetValue(HasSlowSeekPropertyKey, value);
        }

        private static readonly DependencyPropertyKey ErrorCodePropertyKey = DependencyProperty.RegisterReadOnly(nameof(ErrorCode), typeof(MediaEngineErr), typeof(MEMediaElement), new PropertyMetadata(MediaEngineErr.Noerror));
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
        /// <summary>MediaEngine 回调事件或控件合成的时间更新事件到达时发生。</summary>
        /// <remarks>
        /// <para>该事件由 UI 线程触发。参数中的事件码为 <see cref="SharpDX.MediaFoundation.MediaEngineEvent"/>。</para>
        /// <para><see cref="MediaEngineEvent.TimeUpdate"/> 频率较高，处理时建议做节流。</para>
        /// </remarks>
        public event EventHandler<MediaChangedEventArgs> MediaEventChanged;
        #endregion

        #region private
        private readonly D3DImage _d3dImage;
        private Int32Rect _dirtyRect = Int32Rect.Empty;

        // D3D9/D3D11 设备。两者需位于同一适配器 LUID，用于共享纹理。
        private D3D9.Device _d3d9Device;
        private D3D11.Device _d3d11Device;

        // D3D11 共享纹理、对应 DXGI Surface，以及由共享句柄打开的 D3D9 RenderTarget 纹理。
        // D3DImage 直接绑定的是 _d3d9RTTexture 的 Surface。
        private D3D9.Texture _d3d9RTTexture;
        private D3D11.Texture2D _d3d11SharedTexture;
        private SharpDX.DXGI.Surface _dxgiSurface;

        // MediaEngine 及其 DXGI 设备管理器。
        private MediaEngineEx _mediaEngineEx;
        private DXGIDeviceManager _dxgiManager;

        // 视频送帧线程及其取消标记。
        private Task _renderTask;
        private CancellationTokenSource _renderCts;

        /// <summary>待触发的 <see cref="TimelineMarkerTimer"/> 集合。</summary>
        public readonly List<double> MarkerTimes = new List<double>(16);
        #endregion

        /// <summary>类型初始化：确保 MediaFoundation 已启动，并在进程退出时清理。</summary>
        static MEMediaElement()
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

        /// <summary>初始化 <see cref="MEMediaElement"/> 的新实例。</summary>
        public MEMediaElement()
        {
            _d3dImage = new D3DImage();
            _d3dImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;

            this.Source = _d3dImage;
            this.Loaded += MEMediaElement_Loaded;
            this.Unloaded += MEMediaElement_Unloaded;
        }
        /// <summary>D3DImage 前台缓冲可用状态变化时重新设置后台缓冲。</summary>
        /// <remarks>前台缓冲丢失后，原有纹理仍然有效；恢复可用时重新绑定同一个 D3D9 RenderTarget Surface。</remarks>
        private void D3DImage_IsFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            Trace.TraceWarning($"D3DImage IsFrontBufferAvailable:{_d3dImage.IsFrontBufferAvailable} Changed.");

            if (_dirtyRect == Int32Rect.Empty) return;
            if (!_d3dImage.IsFrontBufferAvailable) return;
            if (_d3d9RTTexture == null || _d3d9RTTexture.IsDisposed) return;

            using (var d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0))
            {
                SetBackBuffer(d3d9RTSurface.NativePointer);
            }
        }
        /// <summary>控件加载后订阅 UI 合成事件，并按当前媒体源打开媒体。</summary>
        /// <remarks>设计模式下不创建 D3D 设备和 MediaEngine。</remarks>
        private void MEMediaElement_Loaded(object sender, RoutedEventArgs e)
        {
            this.Loaded -= MEMediaElement_Loaded;
            CompositionTarget.Rendering += CompositionTarget_Rendering;

            if (!DesignerProperties.GetIsInDesignMode(this))
            {
                CreateD3DDevices();
                OpenMediaSource();
            }
        }
        /// <summary>控件卸载时退订事件、停止渲染线程并释放 D3D 资源。</summary>
        private void MEMediaElement_Unloaded(object sender, RoutedEventArgs e)
        {
            this.Unloaded -= MEMediaElement_Unloaded;
            CompositionTarget.Rendering -= CompositionTarget_Rendering;
            _d3dImage.IsFrontBufferAvailableChanged -= D3DImage_IsFrontBufferAvailableChanged;

            Stop();
            DisposeD3DDevices();
            SetBackBuffer(IntPtr.Zero);
        }
        /// <summary>UI 合成前更新 D3DImage 脏矩形，并同步播放时间。</summary>
        /// <remarks>该方法运行在 UI 线程；EnableTimeUpdate 为 false 时，会在此处合成 TimeUpdate 通知。</remarks>
        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            var engine = _mediaEngineEx;
            if (engine == null || engine.IsDisposed) return;
            if (ErrorCode != MediaEngineErr.Noerror) return;

            // FirstFrameReady 有时会渲染失败，也需要在这里实时渲染
            if (HasVideo) UpdateDisplay();

            if (IsPlaying)
            {
                var currentTime = engine.CurrentTime;
                if (!double.IsNaN(currentTime) && currentTime > 0)
                {
                    CurrentTime = TimeSpan.FromSeconds(currentTime);
                    //CurrentTime = TimeSpan.FromTicks((long)Math.Round(currentTime * TimeSpan.TicksPerSecond));  // 高精度 TimeSpan
                    if (!EnableTimeUpdate && MediaEventChanged != null)
                        MediaEventChanged.Invoke(this, MediaChangedEventArgs.TimeUpdateArgs);
                }
                //Trace.WriteLine($"ReadyState:{engine.ReadyState}({(MediaEngineReady)engine.ReadyState})  NetworkState:{engine.NetworkState}({(MediaEngineNetwork)engine.NetworkState})  ErrorCode:{ErrorCode}");
            }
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
                Trace.TraceWarning($"{nameof(MEMediaElement)} D3DImage.AddDirtyRect Exception: {ex.Message}");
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
                Trace.TraceWarning($"{nameof(MEMediaElement)} D3DImage.SetBackBuffer Exception: {ex.Message}");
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

        #region CreateD3DDevices/CreateRenderTextures/StartRenderThread & DisposeResources
        /// <summary>确保创建指定适配器上的 D3D9/D3D11 设备、DXGI 管理器和 MediaEngine。</summary>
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

            // 两台设备需保证 LUID 一致，跨 API 共享纹理可用
            var adapterLuid = MFExtensions.GetAdapterLuid(adapterIndex);

            _d3d9Device = MFExtensions.CreateD3D9Device(adapterIndex);
            _d3d11Device = MFExtensions.CreateD3D11Device(adapterLuid);
            var maxTextureWidth = _d3d9Device.Capabilities.MaxTextureWidth;
            var maxTextureHeight = _d3d9Device.Capabilities.MaxTextureHeight;
            Trace.TraceInformation($"{nameof(MEMediaElement)} {nameof(CreateD3DDevices)} Adapter={adapterIndex}, LUID=0x{adapterLuid:X2}, MaxTextureSize:{maxTextureWidth}x{maxTextureHeight}");

            _dxgiManager = new DXGIDeviceManager();
            _dxgiManager.ResetDevice(_d3d11Device);

            var attributes = new MediaEngineAttributes
            {
                DxgiManager = _dxgiManager,
                VideoOutputFormat = (int)SharpDX.DXGI.Format.B8G8R8A8_UNorm,
            };

            using (var meFactory = new MediaEngineClassFactory())
            {
                using (var mediaEngine = new MediaEngine(meFactory, attributes, MediaEngineCreateFlags.None, OnMediaEngineEvent))
                {
                    _mediaEngineEx = mediaEngine.QueryInterface<MediaEngineEx>();
                }
            }
        }
        /// <summary>释放纹理、MediaEngine、DXGI 管理器以及 D3D 设备。</summary>
        private void DisposeD3DDevices()
        {
            DisposeRenderTextures();

            try { _mediaEngineEx?.Shutdown(); } catch { }
            try { _mediaEngineEx?.Dispose(); } finally { _mediaEngineEx = null; }

            try { _dxgiManager?.Dispose(); } finally { _dxgiManager = null; }

            try { _d3d9Device?.Dispose(); } finally { _d3d9Device = null; }
            try { _d3d11Device?.Dispose(); } finally { _d3d11Device = null; }
        }
        /// <summary>创建或复用视频渲染所需的 D3D11 共享纹理和 D3D9 RenderTarget 纹理。</summary>
        /// <remarks>尺寸一致时直接复用；尺寸变化时先释放旧纹理再创建新的共享纹理。</remarks>
        private void CreateRenderTextures(int width, int height)
        {
            if (_d3d9Device == null || _d3d9Device.IsDisposed)
                throw new InvalidOperationException("操作错误，请先创建 D3D9.Device 对象。");
            if (_d3d11Device == null || _d3d11Device.IsDisposed)
                throw new InvalidOperationException("操作错误，请先创建 D3D11.Device 对象。");

            var maxTextureWidth = _d3d9Device.Capabilities.MaxTextureWidth;
            var maxTextureHeight = _d3d9Device.Capabilities.MaxTextureHeight;
            if (width < 1 || height < 1 || width > maxTextureWidth || height > maxTextureHeight)
                throw new ArgumentOutOfRangeException("size", $"超出最大纹理尺寸 {maxTextureWidth}x{maxTextureHeight} 范围");
            
            if (_d3d11SharedTexture != null && !_d3d11SharedTexture.IsDisposed)
            {
                var description = _d3d11SharedTexture.Description;
                if (description.Width == width && description.Height == height) return;
                DisposeRenderTextures();
            }
            Trace.TraceInformation($"{nameof(MEMediaElement)} {nameof(CreateRenderTextures)} TextureSize:{width}x{height}");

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

            _dxgiSurface = _d3d11SharedTexture.QueryInterface<SharpDX.DXGI.Surface>();
            using (var dxgiResource = _d3d11SharedTexture.QueryInterface<SharpDX.DXGI.Resource>())
            {
                // 创建 D3D9 RenderTarget 纹理
                var sharedHandle = dxgiResource.SharedHandle;
                _d3d9RTTexture = new D3D9.Texture(_d3d9Device, width, height, 1, D3D9.Usage.RenderTarget, D3D9.Format.A8R8G8B8, D3D9.Pool.Default, ref sharedHandle);
                using (var d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0))
                {
                    SetBackBuffer(d3d9RTSurface.NativePointer);
                    _dirtyRect = new Int32Rect(0, 0, width, height);
                }
            }            
        }
        /// <summary>释放 D3D11 共享纹理、DXGI Surface 和 D3D9 RenderTarget 纹理。</summary>
        private void DisposeRenderTextures()
        {
            _dirtyRect = Int32Rect.Empty;
            try { _dxgiSurface?.Dispose(); } finally { _dxgiSurface = null; }
            try { _d3d9RTTexture?.Dispose(); } finally { _d3d9RTTexture = null; }
            try { _d3d11SharedTexture?.Dispose(); } finally { _d3d11SharedTexture = null; }
        }
        /// <summary>启动视频渲染线程；若已有正在运行的线程则不重复创建。 </summary>
        private void StartRenderThread()
        {
            if (_renderTask != null && !_renderTask.IsCompleted) return;

            StopRenderThread();
            Trace.TraceInformation($"{nameof(MEMediaElement)} {nameof(StartRenderThread)} Ready.");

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

        #region UpdateDesignModePreview/ResetMediaState/ApplyEngineSettings
        /// <summary>设计模式下根据 <see cref="MFSource"/> 显示轻量预览。</summary>
        /// <remarks>图片显示首帧；视频尝试创建 MediaEngine 并解码一帧。文件不存在或为音频时显示占位图。</remarks>
        private void UpdateDesignModePreview()
        {
            if (!DesignerProperties.GetIsInDesignMode(this)) return;
            if (MFSource == null || string.IsNullOrWhiteSpace(MFSource.OriginalString))
            {
                this.Source = MFExtensions.CreateDesignPlaceholder(nameof(MEMediaElement));
                return;
            }
            // 不是本地文件
            if (!MFSource.IsFile)
            {
                this.Source = MFExtensions.CreateDesignPlaceholder(nameof(MEMediaElement), MFSource.OriginalString);
                return;
            }
            // 检查文件是否存在，或者是音频文件(不预览音频)
            var filePath = Path.GetFullPath(MFSource.LocalPath);
            if (!File.Exists(filePath) || filePath.IsAudioExtension())
            {
                this.Source = MFExtensions.CreateDesignPlaceholder(nameof(MEMediaElement), filePath);
                return;
            }

            // 预览图片
            if (filePath.IsImageExtension())
            {
                using (var bitmapStream = File.OpenRead(filePath))
                {
                    var decoder = BitmapDecoder.Create(bitmapStream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    this.Source = decoder.Frames[0];
                }
                return;
            }

            // 预览视频帧
            if (filePath.IsVideoExtension())
            {
                CreateD3DDevices();
                ApplyEngineSettings(filePath);

                _mediaEngineEx.AutoPlay = false;
                _mediaEngineEx.Load();

                var maxCount = 8;
                //_mediaEngineEx.CurrentTime = 5.0;
                while (maxCount > 0)
                {
                    if (RenderVideoFrame()) break;

                    maxCount--;
                    Thread.Sleep(40);
                }
            }
        }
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
            TimelineMarkerTimer = double.NaN;

            CanSeek = false;
            CanPause = false;
            IsLiveSource = false;
            HasSlowSeek = false;

            ErrorCode = MediaEngineErr.Noerror;

            if (_mediaEngineEx != null && !_mediaEngineEx.IsDisposed)
            {
                _mediaEngineEx.Tag = false;
            }
        }
        /// <summary>将控件的播放参数应用到 MediaEngine，并设置源字符串。</summary>
        /// <remarks>RealTimeMode 只对下一次 Source/Load 生效；本方法调用后仍需显式调用 Load。</remarks>
        private void ApplyEngineSettings(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) return;
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed) return;

            // 启用/禁用时间更新计时器（影响 TimeUpdate 事件）
            _mediaEngineEx.EnableTimeUpdateTimer(EnableTimeUpdate);

            // 只对下一次 SetSource/Load 生效的属性
            _mediaEngineEx.AutoPlay = AutoPlay;
            _mediaEngineEx.RealTimeMode = RealTimeMode;
            _mediaEngineEx.AudioEndpointRole = (int)AudioEndpointRole;
            _mediaEngineEx.AudioStreamCategory = (int)AudioStreamCategory;

            _mediaEngineEx.Loop = Loop;
            _mediaEngineEx.Muted = Muted;
            _mediaEngineEx.Volume = Volume;
            _mediaEngineEx.Balance = Balance;
            _mediaEngineEx.PlaybackRate = PlaybackRate;
            _mediaEngineEx.Source = source;   // Set Source
        }
        #endregion

        #region OpenMediaSource/OnMediaEngineEvent/OnLoadedMetadata
        /// <summary>打开当前 <see cref="MFSource"/>。</summary>
        /// <remarks>
        /// <para>本地图片使用 WPF 解码后写入 D3D9 RenderTarget。</para>
        /// <para>其它媒体源交由 MediaEngine.Load 处理。</para>
        /// <para>本地文件不存在时直接返回。</para>
        /// </remarks>
        private void OpenMediaSource()
        {
            if (MFSource == null || string.IsNullOrWhiteSpace(MFSource.OriginalString)) return;

            // 源路径 Uri → MediaEngine 源字符串：本地文件取 LocalPath（避开 file:// 转义），其余取 AbsoluteUri。
            var source = MFSource.IsFile ? MFSource.LocalPath : MFSource.IsAbsoluteUri ? MFSource.AbsoluteUri : MFSource.OriginalString;
            Trace.TraceInformation($"{nameof(OpenMediaSource)}:\"{source}\"");

            CreateD3DDevices();
            if (_mediaEngineEx != null && !_mediaEngineEx.IsDisposed) _mediaEngineEx.Pause();

            // 本地文件
            if (MFSource.IsFile)
            {
                var filePath = Path.GetFullPath(source);
                if (!File.Exists(filePath)) return;

                // 本地图片文件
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
            }

            // 网络文件，怎么区分是图片还是视频呢？
            // 网络源：交由 MediaEngine 处理（此处不按扩展名分流图片/视频）
            // 网络源先由图片解码试试？

            ResetMediaState();
            ApplyEngineSettings(source);

            _mediaEngineEx.Load();
        }
        /// <summary>处理 LoadedMetadata 事件，读取流信息、能力标记并初始化播放状态。</summary>
        /// <remarks>该方法运行在 UI 线程。若 AutoPlay 为 true 且存在视频流，会启动渲染线程。</remarks>
        private void OnLoadedMetadata()
        {
            var engine = _mediaEngineEx;

            var frameRate = 0.0;
            bool hasVideo = false, hasAudio = false;
            int width = 0, height = 0, numberOfStreams = 0;

            try { hasVideo = engine.HasVideo(); } catch { }
            try { hasAudio = engine.HasAudio(); } catch { }
            try { numberOfStreams = engine.NumberOfStreams; } catch { }            
            if (hasVideo)
            {
                try { frameRate = engine.GetStreamFrameRate(); } catch { }
                try { engine.GetNativeVideoSize(out width, out height); } catch { }
            }

            HasAudio = hasAudio;
            HasVideo = hasVideo;
            PixelWidth = width;
            PixelHeight = height;
            FrameRate = frameRate;
            NumberOfStreams = numberOfStreams;
            engine.Tag = hasVideo;  // 允许渲染

            IsEnded = false;
            IsPaused = true;
            IsPlaying = !IsPaused;
            CurrentTime = TimeSpan.Zero;
            ErrorCode = MediaEngineErr.Noerror;

            var duration = engine.Duration;
            Duration = double.IsNaN(duration) || duration < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(duration);

            try
            { 
                var characteristics = (MediaSourceCharacteristics)engine.ResourceCharacteristics;

                IsLiveSource = (characteristics & MediaSourceCharacteristics.IsLive) != 0;
                CanSeek = (characteristics & MediaSourceCharacteristics.CanSeek) != 0;
                CanPause = (characteristics & MediaSourceCharacteristics.CanPause) != 0;
                HasSlowSeek = (characteristics & MediaSourceCharacteristics.HasSlowSeek) != 0;
            } 
            catch { }

            // 检查是否启动渲染线程
            if (AutoPlay && hasVideo) StartRenderThread();
        }
        /// <summary>MediaEngine 回调入口。</summary>
        /// <remarks>
        /// <para>该方法运行在 MediaEngine 回调线程。</para>
        /// <para>状态更新和 MediaEventChanged 事件都会切到 UI 线程执行。</para>
        /// <para>高频事件如 TimeUpdate 不建议在此处做重处理。</para>
        /// </remarks>
        private void OnMediaEngineEvent(MediaEngineEvent mediaEvent, long param1, int param2)
        {
            var duration = _mediaEngineEx.Duration;
            var currentTime = _mediaEngineEx.CurrentTime;
#if DEBUG
            Trace.WriteLine($"[{DateTime.Now:hh:mm:ss.fff}] OnMediaEngineEvent: {mediaEvent} param1:{param1} param2:{param2} Time:{currentTime}/{duration} ThreadId:{Thread.CurrentThread.ManagedThreadId}");
#endif
            switch (mediaEvent)
            {
                case MediaEngineEvent.Error:    // 发生错误 param1=MediaEngineErr 枚举值 param2=Result错误
                    var errorCode = (MediaEngineErr)param1;
                    Trace.TraceError($"({nameof(MEMediaElement)}) MediaEngineEvent Error: param1={errorCode}({param1}), param2=0x{param2:X8} ThreadId:{Thread.CurrentThread.ManagedThreadId}");
                    BeginInvokeOnUIThread(() =>
                    {
                        ErrorCode = errorCode;
                        if (errorCode == MediaEngineErr.Decode || errorCode == MediaEngineErr.SourceNotSupported)
                        {
                            var width = (int)this.ActualWidth;
                            var height = (int)this.ActualHeight;
                            if (width < 1 || height < 1)
                            {
                                width = 1024;
                                height = 1024;
                            }
                            var description = $"MFSource: {MFSource.OriginalString}\r\nMediaEngine Error: {errorCode}({(int)errorCode}) param2=0x{param2:X8}";

                            RenderBitmapSource(MFExtensions.CreateTextBitmap(description, width, height));
                        }
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.LoadedMetadata:   // 已加载足够数据，可确定时长与尺寸
                    BeginInvokeOnUIThread(() =>
                    {
                        OnLoadedMetadata();
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.Play:     // 正在切换到播放状态
                case MediaEngineEvent.Playing:  // 播放已开始
                case MediaEngineEvent.Pause:    // 已暂停
                    var isPaused = _mediaEngineEx.IsPaused;
                    BeginInvokeOnUIThread(() =>
                    {
                        IsEnded = false;
                        IsPaused = isPaused;
                        IsPlaying = !isPaused;
                        if (mediaEvent == MediaEngineEvent.Play)
                        {
                            TimelineMarkerTimer = GetNextMarkerTime(currentTime, duration);
                            //Trace.WriteLine($"[{DateTime.Now:hh:mm:ss.fff}]>>{TimelineMarkerTimer} >>> {_mediaEngineEx.TimelineMarkerTimer}");
                        }
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.Ended:    // 播放到末尾；Loop == true 时不发
                    BeginInvokeOnUIThread(() =>
                    {
                        IsEnded = true;
                        IsPaused = true;
                        IsPlaying = false;
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.FirstFrameReady:  // 首帧就绪，可呈现，在没有自动播放时，手动渲染一帧显示
                    var autoPlay = _mediaEngineEx.AutoPlay;
                    BeginInvokeOnUIThread(() =>
                    {
                        if (!autoPlay) RenderVideoFrame();
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.DurationChange:
                    BeginInvokeOnUIThread(() =>
                    {                        
                        Duration = double.IsNaN(duration) || duration < 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(duration);
                        //Duration = double.IsNaN(duration) || duration < 0 ? TimeSpan.Zero : TimeSpan.FromTicks((long)Math.Round(duration * TimeSpan.TicksPerSecond));
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;

                case MediaEngineEvent.Seeked:
                case MediaEngineEvent.TimelineMarker:
                    BeginInvokeOnUIThread(() =>
                    {                        
                        if (mediaEvent == MediaEngineEvent.TimelineMarker)  // 获取下一个标识时间
                        {
                            var markerTime = TimelineMarkerTimer;  // 如果提前了几帧或是几十毫秒触发时，修正计算时间
                            if (!double.IsNaN(markerTime) && currentTime < markerTime)
                                currentTime = markerTime;
                        }

                        TimelineMarkerTimer = GetNextMarkerTime(currentTime, duration);
                        MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2));
                    });
                    return;
            }

            var mediaEventChanged = MediaEventChanged;
            if (mediaEventChanged != null)
                BeginInvokeOnUIThread(() => mediaEventChanged.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2)));
        }

        /// <summary>从 MediaEngine 获取当前视频帧并写入 D3D11 共享纹理。</summary>
        /// <returns>成功返回 <c>true</c>；尺寸无效、设备不可用或传输失败返回 <c>false</c>。</returns>
        /// <exception cref="InvalidOperationException">D3D11 设备或 MediaEngine 尚未创建、已释放时抛出。</exception>
        private bool RenderVideoFrame()
        {
            var device = _d3d11Device;
            var engine = _mediaEngineEx;
            if (device == null || device.IsDisposed)
                throw new InvalidOperationException($"操作错误，请先创建 D3D11.Device 对象。");
            if (engine == null || engine.IsDisposed)
                throw new InvalidOperationException($"操作错误，请先创建 MediaEngine 对象。");

            var dstRawRect = new RawRectangle();
            var srcNorRect = new VideoNormalizedRect { Left = 0, Top = 0, Right = 1, Bottom = 1 };

            #region 获取、检查视频尺寸，创建纹理，或是重用纹理
            try
            {
                engine.GetNativeVideoSize(out var width, out var height);
                if (width < 1 || height < 1) return false;
                dstRawRect = new RawRectangle(0, 0, width, height);

                var dxgiSurface = _dxgiSurface;
                // 纹理未创建，则直接创建。注意：这里需要同步创建，在执行渲染
                if (dxgiSurface == null || dxgiSurface.IsDisposed)
                {
                    this.Dispatcher.Invoke(() => CreateRenderTextures(width, height));
                }
                else
                {
                    // 检查与纹理的尺寸是否一致，不一致就重新创建
                    var surfaceWidth = dxgiSurface.Description.Width;
                    var surfaceHeight = dxgiSurface.Description.Height;
                    if (width != surfaceWidth || height != surfaceHeight)
                    {
                        this.Dispatcher.Invoke(() => CreateRenderTextures(width, height));
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"({nameof(MEMediaElement)}) {nameof(RenderVideoFrame)} GetNativeVideoSize: ({ex.GetType().Name}){ex.Message}");
                return false;
            }
            #endregion

            #region 把当前帧 blit 到 DXGI Surface
            try
            {
                var dxgiSurface = _dxgiSurface;
                if (dxgiSurface == null || dxgiSurface.IsDisposed) return false;

                engine.TransferVideoFrame(dxgiSurface, srcNorRect, dstRawRect, null);
                device.ImmediateContext.Flush();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{nameof(MEMediaElement)} {nameof(RenderVideoFrame)} TransferVideoFrame {dstRawRect.Right}x{dstRawRect.Bottom}: {ex.Message}");
                return false;
            }
            #endregion

            return true;
        }
        /// <summary>视频渲染循环入口：在后台持续检查新帧，并将 MediaEngine 视频帧写入共享纹理。</summary>
        /// <remarks>
        /// <para>该循环由 Task(LongRunning) 启动，通过 <see cref="CancellationToken"/> 结束。</para>
        /// <para>渲染线程生命周期与媒体源切换解耦，换源时不立即销毁线程，等待新源就绪后继续复用。</para>
        /// <para>纯音频源、设备长期不可用或无有效渲染帧时，空闲超过阈值后自动退出，避免线程空转。</para>
        /// </remarks>
        private void RunVideoRenderLoop(CancellationToken cancellationToken)
        {
            var beginTime = DateTime.Now;
            Trace.TraceInformation($"{nameof(MEMediaElement)} Start Video Render Thread ({Thread.CurrentThread.ManagedThreadId}) BeginTime:{beginTime:yyyy-MM-dd hh:mm:ss.fff}");
            
            const int WaitMilliseconds = 4;                  // 帧渲染间隔等待时间 ms
            const int ThreadIdleMilliseconds = 180 * 1000;   // 渲染线程工作空闲时间 ms

            var stopwatch = new Stopwatch();
            long pts = 0, lastPts = long.MinValue;

            // 0. 渲染设备或 MediaEngine 不可用：
            //    当 D3D11 设备或 MediaEngine 尚未创建、已释放时，启动空闲计时并继续等待；
            //    若长时间没有恢复可用状态，则退出渲染线程，避免控件卸载或设备释放后线程常驻空转。
            // 1. 媒体尚未就绪或没有视频流：
            //    Duration 无效时仅短等待，等待元数据加载；
            //    若媒体源没有视频流（如纯音频），则启动空闲计时，超过阈值后退出。
            // 2. 媒体源切换期间不销毁渲染线程：
            //    换源时会先停止旧播放并重置状态，Tag 会被置为 false，渲染循环暂不送帧；
            //    新源 LoadedMetadata 完成后，根据 HasVideo 重新设置 Tag，线程可继续复用。
            // 3. 渲染尺寸变化的复用策略：
            //    每帧通过 MediaEngine.GetNativeVideoSize 获取原生视频尺寸；
            //    若尺寸与当前 DXGI Surface 不一致，则重建共享纹理和 D3D9 RenderTarget；
            //    尺寸一致时直接复用现有纹理，避免重复创建资源。
            while (!cancellationToken.IsCancellationRequested)
            {
                if (stopwatch.IsRunning && stopwatch.ElapsedMilliseconds > ThreadIdleMilliseconds) break;

                var device = _d3d11Device;
                var engine = _mediaEngineEx;
                if (device == null || device.IsDisposed || engine == null || engine.IsDisposed)
                {
                    if (!stopwatch.IsRunning) stopwatch.Start();
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds * 2);
                    continue;
                }

                // 检查渲染前置条件：1.Loading 2.没有 Video 流，则让渲染线程在指定时间后退出
                // 这里不能把暂停做为前置条件，暂停后 FrameStep 功能会受影响，暂停状态下 Seek 时渲染会受影响
                // Tag 属性用于最后一次控制是否渲染
                var duration = engine.Duration;
                if (double.IsNaN(duration) || duration <= 0 || !engine.HasVideo() || (engine.Tag is bool enabledRender && enabledRender == false)) // || engine.IsPaused)
                {
                    if (!stopwatch.IsRunning) stopwatch.Start();
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds * 2);
                    continue;
                }

                #region 获取、检查 Video Pts 是否有推进                
                try
                {
                    if (!engine.OnVideoStreamTick(out pts) || pts < 0 || pts == lastPts)  // 没有新帧就等待
                    {
                        cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                        continue;
                    }
                    lastPts = pts;
                    //Trace.WriteLine($"Pts:{pts}");
                }
                catch (SharpDX.SharpDXException ex)
                {
                    // 无新帧（MF_E_NO_SAMPLE）属正常，静默等待即可
                    // Debug.WriteLine($"{nameof(MEMediaElement)} OnVideoStreamTick Exception: {ex.Message}");
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                    continue;
                }               
                #endregion

                #region 渲染视频帧
                try
                {
                    if (!RenderVideoFrame())
                    {
                        cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                        continue;
                    }

                    if (stopwatch.IsRunning)
                    {
                        stopwatch.Stop();
                        stopwatch.Reset();
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{nameof(MEMediaElement)} {nameof(RenderVideoFrame)} Exception: {ex.Message}");
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                }
                #endregion
            }

            var useTime = DateTime.Now - beginTime;
            Trace.TraceInformation($"{nameof(MEMediaElement)} Exited Video Render Thread ({Thread.CurrentThread.ManagedThreadId})，Running {useTime.TotalMinutes} minutes");
        }
        #endregion

        #region Public Method
        /// <summary>开始或继续播放当前媒体，并确保视频渲染线程已启动。</summary>
        /// <remarks>图片源、已错误媒体源或尚未创建 MediaEngine 时，调用会被忽略。</remarks>
        public void Play()
        {
            if (MFSource == null || string.IsNullOrWhiteSpace(MFSource.OriginalString)) return;
            if (MFSource.IsFile && MFSource.LocalPath.IsImageExtension()) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            mediaEngine.Play();
            StartRenderThread();
        }
        /// <summary>暂停当前播放。</summary>
        /// <remarks>仅当当前媒体支持暂停时生效。最终暂停状态由 MediaEngine 的 Pause 事件异步更新到 <see cref="IsPaused"/>。</remarks>
        public void Pause()
        {
            if (!CanPause) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            mediaEngine.Pause();
        }
        /// <summary>停止播放、停止渲染线程，并将播放位置重置到起点。</summary>
        /// <remarks>若当前媒体支持定位，会同时将 MediaEngine 的位置重置为 0；否则仅重置控件侧的 <see cref="CurrentTime"/>。</remarks>
        public void Stop()
        {
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            mediaEngine.Pause();
            StopRenderThread();

            CurrentTime = TimeSpan.Zero;
            if (CanSeek) mediaEngine.SetCurrentTimeEx(0.0, MediaEngineSeekMode.Approximate); // 快速模式
            //try { _mediaEngineEx.CurrentTime = 0; }
            //catch (Exception ex) { Trace.TraceWarning($"{nameof(MEMediaElement)} Stop Exception: {ex.Message}");  }
        }
        /// <summary>将播放位置定位到指定时间点。</summary>
        /// <param name="position">目标时间点。小于 0 时会修正为 0；大于 <see cref="Duration"/> 时会修正为 <see cref="Duration"/>。</param>
        /// <param name="seekMode">定位模式，例如精确模式或近似模式。</param>
        /// <remarks>仅当 <see cref="Duration"/> 大于 0 且 <see cref="CanSeek"/> 为 <c>true</c> 时生效。</remarks>
        public void Seek(TimeSpan position, MediaEngineSeekMode seekMode = MediaEngineSeekMode.Normal)
        {
            if (Duration <= TimeSpan.Zero || !CanSeek) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            if (position > Duration) position = Duration;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;

            mediaEngine.SetCurrentTimeEx(position.TotalSeconds, seekMode);
        }
        /// <summary>向前或向后逐帧移动一帧。</summary>
        /// <param name="forward"><c>true</c> 表示前进一帧，<c>false</c> 表示后退一帧。</param>
        /// <remarks>
        /// <para>仅当时长有效、媒体支持暂停和定位时生效。</para>
        /// <para>若当前未暂停，本方法会先请求 MediaEngine 暂停；但 Pause 是异步操作，更稳妥的方式是先等待 Pause 事件后再逐帧。</para>
        /// <para>操作完成后，MediaEngine 会发送 <see cref="MediaEngineEvent.FrameStepCompleted"/> 事件并进入暂停状态。</para>
        /// </remarks>
        public void FrameStep(bool forward)
        {
            if (Duration <= TimeSpan.Zero || !CanPause || !CanSeek) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            if (!mediaEngine.IsPaused) mediaEngine.Pause();
            mediaEngine.FrameStep(forward);
        }

        /// <summary>使用指定颜色填充当前 D3D9 RenderTarget 纹理并刷新显示。</summary>
        /// <param name="color">填充颜色（ARGB）；其 RGB 分量会按 <c>color.A</c> 预乘后写入纹理。</param>
        /// <param name="width">目标纹理宽度（像素）；小于 1 时回退到控件实际宽度，实际宽度仍无效时使用 1024。默认值为 0。</param>
        /// <param name="height">目标纹理高度（像素）；小于 1 时回退到控件实际高度，实际高度仍无效时使用 1024。默认值为 0。</param>
        /// <exception cref="InvalidOperationException">D3D9 设备尚未创建或已释放时抛出。</exception>
        /// <exception cref="ArgumentOutOfRangeException">最终纹理尺寸超出 D3D9 设备支持的最大纹理尺寸时抛出。</exception>
        public void RenderColor(Color color, int width = 0, int height = 0)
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
                        var bitmapSource = BitmapSource.Create(width, height, 96, 96,PixelFormats.Pbgra32, null, lockRect.DataPointer, lockRect.Pitch * height, lockRect.Pitch);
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

        /// <summary>查找 <see cref="MarkerTimes"/> 中落在 (currentTime, duration] 区间内的最近一个时间线标记时刻（秒）。</summary>
        /// <param name="currentTime">参考播放位置（秒）；只返回严格晚于该值的标记，传入 <see cref="double.NaN"/> 或负值返回 <see cref="double.NaN"/>。</param>
        /// <param name="duration">媒体时长上界（秒）；超过该值的标记不会触发而被忽略，传入 <see cref="double.NaN"/> 或非正值返回 <see cref="double.NaN"/>。</param>
        /// <returns>满足 <c>currentTime &lt; value &lt;= duration</c> 的最小有效标记时刻（单位：秒）；集合为空、区间内无有效标记或入参无效时返回 <see cref="double.NaN"/>。</returns>
        /// <remarks>
        /// <para>时间复杂度 O(n)，n 为 <see cref="MarkerTimes"/> 的元素个数；不要求集合有序，遍历时忽略 <see cref="double.NaN"/> 及负值。</para>
        /// <para>本方法只做纯查找，不访问 MediaEngine、不修改集合，也不设置 <see cref="TimelineMarkerTimer"/>；结果完全由入参决定。</para>
        /// <para>用于 <see cref="MediaEngineEvent.TimelineMarker"/> 事件后的标记推进时，调用方需先把参考位置抬到刚触发的标记值（见 <c>OnMediaEngineEvent</c> 中对 <c>currentTime</c> 的修正），否则事件回调略早的播放位置会再次选中同一标记。</para>
        /// <para><see cref="MarkerTimes"/> 为公开的非线程安全集合，跨线程访问需由调用方自行同步。</para>
        /// </remarks>
        public double GetNextMarkerTime(double currentTime, double duration)
        {
            if (MarkerTimes.Count == 0) return double.NaN;
            if (double.IsNaN(duration) || duration <= 0) return double.NaN;
            if (double.IsNaN(currentTime) || currentTime < 0 || currentTime >= duration) return double.NaN;

            var best = double.NaN;
            foreach (var value in MarkerTimes)
            {
                if (double.IsNaN(value) || value < 0) continue;
                if (value > currentTime && value <= duration && (double.IsNaN(best) || value < best))
                    best = value;
            }

            return best;
        }

        /// <summary>取消 MediaEngine 中下一个待触发的时间线标记。</summary>
        /// <remarks>
        /// <para>只取消引擎侧待触发的单个标记，不影响 <see cref="MarkerTimes"/> 集合；集合内容需由调用方自行维护。</para>
        /// <para>将 <see cref="TimelineMarkerTimer"/> 设为 <see cref="double.NaN"/>（或非正值、时长无效）时，其属性变更回调会自动取消引擎标记。</para>
        /// <para>取消后不再发送 <see cref="MediaEngineEvent.TimelineMarker"/> 事件；当 <see cref="Duration"/> 无效、媒体处于错误状态或引擎未创建/已释放时静默返回。</para>
        /// </remarks>
        public void CancelTimelineMarkerTimer()
        {
            if (Duration <= TimeSpan.Zero) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return;

            TimelineMarkerTimer = double.NaN;
            mediaEngine.CancelTimelineMarkerTimer();
        }
        /// <summary>尝试获取 MediaEngine 播放统计信息。</summary>
        /// <param name="statisticId">要查询的统计项。</param>
        /// <param name="statistic">查询成功后返回的 Variant 值。</param>
        /// <returns>查询成功返回 <c>true</c>；媒体引擎不可用或查询失败返回 <c>false</c>。</returns>
        /// <remarks>
        /// <para>结果类型随 <paramref name="statisticId"/> 不同而变化。</para>
        /// <para>返回的 <see cref="SharpDX.Win32.Variant"/> 对应底层 PROPVARIANT。若统计项返回字符串、数组或 COM 对象等非标量类型，调用方应在读取后按 PROPVARIANT 规则清理。</para>
        /// </remarks>
        public bool TryGetStatistics(MediaEngineStatistic statisticId, out Variant statistic)
        {
            statistic = default;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return false;

            var mediaEngine = _mediaEngineEx;
            if (mediaEngine == null || mediaEngine.IsDisposed) return false;

            try
            {
                mediaEngine.GetStatistics(statisticId, out statistic);
                return true;
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"({nameof(MEMediaElement)}) GetStatistics Exception: {ex.Message}");
                return false;
            }
        }
        #endregion
    }

}
