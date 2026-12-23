# SourceReader API 中文参考（SharpDX.MediaFoundation 4.2.0）

> 本文是 **Media Foundation 的 SourceReader（源读取器）周边 API 中文文档/笔记**，
> 描述类型本身的能力，不绑定任何具体项目代码。风格与 `Media/Note.MediaEngine.md` 一致。
>
> 依据（已交叉核对）：
> 1. SharpDX 4.2.0 自带 XML 文档 `packages/SharpDX.MediaFoundation.4.2.0/lib/net45/SharpDX.MediaFoundation.xml`；
> 2. **反射 `SharpDX.MediaFoundation.dll` v4.2.0.0 的实际类型**（成员清单、可见性、构造函数、返回类型以此为准）；
> 3. Microsoft Learn 的 `IMFSourceReader` / `IMFSourceReaderEx` / `IMFSourceReaderCallback` 原生文档。
>
> ### ⚠️ 阅读前必知
>
> - 与 `MediaEngine` 不同，`SourceReader` **几乎没有 C# 属性**，绝大多数能力都以 **public 方法**暴露。
>   反射确认 `SourceReader` / `SourceReaderEx` 的公开属性数为 **0**。
> - SharpDX 把原生 `IMFSourceReader::ReadSample` 的 `[out]` 参数 `ppSample` 改成了**返回值**
>   （`Sample ReadSample(...)`），其余 `[out]` 参数保留为 `out`。
> - 原生接口名以 `IMF` 开头，SharpDX 托管类型名不带 `I`；`SourceReader` 对应 `IMFSourceReader`。

---

## 一、类型关系

反射结果（权威）：

```
SharpDX.MediaFoundation.SourceReader    : ComObject
SharpDX.MediaFoundation.SourceReaderEx  : SourceReader
SharpDX.MediaFoundation.SourceReaderCallback     : ComObject   （异步回调接口）
SharpDX.MediaFoundation.SourceReaderCallback2    : SourceReaderCallback
```

- `SourceReaderEx` **继承** `SourceReader`，对应原生 `IMFSourceReaderEx`（Win8+ 扩展），
  增加 Transform（MFT）管理、原生媒体类型设置等能力。
- `SourceReader` 对应 `IMFSourceReader`：从媒体源拉取样本，并控制流选择、媒体类型、定位、刷新、查询底层接口。
- 与 `MediaEngine` 的定位差异：
  - `MediaEngine` 是「播放引擎」——自带音视频同步、音频渲染，帧服务器模式下应用只管显示。
  - `SourceReader` 是「解码读取器」——只负责拉样本，**不做呈现、不做同步**；播放节流、音画同步、
    YUV→RGB 转换（除非开 `EnableVideoProcessing`）都要应用自己处理。

---

## 二、创建与平台入口

### 2.1 平台初始化

| 成员 | 说明 |
|---|---|
| `MediaManager.Startup()` | 初始化 MF 平台，进程级一次。（等价原生 `MFStartup`；XML 文档里也写 `MediaFactory.Startup`） |
| `MediaManager.Shutdown()` | 进程退出时关闭平台。 |
| COM 初始化 | 原生要求先 `CoInitialize(Ex)`；WPF/STA 线程通常已初始化，一般无需手动调。 |

### 2.2 构造函数（反射确认，6 个）

| 构造函数 | 说明 |
|---|---|
| `SourceReader(string url, MediaAttributes attributes)` | 从 URL 创建（`MFCreateSourceReaderFromURL`）。最常用。 |
| `SourceReader(byte[] buffer, MediaAttributes attributes)` | 从内存字节流创建（`MFCreateSourceReaderFromByteStream`）。 |
| `SourceReader(Stream buffer, MediaAttributes attributes)` | 从 .NET `Stream` 创建（SharpDX 内部包成字节流）。 |
| `SourceReader(MediaSource source, MediaAttributes attributes)` | 从已有 `MediaSource` 创建（`MFCreateSourceReaderFromMediaSource`）。 |
| `SourceReader(ComStream comStream, MediaAttributes attributes)` | 从 COM `IStream` 创建。 |
| `SourceReader(IntPtr nativePtr)` | 从原生 `IMFSourceReader*` 指针包装（用于回调/互操作）。 |

