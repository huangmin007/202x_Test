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
using System.Windows.Media.Imaging;
using SharpDX;
using SharpDX.Mathematics.Interop;
using SharpDX.Win32;


// 注意这个类是要手写的，主要解决优化的问题
namespace SpaceCG.Media
{
#if false
    public sealed class MediaFailedEventArgs : EventArgs
    {
        /// <summary> 导致失败的异常。</summary>
        public Exception Exception { get; internal set; }

        /// <summary>  错误类别  </summary>
        public MediaEngineErr ErrorCode { get; }

        /// <summary>  HRESULT 错误码 </summary>
        public int Result { get; }

        public MediaFailedEventArgs(MediaEngineErr errorCode, int result)
        {
            this.ErrorCode = errorCode;
            this.Result = result;
        }

        public MediaFailedEventArgs(Exception exception, MediaEngineErr errorCode, int result)
        {
            this.Exception = exception;
            this.ErrorCode = errorCode;
            this.Result = result;
        }

        public override string ToString()
        {
            return $"{nameof(MediaFailedEventArgs)} Error:{ErrorCode} Result:{Result} {Exception}";
        }
    }
#endif

    public sealed class MediaChangedEventArgs : EventArgs
    {
        public MediaEngineEvent EventType { get; internal set; }

        public long Param1 { get; internal set; }

        public int Param2 { get; internal set; }

        public MediaChangedEventArgs(MediaEngineEvent eventType, long param1, int param2)
        {
            EventType = eventType;
            Param1 = param1;
            Param2 = param2;
        }

        /// <inheritdoc /> 
        public override string ToString()
        {
            if (EventType != MediaEngineEvent.Error)
                return $"{nameof(MediaChangedEventArgs)} EventType:{EventType}({(int)EventType}) Param1:{Param1} Param2:{Param2}";
            return $"{nameof(MediaChangedEventArgs)} EventType:{EventType}({(int)EventType}) ErrorCode:{(MediaEngineErr)Param1}({Param1}) Param2:{Param2}";
        }
    }
#if false
    /// <summary> 适配器选择策略：返回要使用的 D3D 适配器索引。</summary>
    public delegate int AdapterSelector();

    /// <summary> 常用的适配器选择策略集合。 </summary>
    public static class AdapterSelectors
    {
        /// <summary> 默认始终使用适配器 0。 </summary>
        public static readonly AdapterSelector Default = () => 0;

        private static int GetAdapterIndex(int vendorId)
        {
            var _direct3DEx = DxResourceExtensions._direct3DEx;
            var adapterCount = _direct3DEx.AdapterCount;

            for (int i = 0; i < adapterCount; i++)
                if (_direct3DEx.GetAdapterIdentifier(i).VendorId == vendorId) return i;

            return 0;
        }

        /// <summary> 优先选择 NVIDIA 适配器，未找到时回退 0。 </summary>
        public static readonly AdapterSelector Nvidia = () => GetAdapterIndex(0x10DE);

        /// <summary> 优先选择 AMD 适配器，未找到时回退 0。 </summary>
        public static readonly AdapterSelector Amd = () => GetAdapterIndex(0x1002);

        /// <summary> 优先选择 Intel 适配器，未找到时回退 0。 </summary>
        public static readonly AdapterSelector Intel = () => GetAdapterIndex(0x8086);

        /// <summary> 按 NVIDIA → AMD → 非 Intel 的优先级自动选择。 </summary>
        public static readonly AdapterSelector Auto = () =>
        {
            var _direct3DEx = DxResourceExtensions._direct3DEx;
            var adapterCount = _direct3DEx.AdapterCount;

            for (int i = 0; i < adapterCount; i++)
            {
                var id = _direct3DEx.GetAdapterIdentifier(i);
                Trace.WriteLine($"Adapter[{i}] {id.Description}, VendorId=0x{id.VendorId:X4}");
            }

            for (int i = 0; i < adapterCount; i++)
                if (_direct3DEx.GetAdapterIdentifier(i).VendorId == 0x10DE) return i;

            for (int i = 0; i < adapterCount; i++)
                if (_direct3DEx.GetAdapterIdentifier(i).VendorId == 0x1002) return i;

            for (int i = 0; i < adapterCount; i++)
                if (_direct3DEx.GetAdapterIdentifier(i).VendorId == 0x8086) return i;
            return 0;
        };
    }
#endif
    /// <summary> 适配器选择模式，用于 XAML 中指定 D3D 适配器选择策略。 </summary>
    public enum AdapterSelectionMode
    {
        /// <summary> 固定使用适配器 0。 </summary>
        Default,

