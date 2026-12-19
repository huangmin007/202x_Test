# MediaEngine / MediaEngineEx API 中文参考（SharpDX.MediaFoundation 4.2.0）

> 本文是 **Media Foundation 的 MediaEngine 周边 API 中文文档/笔记**，描述类型本身的能力，
> 不绑定任何具体项目代码。
>
> 依据（已交叉核对）：
> 1. SharpDX 4.2.0 自带 XML 文档 `packages/SharpDX.MediaFoundation.4.2.0/lib/net45/SharpDX.MediaFoundation.xml`；
> 2. **反射 `SharpDX.MediaFoundation.dll` v4.2.0.0 的实际类型**（成员清单、可见性、get/set、继承关系以此为准）；
> 3. Microsoft Learn 的 `IMFMediaEngine` / `IMFMediaEngineEx` / `MF_MEDIA_ENGINE_EVENT` 等原生文档。
>
> ### ⚠️ 阅读前必知：XML 文档里的 `M:` 条目 ≠ 公开方法
>
> SharpDX 的代码生成把原生 `GetXxx/SetXxx` 方法对包装成了 **C# 属性**，原生的
> `GetXxx`/`SetXxx` 方法本身保留为 **internal**，外部调用不到。所以：
>
> - 判断「某 API 是属性还是方法」**不能只看 XML 文档里的 `<member name="M:...">` 条目**——
>   那只是原生方法映射的注释。`SetTimelineMarkerTimer`、`GetNumberOfStreams`、`SetBalance`
>   等都是 internal，真正公开的是 `TimelineMarkerTimer`、`NumberOfStreams`、`Balance` **属性**。
> - 本文所有「属性 / 方法」的分类、get/set、可见性均以 **反射程序集**为准。
> - 原生接口名以 `IMF` 开头，SharpDX 托管类型名不带 `I`。

---

## 一、类型关系：`MediaEngine` 与 `MediaEngineEx`

反射结果（权威）：

```
MediaEngine           : ComObject                     （public partial class）
MediaEngineEx         : MediaEngine                   （public partial class）
MediaEngine.IsAssignableFrom(MediaEngineEx) == true
```

结论：

- `MediaEngineEx` **继承** `MediaEngine`。它对应原生 `IMFMediaEngineEx`，后者继承 `IMFMediaEngine`；
  SharpDX 用 C# 继承如实反映了这一点。
- 因此 **`MediaEngineEx` 拥有 `MediaEngine` 的全部属性和方法**（第二节「基础」部分 Ex 都能用），
  并**额外**增加第三节「仅 Ex」部分。
- 二者是同一个底层 COM 对象的两个接口视图。SharpDX 里通过
  `mediaEngine.QueryInterface<MediaEngineEx>()` 拿到 Ex；两个托管对象都要 `Dispose()`，
  但 `Shutdown()` 语义上是同一个引擎，调一次即可。

> ⚠️ 版本差异提醒：网上 MSDN 的「IMFMediaEngineEx 方法列表」会混入 Windows Phone 8 的旧接口
> （`AddTearDown`、`AdvancedSeek`、`SetSourceFromStream` 等），**这些在 SharpDX 4.2 桌面版里不存在**。
> 判断「Ex 有没有某 API」请以本文反射清单为准。

---

## 二、基础 API（MediaEngine，Ex 也可用）

### 2.1 创建与平台入口（非实例成员）