`attributes` 可为 `null`。创建后要先用 `SetStreamSelection` 选流、`SetCurrentMediaType` 定输出格式，再 `ReadSample`。

### 2.3 `SourceReaderAttributeKeys` 常用键

| 键 | 原生键 | 说明 |
|---|---|---|
| `AsyncCallback` | `MF_SOURCE_READER_ASYNC_CALLBACK` | 设置 `SourceReaderCallback`，使 `ReadSample`/`Flush` 变异步。 |
| `D3DManager` | `MF_SOURCE_READER_D3D_MANAGER` | 设置 `DXGIDeviceManager`，**开启 DXVA 硬件解码的开关**。 |
| `DisableDxva` | `MF_SOURCE_READER_DISABLE_DXVA` | 禁用 DXVA。默认 FALSE；显式设 0 表示启用。 |
| `EnableVideoProcessing` | `MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING` | TRUE 时 Source Reader 把 YUV 转 RGB32，但**该转换未针对实时播放优化**（高级 GPU 场景一般关掉，自己用 VideoProcessor）。 |
| `EnableAdvancedVideoProcessing` | `MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING` | 高级视频处理（Win8+）。 |
| `EnableTranscodeOnlyTransforms` | `MF_SOURCE_READER_ENABLE_TRANSCODE_ONLY_TRANSFORMS` | 仅使用转码用途的 MFT。 |
| `DisableCameraPlugins` | `MF_SOURCE_READER_DISABLE_CAMERA_PLUGINS` | 禁用摄像头插件。 |
| `DisconnectMediasourceOnShutdown` | `MF_SOURCE_READER_DISCONNECT_MEDIASOURCE_ON_SHUTDOWN` | TRUE 时释放 reader 不自动 Shutdown 底层 MediaSource，由应用负责。 |
| `MediaSourceCharacteristics` | `MF_SOURCE_READER_MEDIASOURCE_CHARACTERISTICS` | 读取媒体源能力标志。 |
| `MediaSourceConfig` | `MF_SOURCE_READER_MEDIASOURCE_CONFIG` | 媒体源配置。 |

> 注意：`SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms` 只管硬件 MFT，**不影响 DXVA**；
> DXVA 开关是 `D3DManager` + `DisableDxva=0`。

---

## 三、SourceReader public 方法（反射确认，共 15 个签名 / 10 类方法）

> 每个方法多数有 `int` 与 `SourceReaderIndex` 两个重载（后者是强类型枚举，语义相同）。下表单列重载。

### 3.1 流选择与媒体类型

| 方法 | 返回 | 参数 | 中文说明 |
|---|---|---|---|
| `GetStreamSelection(int dwStreamIndex, out RawBool fSelected)` | void | 流索引 | 查询某流是否被选中。 |
| `SetStreamSelection(int / SourceReaderIndex, RawBool fSelected)` | void | 流索引 + 是否选中 | 选中/取消流。取消后该流不再产生数据，`ReadSample` 会返回 `MF_E_INVALIDREQUEST`。取消不用的流可避免未读数据队列无限增长吃内存。 |
| `GetNativeMediaType(int / SourceReaderIndex, int dwMediaTypeIndex)` | `MediaType` | 流索引 + 类型序号 | 取媒体源**原生支持**的格式。用 `dwMediaTypeIndex` 从 0 递增枚举所有格式；文件源通常每流一种，采集设备可能多种。返回的是副本，可安全修改。 |
| `GetCurrentMediaType(int / SourceReaderIndex)` | `MediaType` | 流索引 | 取当前流的媒体类型（即 Source Reader 输出格式）。 |
| `SetCurrentMediaType(int / SourceReaderIndex, MediaType mediaType)` | void | 流索引 + 媒体类型 | 设置流的输出媒体类型。可设为原生类型之一，或（原生为压缩格式时）指定对应的未压缩格式让 SR 找解码器。不支持音频重采样。失败码：`MF_E_INVALIDMEDIATYPE`/`MF_E_INVALIDREQUEST`/`MF_E_TOPO_CODEC_NOT_FOUND` 等。 |

