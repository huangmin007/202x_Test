using System;
using System.Diagnostics;
using SharpDX.Direct3D11;
using SpaceCG.Rendering.Core;
using SpaceCG.Rendering.D3D9;

namespace SpaceCG.Rendering.D3D11
{
    /// <summary>D3D11 共享纹理渲染器基类，继承 <see cref="D3D9RendererBase"/> 以复用 D3D9 RenderTarget。</summary>
    /// <remarks>D3D11 侧创建 BGRA8 共享纹理，D3D9 侧按共享句柄创建 D3DImage 的 RenderTarget。</remarks>
    public abstract class D3D11RendererBase : D3D9RendererBase
    {
        private SharpDX.Direct3D9.Device _d3d9Device;
        private SharpDX.Direct3D11.Texture2D _d3d11Texture2D;

        /// <summary>D3D11 BGRA8 共享纹理，作为渲染输出目标。</summary>
        protected Texture2D D3D11BGRASharedTexture => _d3d11Texture2D;

        /// <summary>创建 D3D11 共享纹理渲染器基类。</summary>
        protected D3D11RendererBase(int width, int height, PixelFormat format) : base(width, height, format)
        {
            
        }

        /// <summary>创建 BGRA8 共享纹理，并以其共享句柄创建 D3D9 RenderTarget。</summary>
        protected void CreateD3D11SharedTexture(SharpDX.Direct3D11.Device d3d11Device)
        {
            if (d3d11Device == null || d3d11Device.IsDisposed) 
                throw new ArgumentNullException(nameof(d3d11Device));

            #region 创建 D3D11 共享纹理
            if (_d3d11Texture2D != null && !_d3d11Texture2D.IsDisposed)
            {
                Trace.TraceWarning($"请勿重复创建 D3D11 Shared Texture2D.");
                return;
            }
            try { _d3d11Texture2D?.Dispose(); } finally { _d3d11Texture2D = null; }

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
            _d3d11Texture2D = new Texture2D(d3d11Device, sharedDescription);
            #endregion

            #region 创建 D3D9 设备及RT纹理
            var adapterIndex = DxResourceExtensions.GetAdapterIndex(d3d11Device);
            _d3d9Device = DxResourceExtensions.CreateD3D9Device(adapterIndex);

            IntPtr sharedHandle = IntPtr.Zero;
            using (var resource = _d3d11Texture2D.QueryInterface<SharpDX.DXGI.Resource>())
            {
                sharedHandle = resource.SharedHandle;
            }
            CreateD3D9RenderTargetTexture(_d3d9Device, ref sharedHandle);
            #endregion
        }

        /// <inheritdoc /> 
        public override void Dispose()
        {
            base.Dispose();

            try { _d3d9Device?.Dispose(); } finally { _d3d9Device = null; }
            try { _d3d11Texture2D?.Dispose(); } finally { _d3d11Texture2D = null; }
        }
    }
}
