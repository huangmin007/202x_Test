using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using SharpDX;
using SharpDX.MediaFoundation;
using SpaceCG.Extensions;
using D3D9 = SharpDX.Direct3D9;
using D3D11 = SharpDX.Direct3D11;

namespace SpaceCG.Media
{
    /// <summary>
    /// MFPlayer 媒体失败事件参数，携带导致失败的异常与错误描述。
    /// </summary>
    public sealed class MediaFailedEventArgs2 : EventArgs
    {
        /// <summary>导致失败的异常。</summary>
        public Exception Error { get; }

        /// <summary>错误描述（等价于 <see cref="Error"/> 的 Message）。</summary>
        public string Message => Error?.Message ?? string.Empty;

        /// <summary>用异常构造。</summary>
        public MediaFailedEventArgs2(Exception error)
        {
            Error = error;
        }

        /// <summary>用错误描述构造。</summary>
        public MediaFailedEventArgs2(string message) : this(new Exception(message))
        {
        }
    }

    /// <summary>
    /// 基于 SharpDX.MediaFoundation.MediaEngine（帧服务器模式）的自包含视频播放控件。
    /// <para>单类实现：MediaEngine → BGRA8 共享纹理 → D3D9Ex A8R8G8B8 RenderTarget → D3DImage 上屏链路内联。</para>
    /// <para>设备创建复用 <see cref="DxResourceExtensions"/>（D3D11/D3D9Ex 设备、LUID、适配器索引转换）。</para>
    /// </summary>
    /// <remarks>
    /// 媒体路径使用 <see cref="MediaSource"/>（因为 Image.Source 已被 D3DImage 占用）。
    /// 设计模式下会真实解码并显示媒体的第一帧（失败时回退占位图），使 WPF 设计器可直接预览画面。
    /// </remarks>
    public sealed class MFPlayer : Image
    {
        #region 依赖属性
        /// <summary>媒体文件路径、URL 或图片 Uri。设置后重新加载。</summary>
        public static readonly DependencyProperty MediaSourceProperty = DependencyProperty.Register(nameof(MediaSource), typeof(Uri), typeof(MFPlayer), new PropertyMetadata(null, OnMediaSourceChanged));

        /// <summary>加载后是否自动播放。</summary>
        public static readonly DependencyProperty AutoPlayProperty = DependencyProperty.Register(nameof(AutoPlay), typeof(bool), typeof(MFPlayer), new PropertyMetadata(true, OnAutoPlayChanged));

        /// <summary>是否循环播放（映射到 MediaEngine.Loop）。</summary>
        public static readonly DependencyProperty LoopProperty = DependencyProperty.Register(nameof(Loop), typeof(bool), typeof(MFPlayer),new PropertyMetadata(true, OnLoopChanged));

