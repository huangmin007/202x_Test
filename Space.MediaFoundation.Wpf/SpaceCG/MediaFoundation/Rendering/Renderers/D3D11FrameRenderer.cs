using System;
using System.Diagnostics;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SharpDX.Mathematics.Interop;
using SpaceCG.MediaFoundation.Rendering.Devices;
using D3D9 = SharpDX.Direct3D9;
using D3D11Device = SharpDX.Direct3D11.Device;

namespace SpaceCG.MediaFoundation.Rendering.Renderers
{
    /// <summary>
    /// D3D11 GPU 帧渲染器：接收同设备（或可共享）的 D3D11 纹理，经 BGRA 共享纹理 → D3D9 打开 → StretchRectangle → RenderTarget。
    /// <para>支持 D3D11Bgra（CopyResource 直通）与 D3D11Nv12（VideoProcessor 转 BGRA）两种输入。</para>
    /// <para>所有 D3D11 ImmediateContext 操作集中在渲染线程并持有设备对 SyncRoot，避免与解码线程并发。</para>
    /// </summary>
    public sealed class D3D11FrameRenderer : D3D9RenderTargetBase
    {
        private Texture2D _sharedBgra;
        private D3D9.Texture _d3d9SharedSource;
        private D3D9.Surface _d3d9SharedSourceSurface;

        // NV12 路径的 VideoProcessor 资源
        private VideoDevice _videoDevice;
        private VideoContext _videoContext;
        private VideoProcessorEnumerator _vpEnumerator;
        private VideoProcessor _videoProcessor;
        private VideoProcessorOutputView _vpOutput;
        private bool _nv12Initialized;
        private int _vpWidth, _vpHeight;

        private readonly PixelFormat _inputFormat;

        public D3D11FrameRenderer(RenderDevicePair devices, int width, int height, PixelFormat inputFormat) : base(devices, width, height, inputFormat)
        {
            if (inputFormat != PixelFormat.D3D11Bgra && inputFormat != PixelFormat.D3D11Nv12 && inputFormat != PixelFormat.D3D11P010)
                throw new ArgumentException($"D3D11FrameRenderer 不接受输入格式：{inputFormat}", nameof(inputFormat));

            _inputFormat = inputFormat;
        }

        private void EnsureSharedBgra()
        {
            if (_sharedBgra != null) return;

            lock (Devices.SyncRoot)
            {
                if (_sharedBgra != null) return;

                var desc = new Texture2DDescription
                {
                    Width = Width,
                    Height = Height,
                    Format = SharpDX.DXGI.Format.B8G8R8A8_UNorm,
                    ArraySize = 1,
                    MipLevels = 1,
                    Usage = ResourceUsage.Default,
                    OptionFlags = ResourceOptionFlags.Shared,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                    SampleDescription = new SampleDescription(1, 0),
                };
                _sharedBgra = new Texture2D(Devices.Device11, desc);

                try
                {
                    IntPtr sharedHandle;
                    using (var dxgiResource = _sharedBgra.QueryInterface<SharpDX.DXGI.Resource>())
                        sharedHandle = dxgiResource.SharedHandle;
                    _d3d9SharedSource = new D3D9.Texture(
                        Devices.Device9, Width, Height, 1,
                        D3D9.Usage.None, D3D9.Format.A8R8G8B8, D3D9.Pool.Default, ref sharedHandle);
                    _d3d9SharedSourceSurface = _d3d9SharedSource.GetSurfaceLevel(0);
                }
                catch
                {
                    DisposeShared();
                    throw;
                }
            }
        }

