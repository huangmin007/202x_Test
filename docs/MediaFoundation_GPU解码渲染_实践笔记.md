# Media Foundation GPU 解码与渲染实践笔记

> 项目：SDX.MF（WPF / .NET Framework 4.8 / SharpDX 4.2.0）
> 日期：2026-12-04
> 涉及示例：Example05（D3D9 DXVA2）、Example06（D3D11VA）

## 一、核心结论（先看这里）

| 结论 | 说明 |
|---|---|
| SourceReader 可以 GPU 解码 | 但**不同编码走的硬件路径不同**：H.264 可用 D3D9 DXVA2；HEVC/H.265 在现代 Windows 上必须走 D3D11VA（`IMFDXGIDeviceManager`） |
| GPU 帧类型 | D3D9 路径 = `IDirect3DSurface9`；D3D11 路径 = `ID3D11Texture2D`（通过 `IMFDXGIBuffer` 取） |
| 判定硬解的唯一可靠指标 | GPU Engine 性能计数器 `\GPU Engine(pid_*)\Utilization Percentage` 中 `engtype_videodecode > 0`。**不能只看 `GetService` 是否成功** |
| DXVA 的陷阱 | 微软 DXVA 文档：软件编解码器也可用 DXVA 卸载部分操作（如 iDCT）。所以 `GetService` 成功只说明 surface 由 D3D9 分配，主体解码可能仍在 CPU |
| IID 绝不能硬编码 | 用 `Utilities.GetGuidFromType(typeof(Surface))` 从 SharpDX 类型元数据取。硬编码写错会让 `GetService` 恒返回 `E_NOINTERFACE`，极易误判为"设备不支持硬解" |

## 二、实测数据对比

测试机：RTX 4060 Laptop + Intel UHD（adapter 0），Windows，装有 `Microsoft.HEVCVideoExtension 2.5.48.0`

| 场景 | 编码规格 | CPU（单核%） | GPU videodecode | GPU 3d | 内存 |
|---|---|---:|---:|---:|---:|
| Example05 + AOA 4K | H265 Main@L153, 3840×2160@59.94 | **281%** | **0%** | 5% | 750MB |
| Example05 + HD.Club 4K | H264 High@L5.1, 3840×2160@29.97, 50Mbps | **9.8%** | **24.91%** | 4.96% | 205MB |
| Example06 + AOA 4K（无节流，全速拉帧） | H265 Main@L153, 3840×2160@59.94 | 148.2% | 97.15%（虚高，全速解码） | 44.64% | 337MB |
| Example06 + AOA 4K（按媒体时间戳节流后） | 同上 | **21.3%** | **20.71%**（25fps 实时负载） | 15.05% | 247MB |

解读：

- Example05 + H265 = **纯软解**（videodecode 0%，CPU 281%）
- Example05 + H264 = **全 GPU 硬解**（videodecode 25%，CPU 9.8%）
- Example06 + H265 = **真 GPU 硬解**（videodecode 97%，CPU 降到 148%；videodecode 满载说明硬件单元是瓶颈，属正常）

## 三、Example05 排障历程（D3D9 DXVA2）

### 3.1 三个真实 Bug

1. **媒体类型错误**：`SetCurrentMediaType` 写回了 `GetNativeMediaType(0)` 的压缩 subtype（H264），应为未压缩的 `VideoFormatGuids.NV12` → `0xC00D36B4 MF_E_INVALIDMEDIATYPE`
2. **软解回退按 RGB32 拷贝 NV12**：`currentLength/height` 算出的是 NV12 的 `width*1.5` stride，却按 `width*4` 读，越界 → `AccessViolationException`
3. **IID_IDirect3DSurface9 硬编码写错**：`GetService` 恒 `E_NOINTERFACE`，花了大量时间误判为"解码器走软解/设备不支持 DXVA2"

### 3.2 正确的取值方式（关键）

```csharp
// IID 从 SharpDX 类型元数据取，绝对不要硬编码
private static readonly Guid IID_IDirect3DSurface9 = Utilities.GetGuidFromType(typeof(Surface));
```

### 3.3 取 GPU 帧的正确调用链