        /// <summary> 按 NVIDIA → AMD → 非 Intel 的优先级自动选择。 </summary>
        Auto,

        /// <summary> 优先选择 NVIDIA 适配器。 </summary>
        Nvidia,

        /// <summary> 优先选择 AMD 适配器。 </summary>
        Amd,

        /// <summary> 优先选择 Intel 适配器。 </summary>
        Intel,
    }

    /// <summary>
    /// 基于 SharpDX.MediaFoundation.MediaEngine（帧服务器模式）的自包含视频播放控件。
    /// <para>单类实现：MediaEngine → BGRA8 共享纹理 → D3D9Ex A8R8G8B8 RenderTarget → D3DImage 上屏链路内联。</para>
    /// </summary>
    /// <remarks>
    /// 媒体路径使用 <see cref="MFSource"/>（因为 Image.Source 已被 D3DImage 占用）。设计模式下会真实解码并显示媒体的第一帧（失败时回退占位图），使 WPF 设计器可直接预览画面。
    /// </remarks>
    public sealed class MEMediaElement : Image
    {
        /// <summary> 媒体错误描述  </summary>
        public static readonly IReadOnlyDictionary<MediaEngineErr, string> MediaEngineErrorDescription = new Dictionary<MediaEngineErr, string>()
        {
            { MediaEngineErr.Noerror, "无错误" },
            { MediaEngineErr.Aborted, "用户请求中止了资源获取" },
            { MediaEngineErr.Network, "获取资源时网络错误" },
            { MediaEngineErr.Decode, "解码错误" },
            { MediaEngineErr.SourceNotSupported, "媒体源/格式不支持" },
            { MediaEngineErr.Encrypted, "加密/保护相关错误" },
        };

        #region 依赖属性
        /// <summary> 标识 <see cref="MFSource"/> 依赖属性。</summary>
        public static readonly DependencyProperty MFSourceProperty = DependencyProperty.Register(nameof(MFSource), typeof(string), typeof(MEMediaElement), new PropertyMetadata(null, (d, e) =>
        {
            var element = (MEMediaElement)d;
            //if (!element.IsLoaded) return;
            if (!DesignerProperties.GetIsInDesignMode(element))
            {
                element.OnMediaSourceChanged();
            }
        }));
        /// <summary> 媒体文件路径、URL 或图片 路径。</summary>
        public string MFSource
        {
            get => (string)GetValue(MFSourceProperty);
            set => SetValue(MFSourceProperty, value);
        }

        /// <summary> 标识 <see cref="AutoPlay"/> 依赖属性。</summary> 
        public static readonly DependencyProperty AutoPlayProperty = DependencyProperty.Register(nameof(AutoPlay), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(true));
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

