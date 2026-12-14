using System;
using SharpDX;
using System.Diagnostics;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.Direct3D9;
using SharpDX.DXGI;
using SpaceCG.Rendering.Core;
using SpaceCG.Rendering.D3D9;

namespace SpaceCG.Rendering.D3D11
{
    /// <summary>D3D11 共享纹理渲染器基类，继承 <see cref="D3D9RendererBase"/> 以复用 D3D9 RenderTarget。</summary>
    /// <remarks>D3D11 侧创建 BGRA8 共享纹理，D3D9 侧按共享句柄创建 D3DImage 的 RenderTarget。</remarks>
    public abstract class D3D11RendererBase : D3D9RendererBase
    {
        /// <summary>D3D11 BGRA8 共享纹理，作为渲染输出目标。</summary>
        protected Texture2D D3D11BGRASharedTexture { get; private set; }

        /// <summary> 自创建的 D3D11 设备。</summary>
        protected SharpDX.Direct3D11.Device D3D11Device { get; private set; }

        /// <summary>当前设备所在适配器的 LUID。</summary>
        public long AdapterLuid { get; private set; }

        /// <summary>创建 D3D11 共享纹理渲染器基类。</summary>
        protected D3D11RendererBase(int width, int height, PixelFormat format) : base(width, height, format)
        {
            
        }

        /// <summary>按适配器 LUID 创建 D3D11 设备。</summary>
        /// <param name="adapterLuid">适配器 LUID。</param>
        protected void CreateD3D11Device(long adapterLuid)
        {
            if (D3D11Device != null)
            {
                Trace.TraceWarning($"请勿重复创建 D3D11 Device。");
                return;
            }
            if (adapterLuid < 0) throw new ArgumentException(nameof(adapterLuid));

            var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
            FeatureLevel[][] levelGroups =
            {
                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                new[] { FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 },
                new[] { FeatureLevel.Level_9_3, FeatureLevel.Level_9_2, FeatureLevel.Level_9_1 },
            };

            SharpDX.Direct3D11.Device device = null;

            using (var factory = new Factory4())
            using (var adapter = factory.GetAdapterByLuid(adapterLuid))
            {
                foreach (var levels in levelGroups)
                {
                    try
                    {
                        device = new SharpDX.Direct3D11.Device(adapter, flags, levels);
                        break;
                    }
                    catch (SharpDXException ex)
                    {
                        Trace.TraceWarning($"D3D11Shared feature level {levels[0]} unavailable: {ex.Message}");
                    }
                }

                if (device == null)
                    throw new InvalidOperationException("无法创建任何可用 feature level 的 D3D11 硬件设备。");

                using (var multithread = device.QueryInterface<SharpDX.Direct3D11.Multithread>())
                {
                    multithread.SetMultithreadProtected(true);
                }

                D3D11Device = device;
                AdapterLuid = adapterLuid;
            }
        }

        /// <summary>按当前选择的适配器创建 D3D11 设备与共享纹理。</summary>
        protected void CreateD3D11SharedTexture()
        {
            var adapterIndex = D3D9Extensions.SelectAdapterIndex();
            var adapterLuid = D3D9Extensions.GetAdapterLuid(adapterIndex);

            CreateD3D11Device(adapterLuid);
            CreateD3D11SharedTexture(D3D11Device);
        }

        /// <summary>创建 BGRA8 共享纹理，并以其共享句柄创建 D3D9 RenderTarget。</summary>
        protected void CreateD3D11SharedTexture(SharpDX.Direct3D11.Device d3d11Device)
        {
            if (d3d11Device == null || d3d11Device.IsDisposed) 
                throw new ArgumentNullException(nameof(d3d11Device));

            try { D3D11BGRASharedTexture?.Dispose(); } finally { D3D11BGRASharedTexture = null; }

            var sharedDescription = new Texture2DDescription()
            {
                Width = Width,
                Height = Height,
                Format = SharpDX.DXGI.Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = ResourceUsage.Default,
                OptionFlags = ResourceOptionFlags.Shared,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
            };

            D3D11BGRASharedTexture = new Texture2D(d3d11Device, sharedDescription);

            using (var dxgiDevice = d3d11Device.QueryInterface<SharpDX.DXGI.Device>())
            {
                using (var adapter = dxgiDevice.GetParent<Adapter>())
                {
                    AdapterLuid = adapter.Description.Luid;
                }
            }

            // 创建 D3D9 纹理，用于输出显示
            IntPtr sharedHandle = D3D11BGRASharedTexture.GetSharedHandle();

            CreateD3D9RenderTexture(AdapterLuid, ref sharedHandle);
        }

        /// <inheritdoc /> 
        public override void Dispose()
        {
            base.Dispose();

            try { D3D11BGRASharedTexture?.Dispose(); } finally { D3D11BGRASharedTexture = null; }
            try { D3D11Device?.Dispose(); } finally { D3D11Device = null; }
        }
    }
}