```csharp
// MSDN: 必须从 sample 的 buffer 取服务，不能直接在 IMFSample 上 GetService
using (var buffer = sample.GetBufferByIndex(0))
{
    MediaFactory.GetService(buffer, MediaServiceKeys.Buffer, IID_IDirect3DSurface9, out surfacePtr);
}
```

### 3.4 DXVA2 设备与呈现约束

- 解码表面与 D3DImage 后台 RT **必须来自同一个 D3D9 设备**，否则 `StretchRectangle` 会 `D3DERR_INVALIDCALL`
- 直接复用 `D3D9Shared.Device`（已带 `PresentFlags.Video` + `CreateFlags.Multithreaded`），不要单独建解码设备
- `StretchRectangle` 用 `TextureFilter.None`（同设备拷贝，不要求驱动支持滤波）
- SharpDX 4.2 的 `StretchRectangle` 返回 void、失败抛 `SharpDXException`

### 3.5 SourceReader 属性（官方要求）

```csharp
attrs.Set(SourceReaderAttributeKeys.D3DManager, deviceManager);     // DXVA 的真正开关
attrs.Set(SourceReaderAttributeKeys.DisableDxva, 0);                // 默认即 FALSE，显式声明
attrs.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1); // 只管硬件 MFT，不影响 DXVA
// 不要 EnableVideoProcessing —— 会插入软件 YUV→RGB 转换 MFT
```

媒体类型：按官方示例只设 `MajorType + Subtype(NV12)`，**不设 FrameSize**，之后用 `GetCurrentMediaType` 读回实际协商尺寸。

## 四、Example06 实现（D3D11VA → D3D9）

### 4.1 渲染管线

```
H265 码流
  → [IMFDXGIDeviceManager + D3D11VA] 硬件解码 → NV12 Texture2D（GPU 显存）
  → [D3D11 VideoProcessorBlt] NV12 → B8G8R8A8_UNorm 共享纹理（GPU）
  → [KMT 共享句柄] D3D9 打开为源纹理 A8R8G8B8
  → [StretchRectangle] → 独立 D3D9 RenderTarget
  → [D3DImage.SetBackBuffer] → 屏幕
```

全程无 CPU 像素搬运（CPU 148% 主要是拉帧调度与驱动开销，不是像素转换）。

### 4.2 关键 API 序列

初始化：

```csharp
D3D11Shared.EnsureInitialized();                 // 设备带 BgraSupport | VideoSupport，无 SingleThreaded
_renderer = new D3DImageRenderer();
_image.Source = _renderer.Source;

_dxgiManager = new DXGIDeviceManager();
_dxgiManager.ResetDevice(D3D11Shared.Device);

var attrs = new MediaAttributes();
attrs.Set(SourceReaderAttributeKeys.D3DManager, _dxgiManager);
attrs.Set(SinkWriterAttributeKeys.ReadwriteEnableHardwareTransforms, 1);
attrs.Set(SourceReaderAttributeKeys.DisableDxva, 0);
_reader = new SourceReader(filePath, attrs);
```

NV12 → BGRA 的 VideoProcessor：

```csharp
_videoDevice = D3D11Shared.Device.QueryInterface<VideoDevice>();
_videoContext = D3D11Shared.Device.ImmediateContext.QueryInterface<VideoContext>();

var desc = new VideoProcessorContentDescription
{
    InputFrameFormat = VideoFrameFormat.Progressive,
    InputFrameRate = new Rational(30, 1), InputWidth = width, InputHeight = height,
    OutputFrameRate = new Rational(30, 1), OutputWidth = width, OutputHeight = height,
    Usage = VideoUsage.PlaybackNormal,
};
_videoDevice.CreateVideoProcessorEnumerator(ref desc, out _vpEnumerator);
_videoDevice.CreateVideoProcessor(_vpEnumerator, 0, out _videoProcessor);
```

从 sample 取 D3D11 纹理：

