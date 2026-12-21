using System;
using System.Collections.Generic;
using SharpDX.MediaFoundation;

namespace SpaceCG.Controls
{
    /// <summary>
    /// MediaEngine 回调事件的事件参数。
    /// </summary>
    /// <remarks>
    /// <para>该类用于把 SharpDX MediaFoundation 的 <see cref="MediaEngineEvent"/> 回调参数转发给 UI 层。</para>
    /// <para><see cref="Param1"/> 和 <see cref="Param2"/> 的含义取决于 <see cref="EventType"/>，并非所有事件都有有效参数。</para>
    /// <para>对于 <see cref="MediaEngineEvent.Error"/>，<see cref="Param1"/> 表示 <see cref="MediaEngineErr"/>，<see cref="Param2"/> 表示 HRESULT 错误码。</para>
    /// </remarks>
    public sealed class MediaChangedEventArgs : EventArgs
    {
        /// <summary> 错误码到中文简述的映射表。 </summary>
        /// <remarks>
        /// <para>仅用于 <see cref="MediaEngineEvent.Error"/> 事件。</para>
        /// <para>键为 <see cref="MediaEngineErr"/>，即 Error 事件的 <see cref="Param1"/>。</para>
        /// </remarks>
        public static readonly IReadOnlyDictionary<MediaEngineErr, string> ErrorDescriptions = new Dictionary<MediaEngineErr, string>
        {
            { MediaEngineErr.Noerror,            "无错误" },
            { MediaEngineErr.Aborted,            "用户请求中止（获取媒体被取消）" },
            { MediaEngineErr.Network,            "网络错误（获取媒体资源时）" },
            { MediaEngineErr.Decode,             "解码错误（解码媒体资源时）" },
            { MediaEngineErr.SourceNotSupported, "不支持该媒体源" },
            { MediaEngineErr.Encrypted,          "加密/受保护内容错误（Win8.1+）" },
        };

        /// <summary> MediaEngine 事件码到中文简述的映射表。</summary>
        /// <remarks>
        /// <para>键为 <see cref="MediaEngineEvent"/>。</para>
        /// <para>部分事件的参数有特殊含义，例如 Error、FormatChange、NotifyStableState，具体以 <see cref="Param1"/>、<see cref="Param2"/> 注释为准。</para>
        /// </remarks>
        public static readonly IReadOnlyDictionary<MediaEngineEvent, string> EventDescriptions = new Dictionary<MediaEngineEvent, string>
        {
            { MediaEngineEvent.LoadStart,          "开始加载媒体源" },
            { MediaEngineEvent.Progress,           "正在加载媒体源 (进度)" },
            { MediaEngineEvent.Suspend,            "加载操作被挂起" },
            { MediaEngineEvent.Abort,              "加载操作被取消" },
            { MediaEngineEvent.Error,              "错误 (param1=MediaEngineErr 类型; param2=HRESULT 错误码或0)" },
            { MediaEngineEvent.Emptied,            "切换到 NETWORK_EMPTY (Load 时或 Load 出错)" },
            { MediaEngineEvent.Stalled,            "加载停滞，等待数据" },
            { MediaEngineEvent.Play,               "正在切换到播放状态" },
            { MediaEngineEvent.Pause,              "已暂停" },
            { MediaEngineEvent.LoadedMetadata,     "已载入足够数据，可得时长与尺寸" },
            { MediaEngineEvent.LoadedData,         "已载入足够数据，可渲染内容 (如首帧)" },
            { MediaEngineEvent.Waiting,            "下一帧不可用，播放等待 (缓冲中)" },
            { MediaEngineEvent.Playing,            "已开始播放" },
            { MediaEngineEvent.CanPlay,            "可播放，但可能需停下缓冲" },
            { MediaEngineEvent.CanPlayThrough,     "可播放到结束，无需缓冲" },
            { MediaEngineEvent.Seeking,            "开始跳转到新位置" },
            { MediaEngineEvent.Seeked,             "已跳转到新位置" },
            { MediaEngineEvent.TimeUpdate,         "播放位置发生变化" },
            { MediaEngineEvent.Ended,              "播放到末尾 (循环时不触发)" },
            { MediaEngineEvent.RateChange,         "播放速率改变" },
            { MediaEngineEvent.DurationChange,     "媒体时长改变" },
            { MediaEngineEvent.VolumeChange,       "音量改变" },
            { MediaEngineEvent.FormatChange,       "输出格式改变 (param1: 0=视频/1=音频; param2=0)" },
            { MediaEngineEvent.PurgeQueuedEvents,  "已清空队列中待处理事件" },
            { MediaEngineEvent.TimelineMarker,     "播放位置到达时间线标记点" },
            { MediaEngineEvent.BalanceChange,      "音频左右声道平衡改变" },
            { MediaEngineEvent.DownloadComplete,   "媒体源数据下载完成" },
            { MediaEngineEvent.BufferingStarted,   "开始缓冲数据" },
            { MediaEngineEvent.BufferingEnded,     "缓冲结束" },
            { MediaEngineEvent.FrameStepCompleted, "逐帧 (FrameStep) 操作完成" },
            { MediaEngineEvent.NotifyStableState,  "加载算法等待启动 (param1=可等待事件句柄，需 SetEvent; 仅 WAITFORSTABLE_STATE 时)" },
            { MediaEngineEvent.FirstFrameReady,    "首帧已就绪，可渲染" },
            { MediaEngineEvent.Trackschange,       "轨道新增或移除 (Win8.1+)" },
            { MediaEngineEvent.OpmInformation,     "OPM输出保护有新信息 (Win8.1+)" },
            { MediaEngineEvent.ResourceLost,       "某组件流失败 (仅当其他流正常时才触发)" },
            { MediaEngineEvent.DelayloadeventChanged, "延迟加载事件改变 (无官方文档)" },
            { MediaEngineEvent.StreamRenderingerror,  "某组件流渲染失败 (仅当其他流正常时才触发)" },
            { MediaEngineEvent.SupportedRateSChanged, "支持播放速率集合改变 (无官方文档)" },
        };