| 类型/成员 | 说明 |
|---|---|
| `MediaManager.Startup()` | 初始化 Media Foundation 平台，进程级一次，必须在创建任何 MF 对象前调用。 |
| `MediaManager.Shutdown()` | 进程退出时关闭平台、释放资源。 |
| `MediaEngineClassFactory` | 对应 `IMFMediaEngineClassFactory`，用于创建引擎。 |
| `new MediaEngine(MediaEngineClassFactory factory, MediaEngineAttributes attributes, MediaEngineCreateFlags createFlags, MediaEngineNotifyDelegate playbackCallback)` | 构造函数。attributes 可为 null，createFlags 默认 `None`，playbackCallback 可为 null。内部调用 `factory.CreateInstance(createFlags, attributes, this)`。 |
| `MediaEngineAttributes` | 引擎初始化属性集合，常用键见 2.2。 |
| `MediaEngineCreateFlags` | 创建标志，见「相关枚举」节。 |
| `MediaEngineNotifyDelegate` | 事件回调委托，签名 `(MediaEngineEvent mediaEvent, long param1, int param2)`。 |

三种工作模式（MSDN `CreateInstance` 说明）：

| 模式 | 含义 | 开关 |
|---|---|---|
| Frame-server（帧服务器，**默认**） | 引擎把未压缩视频帧交给应用自行显示；**音频由引擎渲染**。应用调 `OnVideoStreamTick` + `TransferVideoFrame`。 | `MediaEngineCreateFlags.None` |
| Rendering（渲染） | 引擎同时渲染音视频，视频画到应用提供的 HWND / DirectComposition visual。 | 设 `PlaybackHwnd` / `PlaybackVisual` |
| Audio-only（纯音频） | 只渲染音频，无视频。 | `MediaEngineCreateFlags.AudioOnly` |

### 2.2 `MediaEngineAttributes` 常用键（`MediaEngineAttributeKeys`）

| 键 | 说明 |
|---|---|
| `DxgiManager` | 设置 `DXGIDeviceManager`，指定 MF 用哪个 D3D11 设备做硬件解码/处理，帧服务器模式下把帧写进该设备的纹理。**GPU 解码/共享纹理路径必需**。 |
| `VideoOutputFormat` | 帧服务器模式输出像素格式，取 DXGI 格式的整数值（如 `B8G8R8A8_UNorm`）。 |
| `Callback` | 事件回调对象。SharpDX 构造函数内部自动设置，业务代码不用管。 |
| `PlaybackHwnd` / `PlaybackVisual` | 渲染模式才用，指定视频输出的窗口句柄 / DirectComposition visual。 |

### 2.3 属性（反射确认，共 22 个）

#### 只读（只有 get）

| 属性 | 类型 | 中文说明 | 原生方法映射 |
|---|---|---|---|
| `Buffered` | `MediaTimeRange` | 已缓冲的资源时间范围列表（可为空）。 | `GetBuffered` |
| `Duration` | `double` | 媒体时长（秒）。**无数据时返回 `NaN`**，无界时返回无穷大；变化发 `DurationChange`。 | `GetDuration` |
| `Error` | `MediaError` | 最近一次加载错误对象，无错误为 `null`。 | `GetError` |
| `IsEnded` | `RawBool` | 正向播放是否已到末尾。 | `IsEnded` |
| `IsPaused` | `RawBool` | 当前是否暂停。 | `IsPaused` |
| `IsSeeking` | `RawBool` | 是否正在 seek。 | `IsSeeking` |
| `NetworkState` | `short` | 网络状态（`MediaEngineNetwork`）。 | `GetNetworkState` |
| `Played` | `MediaTimeRange` | 已呈现（播放过）的时间范围。 | `GetPlayed` |
| `ReadyState` | `short` | 就绪状态（`MediaEngineReady`），指示当前资源是否可呈现。 | `GetReadyState` |
| `Seekable` | `MediaTimeRange` | 当前可 seek 的时间范围。是否支持 seek 还可查 Ex 的 `ResourceCharacteristics`。 | `GetSeekable` |
| `StartTime` | `double` | 初始播放位置（秒）。 | `GetStartTime` |

#### 只写（只有 set）

