using System;
using System.Collections.Generic;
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
using System.Windows.Media.Imaging;
using SharpDX.Mathematics.Interop;
using SharpDX.Win32;

// 注意这个类是要手写的，主要解决优化的问题
namespace SpaceCG.Media
{
    /// <summary> Media Engine Event Args  </summary>
    public sealed class MediaChangedEventArgs : EventArgs
    {
        /// <summary>错误码 -> 简述（Error 事件的 param1）。</summary>
        public static readonly IReadOnlyDictionary<MediaEngineErr, string> ErrorDescriptions = new Dictionary<MediaEngineErr, string>
        {
            { MediaEngineErr.Noerror,            "无错误" },
            { MediaEngineErr.Aborted,            "用户请求中止（获取媒体被取消）" },
            { MediaEngineErr.Network,            "网络错误（获取媒体资源时）" },
            { MediaEngineErr.Decode,             "解码错误（解码媒体资源时）" },
            { MediaEngineErr.SourceNotSupported, "不支持该媒体源" },
            { MediaEngineErr.Encrypted,          "加密/受保护内容错误（Win8.1+）" },
        };

        /// <summary>事件码 -> 简述。param1/param2 只在有实用信息时保留。</summary>
        public static readonly IReadOnlyDictionary<MediaEngineEvent, string> EventDescriptions = new Dictionary<MediaEngineEvent, string>
        {
            { MediaEngineEvent.LoadStart,          "开始加载媒体源" },
            { MediaEngineEvent.Progress,           "正在加载媒体源（进度）" },
            { MediaEngineEvent.Suspend,            "加载操作被挂起" },
            { MediaEngineEvent.Abort,              "加载操作被取消" },
            { MediaEngineEvent.Error,              "错误(param1=MediaEngineErr类型; param2=HRESULT错误码或0)" },
            { MediaEngineEvent.Emptied,            "切换到 NETWORK_EMPTY（Load时或Load出错）" },
            { MediaEngineEvent.Stalled,            "加载停滞，等待数据" },
            { MediaEngineEvent.Play,               "正在切换到播放状态" },
            { MediaEngineEvent.Pause,              "已暂停" },
            { MediaEngineEvent.LoadedMetadata,     "已载入足够数据，可得时长与尺寸" },
            { MediaEngineEvent.LoadedData,         "已载入足够数据，可渲染内容（如首帧）" },
            { MediaEngineEvent.Waiting,            "下一帧不可用，播放等待（缓冲中）" },
            { MediaEngineEvent.Playing,            "已开始播放" },
            { MediaEngineEvent.CanPlay,            "可播放，但可能需停下缓冲" },
            { MediaEngineEvent.CanPlayThrough,     "可播放到结束，无需缓冲" },
            { MediaEngineEvent.Seeking,            "开始跳转到新位置" },
            { MediaEngineEvent.Seeked,             "已跳转到新位置" },
            { MediaEngineEvent.TimeUpdate,         "播放位置发生变化" },
            { MediaEngineEvent.Ended,              "播放到末尾（循环时不触发）" },
            { MediaEngineEvent.RateChange,         "播放速率改变" },
            { MediaEngineEvent.DurationChange,     "媒体时长改变" },
            { MediaEngineEvent.VolumeChange,       "音量改变" },
            { MediaEngineEvent.FormatChange,       "输出格式改变(param1: 0=视频/1=音频; param2=0)" },
            { MediaEngineEvent.PurgeQueuedEvents,  "已清空队列中待处理事件" },
            { MediaEngineEvent.TimelineMarker,     "播放位置到达时间线标记点" },
            { MediaEngineEvent.BalanceChange,      "音频左右声道平衡改变" },
            { MediaEngineEvent.DownloadComplete,   "媒体源数据下载完成" },
            { MediaEngineEvent.BufferingStarted,   "开始缓冲数据" },
            { MediaEngineEvent.BufferingEnded,     "缓冲结束" },
            { MediaEngineEvent.FrameStepCompleted, "逐帧(FrameStep)操作完成" },
            { MediaEngineEvent.NotifyStableState,  "加载算法等待启动(param1=可等待事件句柄,需SetEvent; 仅WAITFORSTABLE_STATE时)" },
            { MediaEngineEvent.FirstFrameReady,    "首帧已就绪，可渲染" },
            { MediaEngineEvent.Trackschange,       "轨道新增或移除（Win8.1+）" },
            { MediaEngineEvent.OpmInformation,     "OPM输出保护有新信息（Win8.1+）" },
            { MediaEngineEvent.ResourceLost,       "某组件流失败（仅当其他流正常时才触发）" },
            { MediaEngineEvent.DelayloadeventChanged, "延迟加载事件改变（无官方文档）" },
            { MediaEngineEvent.StreamRenderingerror,  "某组件流渲染失败（仅当其他流正常时才触发）" },
            { MediaEngineEvent.SupportedRateSChanged, "支持播放速率集合改变（无官方文档）" },
        };

        /// <summary> Media Event Type  </summary>
        /// <remarks>
        /// <para><see cref="MediaEngineEvent.Error"/> 事件类型时，Param1: <see cref="MediaEngineErr"/> 枚举值，Param2: Result 错误码</para>
        /// <para><see cref="MediaEngineEvent.FormatChange"/> 输出格式变化	，Param1: 0=视频，1=音频 </para>
        /// </remarks>        
        public MediaEngineEvent EventType { get; internal set; }

        /// <summary> Param1  </summary>
        public long Param1 { get; internal set; }

        /// <summary> Param2  </summary>
        public int Param2 { get; internal set; }

        /// <summary> 事件描述  </summary>
        public string Description { get; internal set; }

        /// <summary>
        /// Media Engine Event Args
        /// </summary>
        /// <param name="eventType"></param>
        /// <param name="param1"></param>
        /// <param name="param2"></param>
        public MediaChangedEventArgs(MediaEngineEvent eventType, long param1, int param2)
        {
            EventType = eventType;
            Param1 = param1;
            Param2 = param2;

            if (eventType != MediaEngineEvent.Error)
            {
                if (EventDescriptions.ContainsKey(eventType)) Description = EventDescriptions[eventType];
            }
            else
            {
                var errorType = (MediaEngineErr)param1;
                if (ErrorDescriptions.ContainsKey(errorType)) Description = $"错误事件：{ErrorDescriptions[errorType]}";
            }
        }

        /// <inheritdoc /> 
        public override string ToString()
        {
            if (EventType != MediaEngineEvent.Error)
                return $"{nameof(MediaChangedEventArgs)} EventType:{EventType}({(int)EventType}) Param1:{Param1} Param2:{Param2} Description:{Description}";
            return $"{nameof(MediaChangedEventArgs)} EventType:{EventType}({(int)EventType}) ErrorCode:{(MediaEngineErr)Param1}({Param1}) Param2:{Param2}  Description:{Description}";
        }
    }

    /// <summary> 适配器选择模式，指定 D3D 适配器选择策略。 </summary>
    public enum AdapterSelectionMode
    {
        /// <summary> 固定使用默认适配器 0。 </summary>
        Default,

        /// <summary> 按 NVIDIA → AMD → Intel 的优先级自动选择。 </summary>
        Auto,

        /// <summary> 优先选择 NVIDIA 适配器。 </summary>
        Nvidia,

        /// <summary> 优先选择 AMD 适配器。 </summary>
        Amd,

        /// <summary> 优先选择 Intel 适配器。 </summary>
        Intel,
    }