        /// <summary> 标识 <see cref="IsMuted"/> 依赖属性。</summary> 
        public static readonly DependencyProperty IsMutedProperty = DependencyProperty.Register(nameof(IsMuted), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false, (d, e)=>
        {
            var element = (MEMediaElement)d;
            var mediaEngineEx = element._mediaEngineEx;
            if (mediaEngineEx != null && !mediaEngineEx.IsDisposed)
                mediaEngineEx.Muted = (bool)e.NewValue;
        }));
        /// <summary> 媒体是否静音。</summary>
        public bool IsMuted
        {
            get => (bool)GetValue(IsMutedProperty);
            set => SetValue(IsMutedProperty, value);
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

        /// <summary> 标识 <see cref="AdapterSelection"/> 依赖属性。 </summary>
        public static readonly DependencyProperty AdapterSelectionProperty = DependencyProperty.Register(nameof(AdapterSelection), typeof(AdapterSelectionMode), typeof(MEMediaElement), new PropertyMetadata(AdapterSelectionMode.Default));
        /// <summary> 指定适配器选择策略。 </summary>
        public AdapterSelectionMode AdapterSelection
        {
            get => (AdapterSelectionMode)GetValue(AdapterSelectionProperty);
            set => SetValue(AdapterSelectionProperty, value);
        }

        private static readonly DependencyPropertyKey IsPausedPropertyKey = DependencyProperty.RegisterReadOnly(nameof(IsPaused), typeof(bool), typeof(MEMediaElement), new PropertyMetadata(false));
        /// <summary> <see cref="IsPaused"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty IsPausedProperty = IsPausedPropertyKey.DependencyProperty;
        /// <summary> 媒体是否已暂停。</summary>
        public bool IsPaused
        {
            get => (bool)GetValue(IsPausedProperty);
            private set => SetValue(IsPausedPropertyKey, value);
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
        /// <summary> 媒体当前的播放位置。</summary>
        public TimeSpan Duration
        {
            get => (TimeSpan)GetValue(DurationProperty);
            private set => SetValue(DurationPropertyKey, value);
        }

        private static readonly DependencyPropertyKey FrameWidthPropertyKey = DependencyProperty.RegisterReadOnly(nameof(FrameWidth), typeof(int), typeof(MEMediaElement), new PropertyMetadata(0));
        /// <summary> <see cref="FrameWidth"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty FrameWidthProperty = FrameWidthPropertyKey.DependencyProperty;
        /// <summary> 媒体 Video 流的帧宽。</summary>
        public int FrameWidth
        {
            get => (int)GetValue(FrameWidthProperty);
            private set => SetValue(FrameWidthPropertyKey, value);
        }
        private static readonly DependencyPropertyKey FrameHeightPropertyKey = DependencyProperty.RegisterReadOnly(nameof(FrameHeight), typeof(int), typeof(MEMediaElement), new PropertyMetadata(0));
        /// <summary> <see cref="FrameHeight"/> 的只读依赖属性标识 </summary>
        public static readonly DependencyProperty FrameHeightProperty = FrameHeightPropertyKey.DependencyProperty;
        /// <summary> 媒体 Video 流的帧高。</summary>
        public int FrameHeight
        {
            get => (int)GetValue(FrameHeightProperty);
            private set => SetValue(FrameHeightPropertyKey, value);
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
        #endregion

        #region 事件
        /// <summary>媒体打开（首帧元数据就绪）后触发。</summary>
        //public event EventHandler<EventArgs> MediaOpened;
        /// <summary>播放结束（非循环）后触发。</summary>
        //public event EventHandler<EventArgs> MediaEnded;
        /// <summary>首帧成功送显后触发（每次打开仅一次）。</summary>
        //public event EventHandler<EventArgs> MediaFirstFrame;
        /// <summary>打开或解码失败后触发，参数携带导致失败的异常与错误描述。</summary>
        //public event EventHandler<MediaFailedEventArgs> MediaFailed;

        public event EventHandler<MediaChangedEventArgs> MediaEventChanged;
        #endregion

        #region
#if false
        /// <summary> 适配器选择策略 </summary>
        public AdapterSelector AdapterSelector
        {
            get => _adapterSelector;
            set
            {
                if (value == null) throw new ArgumentNullException(nameof(value));
                _adapterSelector = value;
            }
        }
        private AdapterSelector _adapterSelector = AdapterSelectors.Default;
#endif
        #endregion

        #region private
        private D3DImage _d3dImage;
        private Int32Rect _dirtyRect = Int32Rect.Empty;

        private D3D9.Device _d3d9Device;
        private D3D11.Device _d3d11Device;
        //private readonly object _deviceLock = new object();

        private D3D9.Texture _d3d9RTTexture;
        //private D3D9.Surface _d3d9RTSurface;
        private D3D11.Texture2D _d3d11SharedTexture;

        private MediaEngineEx _mediaEngineEx;
        private DXGIDeviceManager _dxgiManager;

        private Task _renderTask;
        private CancellationTokenSource _renderCts;
        #endregion

        static MEMediaElement()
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
        public MEMediaElement()
        {
            //if (DesignerProperties.GetIsInDesignMode(this))
            {
                //Source = MFExtensions.CreateDesignPlaceholder(nameof(MEElement));
                //return;
            }
                        
            Loaded += MEElement_Loaded;
            Unloaded += MEElement_Unloaded;
        }
        private void MEElement_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= MEElement_Loaded;

            OnMediaSourceChanged();
            if (AutoPlay) Play();
        }
        private void MEElement_Unloaded(object sender, RoutedEventArgs e)
        {
            Unloaded -= MEElement_Unloaded;

            Stop();
            DisposeTextures();
            DisposeD3DDevices();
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

        private void DispatcherInvoke(Action callback)
        {
            if (this.Dispatcher.CheckAccess())
                callback.Invoke();
            else
                this.Dispatcher.BeginInvoke(callback);
        }

        /// <summary> 设置 D3DImage 后台缓冲区的源 </summary>
        private void SetBackBuffer(IntPtr backBuffer)
        {
            if (_d3dImage == null) return;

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
        /// <summary> 刷新显示 </summary> 
        private void UpdateDisplay()
        {
            if (_d3dImage == null || _dirtyRect == Int32Rect.Empty || !_d3dImage.IsFrontBufferAvailable) return;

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

            if (Source != _d3dImage)
                Source = _d3dImage;
        }

        #region Device & MediaEngine & Texture
        /// <summary> 创建 D3D9、 D3D11 设备与 MediaEngine 等对象。</summary>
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

            // 两台设备需保证 LUID 一致，跨 API 共享纹理可用
            var adapterLuid = DxResourceExtensions.GetAdapterLuid(adapterIndex);

            _d3d11Device = DxResourceExtensions.CreateD3D11Device(adapterLuid);
            _d3d9Device = DxResourceExtensions.CreateD3D9Device(adapterIndex);
            Trace.TraceInformation($"{nameof(MEMediaElement)} Adapter={adapterIndex}, LUID=0x{adapterLuid:X2}");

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
                {
                    _mediaEngineEx = mediaEngine.QueryInterface<MediaEngineEx>();
                }
            }

            _mediaEngineEx.Loop = Loop;
            _mediaEngineEx.Volume = Volume;
            _mediaEngineEx.Muted = IsMuted;
            _mediaEngineEx.PlaybackRate = PlaybackRate;
        }
        /// <summary> 释放 D3D 设备与 MediaEngine 等对象。</summary>
        private void DisposeD3DDevices()
        {
            Stop();

            try { _mediaEngineEx?.Shutdown(); } catch { }
            try { _mediaEngineEx?.Dispose(); } finally { _mediaEngineEx = null; }

            try { _dxgiManager?.Dispose(); } finally { _dxgiManager = null; }

            try { _d3d9Device?.Dispose(); } finally { _d3d9Device = null; }
            try { _d3d11Device?.Dispose(); } finally { _d3d11Device = null; }
        }
        /// <summary> 创建渲染纹理  </summary>
        private void CreateTextures(int width, int height)
        {
            if (width <= 1 || height <= 1) 
                throw new ArgumentOutOfRangeException("尺寸超出范围");
            if (_d3d9Device == null || _d3d9Device.IsDisposed)
                throw new InvalidOperationException("请先初使化 MediaEngine");
            if (_d3d11Device == null || _d3d11Device.IsDisposed)
                throw new InvalidOperationException("请先初使化 MediaEngine");

            if (_d3d11SharedTexture != null && !_d3d11SharedTexture.IsDisposed)
            {
                var description = _d3d11SharedTexture.Description;
                if (description.Width == width && description.Height == height) return;

                DisposeTextures();
            }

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
            IntPtr sharedHandle;
            using (var resource = _d3d11SharedTexture.QueryInterface<SharpDX.DXGI.Resource>())
            {
                sharedHandle = resource.SharedHandle;
            }

            // 创建 D3D9 RenderTarget 纹理
            _d3d9RTTexture = new D3D9.Texture(_d3d9Device, width, height, 1, D3D9.Usage.RenderTarget, D3D9.Format.A8R8G8B8, D3D9.Pool.Default, ref sharedHandle);
            using (var surface = _d3d9RTTexture.GetSurfaceLevel(0))
            {
                SetBackBuffer(surface.NativePointer);
                _dirtyRect = new Int32Rect(0, 0, width, height);
            }
        }
        /// <summary> 释放纹理 </summary> 
        private void DisposeTextures()
        {
            Trace.WriteLine($"DisposeRenderTexture");

            SetBackBuffer(IntPtr.Zero);
            _dirtyRect = Int32Rect.Empty;

            try { _d3d9RTTexture?.Dispose(); } finally { _d3d9RTTexture = null; }
            try { _d3d11SharedTexture?.Dispose(); } finally { _d3d11SharedTexture = null; }
        }
        #endregion

        /// <summary> 媒体源发生变化 </summary> 
        private void OnMediaSourceChanged()
        {
            if (!File.Exists(MFSource)) return;

            if (MFSource.IsImageExtension())
            {
                Stop();
                DisposeTextures();

                FrameRate = 0.0;
                IsPaused = true;
                HasAudio = false;
                Duration = TimeSpan.Zero;
                CurrentTime = TimeSpan.Zero;

                Source = LoadBitmap(MFSource);

                FrameWidth = (int)Source.Width;
                FrameHeight = (int)Source.Height;
                //MediaFirstFrame?.Invoke(this, EventArgs.Empty);               
                MediaEventChanged?.Invoke(this, new MediaChangedEventArgs(MediaEngineEvent.FirstFrameReady, 0, 0));
                return;
            }

            if (_d3dImage == null)
            {
                _d3dImage = new D3DImage();
                _d3dImage.IsFrontBufferAvailableChanged += D3DImage_IsFrontBufferAvailableChanged;
            }

            CreateD3DDevices(AdapterSelection.GetAdapterIndex());

            //Source = _d3dImage;
            _mediaEngineEx.Source = MFSource;
            _mediaEngineEx.Load();
            _mediaEngineEx.Loop = Loop;
            _mediaEngineEx.Volume = Volume;
            _mediaEngineEx.Muted = IsMuted;
            _mediaEngineEx.AutoPlay = AutoPlay;
            _mediaEngineEx.PlaybackRate = PlaybackRate;

            if (this.IsLoaded)
            {
                if (AutoPlay) Play();
            }
        }

        /// <summary> 媒体引擎事件处理 </summary> 
        private void OnMediaEngineEvent(MediaEngineEvent mediaEvent, long param1, int param2)
        {
            if (mediaEvent == MediaEngineEvent.TimeUpdate) return;
            Trace.WriteLine($"MediaEngine Event: {mediaEvent} {param1} {param2}  ThreadId:{Thread.CurrentThread.ManagedThreadId}");

            switch (mediaEvent)
            {
                case MediaEngineEvent.LoadStart:    // 开始加载源（Load()）
                case MediaEngineEvent.Progress:     // 正在加载源
                case MediaEngineEvent.Suspend:      // 挂起加载操作
                case MediaEngineEvent.Abort:        // 取消进行中的加载
                    break;

                case MediaEngineEvent.Error:    // 发生错误 param1=MediaEngineErr 枚举值 param2=Result错误
                    Trace.TraceError($"MediaEngineEvent Error: param1={(MediaEngineErr)param1}({(int)param1}), param2=0x{param2:X8}");
                    //if (MediaFailed == null) break;
                    //var errorCode = (MediaEngineErr)param1;
                    //if (errorCode == MediaEngineErr.Aborted || errorCode == MediaEngineErr.Noerror) break;
                    //DispatcherInvoke(() => MediaFailed.Invoke(this, new MediaFailedEventArgs(errorCode, param2)));
                    break;

                case MediaEngineEvent.Emptied:  // 切换到 NETWORK_EMPTY（Load() 或出错时）
                case MediaEngineEvent.Stalled:  // 加载停滞、等待数据
                    break;

                case MediaEngineEvent.Play:     // 正在切换到播放状态
                case MediaEngineEvent.Playing:  // 播放已开始
                case MediaEngineEvent.Pause:    // 已暂停
                    var isPause = _mediaEngineEx.IsPaused;
                    DispatcherInvoke(() => IsPaused = isPause);
                    break;

                case MediaEngineEvent.LoadedMetadata:   // 已加载足够数据，可确定时长与尺寸
                    var rawTrue = new RawBool(true);
                    var frameRate = _mediaEngineEx.GetStreamFrameRate();

                    var hasVideo = _mediaEngineEx.HasVideo() == rawTrue;
                    var hasAudio = _mediaEngineEx.HasAudio() == rawTrue;

                    try
                    {
                        _mediaEngineEx.GetNativeVideoSize(out int width, out int height);
                        DispatcherInvoke(() =>
                        {
                            HasAudio = hasAudio;
                            HasVideo = hasVideo;

                            FrameWidth = width;
                            FrameHeight = height;

                            FrameRate = frameRate;

                            //MediaOpened?.Invoke(this, EventArgs.Empty);
                        });
                    }
                    catch (Exception ex)
                    {
                        Trace.TraceWarning($"{nameof(MEMediaElement)} MediaEngineEvent.LoadedMetadata Exception: {ex.Message}");
                    }
                    break;

                case MediaEngineEvent.LoadedData:   // 已加载足够数据，可呈现内容（如首帧)
                case MediaEngineEvent.Waiting:      // 下一帧不可用，播放暂停等待
                    break;

                case MediaEngineEvent.Ended:    // 播放到末尾；Loop == true 时不发
                    DispatcherInvoke(() =>
                    {
                        IsPaused = true;
                        CurrentTime = TimeSpan.Zero;
                        //MediaEnded?.Invoke(this, EventArgs.Empty);
                    });
                    break;

                case MediaEngineEvent.FirstFrameReady:  // 首帧就绪，可呈现
                    //if (MediaFirstFrame != null)
                    //    DispatcherInvoke(() => MediaFirstFrame.Invoke(this, EventArgs.Empty));
                    break;

                case MediaEngineEvent.DurationChange:
                    var duration = _mediaEngineEx.Duration;
                    if (duration < 0 || double.IsNaN(duration)) break;
                    DispatcherInvoke(() => Duration = TimeSpan.FromSeconds(duration));
                    break;

                case MediaEngineEvent.Seeked:
                    var currentTime = _mediaEngineEx.CurrentTime;
                    if (currentTime < 0 || double.IsNaN(currentTime)) break;
                    DispatcherInvoke(() => CurrentTime = TimeSpan.FromSeconds(currentTime));
                    break;
            }

            if (MediaEventChanged != null)
                DispatcherInvoke(() => MediaEventChanged.Invoke(this, new MediaChangedEventArgs(mediaEvent, param1, param2)));
        }

        /// <summary> 渲染线程 </summary> 
        private void RenderLoop(CancellationToken cancellationToken)
        {
            Trace.WriteLine($"Start Render Thread......{Thread.CurrentThread.ManagedThreadId}");
            
            const int IdleSleepMs = 4;
            const int FrameIntervalMs = 16;

            int width = 0, height = 0;
            int lastWidth = -1, lastHeight = -1;
            // pts MFTIME 1s = pts / 10000000.0
            long pts = 0, lastPts = long.MinValue;            
            var srcNorRect = new VideoNormalizedRect { Left = 0, Top = 0, Right = 1, Bottom = 1 };

            _mediaEngineEx.Play();
            Trace.WriteLine($"srcNorRect:{srcNorRect}");

            while (!cancellationToken.IsCancellationRequested)
            {
                var device = _d3d11Device;
                var engine = _mediaEngineEx;
                if (device == null || device.IsDisposed) break;
                if (engine == null || engine.IsDisposed) break;

                if (engine.IsPaused)
                {
                    cancellationToken.WaitHandle.WaitOne(IdleSleepMs);
                    continue;
                }

                //if (!engine.HasVideo()) break;
                
                #region 获取、检查 Pts 是否有推进
                try
                {
                    engine.OnVideoStreamTick(out pts);
                }
                catch (SharpDXException ex)
                {
                    Trace.TraceWarning($"{nameof(MEMediaElement)} OnVideoStreamTick Exception:{ex.GetType().Name} Result:{ex.ResultCode} Message:{ex.Message} {ex}");
                    cancellationToken.WaitHandle.WaitOne(FrameIntervalMs);
                    continue;
                }
                if (pts == lastPts)
                {
                    cancellationToken.WaitHandle.WaitOne(IdleSleepMs);
                    continue;
                }
                lastPts = pts;
                Trace.WriteLine($"Pts:{pts}");
                #endregion

                #region 创建纹理，让其尽量达到无缝显示
                try
                {
                    _mediaEngineEx.GetNativeVideoSize(out width, out height);
                    if (width <= 1 || height <= 1)
                    {
                        Trace.TraceWarning($"{nameof(MEMediaElement)} GetNativeVideoSize {width}x{height}");
                        cancellationToken.WaitHandle.WaitOne(16);
                        continue;
                    }
                    if (_d3d11SharedTexture == null || _d3d11SharedTexture.IsDisposed || width != lastWidth || height != lastWidth)
                    {
                        lastWidth = width;
                        lastHeight = height;
                        this.Dispatcher.Invoke(() => CreateTextures(width, height));
                    }
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{nameof(MEMediaElement)} GetNativeVideoSize {width}x{height}: ({ex.GetType().Name}){ex.Message}");
                    cancellationToken.WaitHandle.WaitOne(2);
                    continue;
                }
                #endregion

                #region 把当前帧 blit 到 DXGI Surface
                try
                {
                    var dstRawRect = new RawRectangle(0, 0, width, height);
                    using (var surface = _d3d11SharedTexture.QueryInterface<SharpDX.DXGI.Surface>())
                        engine.TransferVideoFrame(surface, srcNorRect, dstRawRect, null);
                    device.ImmediateContext.Flush();
                }
                catch (Exception ex)
                {
                    Trace.TraceWarning($"{nameof(MEMediaElement)} TransferVideoFrame {width}x{height}: {ex.Message}");
                    cancellationToken.WaitHandle.WaitOne(FrameIntervalMs);
                    continue;
                }
                #endregion

                // 刷新显示
                var currentTime = engine.CurrentTime;
                DispatcherInvoke(() =>
                {
                    UpdateDisplay();
                    CurrentTime = TimeSpan.FromSeconds(currentTime);
                });
            }

            Trace.WriteLine($"Exit Render Thread ....");
        }

        #region Public Method
        /// <summary>开始/继续播放。</summary>
        /// <remarks>这里会出现先创建渲染线程，那如果是音频文件，线程就已经启来了？还是必须等 MediaEngine.Load() 完成？</remarks>
        public void Play()
        {
            if (MFSource.IsImageExtension()) return;
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed) return;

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
        /// <summary>暂停播放。</summary>
        public void Pause()
        {
            if (Duration <= TimeSpan.Zero) return;
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed) return;

            _mediaEngineEx.Pause();
        }
        /// <summary>停止播放并回到起点。</summary>
        public void Stop()
        {
            if (Duration <= TimeSpan.Zero) return;
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed) return;

            _mediaEngineEx.Pause();
            try { _mediaEngineEx.CurrentTime = 0; }
            catch (Exception ex) { Trace.TraceWarning($"{nameof(MEMediaElement)} Stop Exception: {ex.Message}");  }

            IsPaused = true;
            CurrentTime = TimeSpan.Zero;

            try { _renderCts?.Cancel(); } catch { }
            try { _renderTask?.Wait(100); _renderTask?.Dispose(); } finally { _renderTask = null; }
            try { _renderCts?.Dispose(); } finally { _renderCts = null; }
        }
        /// <summary> 定位到指定时间点播放。 </summary> 
        public void Seek(TimeSpan position)
        {
            if (Duration <= TimeSpan.Zero) return;
            if (_mediaEngineEx == null || _mediaEngineEx.IsDisposed || _mediaEngineEx.IsSeeking) return;

            if (position > Duration) position = Duration;
            if (position < TimeSpan.Zero) position = TimeSpan.Zero;

            try { _mediaEngineEx.CurrentTime = position.TotalSeconds; }
            catch (Exception ex) { Trace.TraceWarning($"{nameof(MEMediaElement)} Seek {position} Exception: {ex.Message}"); }
        }
        #endregion