| 属性 | 类型 | 中文说明 | 原生方法映射 |
|---|---|---|---|
| `Source` | `string` | 设置媒体资源 URL，等价 HTML5 `src`。**SharpDX 里只有 setter，读当前 URL 请用 `GetCurrentSource()`**。此 URL 优先于 `SourceElements`；设置后调 `Load()`。加载异步：开始 `LoadStart`，成功依次 `LoadedMetadata`→`LoadedData`→`CanPlay`→`CanPlayThrough`，失败 `Error`。 | `SetSource` |
| `SourceElements` | `MediaEngineSrcElements` | 设置媒体源候选列表，引擎逐个尝试直到成功。 | `SetSourceElements` |
| `ErrorCode` | `MediaEngineErr` | 设置当前错误码。 | `SetErrorCode` |

#### 可读可写（get + set）

| 属性 | 类型 | 中文说明 | 原生方法映射 |
|---|---|---|---|
| `AutoPlay` | `RawBool` | 是否 `Load()` 完成后自动播放。 | `Get/SetAutoPlay` |
| `CurrentTime` | `double` | 当前播放位置（**秒**）。**setter 即 seek**：异步，发 `Seeking`→`Seeked`。 | `Get/SetCurrentTime` |
| `DefaultPlaybackRate` | `double` | 默认播放速率（1.0 正常，负值倒放），影响下一次 `Play()`。 | `Get/SetDefaultPlaybackRate` |
| `Loop` | `RawBool` | 是否循环。开启时到末尾跳回开头；**循环开启时不发 `Ended` 事件**。 | `Get/SetLoop` |
| `Muted` | `RawBool` | 静音开关。 | `Get/SetMuted` |
| `PlaybackRate` | `double` | 当前播放速率（1.0 正常，负值倒放）。 | `Get/SetPlaybackRate` |
| `Preload` | `MediaEnginePreload` | 预加载提示标志。 | `Get/SetPreload` |
| `Volume` | `double` | 音量，衰减量表示：`0.0` 静音，`1.0` 满音量。变化发 `VolumeChange`。 | `Get/SetVolume` |

### 2.4 public 方法（反射确认，共 12 个）

> 这 12 个才是真正能从 C# 调用的 `MediaEngine` 方法。原生 `IMFMediaEngine` 的 40+ 个方法中，
> `GetXxx/SetXxx` 对已包装成上面 2.3 的属性（并保留为 internal），其余列在此。

| 方法 | 返回 | 参数 | 中文说明 |
|---|---|---|---|
| `Load()` | void | — | 加载当前媒体源，显式触发资源加载算法。多为重载 `SourceElements` 后调用，或加载新源前先 `Source=...`。异步，事件序列同 `Source`。 |
| `Play()` | void | — | 开始播放，异步：开始发 `Play`，进行中发 `Playing`。 |
| `Pause()` | void | — | 暂停，异步：完成发 `Pause`。 |
| `Shutdown()` | void | — | 关闭引擎、释放其占用资源。 |
| `OnVideoStreamTick(out long pts)` | `bool` | `pts`：帧呈现时间 | **帧服务器专用**。查询是否有新视频帧。`pts` 单位 100ns（MFTIME），秒值 = `pts / 10000000.0`。⚠️ **SharpDX 4.2 的 bool 返回值不可靠**：它判断 `Result.Success`，而 `S_FALSE(1)` 也算成功，无新帧时也可能返回 true；**判新帧应靠 `pts` 是否变化**。元数据就绪前可能抛 `SharpDXException`。另有 internal 的 `OnVideoStreamTick_(out long pts)` 返回原始 `Result`。 |
| `TransferVideoFrame(IUnknown dstSurf, VideoNormalizedRect? src, RawRectangle dst, RawColorBGRA? borderClr)` | void | 见右 | **帧服务器专用**。把当前帧 blit 到 DXGI Surface 或 WIC 位图。引擎自动缩放/letterbox 到目标矩形，空白填 `borderClr`。一般先 `OnVideoStreamTick` 判有新帧再调。 |
| `GetNativeVideoSize(out int cx, out int cy)` | void | 宽、高 | 取按宽高比校正后的视频帧尺寸（像素）。如 720×480 且 PAR 4:3 时返回 640×480。 |
| `GetVideoAspectRatio(out int cx, out int cy)` | void | 比例 x、y | 取图像宽高比（像素宽高比已归一为 1:1）。 |
| `CanPlayType(string type, out MediaEngineCanPlay answer)` | void | MIME 类型（可带 codecs 参数） | 查询播放某类型资源的可能性：`NotSupported`/`Maybe`/`Probably`。 |
| `GetCurrentSource(IntPtr urlOut)` | void | BSTR 输出指针 | 取当前媒体资源 URL，无资源时为空串。调用方须 `SysFreeString`。对应 `currentSrc`。 |
| `HasVideo()` | `RawBool` | — | 当前资源是否含视频流。 |
| `HasAudio()` | `RawBool` | — | 当前资源是否含音频流。 |