### 3.2 读取样本（核心）

| 方法 | 返回 | 参数 | 中文说明 |
|---|---|---|---|
| `ReadSample(int / SourceReaderIndex dwStreamIndex, SourceReaderControlFlags dwControlFlags, out int dwActualStreamIndex, out SourceReaderFlags dwStreamFlags, out long llTimestamp)` | `Sample` | 见右 | **核心方法**。从媒体源读下一个样本。SharpDX 把原生 `[out] ppSample` 改成**返回值**（无样本时为 `null`），其余 `[out]` 保留。`llTimestamp` 为样本时间戳（**100ns 单位**）。流索引可选 `AnyStream`（取任意流下一帧）。未选中的流返回 `MF_E_INVALIDREQUEST`。 |

`ReadSample` 的两种模式（XML 文档要点）：

- **同步模式**（未设 `AsyncCallback`）：方法阻塞直到下一帧可用；`dwStreamFlags`/`sample` 不能为 null。
- **异步模式**（设了 `AsyncCallback`）：所有 `out` 参数必须为 null，方法立即返回，完成时回调
  `SourceReaderCallback.OnReadSample(...)`。错误可能同步或异步出现，返回值与回调的 `hrStatus` 都要检查。
- `sample` 可能为 `null` 但方法仍成功：`dwStreamFlags` 带 `Endofstream`（流结束）或 `StreamTick`（流间隙）时。

### 3.3 定位与刷新

| 方法 | 返回 | 参数 | 中文说明 |
|---|---|---|---|
| `SetCurrentPosition(long position)` | void | 位置（**100ns 单位**） | seek 到新位置。**不保证精确**——视频通常跳到目标前最近关键帧；seek 后应继续 `ReadSample` 推进到目标位置。 |
| `Flush(int / SourceReaderIndex dwStreamIndex)` | void | 流索引 | 丢弃排队样本、取消挂起请求。异步模式下完成回调 `OnFlush`；flush 挂起期间 `ReadSample` 返回 `MF_E_NOTACCEPTING`。 |

### 3.4 查询底层接口与属性

| 方法 | 返回 | 参数 | 中文说明 |
|---|---|---|---|
| `GetServiceForStream(int / SourceReaderIndex, Guid guidService, Guid riid)` | `IntPtr` | 流索引 + 服务 GUID + 接口 IID | 从底层媒体源或解码器查询接口（如 DXVA 的 `IDirect3DSurface9`、`IMFDXGIBuffer`）。**IID 必须从 SharpDX 类型元数据取**（`Utilities.GetGuidFromType(typeof(Surface))`），不要硬编码。 |
| `GetPresentationAttribute(int / SourceReaderIndex, Guid guidAttribute)` | `Variant` | 流索引 + 属性 GUID | 从底层媒体源取表示层属性，如时长（`PresentationDescriptionAttributeKeys.Duration`）。 |
| `GetPresentationAttribute<T>(SourceReaderIndex, MediaAttributeKey<T>)` | `T` | 强类型键 | 泛型重载，直接返回强类型值。 |

---

## 四、SourceReaderEx public 方法（反射确认，4 个）

`SourceReaderEx : SourceReader`，对应 `IMFSourceReaderEx`（Win8+）。只有 1 个 `IntPtr nativePtr` 构造。

| 方法 | 返回 | 参数 | 中文说明 |
|---|---|---|---|
| `SetNativeMediaType(int dwStreamIndex, MediaType mediaType, out int dwStreamFlags)` | void | 流索引 + 媒体类型 + 标志 | 设置流的**原生**媒体类型，返回 `SourceReaderFlags`。 |
| `AddTransformForStream(int dwStreamIndex, IUnknown transformOrActivate)` | void | 流索引 + MFT 或 Activate | 为该流插入一个变换（MFT）。 |
| `GetTransformForStream(int dwStreamIndex, int dwTransformIndex, out Guid guidCategory, out Transform transform)` | void | 流索引 + 变换序号 | 查询已插入的变换。 |
| `RemoveAllTransformsForStream(int dwStreamIndex)` | void | 流索引 | 移除该流所有变换。 |