        /// <summary>是否暂停（只读依赖属性，由引擎同步；请用 <see cref="Play()"/>/<see cref="Pause()"/> 切换）。</summary>
        private static readonly DependencyPropertyKey IsPausedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsPaused), typeof(bool), typeof(MFPlayer), new PropertyMetadata(false));
        /// <summary>是否暂停（只读）。</summary>
        public static readonly DependencyProperty IsPausedProperty = IsPausedPropertyKey.DependencyProperty;

        /// <summary>音量，范围 0~1。</summary>
        public static readonly DependencyProperty VolumeProperty = DependencyProperty.Register( nameof(Volume), typeof(double), typeof(MFPlayer),new PropertyMetadata(1.0, OnVolumeChanged, CoerceVolume));

        /// <summary>是否静音。</summary>
        public static readonly DependencyProperty IsMutedProperty = DependencyProperty.Register( nameof(IsMuted), typeof(bool), typeof(MFPlayer),new PropertyMetadata(false, OnIsMutedChanged));

        /// <summary>当前播放位置（只读依赖属性，由引擎同步；定位请用 <see cref="Seek(TimeSpan)"/>）。</summary>
        private static readonly DependencyPropertyKey PositionPropertyKey = DependencyProperty.RegisterReadOnly(nameof(Position), typeof(TimeSpan), typeof(MFPlayer), new PropertyMetadata(TimeSpan.Zero));
        /// <summary>当前播放位置（只读）。</summary>
        public static readonly DependencyProperty PositionProperty = PositionPropertyKey.DependencyProperty;

        /// <summary>媒体时长（只读依赖属性，由 MediaEngine.Duration 同步）。</summary>
        private static readonly DependencyPropertyKey DurationPropertyKey = DependencyProperty.RegisterReadOnly( nameof(Duration), typeof(TimeSpan), typeof(MFPlayer),new PropertyMetadata(TimeSpan.Zero));
        /// <summary>媒体时长（只读）。</summary>
        public static readonly DependencyProperty DurationProperty = DurationPropertyKey.DependencyProperty;

        /// <summary>媒体文件路径、URL 或图片 Uri。</summary>
        public Uri MediaSource
        {
            get => (Uri)GetValue(MediaSourceProperty);
            set => SetValue(MediaSourceProperty, value);
        }

        /// <summary>加载后是否自动播放。</summary>
        public bool AutoPlay
        {
            get => (bool)GetValue(AutoPlayProperty);
            set => SetValue(AutoPlayProperty, value);
        }

        /// <summary>是否循环播放。</summary>
        public bool Loop
        {
            get => (bool)GetValue(LoopProperty);
            set => SetValue(LoopProperty, value);
        }

        
        /// <summary>音量，范围 0~1。</summary>
        public double Volume
        {
            get => (double)GetValue(VolumeProperty);
            set => SetValue(VolumeProperty, value);
        }

        /// <summary>是否静音。</summary>
        public bool IsMuted
        {
            get => (bool)GetValue(IsMutedProperty);
            set => SetValue(IsMutedProperty, value);
        }

        /// <summary>是否暂停（只读；切换请用 <see cref="Play()"/>/<see cref="Pause()"/>）。</summary>
        public bool IsPaused => (bool)GetValue(IsPausedProperty);

        /// <summary>当前播放位置（只读；定位请用 <see cref="Seek(TimeSpan)"/>）。</summary>
        public TimeSpan Position => (TimeSpan)GetValue(PositionProperty);

        /// <summary>媒体时长（只读，由引擎同步）。</summary>
        public TimeSpan Duration => (TimeSpan)GetValue(DurationProperty);

        private static object CoerceVolume(DependencyObject d, object baseValue)
        {
            double v = (double)baseValue;
            if (v < 0.0) return 0.0;
            if (v > 1.0) return 1.0;
            return v;
        }

        private static void OnMediaSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var player = (MFPlayer)d;
            if (player._isDesignMode)
            {
                player.TryShowDesignFrame();
                return;
            }

            var uri = e.NewValue as Uri;
            if (uri == null)
            {
                player.ResetRender();
                return;
            }
            if (player._initialized) player.Open();
            // 否则等 Loaded 时统一打开
        }

        private static void OnAutoPlayChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            // AutoPlay 在 Open() 时生效；运行时切换不主动改变播放状态
        }

        private static void OnLoopChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var player = (MFPlayer)d;
            player.ApplyToEngine(engine => engine.Loop = (bool)e.NewValue);
        }

        private static void OnVolumeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var player = (MFPlayer)d;
            player.ApplyToEngine(engine => engine.Volume = (double)e.NewValue);
        }

        private static void OnIsMutedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var player = (MFPlayer)d;
            player.ApplyToEngine(engine => engine.Muted = (bool)e.NewValue);
        }

        private void ApplyToEngine(Action<MediaEngine> action)
        {
            var engine = _mediaEngine;
            if (engine == null) return;
            try { action(engine); }
            catch (Exception ex) { Trace.TraceWarning($"MFPlayer ApplyToEngine: {ex.Message}"); }
        }

        #endregion

        #region 字段

        private readonly bool _isDesignMode;
        private readonly Dispatcher _dispatcher;

        private D3DImage _d3dImage;
        private Int32Rect _dirtyRect;
        private bool _backBufferDirty;
        private int _updatePending;

        private bool _initialized;

        // 解码/呈现侧设备（本控件独占，均由 DxResourceExtensions 创建）
        private D3D11.Device _d3d11Device;
        private D3D9.Device _d3d9Device;
        private readonly object _deviceLock = new object();

        private DXGIDeviceManager _dxgiManager;
        private MediaEngine _mediaEngine;
        private MediaEngineEx _engineEx;

        // BGRA8 共享纹理：MediaEngine 帧服务器写入目标，同时作为 D3D9 RenderTarget 的来源
        private D3D11.Texture2D _sharedTexture;
        private D3D9.Texture _d3d9RTTexture;
        private D3D9.Surface _d3d9RTSurface;
        private int _texWidth, _texHeight;

        private Task _renderTask;
        private CancellationTokenSource _renderCts;

        // 播放控制同步标志
        private bool _firstFrameRaised;  // MediaFirstFrame 每次打开只触发一次

        private const int IdleSleepMs = 4;

        // 设计模式首帧缓存：设计器会反复重建控件，按 URL 缓存已解码的位图避免重复开销
        private static readonly Dictionary<string, ImageSource> DesignFrameCache = new Dictionary<string, ImageSource>();

        #endregion

        #region 源 Uri 处理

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

        /// <summary>缓存键与存在性判断用的源字符串，与 <see cref="ToEngineSource"/> 保持一致。</summary>
        private static string ToSourceKey(Uri uri) => ToEngineSource(uri);

        /// <summary>是否为静态图片源。</summary>
        private static bool IsImageSource(Uri uri)
        {
            if (uri == null) return false;
            string ext = Path.GetExtension(ToSourceKey(uri) ?? string.Empty);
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

        #endregion

        #region 事件

        /// <summary>媒体打开（首帧元数据就绪）后触发。</summary>
        public event EventHandler MediaOpened;
        /// <summary>播放结束（非循环）后触发。</summary>
        public event EventHandler MediaEnded;
        /// <summary>打开或解码失败后触发，参数携带导致失败的异常与错误描述。</summary>
        public event EventHandler<MediaFailedEventArgs2> MediaFailed;
        /// <summary>首帧成功送显后触发（每次打开仅一次）。</summary>
        public event EventHandler MediaFirstFrame;

        private void RaiseMediaOpened() => _dispatcher.BeginInvoke(new Action(() => MediaOpened?.Invoke(this, EventArgs.Empty)));
        private void RaiseMediaEnded() => _dispatcher.BeginInvoke(new Action(() => MediaEnded?.Invoke(this, EventArgs.Empty)));
        private void RaiseMediaFirstFrame()
        {
            if (_firstFrameRaised) return;
            _firstFrameRaised = true;
            _dispatcher.BeginInvoke(new Action(() => MediaFirstFrame?.Invoke(this, EventArgs.Empty)));
        }
        private void RaiseMediaFailed(string message) => RaiseMediaFailed(new Exception(message));

        private void RaiseMediaFailed(Exception error)
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                Trace.TraceError($"MFPlayer MediaFailed: {error.Message}");
                MediaFailed?.Invoke(this, new MediaFailedEventArgs2(error));
            }));
        }

        #endregion

        static MFPlayer()
        {
            MediaManager.Startup();
            Application.Current.Exit += (s, e) =>
            {
                MediaManager.Shutdown();
            };
        }

        #region 生命周期

        /// <summary>构造。设计模式下解码并显示首帧（失败时回退占位图），不启动渲染循环。</summary>
        public MFPlayer()
        {
            _isDesignMode = DesignerProperties.GetIsInDesignMode(this);
            if (_isDesignMode)
            {
                // 首帧解码放在 Loaded 之后尝试——此时 XAML 的 MediaSource 已赋值完毕
                Source = CreateDesignPlaceholder();
                Loaded += MFPlayer_DesignLoaded;
                return;
            }

            _dispatcher = Dispatcher.CurrentDispatcher;

            _d3dImage = new D3DImage();
            _d3dImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;
            Source = _d3dImage;

            Loaded += MFPlayer_Loaded;
            Unloaded += MFPlayer_Unloaded;
        }

        private void MFPlayer_Loaded(object sender, RoutedEventArgs e)
        {
            if (_isDesignMode) return;
            try
            {
                EnsureInitialized();
                if (MediaSource != null) Open();
            }
            catch (Exception ex)
            {
                Trace.TraceError($"MFPlayer Loaded: {ex}");
            }
        }

        private void MFPlayer_Unloaded(object sender, RoutedEventArgs e)
        {
            if (_isDesignMode) return;
            ResetRender();
        }

        private void D3DImage_IsFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_d3dImage != null && _d3dImage.IsFrontBufferAvailable && _backBufferDirty)
                UpdateDisplay();
        }

        #endregion

        #region 播放控制

        /// <summary>开始/继续播放。</summary>
        public void Play()
        {
            SetValue(IsPausedPropertyKey, false);
            ApplyToEngine(engine => { if (engine.IsPaused) engine.Play(); });
        }

        /// <summary>暂停播放。</summary>
        public void Pause()
        {
            ApplyToEngine(engine => engine.Pause());
            SetValue(IsPausedPropertyKey, true);
        }

        /// <summary>停止播放并回到起点。</summary>
        public void Stop()
        {
            ApplyToEngine(engine =>
            {
                engine.Pause();
                try { engine.CurrentTime = 0; } catch { }
            });
            SetValue(PositionPropertyKey, TimeSpan.Zero);
            SetValue(IsPausedPropertyKey, true);
        }

        /// <summary>定位到指定时间点（Position 为只读，Seek 是改变播放位置的唯一入口）。</summary>
        public void Seek(TimeSpan position)
        {
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;
            var duration = Duration;
            if (duration > TimeSpan.Zero && position > duration) position = duration;

            SetValue(PositionPropertyKey, position);  // 立即反馈到只读 DP
            SeekCore(position);
        }

        /// <summary>实际执行 Seek：设置 MediaEngine.CurrentTime（单位秒，SharpDX 将 SetCurrentTime 映射为该属性 setter）。</summary>
        private void SeekCore(TimeSpan position)
        {
            ApplyToEngine(engine =>
            {
                try { engine.CurrentTime = position.TotalSeconds; }
                catch (Exception ex) { Trace.TraceWarning($"MFPlayer Seek {position}: {ex.Message}"); }
            });
        }

        /// <summary>引擎时长 → 反向同步 Duration（只读 DP）。</summary>
        private void SyncDurationFromEngine()
        {
            double seconds;
            try { seconds = _mediaEngine.Duration; }
            catch (Exception ex) { Trace.TraceWarning($"MFPlayer Duration: {ex.Message}"); return; }
            if (seconds < 0 || double.IsNaN(seconds)) return;
            var value = TimeSpan.FromSeconds(seconds);
            Action apply = () => SetValue(DurationPropertyKey, value);
            if (_dispatcher.CheckAccess()) apply();
            else _dispatcher.BeginInvoke(apply);
        }

        /// <summary>引擎播放进度 → 反向同步只读 Position。</summary>
        private void SyncPositionFromEngine(double seconds)
        {
            if (seconds < 0 || double.IsNaN(seconds)) return;
            var value = TimeSpan.FromSeconds(seconds);
            Action apply = () => SetValue(PositionPropertyKey, value);
            if (_dispatcher.CheckAccess()) apply();
            else _dispatcher.BeginInvoke(apply);
        }

        #endregion

        #region 初始化

        /// <summary>创建解码侧 D3D11、呈现侧 D3D9Ex 设备与 MediaEngine（幂等）。</summary>
        private void EnsureInitialized()
        {
            if (_initialized) return;

            // 两台设备使用同一独显适配器索引，保证 LUID 一致，跨 API 共享纹理可用
            int adapterIndex = DxResourceExtensions.GetDiscreteAdapterIndex();
            long luid = DxResourceExtensions.GetAdapterLuid(adapterIndex);
            _d3d11Device = DxResourceExtensions.CreateD3D11Device(luid);
            _d3d9Device = DxResourceExtensions.CreateD3D9Device(adapterIndex);
            Trace.WriteLine($"MFPlayer adapter={adapterIndex}, LUID=0x{luid:X2}");

            _dxgiManager = new DXGIDeviceManager();
            _dxgiManager.ResetDevice(_d3d11Device);

            var attributes = new MediaEngineAttributes
            {
                DxgiManager = _dxgiManager,
                VideoOutputFormat = (int)SharpDX.DXGI.Format.B8G8R8A8_UNorm,
            };

            using (var factory = new MediaEngineClassFactory())
                _mediaEngine = new MediaEngine(factory, attributes, MediaEngineCreateFlags.None, OnMediaEngineEvent);

            _engineEx = _mediaEngine.QueryInterface<MediaEngineEx>();

            _mediaEngine.Loop = Loop;
            _mediaEngine.Volume = Volume;
            _mediaEngine.Muted = IsMuted;

            _initialized = true;
        }

        /// <summary>加载 <see cref="MediaSource"/> 并按需播放。静态图片走位图分支，视频走 MediaEngine。</summary>
        private void Open()
        {
            var uri = MediaSource;
            if (uri == null) return;

            // 静态图片：用 WPF 解码后直接上屏，不占用 MediaEngine/D3DImage 渲染链
            if (IsImageSource(uri))
            {
                OpenImage(uri);
                return;
            }

            var engine = _engineEx;
            if (engine == null) return;

            // 从图片切回视频：恢复 Image.Source 为 D3DImage
            if (!ReferenceEquals(Source, _d3dImage)) Source = _d3dImage;

            // 换源前停掉旧渲染循环并释放旧纹理
            StopRenderLoop();
            ReleaseTextures();

            string source = ToEngineSource(uri);
            try
            {
                engine.Source = source;
                engine.Load();
                engine.Loop = Loop;
                engine.Volume = Volume;
                engine.Muted = IsMuted;

                // Load 完成：同步时长、复位首帧标记、重置进度
                _firstFrameRaised = false;
                SyncDurationFromEngine();
                SyncPositionFromEngine(_mediaEngine.CurrentTime);
                RaiseMediaOpened();

                if (AutoPlay)
                {
                    SetValue(IsPausedPropertyKey, false);
                    engine.Play();
                }
                else
                {
                    SetValue(IsPausedPropertyKey, true);
                }

                StartRenderLoop();
                Trace.WriteLine($"MFPlayer Open: {source}, Duration={Duration}");
            }
            catch (Exception ex)
            {
                Trace.TraceError($"MFPlayer Open Failed: {ex}");
                RaiseMediaFailed($"打开失败：{ex.Message}");
            }
        }

        /// <summary>静态图片分支：停掉视频渲染链，解码位图替换 Source，重置只读状态并触发事件。</summary>
        private void OpenImage(Uri uri)
        {
            StopRenderLoop();
            ReleaseTextures();

            try
            {
                var bitmap = LoadBitmap(uri);
                Source = bitmap;

                SetValue(DurationPropertyKey, TimeSpan.Zero);
                SetValue(PositionPropertyKey, TimeSpan.Zero);
                SetValue(IsPausedPropertyKey, true);

                _firstFrameRaised = false;
                RaiseMediaOpened();
                RaiseMediaFirstFrame();
                Trace.WriteLine($"MFPlayer OpenImage: {uri}");
            }
            catch (Exception ex)
            {
                Trace.TraceError($"MFPlayer OpenImage Failed: {ex}");
                RaiseMediaFailed($"打开图片失败：{ex.Message}");
            }
        }

        /// <summary>停止渲染、释放引擎与设备。可由 Loaded 重新初始化。</summary>
        private void ResetRender()
        {
            StopRenderLoop();

            try { _engineEx?.Shutdown(); } catch { }
            try { _engineEx?.Dispose(); } catch { }
            _engineEx = null;
            try { _mediaEngine?.Dispose(); } catch { }
            _mediaEngine = null;
            try { _dxgiManager?.Dispose(); } catch { }
            _dxgiManager = null;

            ReleaseTextures();

            lock (_deviceLock)
            {
                try { _d3d11Device?.Dispose(); } catch { }
                _d3d11Device = null;
                try { _d3d9Device?.Dispose(); } catch { }
                _d3d9Device = null;
            }

            _initialized = false;

            if (_d3dImage != null && _d3dImage.IsFrontBufferAvailable)
            {
                try
                {
                    _d3dImage.Lock();
                    try { _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero); }
                    finally { _d3dImage.Unlock(); }
                }
                catch { }
            }
            _backBufferDirty = false;
            _dirtyRect = Int32Rect.Empty;
        }

        #endregion

        #region 渲染

        private void StartRenderLoop()
        {
            StopRenderLoop();
            _renderCts = new CancellationTokenSource();
            var token = _renderCts.Token;
            _renderTask = Task.Factory.StartNew(() => RenderLoop(token), token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private void StopRenderLoop()
        {
            try { _renderCts?.Cancel(); } catch { }
            if (_renderTask != null && !_renderTask.IsCompleted)
            {
                try { _renderTask.Wait(1000); } catch { }
            }
            try { _renderTask?.Dispose(); } catch { }
            _renderTask = null;
            try { _renderCts?.Dispose(); } catch { }
            _renderCts = null;
        }

        private void RenderLoop(CancellationToken token)
        {
            try { RenderLoopCore(token); }
            catch (Exception ex) { Trace.TraceError($"MFPlayer RenderLoop: {ex}"); }
        }

        private void RenderLoopCore(CancellationToken token)
        {
            var sourceRect = new VideoNormalizedRect { Left = 0, Top = 0, Right = 1, Bottom = 1 };
            long lastPts = long.MinValue;

            while (!token.IsCancellationRequested)
            {
                var engine = _engineEx;
                var device = _d3d11Device;
                if (engine == null || device == null) break;

                long pts;
                try { engine.OnVideoStreamTick(out pts); }
                catch (SharpDXException)
                {
                    token.WaitHandle.WaitOne(16);
                    continue;
                }

                if (pts == lastPts)
                {
                    token.WaitHandle.WaitOne(IdleSleepMs);
                    continue;
                }

                int width, height;
                try { engine.GetNativeVideoSize(out width, out height); }
                catch (SharpDXException)
                {
                    token.WaitHandle.WaitOne(16);
                    continue;
                }
                if (width <= 1 || height <= 1)
                {
                    token.WaitHandle.WaitOne(16);
                    continue;
                }
                lastPts = pts;

                lock (_deviceLock)
                {
                    if (_sharedTexture == null || _sharedTexture.IsDisposed || width != _texWidth || height != _texHeight)
                    {
                        if (!EnsureTextures(device, width, height))
                        {
                            token.WaitHandle.WaitOne(16);
                            continue;
                        }
                    }

                    try
                    {
                        var dst = new SharpDX.Mathematics.Interop.RawRectangle(0, 0, width, height);
                        // 帧服务器目标必须是 DXGI Surface（从纹理 QueryInterface）
                        using (var surface = _sharedTexture.QueryInterface<SharpDX.DXGI.Surface>())
                            engine.TransferVideoFrame(surface, sourceRect, dst, null);

                        // MF 用自己的上下文写入，Flush 保证 D3D9 侧读到最新帧
                        device.ImmediateContext.Flush();
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning($"MFPlayer TransferVideoFrame {width}x{height}: {ex.Message}");
                        token.WaitHandle.WaitOne(16);
                        continue;
                    }
                }

                // 首帧成功送显 → 触发一次 MediaFirstFrame
                RaiseMediaFirstFrame();

                // 引擎进度 → 反向同步 Position（每帧读，内部切 UI 线程并抑制 Seek 回环）
                try { SyncPositionFromEngine(_mediaEngine.CurrentTime); } catch { }

                // UI 线程刷新 D3DImage（合并挂起请求，避免 BeginInvoke 堆积）
                var dirty = new Int32Rect(0, 0, width, height);
                _dirtyRect = dirty;
                if (Interlocked.Exchange(ref _updatePending, 0) == 0)
                {
                    _dispatcher.BeginInvoke(new Action(UpdateDisplay));
                }
            }
        }

        /// <summary>创建/重建 BGRA8 共享纹理与 D3D9 RenderTarget。返回是否成功。</summary>
        private bool EnsureTextures(D3D11.Device d3d11Device, int width, int height)
        {
            ReleaseTextures();

            try
            {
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
                _sharedTexture = new D3D11.Texture2D(d3d11Device, desc);

                IntPtr sharedHandle;
                using (var resource = _sharedTexture.QueryInterface<SharpDX.DXGI.Resource>())
                    sharedHandle = resource.SharedHandle;

                _d3d9RTTexture = new D3D9.Texture(_d3d9Device, width, height, 1,
                    D3D9.Usage.RenderTarget, D3D9.Format.A8R8G8B8, D3D9.Pool.Default, ref sharedHandle);
                _d3d9RTSurface = _d3d9RTTexture.GetSurfaceLevel(0);

                _texWidth = width;
                _texHeight = height;
                _backBufferDirty = true;
                Trace.WriteLine($"MFPlayer textures: {width}x{height} BGRA8 shared → A8R8G8B8 RT");
                return true;
            }
            catch (Exception ex)
            {
                Trace.TraceError($"MFPlayer EnsureTextures: {ex.Message}");
                ReleaseTextures();
                return false;
            }
        }

        private void ReleaseTextures()
        {
            lock (_deviceLock)
            {
                try { _d3d9RTSurface?.Dispose(); } catch { }
                _d3d9RTSurface = null;
                try { _d3d9RTTexture?.Dispose(); } catch { }
                _d3d9RTTexture = null;
                try { _sharedTexture?.Dispose(); } catch { }
                _sharedTexture = null;
                _texWidth = _texHeight = 0;
                _backBufferDirty = false;
            }
        }

        /// <summary>UI 线程：设置后台缓冲并标记脏矩形。异常时重设后台缓冲。</summary>
        private void UpdateDisplay()
        {
            var image = _d3dImage;
            if (image == null || !image.IsFrontBufferAvailable) return;
            if (_d3d9RTSurface == null || _d3d9RTSurface.IsDisposed) return;
            if (_dirtyRect.Width <= 1 || _dirtyRect.Height <= 1) return;

            bool failed = false;
            try
            {
                image.Lock();
                try
                {
                    if (_backBufferDirty)
                    {
                        image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _d3d9RTSurface.NativePointer);
                        _backBufferDirty = false;
                    }
                    image.AddDirtyRect(_dirtyRect);
                }
                finally { image.Unlock(); }
            }
            catch (Exception ex)
            {
                failed = true;
                Trace.TraceWarning($"MFPlayer UpdateDisplay: {ex.Message}");
            }

            if (failed)
            {
                _backBufferDirty = true;
                try
                {
                    image.Lock();
                    try { image.SetBackBuffer(D3DResourceType.IDirect3DSurface9, _d3d9RTSurface.NativePointer); }
                    finally { image.Unlock(); }
                }
                catch { }
            }
        }

        private void OnMediaEngineEvent(MediaEngineEvent mediaEvent, long param1, int param2)
        {
            if (mediaEvent == MediaEngineEvent.TimeUpdate) return;

            switch (mediaEvent)
            {
                case MediaEngineEvent.Play:
                    SetPausedFromEngine(false);
                    break;
                case MediaEngineEvent.Pause:
                    SetPausedFromEngine(true);
                    break;
                case MediaEngineEvent.Ended:
                    if (!Loop) SetPausedFromEngine(true);
                    RaiseMediaEnded();
                    break;
                case MediaEngineEvent.Error:
                    RaiseMediaFailed($"解码错误：HRESULT=0x{param1:X8}, param2={param2}");
                    break;
                case MediaEngineEvent.FirstFrameReady:
                    RaiseMediaFirstFrame();
                    break;
                case MediaEngineEvent.LoadedMetadata:
                case MediaEngineEvent.DurationChange:
                    SyncDurationFromEngine();
                    break;
                case MediaEngineEvent.Seeked:
                    // Seek 完成后用引擎实际时间校正 Position
                    try { SyncPositionFromEngine(_mediaEngine.CurrentTime); } catch { }
                    break;
            }
            Trace.WriteLine($"MFPlayer MediaEngine Event: {mediaEvent}");
        }

        private void SetPausedFromEngine(bool paused)
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if ((bool)GetValue(IsPausedProperty) != paused)
                    SetValue(IsPausedPropertyKey, paused);
            }));
        }

        #endregion

        #region 设计模式首帧预览

        /// <summary>设计模式下控件加载完成后，尝试解码并显示首帧。</summary>
        private void MFPlayer_DesignLoaded(object sender, RoutedEventArgs e)
        {
            if (!_isDesignMode) return;
            TryShowDesignFrame();
        }

        /// <summary>设计模式下尝试解码 MediaSource 的首帧并显示；无源或失败时保留占位图。</summary>
        private void TryShowDesignFrame()
        {
            if (!_isDesignMode) return;

            var uri = MediaSource;
            if (uri == null)
            {
                Source = CreateDesignPlaceholder();
                return;
            }

            try
            {
                // 静态图片：直接用 WPF 解码，不走 MediaEngine
                if (IsImageSource(uri))
                {
                    Source = LoadBitmap(uri);
                    return;
                }

                string key = ToSourceKey(uri);
                ImageSource frame;
                lock (DesignFrameCache)
                {
                    if (!DesignFrameCache.TryGetValue(key, out frame))
                    {
                        frame = DecodeDesignFirstFrame(key);
                        if (frame != null) DesignFrameCache[key] = frame;
                    }
                }
                Source = frame ?? CreateDesignPlaceholder();
            }
            catch (Exception ex)
            {
                Trace.TraceWarning($"MFPlayer 设计模式首帧解码失败，回退占位图：{ex.Message}");
                Source = CreateDesignPlaceholder();
            }
        }

        /// <summary>
        /// 设计模式同步解码首帧：用临时 MediaEngine 取一帧 BGRA → staging → WriteableBitmap。
        /// <para>设计器不呈现 D3DImage，故必须读回 CPU 位图；全部资源用后即弃，不启动渲染循环。</para>
        /// </summary>
        private static ImageSource DecodeDesignFirstFrame(string url)
        {
            // 仅支持本地文件；URL / 设备源在设计模式下不尝试
            if (!File.Exists(url))
            {
                Trace.TraceWarning($"MFPlayer 设计模式源文件不存在：{url}");
                return null;
            }

            D3D11.Device device = null;
            DXGIDeviceManager manager = null;
            MediaEngine engine = null;
            MediaEngineEx engineEx = null;
            D3D11.Texture2D target = null;
            D3D11.Texture2D staging = null;

            try
            {
                int adapterIndex = DxResourceExtensions.GetDiscreteAdapterIndex();
                device = DxResourceExtensions.CreateD3D11Device(adapterIndex);

                manager = new DXGIDeviceManager();
                manager.ResetDevice(device);

                var attributes = new MediaEngineAttributes
                {
                    DxgiManager = manager,
                    VideoOutputFormat = (int)SharpDX.DXGI.Format.B8G8R8A8_UNorm,
                };

                using (var factory = new MediaEngineClassFactory())
                    engine = new MediaEngine(factory, attributes, MediaEngineCreateFlags.None, null);

                engineEx = engine.QueryInterface<MediaEngineEx>();
                engine.Source = url;
                engine.Load();

                // 等待首帧：帧服务器在 Load 后即 hold 首帧，轮询 OnVideoStreamTick 直到拿到 PTS（带超时）
                long pts = long.MinValue;
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 3000)
                {
                    try { engineEx.OnVideoStreamTick(out pts); }
                    catch (SharpDXException) { pts = long.MinValue; }
                    if (pts != long.MinValue) break;
                    Thread.Sleep(16);
                }
                if (pts == long.MinValue)
                {
                    Trace.TraceWarning("MFPlayer 设计模式首帧超时");
                    return null;
                }

                int width, height;
                engineEx.GetNativeVideoSize(out width, out height);
                if (width <= 1 || height <= 1) return null;

                var targetDesc = new D3D11.Texture2DDescription
                {
                    Width = width,
                    Height = height,
                    Format = SharpDX.DXGI.Format.B8G8R8A8_UNorm,
                    ArraySize = 1,
                    MipLevels = 1,
                    Usage = D3D11.ResourceUsage.Default,
                    BindFlags = D3D11.BindFlags.RenderTarget,
                    CpuAccessFlags = D3D11.CpuAccessFlags.None,
                    // 帧服务器目标必须是 Shared DXGI surface（MediaEngine 内部经共享句柄写入），与运行时 EnsureTextures 一致。
                    OptionFlags = D3D11.ResourceOptionFlags.Shared,
                    SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
                };
                target = new D3D11.Texture2D(device, targetDesc);

                var srcRect = new VideoNormalizedRect { Left = 0, Top = 0, Right = 1, Bottom = 1 };
                var dstRect = new SharpDX.Mathematics.Interop.RawRectangle(0, 0, width, height);
                using (var surface = target.QueryInterface<SharpDX.DXGI.Surface>())
                    engineEx.TransferVideoFrame(surface, srcRect, dstRect, null);
                device.ImmediateContext.Flush();

                // 读回 CPU：staging 纹理 → Map → 逐行拷贝到大端对齐的 WriteableBitmap
                var stagingDesc = targetDesc;
                stagingDesc.Usage = D3D11.ResourceUsage.Staging;
                stagingDesc.BindFlags = D3D11.BindFlags.None;
                stagingDesc.CpuAccessFlags = D3D11.CpuAccessFlags.Read;
                stagingDesc.OptionFlags = D3D11.ResourceOptionFlags.None;  // Shared 与 Staging 不兼容
                staging = new D3D11.Texture2D(device, stagingDesc);
                device.ImmediateContext.CopyResource(target, staging);

                var bitmap = new WriteableBitmap(width, height, 96, 96, PixelFormats.Bgr32, null);
                var mapped = device.ImmediateContext.MapSubresource(staging, 0, D3D11.MapMode.Read, D3D11.MapFlags.None);
                try
                {
                    var data = mapped.DataPointer;
                    int srcPitch = mapped.RowPitch;
                    bitmap.Lock();
                    try
                    {
                        var dst = bitmap.BackBuffer;
                        int dstStride = bitmap.BackBufferStride;
                        int lineBytes = width * 4;
                        var line = new byte[lineBytes];
                        for (int y = 0; y < height; y++)
                        {
                            Marshal.Copy(IntPtr.Add(data, y * srcPitch), line, 0, lineBytes);
                            Marshal.Copy(line, 0, IntPtr.Add(dst, y * dstStride), lineBytes);
                        }
                        bitmap.AddDirtyRect(new Int32Rect(0, 0, width, height));
                    }
                    finally { bitmap.Unlock(); }
                }
                finally { device.ImmediateContext.UnmapSubresource(staging, 0); }

                bitmap.Freeze();
                Trace.WriteLine($"MFPlayer 设计模式首帧解码成功：{width}x{height}");
                return bitmap;
            }
            finally
            {
                try { staging?.Dispose(); } catch { }
                try { target?.Dispose(); } catch { }
                try { engineEx?.Dispose(); } catch { }
                try { engine?.Dispose(); } catch { }
                try { manager?.Dispose(); } catch { }
                try { device?.Dispose(); } catch { }
            }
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