**事件**：`PlaybackEvent`（`MediaEngineNotifyDelegate`），见第五节。

---

## 三、仅 MediaEngineEx 的 API

### 3.1 属性（反射确认，共 12 个）

> 注意：XML 文档里的 `SetTimelineMarkerTimer`、`GetNumberOfStreams`、`SetBalance`、
> `SetStereo3DFramePackingMode` 等 `M:` 条目**都是 internal 原生方法映射**，
> 对 C# 使用者而言它们是下面的**属性**，不是公开方法。

| 属性 | 类型 | 读写 | 中文说明 | 原生方法映射 |
|---|---|---|---|---|
| `Balance` | `double` | get/set | 左右声道平衡。`-1` 左满右静，`1` 右满左静，`0` 均衡（默认）。变化发 `BalanceChange`。 | `Get/SetBalance` |
| `TimelineMarkerTimer` | `double` | get/set | 下一个时间线标记的触发时间（秒）；**无标记时 get 返回 `NaN`**。设定标记发 `TimelineMarker` 事件；再次 set 会取消上一个未触发标记，seek 越过标记点则不触发。 | `Get/SetTimelineMarkerTimer` |
| `IsProtected` | `RawBool` | get | 媒体资源是否含受保护内容。 | `IsProtected` |
| `IsStereo3D` | `RawBool` | get | 是否含立体 3D 视频。 | `IsStereo3D` |
| `NumberOfStreams` | `int` | get | 媒体资源中的流数量。 | `GetNumberOfStreams` |
| `ResourceCharacteristics` | `ResourceCharacteristics` | get | 描述媒体资源的标志位（是否可 seek、是否慢速等）。 | `GetResourceCharacteristics` |
| `Stereo3DFramePackingMode` | `MediaEngineS3DPackingMode` | get/set | 3D 视频两视图在帧内的排布（并排 / 上下）。 | `Get/SetStereo3DFramePackingMode` |
| `Stereo3DRenderMode` | `Video3DOutputType` | get/set | 3D 视频的呈现方式。 | `Get/SetStereo3DRenderMode` |
| `VideoSwapchainHandle` | `IntPtr` | get | 无窗口交换链句柄；先 `EnableWindowlessSwapchainMode(true)` 才有效。 | `GetVideoSwapchainHandle` |
| `AudioStreamCategory` | `int` | get/set | 下一次 `SetSource`/`Load` 使用的音频流类别（`AudioStreamCategory` 枚举）。 | `Get/SetAudioStreamCategory` |
| `AudioEndpointRole` | `int` | get/set | 下一次 `SetSource`/`Load` 使用的音频设备终端角色（`ERole` 枚举）。 | `Get/SetAudioEndpointRole` |
| `RealTimeMode` | `RawBool` | get/set | 下一次 `SetSource`/`Load` 使用的实时模式。 | `Get/SetRealTimeMode` |

### 3.2 public 方法（反射确认，共 19 个）