        /// <inheritdoc />
        public override void RenderFrame(MediaFrame frame)
        {
            EnsureFrame(frame);
            var texture = frame.GetResource<Texture2D>();
            if (texture == null || texture.IsDisposed)
            {
                Trace.TraceWarning("D3D11FrameRenderer: 帧资源不是有效的 D3D11 Texture2D。");
                return;
            }

            // 设备归属校验：CopyResource / VideoProcessor 要求源纹理与渲染设备同属一台 D3D11 Device。
            // 若解码层声明了 DeviceOwner，先做引用一致性检查，避免跨设备调用产生非法结果或驱动崩溃。
            if (frame.DeviceOwner is D3D11Device owner && !ReferenceEquals(owner, Devices.Device11))
            {
                Trace.TraceError("D3D11FrameRenderer: 帧纹理来自另一台 D3D11 设备，跨设备 CopyResource 非法。请用注入式构造让解码器与渲染器共享同一 RenderDevicePair，或改走 CPU 回读路径。");
                return;
            }

            EnsureSharedBgra();

            lock (Devices.SyncRoot)
            {
                var ctx = Devices.Device11.ImmediateContext;
                if (_inputFormat == PixelFormat.D3D11Bgra)
                {
                    if (texture != _sharedBgra)
                        ctx.CopyResource(texture, _sharedBgra);
                }
                else
                {
                    // NV12 / P010 → BGRA：VideoProcessor
                    EnsureVideoProcessorLocked();
                    RenderNv12Locked(texture, frame.SubresourceIndex, ctx);
                }
                ctx.Flush();
            }

            // 共享纹理 → D3D9 RenderTarget → D3DImage
            lock (Devices.SyncRoot)
            {
                Devices.Device9.StretchRectangle(_d3d9SharedSourceSurface, RenderSurface, D3D9.TextureFilter.None);
            }
        }

        // 已在 SyncRoot 内调用
        private void EnsureVideoProcessorLocked()
        {
            if (_nv12Initialized && _vpWidth == Width && _vpHeight == Height) return;
            ReleaseVideoProcessor();
            _videoDevice = Devices.Device11.QueryInterface<VideoDevice>();
            _videoContext = Devices.Device11.ImmediateContext.QueryInterface<VideoContext>();
            var content = new VideoProcessorContentDescription
            {
                InputFrameFormat = VideoFrameFormat.Progressive,
                InputWidth = Width,
                InputHeight = Height,
                OutputWidth = Width,
                OutputHeight = Height,
                Usage = VideoUsage.PlaybackNormal,
            };
            _videoDevice.CreateVideoProcessorEnumerator(ref content, out _vpEnumerator);
            _videoDevice.CreateVideoProcessor(_vpEnumerator, 0, out _videoProcessor);
            var outDesc = new VideoProcessorOutputViewDescription
            {
                Dimension = VpovDimension.Texture2D,
                Texture2D = new Texture2DVpov { MipSlice = 0 },
            };
            _videoDevice.CreateVideoProcessorOutputView(_sharedBgra, _vpEnumerator, outDesc, out _vpOutput);
            _vpWidth = Width;
            _vpHeight = Height;
            _nv12Initialized = true;
        }

        private void RenderNv12Locked(Texture2D texture, int arraySlice, DeviceContext ctx)
        {
            var inDesc = new VideoProcessorInputViewDescription
            {
                FourCC = 0,
                Dimension = VpivDimension.Texture2D,
                Texture2D = new Texture2DVpiv { MipSlice = 0, ArraySlice = arraySlice },
            };
            _videoDevice.CreateVideoProcessorInputView(texture, _vpEnumerator, inDesc, out var inputView);
            try
            {
                var stream = new VideoProcessorStream
                {
                    Enable = new RawBool(true),
                    OutputIndex = 0,
                    InputFrameOrField = 0,
                    PastFrames = 0,
                    FutureFrames = 0,
                    PInputSurface = inputView,
                };
                _videoContext.VideoProcessorBlt(_videoProcessor, _vpOutput, 0, 1, new[] { stream });
                ctx.Flush();
            }
            finally
            {
                inputView?.Dispose();
            }
        }

        private void ReleaseVideoProcessor()
        {
            try { _vpOutput?.Dispose(); } catch { } finally { _vpOutput = null; }
            try { _videoProcessor?.Dispose(); } catch { } finally { _videoProcessor = null; }
            try { _vpEnumerator?.Dispose(); } catch { } finally { _vpEnumerator = null; }
            try { _videoContext?.Dispose(); } catch { } finally { _videoContext = null; }
            try { _videoDevice?.Dispose(); } catch { } finally { _videoDevice = null; }
            _nv12Initialized = false;
        }

        private void DisposeShared()
        {
            try { _d3d9SharedSourceSurface?.Dispose(); } catch { } finally { _d3d9SharedSourceSurface = null; }
            try { _d3d9SharedSource?.Dispose(); } catch { } finally { _d3d9SharedSource = null; }
            try { _sharedBgra?.Dispose(); } catch { } finally { _sharedBgra = null; }
        }

        public override void Dispose()
        {
            ReleaseVideoProcessor();
            lock (Devices.SyncRoot)
                DisposeShared();
            base.Dispose();
        }
    }
}