```csharp
using (var buffer = sample.GetBufferByIndex(0))
using (var dxgiBuffer = buffer.QueryInterface<DXGIBuffer>())
{
    IntPtr texPtr;
    dxgiBuffer.GetResource(Utilities.GetGuidFromType(typeof(Texture2D)), out texPtr);
    nv12Texture = Texture2D.FromPointer<Texture2D>(texPtr);
}
```

### 4.3 SharpDX 4.2 API 踩坑（全部实测）

- `CreateVideoProcessorEnumerator` / `CreateVideoProcessor` / `CreateVideoProcessorOutputView` / `CreateVideoProcessorInputView` 都是 **out 参数风格**（返回 void），不是返回值风格
- `VideoFrameFormat` 枚举只有 `Progressive / InterlacedTopFieldFirst / InterlacedBottomFieldFirst`，没有 `Interlaced`
- `VideoProcessorFormatSupport` 枚举只有 `Input / Output`，没有 `Convert / RenderTarget`
- 需要 `using SharpDX.Mathematics.Interop;` 才能用 `RawBool` / `RawRectangle`
- `VideoProcessorBlt` 后必须 `ImmediateContext.Flush()`
- `CopyResource` 托管签名是 **(source, destination)**，与原生反序，写反会全黑

## 五、如何判定"全 GPU 路径"

1. **看 GPU Engine 计数器**（最权威）：

```powershell
Get-Counter "\GPU Engine(*)\Utilization Percentage" |
  ForEach-Object { $_.CounterSamples } |
  Where-Object { $_.Path -match "engtype_videodecode" -and $_.CookedValue -gt 0 }
```

2. **看 CPU 与内存**：软解 4K H265 ≈ 280% 单核 + 750MB；硬解 ≈ 150% + 337MB；H264 4K 硬解 ≈ 10% + 205MB

3. **不要只看** `GetService` 成功或 `IsHardwareDecoded` 标志——它们只能证明 DXVA 参与，不能证明主体解码在 GPU

## 六、测试与运行方式

- 默认启动 Example05（当前测试视频可在 MainWindow 顶部切换）
- 按数字键 `6` 或命令行 `SDX.MF.exe --ex6`：启动 Example06（D3D11VA）
- 自检命令：`SDX.MF.exe --renderer-selftest`
- 日志：`bin\Debug\trace.log`（追加写）

## 七、播放节流（必须做）

SourceReader 对文件源会**尽快返回 sample**，不节流会导致全速解码（CPU 爆高、播放过快、GPU 占用虚高）。两种示例都按媒体时间戳节流：

```csharp
var clock = Stopwatch.StartNew();
long firstTimestamp = -1; // 本轮播放首帧（100ns）
long lastTimestamp = -1;

// EndOfStream / seek 循环播放时重置基准
clock.Restart();
firstTimestamp = -1;
lastTimestamp = -1;

// 每帧：
if (firstTimestamp < 0) firstTimestamp = timestamp;
long mediaMs = (timestamp - firstTimestamp) / 10000;
long wait = mediaMs - clock.ElapsedMilliseconds;
if (wait > 2) token.WaitHandle.WaitOne((int)Math.Min(wait, 200));
```

注意点：
- 用 `firstTimestamp` 做基准，而不是直接用 `timestamp`——媒体时间戳通常不从 0 开始（实测首帧 10806111 = 1.08s）
- 循环播放 seek 后必须 `clock.Restart()` 并清零 `firstTimestamp`，否则下一轮 `wait` 是巨大负数，节流完全失效
- 增加时间戳回退检测（`timestamp/10000 < lastTimestamp - 100`）兜底某些源 seek 后不报 EndOfStream 的情况
- 用 `token.WaitHandle.WaitOne` 而非 `Thread.Sleep`，取消时能立即退出

实测效果（Example06 + H265 4K）：CPU **148.2% → 21.3%**，内存 337MB → 247MB，GPU videodecode 97% → 20.71%（后者是真实 25fps 负载，前者是全速解码虚高）。

## 八、待办 / 后续方向

- 可考虑共享纹理直接作为 MediaEngine 帧服务器目标（Example02 已验证），对比两种 D3D11VA 方案的 GPU/CPU 差异
- H264 4K 在 Example05（D3D9）已是全 GPU，无需改 D3D11