| 方法 | 返回 | 参数 | 中文说明 |
|---|---|---|---|
| `SetSourceFromByteStream(ByteStream byteStream, string url)` | void | 字节流 + URL | 便捷重载，从字节流打开媒体资源（内部转 Unicode 后调另一重载）。 |
| `SetSourceFromByteStream(IByteStream byteStreamRef, IntPtr urlRef)` | void | COM 字节流 + BSTR 指针 | 原始重载。 |
| `GetStatistics(MediaEngineStatistic statisticID, out Variant statisticRef)` | void | 统计项 ID | 取播放统计信息，结果类型随 ID 变化，调用方须 `PropVariantClear`。统计项见枚举节。 |
| `GetPresentationAttribute(Guid guidMFAttribute, out Variant vValueRef)` | void | 属性 GUID | 取表示层属性（Presentation Descriptor Attributes），结果须 `PropVariantClear`。 |
| `GetStreamAttribute(int dwStreamIndex, Guid guidMFAttribute, out Variant vValueRef)` | void | 流索引 + 属性 GUID | 取指定流的属性（Stream/Media Type Attributes），结果须 `PropVariantClear`。 |
| `GetStreamSelection(int dwStreamIndex, out RawBool enabledRef)` | void | 流索引 + 是否选中 | 查询流是否被选中播放。 |
| `SetStreamSelection(int dwStreamIndex, RawBool enabled)` | void | 流索引 + 是否选中 | 选中/取消选中某流（如切换音轨、字幕轨）。 |
| `ApplyStreamSelections()` | void | — | 应用此前 `SetStreamSelection` 的更改。 |
| `FrameStep(RawBool forward)` | void | 前进/后退 | 单帧步进，异步；完成发 `FrameStepCompleted` 并进入暂停。步进方向与当前播放方向无关。 |
| `IsPlaybackRateSupported(double rate)` | `RawBool` | 速率 | 查询是否支持指定播放速率；结果随媒体而变（有的格式不支持倒放）。 |
| `SetCurrentTimeEx(double seekTime, MediaEngineSeekMode seekMode)` | void | 时间（秒）+ seek 模式 | 按指定 seek 模式定位（精确/非精确）。 |
| `InsertVideoEffect(IUnknown effectRef, RawBool fOptional)` | void | MFT/Activate + 是否可选 | 插入视频效果；**下一次加载资源时生效**。可选效果添加失败被忽略，必选效果失败则播放报错；超额返回 `InvalidRequest`。 |
| `InsertAudioEffect(IUnknown effectRef, RawBool fOptional)` | void | 同上 | 插入音频效果，规则同上。 |
| `RemoveAllEffects()` | void | — | 移除所有已插入的音视频效果。 |
| `CancelTimelineMarkerTimer()` | void | — | 取消下一个待触发标记（**设置标记用 `TimelineMarkerTimer` 属性**）。 |
| `UpdateVideoStream(VideoNormalizedRect? src, RawRectangle? dst, RawColorBGRA? borderClr)` | void | 源/目标矩形 + 边框色 | **仅 rendering 模式有效**：重定位视频、更新边框色或重绘当前帧；全 null 表示重绘最近一帧。**帧服务器模式下无效果**。 |
| `EnableWindowlessSwapchainMode(RawBool fEnable)` | void | 是否启用 | 启用/禁用无窗口交换链模式，配合 `VideoSwapchainHandle` + DirectComposition 呈现。 |
| `EnableHorizontalMirrorMode(RawBool fEnable)` | void | 是否启用 | 启用/禁用视频水平镜像。 |
| `EnableTimeUpdateTimer(RawBool fEnableTimer)` | void | 是否启用 | 启用/禁用时间更新计时器（影响 `TimeUpdate` 事件频率）。 |

---

## 四、事件：`MediaEngineEvent` 与参数 `param1`/`param2`

### 4.1 回调签名

```csharp
public delegate void MediaEngineNotifyDelegate(MediaEngineEvent mediaEvent, long param1, int param2);
```