---

## 五、异步回调：`SourceReaderCallback`

通过 `SourceReaderAttributeKeys.AsyncCallback` 设置后，`ReadSample`/`Flush` 变异步。
`SourceReaderCallback : ComObject`，`SourceReaderCallback2 : SourceReaderCallback`。

| 回调方法 | 参数 | 中文说明 |
|---|---|---|
| `OnReadSample(Result hrStatus, int dwStreamIndex, int dwStreamFlags, long llTimestamp, Sample sample)` | 状态码、流索引、流标志、时间戳(100ns)、样本 | `ReadSample` 完成时调用。`sample` 可能为 null（流结束/间隙）。`hrStatus` 与同步返回值都要检查。 |
| `OnFlush(int dwStreamIndex)` | 流索引 | `Flush` 完成时调用。 |
| `OnEvent(int dwStreamIndex, MediaEvent event)` | 流索引 + 事件 | 收到底层媒体源的某些事件时调用（BufferingStarted/Stopped、ConnectStart/End、SourceCharacteristicsChanged、SourceMetadataChanged 等）。流事件时索引为流号，源事件时为 `MediaSource`。 |

> 三个回调都返回 `Result`，但**当前 Source Reader 忽略其返回值**。回调在 MF 工作线程触发，
> 更新 UI 必须切回 UI 线程。

---

## 六、相关枚举

| 枚举 | 成员与含义 |
|---|---|
| `SourceReaderIndex` | `InvalidStreamIndex`(非法)、`AllStreams`(=`AnyStream`，所有流)、`AnyStream`(任意流，取下一可用样本)、`FirstAudioStream`(第一个音频流)、`FirstVideoStream`(第一个视频流)、`MediaSource`(表示媒体源本身，用于 `GetPresentationAttribute`/`OnEvent`)。底层值：`0~0xFFFFFFFB` 为从 0 起的流索引，`0xFFFFFFFC`=FirstVideo，`0xFFFFFFFD`=FirstAudio，`0xFFFFFFFE`=AllStreams。 |
| `SourceReaderControlFlags` | `None`、`ControlfDrain`（`MF_SOURCE_READER_CONTROLF_DRAIN`，排空/耗尽流）。 |
| `SourceReaderFlags` | `Error`、`Endofstream`（流结束，sample=null）、`Newstream`、`Nativemediatypechanged`、`Currentmediatypechanged`、`StreamTick`（流间隙，sample=null，时间戳指示间隙位置）、`AllEffectsremoved`、`None`。 |
| `SourceReaderAttributeKeys` | 见 2.3。 |

---

## 七、典型使用流程与注意事项

### 7.1 同步解码一帧的骨架（DXVA2 → D3D9 Surface）

```csharp
using (var attrs = new MediaAttributes())
{
    attrs.Set(SourceReaderAttributeKeys.D3DManager, deviceManager); // 开 DXVA
    attrs.Set(SourceReaderAttributeKeys.DisableDxva, 0);
    using (var reader = new SourceReader(url, attrs))
    {
        // 选视频流；不用的流取消，避免内存增长
        reader.SetStreamSelection(SourceReaderIndex.AllStreams, false);
        reader.SetStreamSelection(SourceReaderIndex.FirstVideoStream, true);

        // 指定未压缩输出格式（NV12），不要写 FrameSize，读回协商后的尺寸
        using (var mt = new MediaType())
        {
            mt.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video);
            mt.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12);
            reader.SetCurrentMediaType(SourceReaderIndex.FirstVideoStream, mt);
        }
        using (var current = reader.GetCurrentMediaType(SourceReaderIndex.FirstVideoStream))
        {
            long frameSize = current.Get(MediaTypeAttributeKeys.FrameSize);
            int width = (int)(frameSize >> 32), height = (int)(frameSize & 0xFFFFFFFF);
        }

        // 拉帧
        int actual; SourceReaderFlags flags; long pts;
        using (Sample sample = reader.ReadSample(SourceReaderIndex.FirstVideoStream,
            SourceReaderControlFlags.None, out actual, out flags, out pts))
        {
            if (sample != null && !flags.HasFlag(SourceReaderFlags.Endofstream))
            {
                using (var buffer = sample.GetBufferByIndex(0))
                {
                    // 从 buffer 取 DXVA2 surface（不能直接在 IMFSample 上 GetService）
                    IntPtr ptr;
                    MediaFactory.GetService(buffer, MediaServiceKeys.Buffer,
                        Utilities.GetGuidFromType(typeof(Surface)), out ptr);
                }
            }
        }
    }
}
```