    /// <summary>
    /// 基于 Windows 系统 SharpDX.MediaFoundation.<see cref="SharpDX.MediaFoundation.MediaEngine"/>（帧服务器模式）的多媒体播放控件。
    /// <para>支持媒体：音频、图片、视频（有些解码不支持，例如 MOV 在 Windows 下默认不支持）</para>
    /// <para>渲染实现：MediaEngine → BGRA8 共享纹理 → D3D9Ex A8R8G8B8 RenderTarget → D3DImage 上屏链路内联。</para>
    /// </summary>
    /// <remarks>
    /// <para>整体目标是：达到快速显示、快速切换源，减少 UI 交互闪屏或是视觉上切换过程慢；渲染线程生命周期与源切换解耦，渲染线程可复用。</para>
    /// <para>注意：释放纹理时渲染后的画面不会消失，但设置 <see cref="D3DImage"/> 后台缓冲区为 <see cref="IntPtr.Zero"/> 时，画面就会消失。</para>
    /// </remarks>
    public sealed class MEMediaElement : Image
    {
        #region DependencyProperty 依赖属性
        #region DependencyProperty.Register
        /// <summary> 标识 <see cref="MFSource"/> 依赖属性。</summary>
        public static readonly DependencyProperty MFSourceProperty = DependencyProperty.Register(nameof(MFSource), typeof(Uri), typeof(MEMediaElement), new PropertyMetadata(null, (d, e) =>
        {
            var mediaElement = (MEMediaElement)d;
            if (DesignerProperties.GetIsInDesignMode(mediaElement))
            {
                mediaElement.DesignPreview();
                return;
            }
            if (mediaElement.IsLoaded) mediaElement.OpenMediaSource();
        }));
        /// <summary> 媒体文件路径、URL 或图片 路径。</summary>
        public Uri MFSource
        {
            get => (Uri)GetValue(MFSourceProperty);
            set => SetValue(MFSourceProperty, value);
        }