- `mediaEvent`：事件码。小于 1000 的值对应 HTML5 media element 事件。
- `param1`、`param2`：事件附参，**含义随事件而变**；未列出参数的事件应忽略它们。
- `param2` 是 **`int` 数值**（原生 HRESULT 错误码，可能 0），不是 `Result` 类型；
  要当 `Result` 用须 `new Result(param2)`（`Result` 是 struct，有 `int`/`uint` 两个构造）。
  `Error` 事件里 `param1` 才是 `MediaEngineErr` 枚举，`param2` 才是 HRESULT（常为负数，如
  `E_FAIL=0x80004005` → `-2147467259`，打印用 `X8` 或 `hr.Code` 更直观）。
- 回调在 **MF 内部线程**触发，不是 UI 线程；要更新 UI 必须自行切回 UI 线程。
- `TimeUpdate` 每秒触发数十次，日志处理时通常直接过滤。

### 4.2 事件全表与参数含义

| 事件 | 中文含义 | param1 | param2 |
|---|---|---|---|
| `LoadStart` | 开始加载源（`Load()`） | — | — |
| `Progress` | 正在加载源 | — | — |
| `Suspend` | 挂起加载操作 | — | — |
| `Abort` | 取消进行中的加载 | — | — |
| `Error` | 发生错误 | `MediaEngineErr` 枚举值 | HRESULT 数值（`int`），或 0 |
| `Emptied` | 切换到 `NETWORK_EMPTY`（`Load()` 或出错时） | — | — |
| `Stalled` | 加载停滞、等待数据 | — | — |
| `Play` | 正在切换到播放状态 | — | — |
| `Pause` | 已暂停 | — | — |
| `LoadedMetadata` | 已加载足够数据，可确定时长与尺寸 | — | — |
| `LoadedData` | 已加载足够数据，可呈现内容（如首帧） | — | — |
| `Waiting` | 下一帧不可用，播放暂停等待 | — | — |
| `Playing` | 播放已开始 | — | — |
| `CanPlay` | 可开始播放，但可能需缓冲 | — | — |
| `CanPlayThrough` | 估计可播到结尾而无需缓冲 | — | — |
| `Seeking` | 开始 seek | — | — |
| `Seeked` | seek 完成 | — | — |
| `TimeUpdate` | 播放位置变化 | — | — |
| `Ended` | 播放到末尾；**`Loop == true` 时不发** | — | — |
| `RateChange` | 播放速率变化 | — | — |
| `DurationChange` | 时长变化 | — | — |
| `VolumeChange` | 音量变化 | — | — |
| `FormatChange` | 输出格式变化 | 0=视频，1=音频 | 0 |
| `PurgeQueuedEvents` | 引擎清空了挂起事件队列 | — | — |
| `TimelineMarker` | 到达时间线标记（设置 `TimelineMarkerTimer` 属性） | — | — |
| `BalanceChange` | 声道平衡变化（`Balance` 属性） | — | — |
| `DownloadComplete` | 源数据下载完成 | — | — |
| `BufferingStarted` | 开始缓冲 | — | — |
| `BufferingEnded` | 停止缓冲 | — | — |
| `FrameStepCompleted` | `FrameStep()` 完成 | — | — |
| `NotifyStableState` | Load 算法等待启动（需 `WaitForStableState` 标志） | 可等待事件的 `HANDLE` | 0 |
| `FirstFrameReady` | 首帧就绪，可呈现 | — | — |
| `Trackschange` | 新增/移除轨道（Win8.1+，注意 SharpDX 里是小写 c） | — | — |
| `OpmInformation` | OPM（输出保护管理）有新信息（Win8.1+） | — | — |

---

## 五、相关枚举