### 7.2 关键注意事项

1. **平台初始化**：`MediaManager.Startup()` / `Shutdown()` 进程级配对；创建 reader 前先初始化。
2. **DXVA 开关**：`D3DManager` + `DisableDxva=0`；`ReadwriteEnableHardwareTransforms` 不影响 DXVA。
3. **IID 从类型元数据取**：`Utilities.GetGuidFromType(typeof(Surface))`，硬编码写错会导致 `GetService` 恒 `E_NOINTERFACE`，极易误判成"不支持硬解"。
4. **从 buffer 取服务**：`MediaFactory.GetService(sample.GetBufferByIndex(0), MediaServiceKeys.Buffer, ...)`，不要在 `IMFSample` 上取。
5. **媒体类型**：只设 `MajorType + Subtype`，**不设 FrameSize**，再 `GetCurrentMediaType` 读回协商尺寸。
6. **播放节流**：SourceReader 对文件源会尽快返回 sample，必须按时间戳（100ns）节流，否则全速解码、CPU 爆高、播放过快。
7. **时间单位**：`ReadSample` 的 `llTimestamp`、`SetCurrentPosition` 的 `position` 都是 **100ns**；秒值 = 值 / 10,000,000。
8. **样本判空**：`ReadSample` 返回的 `sample` 可能为 null（流结束/间隙），用 `SourceReaderFlags` 区分；用 `using` 释放。
9. **硬解判定**：`GetService` 成功只说明 surface 由 D3D 分配，不代表主体解码在 GPU；唯一可靠指标是 GPU Engine 计数器 `engtype_videodecode > 0`。
10. **H264 vs H265**：H264 4K 走 D3D9 DXVA2 可全 GPU；H265/HEVC 4K 必须走 D3D11VA（`SourceReaderEx` + `DXGIDeviceManager` + VideoProcessor），DXVA2 路径会软解。详见 `docs/MediaFoundation_GPU解码渲染_实践笔记.md`。

---

## 八、SourceResolver（源解析器）

`SharpDX.MediaFoundation.SourceResolver : ComObject`，对应原生 **`IMFSourceResolver`**。
作用是把一个 URL / 字节流**解析**成媒体源（`MediaSource`）或字节流（`ByteStream`）对象，
通常用它来显式创建 `MediaSource`。

### 8.1 构造

反射确认两个构造函数：

| 构造 | 说明 |
|---|---|
| `SourceResolver()` | 无参，内部调用 `MFCreateSourceResolver`，最常用。 |
| `SourceResolver(IntPtr nativePtr)` | 包装已有原生 `IMFSourceResolver*`。 |

### 8.2 public 方法（反射确认，共 11 个）