        /// <summary>
        /// 共享的时间更新事件参数实例。
        /// </summary>
        /// <remarks>
        /// <para>用于 <see cref="MediaEngineEvent.TimeUpdate"/> 类型的时间更新通知。</para>
        /// <para><see cref="Param1"/> 和 <see cref="Param2"/> 均为 0，时间更新本身不携带额外参数。</para>
        /// <para>该实例约定为只读共享对象，内部代码不应修改其属性。</para>
        /// <para>时间更新事件频率较高，事件处理方应根据需要进行节流。</para>
        /// </remarks>
        public static readonly MediaChangedEventArgs TimeUpdateArgs = new MediaChangedEventArgs(MediaEngineEvent.TimeUpdate, 0, 0);

        /// <summary>
        /// MediaEngine 事件类型。
        /// </summary>
        /// <remarks>
        /// <para><see cref="MediaEngineEvent.Error"/> 时，<see cref="Param1"/> 为 <see cref="MediaEngineErr"/>，<see cref="Param2"/> 为 HRESULT。</para>
        /// <para><see cref="MediaEngineEvent.FormatChange"/> 时，<see cref="Param1"/> 为 0 表示视频，1 表示音频。</para>
        /// <para><see cref="MediaEngineEvent.NotifyStableState"/> 时，<see cref="Param1"/> 为可等待事件句柄。</para>
        /// <para>其它大多数事件中，<see cref="Param1"/> 和 <see cref="Param2"/> 可能为 0。</para>
        /// </remarks>
        public MediaEngineEvent EventType { get; internal set; }

        /// <summary>MediaEngine 回调的第一个参数。</summary>
        /// <remarks>具体含义由 <see cref="EventType"/> 决定，并非所有事件都有有效值。</remarks>
        public long Param1 { get; internal set; }

        /// <summary>MediaEngine 回调的第二个参数。</summary>
        /// <remarks>具体含义由 <see cref="EventType"/> 决定。对于 <see cref="MediaEngineEvent.Error"/>，通常表示 HRESULT 错误码。</remarks>
        public int Param2 { get; internal set; }

        /// <summary>当前事件的中文简述。</summary>
        /// <remarks>构造时根据 <see cref="EventDescriptions"/> 或 <see cref="ErrorDescriptions"/> 生成；未知事件可能为 null。</remarks>
        public string Description { get; internal set; }

        /// <summary>
        /// 初始化 <see cref="MediaChangedEventArgs"/> 的新实例。
        /// </summary>
        /// <param name="eventType">MediaEngine 事件类型。</param>
        /// <param name="param1">MediaEngine 回调的第一个参数。</param>
        /// <param name="param2">MediaEngine 回调的第二个参数。</param>
        /// <remarks>
        /// 构造函数会根据事件类型自动填充 <see cref="Description"/>：
        /// <list type="bullet">
        /// <item><description>Error 事件使用 <see cref="ErrorDescriptions"/>。</description></item>
        /// <item><description>其它事件使用 <see cref="EventDescriptions"/>。</description></item>
        /// </list>
        /// </remarks>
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

}