| 枚举 | 成员与含义 |
|---|---|
| `MediaEngineCreateFlags` | `None`(0，帧服务器默认)、`AudioOnly`(纯音频)、`WaitForStableState`(Load 前发 `NotifyStableState` 并等待应用 SetEvent)、`ForceMute`(强制静音)、`RealTimeMode`(实时模式)、`DisableLocalPlugins`(禁用本地插件)、`CreateFlagsMask`(掩码)。 |
| `MediaEngineErr` | `Noerror`、`Aborted`（用户中止获取）、`Network`（网络错误）、`Decode`（解码错误）、`SourceNotSupported`（资源不支持）、`Encrypted`（加密相关，Win8.1+）。>0 的值对应 HTML5 `MediaError`。 |
| `MediaEngineEvent` | 见第四节事件全表。 |
| `MediaEngineCanPlay` | `NotSupported`（不能播放）、`Maybe`（可能）、`Probably`（很可能）。 |
| `MediaEngineNetwork` | `Empty`、`Idle`、`Loading`、`NoSource`。对应 HTML5 `networkState`。 |
| `MediaEngineReady` | `HaveNothing`（无数据）、`HaveMetadata`（有元数据含时长/尺寸）、`HaveCurrentData`（当前位置有数据但不足以播放/seek）、`HaveFutureData`（有足够数据做少量播放/seek）、`HaveEnoughData`（数据足够按当前速率播放）。 |
| `MediaEnginePreload` | `Missing`、`Empty`、`None`、`Metadata`、`Automatic`。 |
| `MediaEngineStatistic` | `FramesRendered`（已呈现帧数）、`FramesDropped`（丢帧数）、`BytesDownloaded`（下载字节数）、`BufferProgress`（缓冲进度）、`FramesPerSecond`（帧率）、`PlaybackJitter`（播放抖动）、`FramesCorrupted`（损坏帧数）、`TotalFrameDelay`（总帧延迟）。配合 `Ex.GetStatistics()` 使用。 |
| `MediaEngineS3DPackingMode` | `None`、`SideBySide`、`TopBottom`。 |
| `MediaEngineSeekMode`（Ex `SetCurrentTimeEx`） | seek 模式（精确/非精确）。 |

---

## 六、帧服务器模式关键注意事项

1. **判帧只认 pts**：`OnVideoStreamTick` 的 `bool` 返回值在 SharpDX 4.2 里不可信（S_FALSE 也返回 true），
   用 `pts` 是否变化来判断新帧。
2. **目标纹理要求**：`TransferVideoFrame` 的目标必须是带 KMT 共享句柄的纹理
   （D3D11 `ResourceOptionFlags.Shared`），且要传从纹理 `QueryInterface` 出的 **DXGI Surface**，
   不是 `Texture2D` 本身；否则白屏或 `E_INVALIDARG`。
3. **写完要 Flush**：MF 用自己的 D3D11 上下文写入，之后在对应上下文补一次 `Flush()`，
   其他 API/设备才能读到最新帧。
4. **时间单位**：`CurrentTime`/`Duration`/`PlaybackRate` 用秒；`OnVideoStreamTick` 的 `pts` 用 100ns。
5. **NaN 防护**：`Duration` 无数据时是 `NaN`，`TimelineMarkerTimer` 无标记时也是 `NaN`，写入 UI 前要过滤。
6. **线程与生命周期**：事件回调在 MF 线程；`Shutdown()` 后再 `Dispose()`；渲染线程停止后再释放引擎与设备。
7. **硬解判定**：`DxgiManager` 设置成功不代表一定走硬件解码；判定要看 GPU Engine 计数器 `engtype_videodecode > 0`。

---

## 七、参考

- SharpDX 4.2.0 API 文档：`packages/SharpDX.MediaFoundation.4.2.0/lib/net45/SharpDX.MediaFoundation.xml`
- SharpDX 源码：<https://github.com/sharpdx/SharpDX>（`Source/SharpDX.MediaFoundation/`）
- Microsoft Learn：`IMFMediaEngine` / `IMFMediaEngineEx` / `MF_MEDIA_ENGINE_EVENT` / `MF_MEDIA_ENGINE_ERR`
  <https://learn.microsoft.com/zh-cn/windows/win32/api/mfmediaengine/>