| 方法 | 返回 | 参数 | 中文说明 |
|---|---|---|---|
| `CreateObjectFromURL(string url, SourceResolverFlags flags, out ObjectType objectType)` | `IUnknown` | URL + 标志 + 对象类型 | 同步从 URL/路径创建对象；最常用。设 `flags = MediaSource` 得到媒体源，再把返回的 `IUnknown` 转成 `MediaSource`（见 8.3）。 |
| `CreateObjectFromURL(string url, SourceResolverFlags flags, ComObject propertyStore, out ObjectType objectType)` | `IUnknown` | 带属性存储 | 重载。 |
| `CreateObjectFromStream(ByteStream stream, string url, SourceResolverFlags flags, out ObjectType objectType)` | `IUnknown` | 字节流 + URL + 标志 | 同步从字节流创建（另有省略 propertyStore / objectType 的重载）。 |
| `CreateObjectFromByteStream(IByteStream byteStream, string url, int flags, ComObject props, out ObjectType objectType, out IUnknown objectOut)` | void | 原始签名 | 对应 `IMFSourceResolver::CreateObjectFromByteStream`。 |
| `BeginCreateObjectFromURL(...)` / `EndCreateObjectFromURL(AsyncResult, out ObjectType, out IUnknown)` | void | 异步版 | `CreateObjectFromURL` 的异步形式。 |
| `BeginCreateObjectFromByteStream(...)` / `EndCreateObjectFromByteStream(AsyncResult, out ObjectType, out IUnknown)` | void | 异步版 | 字节流异步形式。 |
| `CancelObjectCreation(IUnknown cancelCookie)` | void | 取消令牌 | 取消异步创建。 |

### 8.3 示例：从 URL 创建 MediaSource

> ⚠️ `CreateObjectFromURL` 返回的是 **`SharpDX.IUnknown`**，不是 `ComObject`。
> `IUnknown` 上只有 `Result QueryInterface(ref Guid guid, out IntPtr comObject)`、
> `AddReference()`、`Release()`，**没有**泛型 `QueryInterface<T>()` 实例方法
> （泛型版是 `ComObject` 的静态方法 `ComObject.QueryInterface<T>(object)` / `As<T>(IntPtr)`）。

```csharp
MediaManager.Startup();

using (var resolver = new SourceResolver())
{
    ObjectType objectType;
    IUnknown obj = resolver.CreateObjectFromURL(
        @"C:\video.mp4", SourceResolverFlags.MediaSource, out objectType);
    try
    {
        // 方式一：IUnknown.QueryInterface(ref Guid, out IntPtr) + ComObject.As<T>(IntPtr)
        Guid iid = Utilities.GetGuidFromType(typeof(MediaSource));
        IntPtr ptr;
        Result hr = obj.QueryInterface(ref iid, out ptr);   // 检查 hr.Success
        using (var source = ComObject.As<MediaSource>(ptr)) // 或 new MediaSource(ptr)
        {
            // 可传给 new SourceReader(source, attrs)，或手动搭拓扑
        }
    }
    finally
    {
        obj.Release();
    }
}
```

也可直接用 `ComObject` 的静态封装（内部同样是 `QueryInterface(ref Guid, out IntPtr)`）：

```csharp
using (var source = ComObject.QueryInterface<MediaSource>(obj)) { /* ... */ }
```

> 注意：如果只是解码播放，通常不必手动用 `SourceResolver`——`new SourceReader(url, attrs)` 内部
> 已经调用它解析了源。只有需要复用同一个源、自定义源、或手动搭 Topology 时才显式创建。

### 8.4 相关枚举

| 枚举 | 成员与含义 |
|---|---|
| `SourceResolverFlags` | `None`(0)、`MediaSource`(1，解析为媒体源)、`ByteStream`(2，解析为字节流)、`ContentDoesNotHaveToMatchExtensionOrMimeType`(16)、`KeepByteStreamAliveOnFail`(32)、`DisableLocalPlugins`(64)、`Read`(65536)、`Write`(131072) 等。 |
| `ObjectType` | `MediaSource`(0)、`ByteStream`(1)、`Invalid`(2)。对应原生 `MF_OBJECT_TYPE`。 |

---

## 九、MediaSource（媒体源）

`SharpDX.MediaFoundation.MediaSource : MediaEventGenerator : ComObject`，对应原生 **`IMFMediaSource`**。
代表一个**能产生媒体数据的对象**：视频/音频文件、网络流、摄像头/麦克风等硬件设备。
内部含一个或多个**流（stream）**，每个流提供一种类型的数据（音频/视频）。
因继承 `MediaEventGenerator`，还能收媒体事件（`GetEvent`/`BeginGetEvent`/`EndGetEvent`）。