        #region Static Method        
        /// <summary>用 WPF 解码图片并冻结后返回，可用于运行时上屏与设计模式预览。</summary>
        private static BitmapImage LoadBitmap(string uriString)
        {
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(uriString);
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        #endregion
    }

    internal static class MFExtensions
    {
        /// <summary> 创建占位设计  </summary>
        public static ImageSource CreateDesignPlaceholder(string text)
        {
            var group = new DrawingGroup();
            using (var dc = group.Open())
            {
                dc.DrawRectangle(new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x2B, 0x2B, 0x2B)), null, new Rect(0, 0, 320, 180));

                var triangle = new StreamGeometry();
                using (var g = triangle.Open())
                {
                    g.BeginFigure(new System.Windows.Point(140, 65), true, true);
                    g.LineTo(new System.Windows.Point(140, 115), true, true);
                    g.LineTo(new System.Windows.Point(185, 90), true, true);
                }
                triangle.Freeze();
                dc.DrawGeometry(new SolidColorBrush(Colors.LightGray), null, triangle);

                var formattedText = new FormattedText(text, System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 14, Brushes.Gray, 1.0);
                dc.DrawText(formattedText, new System.Windows.Point(12, 150));
            }
            group.Freeze();
            return new DrawingImage(group);
        }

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
                catch (SharpDXException)
                {
                    continue;   // 音频流无此属性，跳过
                }
            }

            return 0;
        }

        /// <summary>
        /// 判断文件名（或路径）的扩展名是否为常见视频格式。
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
        /// 判断文件名（或路径）的扩展名是否为常见图片格式。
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
        /// 判断文件名（或路径）的扩展名是否为常见音频频格式。
        /// <para>扩展名比较忽略大小写，支持：mp3, wav。</para>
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