        /// <summary> 标识 <see cref="AutoPlay"/> 依赖属性。</summary> 
        public static readonly DependencyProperty AutoPlayProperty = DependencyProperty.Register(nameof(AutoPlay), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(true, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngineEx = element._mediaEngineEx;
            if (mediaEngineEx != null && !mediaEngineEx.IsDisposed)
                mediaEngineEx.AutoPlay = (bool)e.NewValue;
        }));
        /// <summary> 加载后是否自动播放，默认为 true。</summary>
        public bool AutoPlay
        {
            get => (bool)GetValue(AutoPlayProperty);
            set => SetValue(AutoPlayProperty, value);
        }
        /// <summary> 标识 <see cref="Loop"/> 依赖属性。</summary> 
        public static readonly DependencyProperty LoopProperty = DependencyProperty.Register(nameof(Loop), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(true, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngineEx = element._mediaEngineEx;
            if (mediaEngineEx != null && !mediaEngineEx.IsDisposed)
                mediaEngineEx.Loop = (bool)e.NewValue;
        }));
        /// <summary> 是否自动循环播放。</summary>
        public bool Loop
        {
            get => (bool)GetValue(LoopProperty);
            set => SetValue(LoopProperty, value);
        }
        /// <summary> 标识 <see cref="Muted"/> 依赖属性。</summary> 
        public static readonly DependencyProperty MutedProperty = DependencyProperty.Register(nameof(Muted), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngineEx = element._mediaEngineEx;
            if (mediaEngineEx != null && !mediaEngineEx.IsDisposed)
                mediaEngineEx.Muted = (bool)e.NewValue;
        }));
        /// <summary> 媒体是否静音。</summary>
        public bool Muted
        {
            get => (bool)GetValue(MutedProperty);
            set => SetValue(MutedProperty, value);
        }

        /// <summary> 标识 <see cref="Volume"/> 依赖属性。</summary> 
        public static readonly DependencyProperty VolumeProperty = DependencyProperty.Register(nameof(Volume), typeof(double), typeof(MEMediaElement), new PropertyMetadata(1.0, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngineEx = element._mediaEngineEx;
            if (mediaEngineEx != null && !mediaEngineEx.IsDisposed)
                mediaEngineEx.Volume = (double)e.NewValue;
        }, (d, bv) => Math.Max(0.0, Math.Min(1.0, (double)bv))));
        /// <summary> 媒体音量，范围 0.0~1.0。</summary>
        public double Volume
        {
            get => (double)GetValue(VolumeProperty);
            set => SetValue(VolumeProperty, value);
        }
        /// <summary> 标识 <see cref="PlaybackRate"/> 依赖属性。</summary> 
        public static readonly DependencyProperty PlaybackRateProperty = DependencyProperty.Register(nameof(PlaybackRate), typeof(double), typeof(MEMediaElement), new PropertyMetadata(1.0, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngineEx = element._mediaEngineEx;
            if (mediaEngineEx != null && !mediaEngineEx.IsDisposed)
                mediaEngineEx.PlaybackRate = (double)e.NewValue;
        }, (d, bv) => Math.Max(-3.0, Math.Min(3.0, (double)bv))));
        /// <summary> 当前播放速率，默认为 1.0，范围 -3.0~3.0（负值倒放，有的格式不支持倒放）。</summary>
        public double PlaybackRate
        {
            get => (double)GetValue(PlaybackRateProperty);
            set => SetValue(PlaybackRateProperty, value);
        }
        /// <summary> 标识 <see cref="Balance"/> 依赖属性。</summary> 
        public static readonly DependencyProperty BalanceProperty = DependencyProperty.Register(nameof(Balance), typeof(double), typeof(MEMediaElement), new PropertyMetadata(0.0, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngineEx = element._mediaEngineEx;
            if (mediaEngineEx != null && !mediaEngineEx.IsDisposed)
                mediaEngineEx.Balance = (double)e.NewValue;
        }, (d, bv) => Math.Max(-1.0, Math.Min(1.0, (double)bv))));
        /// <summary> 左右声道平衡。-1 左满右静，1 右满左静，0 均衡（默认）。</summary>
        public double Balance
        {
            get => (double)GetValue(BalanceProperty);
            set => SetValue(BalanceProperty, value);
        }
        /// <summary> 标识 <see cref="TimelineMarkerTimer"/> 依赖属性。</summary> 
        public static readonly DependencyProperty TimelineMarkerTimerProperty = DependencyProperty.Register(nameof(TimelineMarkerTimer), typeof(double), typeof(MEMediaElement), new PropertyMetadata(double.NaN, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngineEx = element._mediaEngineEx;
            if (mediaEngineEx != null && !mediaEngineEx.IsDisposed && element.Duration.TotalSeconds > 0)
                mediaEngineEx.TimelineMarkerTimer = (double)e.NewValue;
        }));
        /// <summary> 
        /// 下一个时间线标记的触发时间(秒)，无标记时 <see cref="double.NaN"/>。
        /// <para>设定标记发 <see cref="MediaEngineEvent.TimelineMarker"/> 事件；再次设置会取消上一个未触发标记，seek 越过标记点则不触发。</para>
        /// </summary>
        public double TimelineMarkerTimer
        {
            get => (double)GetValue(TimelineMarkerTimerProperty);
            set => SetValue(TimelineMarkerTimerProperty, value);
        }

        /// <summary> 标识 <see cref="RealTimeMode"/> 依赖属性。</summary> 
        public static readonly DependencyProperty RealTimeModeProperty = DependencyProperty.Register(nameof(RealTimeMode), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary> 设置媒体引擎为实时模式，主要用于网络实时渲染，下一次设置 <see cref="MFSource"/> 时生效。</summary>
        public bool RealTimeMode
        {
            get => (bool)GetValue(RealTimeModeProperty);
            set => SetValue(RealTimeModeProperty, value);
        }
        /// <summary> 标识 <see cref="EnableTimeUpdate"/> 依赖属性。</summary> 
        public static readonly DependencyProperty EnableTimeUpdateProperty = DependencyProperty.Register(nameof(EnableTimeUpdate), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false, (d, e) =>
        {
            var element = (MEMediaElement)d;
            var mediaEngineEx = element._mediaEngineEx;
            if (mediaEngineEx != null && !mediaEngineEx.IsDisposed)
                mediaEngineEx.EnableTimeUpdateTimer(new RawBool((bool)e.NewValue));
        }));
        /// <summary> 是否开启 <see cref="MediaEngineEvent.TimeUpdate"/> 事件，默认为 false。</summary>
        public bool EnableTimeUpdate
        {
            get => (bool)GetValue(EnableTimeUpdateProperty);
            set => SetValue(EnableTimeUpdateProperty, value);
        }

        /// <summary> 标识 <see cref="AdapterSelection"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AdapterSelectionProperty = DependencyProperty.Register(nameof(AdapterSelection), typeof(AdapterSelectionMode), typeof(MEMediaElement), new PropertyMetadata(AdapterSelectionMode.Default));
        /// <summary> 指定适配器选择策略。 </summary>
        public AdapterSelectionMode AdapterSelection
        {
            get => (AdapterSelectionMode)GetValue(AdapterSelectionProperty);
            set => SetValue(AdapterSelectionProperty, value);
        }
        #endregion

        #region DependencyProperty.RegisterReadOnly
        private static readonly DependencyPropertyKey IsEndedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsEnded), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(true));
        /// <summary> <see cref="IsEnded"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty IsEndedProperty = IsEndedPropertyKey.DependencyProperty;
        /// <summary> 媒体播放是否已到末尾。</summary>
        public bool IsEnded
        {
            get => (bool)GetValue(IsEndedProperty);
            private set => SetValue(IsEndedPropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsPausedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsPaused), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(true));
        /// <summary> <see cref="IsPaused"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty IsPausedProperty = IsPausedPropertyKey.DependencyProperty;
        /// <summary> 媒体是否已暂停。</summary>
        public bool IsPaused
        {
            get => (bool)GetValue(IsPausedProperty);
            private set => SetValue(IsPausedPropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsPlayingPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsPlaying), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary> <see cref="IsPlaying"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty IsPlayingProperty = IsPlayingPropertyKey.DependencyProperty;
        /// <summary> 媒体是否正在播放。</summary>
        public bool IsPlaying
        {
            get => (bool)GetValue(IsPlayingProperty);
            private set => SetValue(IsPlayingPropertyKey, value);
        }

        private static readonly DependencyPropertyKey HasVideoPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasVideo), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(true));
        /// <summary> <see cref="HasVideo"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty HasVideoProperty = HasVideoPropertyKey.DependencyProperty;
        /// <summary> 媒体是否有 Video 流。</summary>
        public bool HasVideo
        {
            get => (bool)GetValue(HasVideoProperty);
            private set => SetValue(HasVideoPropertyKey, value);
        }
        private static readonly DependencyPropertyKey HasAudioPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasAudio), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary> <see cref="HasAudio"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty HasAudioProperty = HasAudioPropertyKey.DependencyProperty;
        /// <summary> 媒体是否有 Audio 流。</summary>
        public bool HasAudio
        {
            get => (bool)GetValue(HasAudioProperty);
            private set => SetValue(HasAudioPropertyKey, value);
        }

        private static readonly DependencyPropertyKey CurrentTimePropertyKey = DependencyProperty.RegisterReadOnly(nameof(CurrentTime), typeof(TimeSpan), typeof(MEMediaElement), new PropertyMetadata(TimeSpan.Zero));
        /// <summary> <see cref="CurrentTime"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty CurrentTimeProperty = CurrentTimePropertyKey.DependencyProperty;
        /// <summary> 媒体当前的播放位置。</summary>
        public TimeSpan CurrentTime
        {
            get => (TimeSpan)GetValue(CurrentTimeProperty);
            private set => SetValue(CurrentTimePropertyKey, value);
        }
        private static readonly DependencyPropertyKey DurationPropertyKey = DependencyProperty.RegisterReadOnly(nameof(Duration), typeof(TimeSpan), typeof(MEMediaElement), new PropertyMetadata(TimeSpan.Zero));
        /// <summary> <see cref="Duration"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty DurationProperty = DurationPropertyKey.DependencyProperty;
        /// <summary> 当前的媒体时长。</summary>
        public TimeSpan Duration
        {
            get => (TimeSpan)GetValue(DurationProperty);
            private set => SetValue(DurationPropertyKey, value);
        }

        private static readonly DependencyPropertyKey PixelWidthPropertyKey = DependencyProperty.RegisterReadOnly(nameof(PixelWidth), typeof(int), typeof(MEMediaElement), new PropertyMetadata(0));
        /// <summary> <see cref="PixelWidth"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty PixelWidthProperty = PixelWidthPropertyKey.DependencyProperty;
        /// <summary> 媒体 Video 流的像素宽。</summary>
        public int PixelWidth
        {
            get => (int)GetValue(PixelWidthProperty);
            private set => SetValue(PixelWidthPropertyKey, value);
        }
        private static readonly DependencyPropertyKey PixelHeightPropertyKey = DependencyProperty.RegisterReadOnly(nameof(PixelHeight), typeof(int), typeof(MEMediaElement), new PropertyMetadata(0));
        /// <summary> <see cref="PixelHeight"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty PixelHeightProperty = PixelHeightPropertyKey.DependencyProperty;
        /// <summary> 媒体 Video 流的像素高。</summary>
        public int PixelHeight
        {
            get => (int)GetValue(PixelHeightProperty);
            private set => SetValue(PixelHeightPropertyKey, value);
        }
        private static readonly DependencyPropertyKey FrameRatePropertyKey = DependencyProperty.RegisterReadOnly(nameof(FrameRate), typeof(double), typeof(MEMediaElement), new PropertyMetadata(0.0));
        /// <summary> <see cref="FrameRate"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty FrameRateProperty = FrameRatePropertyKey.DependencyProperty;
        /// <summary> 媒体流的帧率。</summary>
        public double FrameRate
        {
            get => (double)GetValue(FrameRateProperty);
            private set => SetValue(FrameRatePropertyKey, value);
        }

        private static readonly DependencyPropertyKey NumberOfStreamsPropertyKey = DependencyProperty.RegisterReadOnly(nameof(NumberOfStreams), typeof(int), typeof(MEMediaElement), new PropertyMetadata(0));
        /// <summary> <see cref="NumberOfStreams"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty NumberOfStreamsProperty = NumberOfStreamsPropertyKey.DependencyProperty;
        /// <summary> 媒体资源中的流数量。</summary>
        public int NumberOfStreams
        {
            get => (int)GetValue(NumberOfStreamsProperty);
            private set => SetValue(NumberOfStreamsPropertyKey, value);
        }

        // MediaSourceCharacteristics、ResourceCharacteristics
        private static readonly DependencyPropertyKey CanSeekPropertyKey = DependencyProperty.RegisterReadOnly(nameof(CanSeek), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary> <see cref="CanSeek"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty CanSeekProperty = CanSeekPropertyKey.DependencyProperty;
        /// <summary> 当前媒体状态是否支持定位（seek）。</summary>
        public bool CanSeek
        {
            get => (bool)GetValue(CanSeekProperty);
            private set => SetValue(CanSeekPropertyKey, value);
        }
        private static readonly DependencyPropertyKey CanPausePropertyKey = DependencyProperty.RegisterReadOnly(nameof(CanPause), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary> <see cref="CanPause"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty CanPauseProperty = CanPausePropertyKey.DependencyProperty;
        /// <summary> 当前媒体状态是否支持暂停。</summary>
        public bool CanPause
        {
            get => (bool)GetValue(CanPauseProperty);
            private set => SetValue(CanPausePropertyKey, value);
        }
        private static readonly DependencyPropertyKey IsLiveSourcePropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsLiveSource), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary> <see cref="IsLiveSource"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty IsLiveSourceProperty = IsLiveSourcePropertyKey.DependencyProperty;
        /// <summary> 媒体源是否是持续运行的数据源（如直播，实时流等） 。</summary>
        public bool IsLiveSource
        {
            get => (bool)GetValue(IsLiveSourceProperty);
            private set => SetValue(IsLiveSourcePropertyKey, value);
        }        
        private static readonly DependencyPropertyKey HasSlowSeekPropertyKey = DependencyProperty.RegisterReadOnly(nameof(HasSlowSeek), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary> <see cref="HasSlowSeek"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty HasSlowSeekProperty = HasSlowSeekPropertyKey.DependencyProperty;
        /// <summary> 边下边播时，seek 到未下载部分可能耗时很长（HAS_SLOW_SEEK）。</summary>
        public bool HasSlowSeek
        {
            get => (bool)GetValue(HasSlowSeekProperty);
            private set => SetValue(HasSlowSeekPropertyKey, value);
        }

        private static readonly DependencyPropertyKey ErrorCodePropertyKey = DependencyProperty.RegisterReadOnly(nameof(ErrorCode), typeof(MediaEngineErr), typeof(MEMediaElement), new PropertyMetadata(MediaEngineErr.Noerror));
        /// <summary> <see cref="ErrorCode"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty ErrorCodeProperty = ErrorCodePropertyKey.DependencyProperty;
        /// <summary> 当前媒体状态之错误码。</summary>
        public MediaEngineErr ErrorCode
        {
            get => (MediaEngineErr)GetValue(ErrorCodeProperty);
            private set => SetValue(ErrorCodePropertyKey, value);
        }
        #endregion
        #endregion

        #region 事件        
        /// <summary> MF.MediaEngine 回调事件时发生，该事件已发送到 UI 线程上处理。 </summary>
        public event EventHandler<MediaChangedEventArgs> MediaEventChanged;
        #endregion

        #region private
        private readonly D3DImage _d3dImage;
        private Int32Rect _dirtyRect = Int32Rect.Empty;

        private D3D9.Device _d3d9Device;
        private D3D11.Device _d3d11Device;

        private D3D9.Texture _d3d9RTTexture;
        private D3D11.Texture2D _d3d11SharedTexture;
        private SharpDX.DXGI.Surface _dxgiSurface;

        private MediaEngineEx _mediaEngineEx;
        private DXGIDeviceManager _dxgiManager;

        private Task _renderTask;
        private CancellationTokenSource _renderCts;
        #endregion

        static MEMediaElement()
        {
            MediaManager.Startup();
            if (Application.Current != null)
            {
                Application.Current.Exit += (s, e) =>
                {
                    MediaManager.Shutdown();
                };
            }
            else
            {
                AppDomain.CurrentDomain.ProcessExit += (s, e) =>
                {
                    MediaManager.Shutdown();
                };
            }
        }

        /// <summary>
        /// 构造函数
        /// </summary>
        public MEMediaElement()
        {
            _d3dImage = new D3DImage();
            _d3dImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;

            this.Source = _d3dImage;
            this.Loaded += MEMediaElement_Loaded;
            this.Unloaded += MEMediaElement_Unloaded;
        }
        private void D3DImage_IsFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            Trace.TraceWarning($"D3DImage IsFrontBufferAvailable:{_d3dImage.IsFrontBufferAvailable} Changed.");

            if (_dirtyRect == Int32Rect.Empty) return;
            if (!_d3dImage.IsFrontBufferAvailable) return;
            if (_d3d9RTTexture == null || _d3d9RTTexture.IsDisposed) return;

            using (var surface = _d3d9RTTexture.GetSurfaceLevel(0))
            {
                SetBackBuffer(surface.NativePointer);
            }
        }
        private void MEMediaElement_Loaded(object sender, RoutedEventArgs e)
        {
            this.Loaded -= MEMediaElement_Loaded;
            CompositionTarget.Rendering += CompositionTarget_Rendering;
            if (!DesignerProperties.GetIsInDesignMode(this)) OpenMediaSource();
        }
        private void MEMediaElement_Unloaded(object sender, RoutedEventArgs e)
        {
            this.Unloaded -= MEMediaElement_Unloaded;
            CompositionTarget.Rendering -= CompositionTarget_Rendering;
            _d3dImage.IsFrontBufferAvailableChanged -= D3DImage_IsFrontBufferAvailableChanged;

            Stop();
            DisposeD3DDevices();
            SetBackBuffer(IntPtr.Zero);
        }
        private void CompositionTarget_Rendering(object sender, EventArgs e)
        {
            if (ErrorCode != MediaEngineErr.Noerror) return;

            // FirstFrameReady 有时会渲染失败，也需要在这里实时渲染
            if (HasVideo) UpdateDisplay();

            if (IsPlaying)
            {
                var engine = _mediaEngineEx;
                if (engine != null)
                {
                    var currentTime = engine.CurrentTime;
                    if (!double.IsNaN(currentTime) && currentTime >= 0)
                        CurrentTime = TimeSpan.FromSeconds(currentTime);
                    //Trace.WriteLine($"ReadyState:{engine.ReadyState}({(MediaEngineReady)engine.ReadyState})  NetworkState:{engine.NetworkState}({(MediaEngineNetwork)engine.NetworkState})  ErrorCode:{ErrorCode}");
                }
            }
        }

        #region UpdateDisplay/SetBackBuffer/DispatcherInvoke
        /// <summary> 刷新渲染显示 </summary> 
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
            // 为考虑画面的无缝切换效果
            if (Source != _d3dImage) Source = _d3dImage;
        }
        /// <summary> 设置 D3DImage 后台缓冲区的源 </summary>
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
        /// <summary> 在当前 UI 线程上执行指定的委托 </summary> 
        private void DispatcherInvoke(Action callback)
        {
            if (this.Dispatcher.CheckAccess())
                callback.Invoke();
            else
                this.Dispatcher.BeginInvoke(callback);
        }
        #endregion

        #region CreateD3DDevices/CreateTextures/StartRenderThread & DisposeResources
        /// <summary> 创建 D3D9、 D3D11 设备与 MediaEngine 等对象。如果是同一个适配器索引，则不处理。</summary>
        private void CreateD3DDevices(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= DxResourceExtensions._direct3DEx.AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            if (_d3d9Device != null && !_d3d9Device.IsDisposed)
            {
                var d3dAdapterIndex = _d3d9Device.CreationParameters.AdapterOrdinal;
                if (adapterIndex == d3dAdapterIndex) return;

                DisposeD3DDevices();
            }

            Trace.WriteLine($"CreateD3DDevices");
            // 两台设备需保证 LUID 一致，跨 API 共享纹理可用
            var adapterLuid = DxResourceExtensions.GetAdapterLuid(adapterIndex);

            _d3d9Device = DxResourceExtensions.CreateD3D9Device(adapterIndex);
            _d3d11Device = DxResourceExtensions.CreateD3D11Device(adapterLuid);
            Trace.TraceInformation($"{nameof(MEMediaElement)} CreateD3DDevices Adapter={adapterIndex}, LUID=0x{adapterLuid:X2}, MaxTextureSize:{_d3d9Device.Capabilities.MaxTextureWidth}x{_d3d9Device.Capabilities.MaxTextureHeight}");

            _dxgiManager = new DXGIDeviceManager();
            _dxgiManager.ResetDevice(_d3d11Device);

            var attributes = new MediaEngineAttributes
            {
                DxgiManager = _dxgiManager,
                VideoOutputFormat = (int)SharpDX.DXGI.Format.B8G8R8A8_UNorm,
            };

            using (var factory = new MediaEngineClassFactory())
            {
                using (var mediaEngine = new MediaEngine(factory, attributes, MediaEngineCreateFlags.None, OnMediaEngineEvent))
                //using (var mediaEngine = new MediaEngine(factory, attributes, MediaEngineCreateFlags.RealTimeMode, OnMediaEngineEvent))
                {
                    _mediaEngineEx = mediaEngine.QueryInterface<MediaEngineEx>();
                }
            }
        }
        /// <summary> 释放 D3D 设备与 MediaEngine 等对象(同时释放纹理)。</summary>
        private void DisposeD3DDevices()
        {
            Trace.WriteLine("DisposeD3DDevices");
            DisposeTextures();

            try { _mediaEngineEx?.Shutdown(); } catch { }
            try { _mediaEngineEx?.Dispose(); } finally { _mediaEngineEx = null; }

            try { _dxgiManager?.Dispose(); } finally { _dxgiManager = null; }

            try { _d3d9Device?.Dispose(); } finally { _d3d9Device = null; }
            try { _d3d11Device?.Dispose(); } finally { _d3d11Device = null; }
        }
        /// <summary> 创建渲染纹理。如果尺寸与之前创建的纹理尺寸一致，则不处理。  </summary>
        private void CreateTextures(int width, int height)
        {
            if (width <= 1 || height <= 1) 
                throw new ArgumentOutOfRangeException("size", "尺寸超出范围");
            if (_d3d9Device == null || _d3d9Device.IsDisposed)
                throw new InvalidOperationException("请先初使化 D3D9Device");
            if (_d3d11Device == null || _d3d11Device.IsDisposed)
                throw new InvalidOperationException("请先初使化 D3D11Device");

            if (_d3d11SharedTexture != null && !_d3d11SharedTexture.IsDisposed)
            {
                var description = _d3d11SharedTexture.Description;
                if (description.Width == width && description.Height == height) return;
                DisposeTextures();
            }

            Trace.WriteLine($"CreateTextures {width}x{height}");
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
            using (var resource = _d3d11SharedTexture.QueryInterface<SharpDX.DXGI.Resource>())
            {
                // 创建 D3D9 RenderTarget 纹理
                var sharedHandle = resource.SharedHandle;
                _d3d9RTTexture = new D3D9.Texture(_d3d9Device, width, height, 1, D3D9.Usage.RenderTarget, D3D9.Format.A8R8G8B8, D3D9.Pool.Default, ref sharedHandle);
                using (var d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0))
                {
                    SetBackBuffer(d3d9RTSurface.NativePointer);
                    _dirtyRect = new Int32Rect(0, 0, width, height);
                }
            }            
        }
        /// <summary> 释放纹理。 </summary> 
        private void DisposeTextures()
        {
            Trace.WriteLine($"DisposeTextures");

            _dirtyRect = Int32Rect.Empty;

            try { _dxgiSurface?.Dispose(); } finally { _dxgiSurface = null; }
            try { _d3d9RTTexture?.Dispose(); } finally { _d3d9RTTexture = null; }
            try { _d3d11SharedTexture?.Dispose(); } finally { _d3d11SharedTexture = null; }
        }
        /// <summary> 启动渲染线程。如果渲染线程正在运行，则不处理。 </summary>
        private void StartRenderThread()
        {
            if (_renderTask != null && !_renderTask.IsCompleted) return;

            StopRenderThread();

            Trace.WriteLine("StartRenderThread");
            _renderCts = new CancellationTokenSource();
            var cancellationToken = _renderCts.Token;
            _renderTask = Task.Factory.StartNew(() => OnRenderLoop(cancellationToken), cancellationToken, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
        /// <summary> 停止渲染线程。  </summary>
        private void StopRenderThread()
        {
            Trace.WriteLine("StopRenderThread");
            try { _renderCts?.Cancel(); } catch { }
            try { _renderTask?.Wait(100); _renderTask?.Dispose(); } finally { _renderTask = null; }
            try { _renderCts?.Dispose(); } finally { _renderCts = null; }
        }
        #endregion

        #region DesignPreview/ResetReadOnlyProperties/UpdateEngineProperties
        /// <summary> 设计模式下的本地文件预览  </summary>
        private void DesignPreview()
        {
            var isDesignMode = DesignerProperties.GetIsInDesignMode(this);
            if (!isDesignMode) return;
            if (MFSource == null || !MFSource.IsFile) return;

            var filePath = Path.GetFullPath(MFSource.LocalPath);
            if (!File.Exists(filePath) || filePath.IsAudioExtensions())
            {
                this.Source = MFExtensions.CreateDesignPlaceholder(nameof(MEMediaElement));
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
                // 创建设备
                CreateD3DDevices(AdapterSelection.GetAdapterIndex());

                UpdateEngineProperties(filePath);

                _mediaEngineEx.AutoPlay = false;
                _mediaEngineEx.Load();

                var maxCount = 8;
                //_mediaEngineEx.CurrentTime = 5.0;
                while (maxCount > 0)
                {
                    if (RenderNextFrame()) break;

                    maxCount--;
                    Thread.Sleep(40);
                }
            }
        }
        /// <summary> 重置只读属性值 </summary>
        private void ResetReadOnlyProperties()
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

            CanSeek = false;
            CanPause = false;
            IsLiveSource = false;
            HasSlowSeek = false;

            ErrorCode = MediaEngineErr.Noerror;
        }
        /// <summary> 更新媒体引擎属性 </summary>
        private void UpdateEngineProperties(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) return;
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed) return;

            _mediaEngineEx.EnableTimeUpdateTimer(EnableTimeUpdate); // 启用/禁用时间更新计时器（影响 TimeUpdate 事件）

            // 只对下一次 SetSource/Load 生效的属性
            _mediaEngineEx.RealTimeMode = RealTimeMode;

            _mediaEngineEx.Loop = Loop;
            _mediaEngineEx.Muted = Muted;
            _mediaEngineEx.Volume = Volume;
            _mediaEngineEx.Source = source;   // Set Source
            _mediaEngineEx.Balance = Balance;
            _mediaEngineEx.AutoPlay = AutoPlay;
            _mediaEngineEx.PlaybackRate = PlaybackRate;
        }
        #endregion

        #region OpenMediaSource/OnMediaEngineEvent/OnLoadedMetadata
        /// <summary> 打开媒体资源 </summary> 
        private void OpenMediaSource()
        {
            if (MFSource == null || string.IsNullOrWhiteSpace(MFSource.OriginalString)) return;

            // 源路径 Uri → MediaEngine 源字符串：本地文件取 LocalPath（避开 file:// 转义），其余取 AbsoluteUri。
            var source = !MFSource.IsAbsoluteUri ? MFSource.OriginalString : MFSource.IsFile ? MFSource.LocalPath : MFSource.AbsoluteUri;
            Trace.WriteLine($"OpenMeidaSource:\"{source}\"");

            CreateD3DDevices(AdapterSelection.GetAdapterIndex());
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

                        ResetReadOnlyProperties();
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

            ResetReadOnlyProperties();
            UpdateEngineProperties(source);

            _mediaEngineEx.Load();
        }
        /// <summary> 媒体 Metadata 加载完成。</summary>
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

            try 
            { 
                var characteristics = (MediaSourceCharacteristics)engine.ResourceCharacteristics;

                IsLiveSource = (characteristics & MediaSourceCharacteristics.IsLive) != 0;
                CanSeek = (characteristics & MediaSourceCharacteristics.CanSeek) != 0;
                CanPause = (characteristics & MediaSourceCharacteristics.CanPause) != 0;
                HasSlowSeek = (characteristics & MediaSourceCharacteristics.HasSlowSeek) != 0;
            } 
            catch { }

            IsEnded = false;
            IsPaused = true;
            IsPlaying = !IsPaused;
            CurrentTime = TimeSpan.Zero;
            ErrorCode = MediaEngineErr.Noerror;

            try
            {
                // 加载完成后才能设置的属性
                if (!double.IsNaN(TimelineMarkerTimer) && TimelineMarkerTimer > 0)
                    engine.TimelineMarkerTimer = TimelineMarkerTimer;
            } catch { }

            if (AutoPlay && hasVideo) StartRenderThread();
        }
        /// <summary> 媒体引擎事件处理 </summary> 
        private void OnMediaEngineEvent(MediaEngineEvent mediaEvent, long param1, int param2)
        {
            Trace.WriteLine($"[{DateTime.Now:hh:mm:ss.fff}] MediaEngine Event: {mediaEvent} {param1} {param2}  ThreadId:{Thread.CurrentThread.ManagedThreadId}");
            switch (mediaEvent)
            {
                case MediaEngineEvent.Error:    // 发生错误 param1=MediaEngineErr 枚举值 param2=Result错误
                    var errorCode = (MediaEngineErr)param1;
                    Trace.TraceError($"({nameof(MEMediaElement)}) MediaEngineEvent Error: param1={errorCode}({param1}), param2=0x{param2:X8}");
                    DispatcherInvoke(() =>
                    {
                        ErrorCode = errorCode;
                        if (errorCode == MediaEngineErr.Decode || errorCode == MediaEngineErr.SourceNotSupported)
                        {
                            var width = this.ActualWidth <= 0 ? 1280 : (int)this.ActualWidth;
                            var height = this.ActualHeight <= 0 ? 720 : (int)this.ActualHeight;
                            var description = $"MFSource: {MFSource.OriginalString}\r\nMediaEngine Error: {errorCode}({(int)errorCode}) param2=0x{param2:X8}";

                            RenderBitmapSource(MFExtensions.CreateTextBitmap(description, width, height));
                        }
                    });
                    break;

                case MediaEngineEvent.LoadedMetadata:   // 已加载足够数据，可确定时长与尺寸                    
                    DispatcherInvoke(() => OnLoadedMetadata());
                    break;

                case MediaEngineEvent.Play:     // 正在切换到播放状态
                case MediaEngineEvent.Playing:  // 播放已开始
                case MediaEngineEvent.Pause:    // 已暂停
                    var isPaused = _mediaEngineEx.IsPaused;
                    DispatcherInvoke(() =>
                    {
                        IsEnded = false;
                        IsPaused = isPaused;
                        IsPlaying = !IsPaused; 
                    });
                    break;

                case MediaEngineEvent.Ended:    // 播放到末尾；Loop == true 时不发
                    DispatcherInvoke(() =>
                    {
                        IsEnded = true;
                        IsPaused = true;
                        IsPlaying = !IsPaused;
                    });
                    break;

                case MediaEngineEvent.FirstFrameReady:  // 首帧就绪，可呈现
                    var autoPlay = _mediaEngineEx.AutoPlay;
                    if (!autoPlay) DispatcherInvoke(() => RenderNextFrame());
                    break;

                case MediaEngineEvent.DurationChange:
                    var duration = _mediaEngineEx.Duration;
                    if (duration < 0 || double.IsNaN(duration)) break;
                    DispatcherInvoke(() => Duration = TimeSpan.FromSeconds(duration));
                    break;

                case MediaEngineEvent.Seeking:
                    break;

                case MediaEngineEvent.Seeked:
#if false
                    var currentTime = _mediaEngineEx.CurrentTime;
                    DispatcherInvoke(() =>
                    {
                        //if (IsPaused) RenderNextFrame();
                        if (!double.IsNaN(currentTime) && currentTime >= 0)
                            CurrentTime = TimeSpan.FromSeconds(currentTime);
                    });
#endif
                    break;

                case MediaEngineEvent.FrameStepCompleted:
                    DispatcherInvoke(() => RenderNextFrame());
                    break;
            }

            var mediaEventChanged = MediaEventChanged;
            if (mediaEventChanged != null)
                DispatcherInvoke(() => mediaEventChanged?.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2)));
        }
        
        /// <summary> 渲染视频帧 </summary> 
        private bool RenderNextFrame()
        {
            var device = _d3d11Device;
            var engine = _mediaEngineEx;
            if (device == null || device.IsDisposed) return false;
            if (engine == null || engine.IsDisposed) return false;

            int width = 0, height = 0;
            var dstRawRect = new RawRectangle();
            var srcNorRect = new VideoNormalizedRect { Left = 0, Top = 0, Right = 1, Bottom = 1 };

            #region 获取视频流尺寸
            try
            {
                engine.GetNativeVideoSize(out width, out height);
                if (width <= 1 || height <= 1) return false;

                CreateTextures(width, height);
                dstRawRect = new RawRectangle(0, 0, width, height);
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"({nameof(MEMediaElement)}) RenderNextFrame Exception: ({ex.GetType().Name}){ex.Message}");
                return false;
            }
            #endregion

            #region 把当前帧 blit 到 DXGI Surface
            try
            {
                engine.TransferVideoFrame(_dxgiSurface, srcNorRect, dstRawRect, null);
                device.ImmediateContext.Flush();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"{nameof(MEMediaElement)} RenderNextFrame TransferVideoFrame {width}x{height}: {ex.Message}");
                return false;
            }
            #endregion

            return true;
        }
        /// <summary> 渲染 <see cref="BitmapSource"/> 到纹理 </summary> 
        private void RenderBitmapSource(BitmapSource bitmapSource)
        {
            if (bitmapSource == null) throw new ArgumentNullException(nameof(bitmapSource));
            if (_d3d9Device == null || _d3d9Device.IsDisposed) return;

            var width = bitmapSource.PixelWidth;
            var height = bitmapSource.PixelHeight;
            if (width <= 1 || height <= 1) throw new ArgumentNullException(nameof(bitmapSource));

            CreateTextures(width, height);

            // 临时可锁 surface 接 WIC 像素（SystemMemory 可 Lock）                    
            using (var offscreenSurface = D3D9.Surface.CreateOffscreenPlainEx((D3D9.DeviceEx)_d3d9Device, width, height, D3D9.Format.A8R8G8B8, D3D9.Pool.SystemMemory, D3D9.Usage.None))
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
                    _d3d9Device.UpdateSurface(offscreenSurface, d3d9RTSurface);
                }
            }

            UpdateDisplay();
        }
        /// <summary> 渲染线程生命周期与源切换解耦，线程可复用。 </summary> 
        private void OnRenderLoop(CancellationToken cancellationToken)
        {
            var beginTime = DateTime.Now;
            Trace.WriteLine($"{nameof(MEMediaElement)} Start Render Thread ({Thread.CurrentThread.ManagedThreadId}) {beginTime:yyyy-MM-dd hh:mm:ss.fff} ......");
            
            const int WaitMilliseconds = 4;                  // 帧渲染间隔等待时间 ms
            const int ThreadIdleMilliseconds = 60 * 1000;    // 渲染线程工作空闲时间 ms

            int width = 0, height = 0;
            long pts = 0, lastPts = long.MinValue;
            Stopwatch stopwatch = Stopwatch.StartNew();

            var dstRawRect = new RawRectangle();
            var srcNorRect = new VideoNormalizedRect { Left = 0, Top = 0, Right = 1, Bottom = 1 };

            // 0.渲染相关设备已释放，长时间没有创建动作，退出渲染线程
            // 1.媒体源没有 Video 流，且长时间没有渲染动作，退出渲染线程
            // 2.切换视频源不影响渲染
            // 3.如果渲染尺寸不一样，则需要重新创建，否则就使用原来的纹理
            while (!cancellationToken.IsCancellationRequested)
            {
                if (stopwatch.IsRunning && stopwatch.ElapsedMilliseconds > ThreadIdleMilliseconds) break;

                var device = _d3d11Device;
                var engine = _mediaEngineEx;
                if (device == null || device.IsDisposed || engine == null || engine.IsDisposed)
                {
                    if (!stopwatch.IsRunning) stopwatch.Start();
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                    continue;
                }

                // 检查渲染前置条件：Loading 或者 IsPaused
                var duration = engine.Duration;
                if (double.IsNaN(duration) || duration <= 0 || engine.IsPaused)
                {
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                    continue;
                }

                // 检查渲染前置条件：没有 Video 流，则让渲染线程在指定时间后退出
                if (!engine.HasVideo())
                {
                    if (!stopwatch.IsRunning) stopwatch.Start();
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds * 2);
                    continue;
                }

                #region 获取、检查 Video Pts 是否有推进                
                try
                {
                    if (!engine.OnVideoStreamTick(out pts))  // 没有新帧就等待
                    {
                        cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                        continue;
                    }                
                }
                catch (SharpDX.SharpDXException ex)
                {
                    //Debug.WriteLine($"{nameof(MEMediaElement)} OnVideoStreamTick Exception: {ex.Message}");
                    // 无新帧（MF_E_NO_SAMPLE）属正常，静默等待即可
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                    continue;
                }
                if (pts < 0 || pts == lastPts)
                {
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                    continue;
                }
                lastPts = pts;
                //Trace.WriteLine($"Pts:{pts}");
                #endregion

                #region 获取、检查视频尺寸，创建纹理
                var dxgiSurface = _dxgiSurface;
                try
                {
                    engine.GetNativeVideoSize(out width, out height);
                    if (width <= 1 || height <= 1)
                    {
                        Trace.TraceWarning($"{nameof(MEMediaElement)} GetNativeVideoSize {width}x{height}");
                        cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                        continue;
                    }

                    dstRawRect.Right = width;
                    dstRawRect.Bottom = height;

                    // 纹理未创建，则直接创建
                    if (dxgiSurface == null || dxgiSurface.IsDisposed)
                    {
                        this.Dispatcher.Invoke(() => CreateTextures(width, height));
                    }
                    else
                    {
                        // 检查与纹理的尺寸是否一致，不一致就重新创建
                        var surfaceWidth = dxgiSurface.Description.Width;
                        var surfaceHeight = dxgiSurface.Description.Height;

                        if (width != surfaceWidth || height != surfaceHeight)
                        {
                            this.Dispatcher.Invoke(() => CreateTextures(width, height));
                        }
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{nameof(MEMediaElement)} GetNativeVideoSize {width}x{height}: ({ex.GetType().Name}){ex.Message}");
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                    continue;
                }
                #endregion

                if (stopwatch.IsRunning)
                {
                    stopwatch.Stop();
                    stopwatch.Reset();
                }

                #region 把当前帧 blit 到 DXGI Surface
                try
                {
                    engine.TransferVideoFrame(dxgiSurface, srcNorRect, dstRawRect, null);
                    device.ImmediateContext.Flush();
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{nameof(MEMediaElement)} TransferVideoFrame {width}x{height}: {ex.Message}");
                    cancellationToken.WaitHandle.WaitOne(WaitMilliseconds);
                    continue;
                }
                #endregion
            }

            var useTime = DateTime.Now - beginTime;
            Trace.WriteLine($"{nameof(MEMediaElement)} Exited Render Thread ({Thread.CurrentThread.ManagedThreadId})，Running {useTime.TotalHours:2F} hours ....");
        }
        #endregion

        #region Public Method
        /// <summary> 开始/继续播放，同时会启动渲染线程(如果没有启动)。</summary>
        public void Play()
        {
            if (MFSource != null && MFSource.IsFile && MFSource.LocalPath.IsImageExtension()) return;
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            _mediaEngineEx.Play();
            StartRenderThread();
        }
        /// <summary> 暂停播放。</summary>
        public void Pause()
        {
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed || !CanPause) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            _mediaEngineEx.Pause();
        }
        /// <summary> 停止播放并回到起点，同时会退出渲染线程。</summary>
        public void Stop()
        {
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            _mediaEngineEx.Pause();
            StopRenderThread();

            try { _mediaEngineEx.CurrentTime = 0; }
            catch (Exception ex) { Trace.TraceWarning($"{nameof(MEMediaElement)} Stop Exception: {ex.Message}");  }

            CurrentTime = TimeSpan.Zero;
        }
        /// <summary> 定位到指定时间点播放。 </summary> 
        /// <param name="position"></param>
        /// <param name="seekMode"></param>
        public void Seek(TimeSpan position, MediaEngineSeekMode seekMode = MediaEngineSeekMode.Normal)
        {
            if (Duration <= TimeSpan.Zero || !CanSeek) return;
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed || _mediaEngineEx.IsSeeking) return;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return;

            if (position > Duration) position = Duration;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;

            _mediaEngineEx.SetCurrentTimeEx(position.TotalSeconds, seekMode);
        }

        /// <summary> 指定的颜色渲染纹理  </summary>
        /// <param name="color"></param>
        public void RenderColor(System.Windows.Media.Color color)
        {
            if (_d3d9Device == null || _d3d9Device.IsDisposed) return;

            var width = this.ActualWidth <= 0 ? 1280 : (int)this.ActualWidth;
            var height = this.ActualHeight <= 0 ? 720 : (int)this.ActualHeight;

            CreateTextures(width, height);

            // 预乘 alpha（premultiplied）
            byte a = color.A;
            byte r = (byte)(color.R * a / 255);
            byte g = (byte)(color.G * a / 255);
            byte b = (byte)(color.B * a / 255);

            using (var d3d9Surface = _d3d9RTTexture.GetSurfaceLevel(0))
            {
                _d3d9Device.ColorFill(d3d9Surface, new RawColorBGRA(b, g, r, a));
            }

            UpdateDisplay();
        }
        /// <summary> 取播放统计信息，结果类型随 ID 变化。 </summary>
        /// <param name="statisticId"></param>
        /// <param name="statistic"></param>
        /// <returns></returns>
        public bool GetStatistics(MediaEngineStatistic statisticId, out Variant statistic)
        {
            statistic = default;
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed) return false;
            if (ErrorCode == MediaEngineErr.Decode || ErrorCode == MediaEngineErr.SourceNotSupported) return false;

            try
            {
                _mediaEngineEx.GetStatistics(statisticId, out statistic);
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

    internal static class MFExtensions
    {
        /// <summary> 创建占位设计  </summary>
        public static ImageSource CreateDesignPlaceholder(string text)
        {
            var group = new DrawingGroup();
            using (DrawingContext dc = group.Open())
            {
                dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromArgb(0xA0, 0x1B, 0x1B, 0x1B)), null, new Rect(0, 0, 320, 180));

                var triangle = new StreamGeometry();
                using (var g = triangle.Open())
                {
                    g.BeginFigure(new System.Windows.Point(140, 65), true, true);
                    g.LineTo(new System.Windows.Point(140, 115), true, true);
                    g.LineTo(new System.Windows.Point(185, 90), true, true);
                }
                triangle.Freeze();
                dc.DrawGeometry(new SolidColorBrush(Colors.LightGray), null, triangle);

                var formattedText = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, Brushes.GreenYellow, 1.0);
                dc.DrawText(formattedText, new System.Windows.Point(12, 150));
            }
            group.Freeze();
            return new DrawingImage(group);
        }

        /// <summary> 创建文本位图 </summary>
        /// <param name="text"></param>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <returns></returns>
        public static BitmapSource CreateTextBitmap(string text, int width, int height)
        {
            // 1. 用 WPF 画文字到 Pbgra32 位图
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xA0, 0x30, 0x30, 0x30)), null, new Rect(0, 0, width, height));
                var formattedText = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 24, Brushes.Red, 1.0);
                
                // 居中：用文本自身尺寸反算左上角，四舍五入避免半像素模糊
                var x = Math.Round((width - formattedText.Width) / 2.0);
                var y = Math.Round((height - formattedText.Height) / 2.0);

                dc.DrawText(formattedText, new Point(x, y));
            }
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();

            return bitmap;
        }

        /// <summary>
        /// 根据适配器选择模式，获取适配器索引。
        /// </summary>
        /// <param name="mode"></param>
        /// <returns></returns>
        public static int GetAdapterIndex(this AdapterSelectionMode mode)
        {
            var _direct3DEx = DxResourceExtensions._direct3DEx;
            var adapterCount = _direct3DEx.AdapterCount;

            switch (mode)
            {
                case AdapterSelectionMode.Default: return 0;

                case AdapterSelectionMode.Auto:
                    for (int i = 0; i < adapterCount; i++)
                        if (_direct3DEx.GetAdapterIdentifier(i).VendorId == 0x10DE) return i;   // Nvidia
                    for (int i = 0; i < adapterCount; i++)
                        if (_direct3DEx.GetAdapterIdentifier(i).VendorId == 0x1002) return i;   // AMD
                    for (int i = 0; i < adapterCount; i++)
                        if (_direct3DEx.GetAdapterIdentifier(i).VendorId == 0x8086) return i;   // Intel
                    return 0;

                case AdapterSelectionMode.Nvidia:
                    for (int i = 0; i < adapterCount; i++)
                        if (_direct3DEx.GetAdapterIdentifier(i).VendorId == 0x10DE) return i;   // Nvidia
                    return 0;

                case AdapterSelectionMode.Amd:
                    for (int i = 0; i < adapterCount; i++)
                        if (_direct3DEx.GetAdapterIdentifier(i).VendorId == 0x1002) return i;   // AMD
                    return 0;

                case AdapterSelectionMode.Intel:
                    for (int i = 0; i < adapterCount; i++)
                        if (_direct3DEx.GetAdapterIdentifier(i).VendorId == 0x8086) return i;   // Intel
                    return 0;

                default:
                    return 0;
            }
        }

        /// <summary>
        /// 获取流的帧率。
        /// </summary>
        /// <param name="engine"></param>
        /// <returns></returns>
        public static double GetStreamFrameRate(this MediaEngineEx engine)
        {
            var count = engine.NumberOfStreams;
            for (int i = 0; i < count; i++)
            {
                try
                {
                    engine.GetStreamAttribute(i, MediaTypeAttributeKeys.FrameRate.Guid, out var v);

                    long packed = Convert.ToInt64(v.Value);   // MF_MT_FRAME_RATE: VT_UI8 打包值
                    int num = (int)(packed >> 32);            // 高 32 位分子
                    int den = (int)(packed & 0xFFFFFFFF);     // 低 32 位分母
                    if (num > 0 && den > 0) return (double)num / den;
                }
                catch (SharpDX.SharpDXException)
                {
                    continue;   // 音频流无此属性，跳过
                }
            }

            return 0;
        }

        /// <summary>
        /// 判断本地文件名（或路径）的扩展名是否为常见视频格式。
        /// <para>扩展名比较忽略大小写，支持：mp4, mkv, m4v, mov, avi, webm, ts, mts, m2ts, flv, wmv。</para>
        /// </summary>
        /// <param name="fileName">文件名或文件路径</param>
        /// <returns>是视频文件扩展名返回 <c>true</c>；null/空白/无扩展名返回 <c>false</c></returns>
        public static bool IsVideoExtension(this string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(extension)) return false;

            switch (extension)
            {
                case ".mp4":
                case ".mkv":
                case ".m4v":
                case ".mov":
                case ".avi":
                case ".webm":
                case ".ts":
                case ".mts":
                case ".m2ts":
                case ".flv":
                case ".wmv":
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 判断本地文件名（或路径）的扩展名是否为常见图片格式。
        /// <para>扩展名比较忽略大小写，支持：jpg, jpeg, png, bmp, webp, gif, tif, tiff, ico, heic, heif。</para>
        /// </summary>
        /// <param name="fileName">文件名或文件路径</param>
        /// <returns>是图片文件扩展名返回 <c>true</c>；null/空白/无扩展名返回 <c>false</c></returns>
        public static bool IsImageExtension(this string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(extension)) return false;

            switch (extension)
            {
                case ".jpg":
                case ".jpeg":
                case ".png":
                case ".bmp":
                case ".webp":
                case ".gif":   // 虽然支持动画，但大量还是单帧
                case ".tif":
                case ".tiff":
                case ".ico":
                case ".heic":
                case ".heif":
                    return true;
            }

            return false;
        }

        /// <summary>
        /// 判断本地文件名（或路径）的扩展名是否为常见音频格式。
        /// <para>扩展名比较忽略大小写，支持：mp3, wav 等常用格式。</para>
        /// </summary>
        /// <param name="fileName">文件名或文件路径</param>
        /// <returns>是音频文件扩展名返回 <c>true</c>；null/空白/无扩展名返回 <c>false</c></returns>
        public static bool IsAudioExtensions(this string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName)) return false;

            var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(extension)) return false;

            switch (extension)
            {
                case ".ape":
                case ".mp3":
                case ".wav":
                case ".aac":
                case ".ogg":
                case ".flac":
                case ".alac":
                    return true;
            }

            return false;
        }
    }
}