Win8+ 扩展：`MediaSourceEx : MediaSource`（`GetStreamAttributes`）、`MediaSource2 : MediaSourceEx`（`SetMediaType`）。

### 9.1 public 方法（反射确认，共 5 个）

| 方法 | 返回 | 参数 | 中文说明 |
|---|---|---|---|
| `CreatePresentationDescriptor(out PresentationDescriptor)` | void | 演示描述符 | 取媒体源的演示描述符副本，用于选择流、了解内容信息。 |
| `Start(PresentationDescriptor, Guid?, Variant?)` | void | 描述符 + 时间格式 + 起始位置 | 按指定位置启动 / seek / 重启媒体源。 |
| `Pause()` | void | — | 暂停所有活动流。 |
| `Stop()` | void | — | 停止所有活动流。 |
| `Shutdown()` | void | — | 关闭媒体源、释放资源。 |

### 9.2 属性（反射确认，1 个）

| 属性 | 类型 | 读写 | 说明 |
|---|---|---|---|
| `Characteristics` | `int` | get | 媒体源特征标志（`MediaSourceCharacteristics`），对应原生 `GetCharacteristics`。 |

### 9.3 创建方式

**不要直接 new**（`MediaSource` 只有 `IntPtr nativePtr` 构造，用于包装已有原生指针）。
通过上一节的 `SourceResolver` 解析：

```csharp
var resolver = new SourceResolver();
ObjectType objectType;
IUnknown obj = resolver.CreateObjectFromURL(url, SourceResolverFlags.MediaSource, out objectType);
// CreateObjectFromURL 返回 IUnknown，只能 QueryInterface(ref Guid, out IntPtr)
using (var source = ComObject.QueryInterface<MediaSource>(obj))  // 详见 8.3
{
    // 用完 source.Shutdown();
}
obj.Release();
```

也可把 `MediaSource` 传给 `new SourceReader(MediaSource source, MediaAttributes attributes)` 复用同一个源。

### 9.4 `MediaSourceCharacteristics` 枚举

| 成员 | 值 | 含义 |
|---|---|---|
| `IsLive` | 1 | 实时源（如直播/采集设备） |
| `CanSeek` | 2 | 支持 seek |
| `CanPause` | 4 | 支持暂停 |
| `HasSlowSeek` | 8 | seek 较慢 |
| `HasMultiplePresentations` | 16 | 有多个 presentation |
| `CanSkipforward` | 32 | 支持快进 |
| `CanSkipbackward` | 64 | 支持快退 |
| `DoesNotUseNetwork` | 128 | 不使用网络 |

### 9.5 注意事项

- **与 SourceReader 配合时**：使用 SourceReader 期间**不要在 MediaSource 上自行调用**
  `Start`/`Pause`/`Stop` 及 `MediaEventGenerator` 方法——这些由 SourceReader 内部接管，否则冲突。
- **生命周期**：默认释放 SourceReader 时会自动 `Shutdown` 底层 MediaSource；若设了
  `SourceReaderAttributeKeys.DisconnectMediasourceOnShutdown = true`，则需应用自己 `Shutdown`。

---

## 十、参考

- SharpDX 4.2.0 API 文档：`packages/SharpDX.MediaFoundation.4.2.0/lib/net45/SharpDX.MediaFoundation.xml`
- Microsoft Learn：`IMFSourceReader` / `IMFSourceReaderEx` / `IMFSourceReaderCallback` / `IMFSourceResolver` / `IMFMediaSource` / `IMFAttributes` / `MF_SOURCE_READER_*`
  <https://learn.microsoft.com/zh-cn/windows/win32/api/mfreadwrite/>
  <https://learn.microsoft.com/zh-cn/windows/win32/api/mfidl/>
- 本项目实践笔记：`docs/MediaFoundation_GPU解码渲染_实践笔记.md`
