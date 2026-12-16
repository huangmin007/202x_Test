using System;
using SharpDX.Direct3D11;
using SpaceCG.Extensions;
using SpaceCG.Media;
using SpaceCG.Rendering;

namespace SpaceCG.Rendering.D3D11
{
    /// <summary>
    /// [CPU(Planar)-GPU] D3D11 渲染 <see cref="PixelFormat.NV12"/> 像素格式的渲染器
    /// </summary>
    public class D3D11NV12Renderer : D3D11VideoProcessorRenderer
    {
        private Device _d3d11Device;

        private Texture2D _nv12Texture;

        /// <summary>
        /// D3D11 NV12 纹理
        /// </summary>
        protected Texture2D D3D11NV12Texture => _nv12Texture;

#if false
        /// <summary>
        /// [CPU(Planar)-GPU] D3D11 <see cref="PixelFormat.NV12"/> 像素格式的渲染器
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <param name="d3d11Device">D3D11 Device</param>
        public D3D11NV12Renderer(int width, int height, SharpDX.Direct3D11.Device d3d11Device) : base(width, height, PixelFormat.NV12)
        {
            CreateD3D11VideoProcessor(d3d11Device);
            CreateD3D11NV12Texture(d3d11Device);
        }
#endif
        /// <summary>
        /// [CPU(Planar)-GPU] D3D11 <see cref="PixelFormat.NV12"/> 像素格式的渲染器
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <param name="adapterIndex"></param>
        public D3D11NV12Renderer(int width, int height, int adapterIndex) : base(width, height, PixelFormat.NV12)
        {
            if (adapterIndex < 0 || adapterIndex >= DxResourceExtensions.AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            var adapterLuid = DxResourceExtensions.GetAdapterLuid(adapterIndex);
            _d3d11Device = DxResourceExtensions.CreateD3D11Device(adapterLuid);

            CreateD3D11VideoProcessor(_d3d11Device);
            CreateD3D11NV12Texture(_d3d11Device);
        }

        /// <summary>
        /// 创建 D3D11 NV12 纹理
        /// </summary>
        /// <param name="d3d11Device"></param>
        protected void CreateD3D11NV12Texture(Device d3d11Device)
        {
            var nv12Description = new Texture2DDescription
            {
                Width = Width,
                Height = Height,
                Format = SharpDX.DXGI.Format.NV12,
                ArraySize = 1,
                MipLevels = 1,
                Usage = ResourceUsage.Dynamic,
                BindFlags = BindFlags.Decoder | BindFlags.ShaderResource,
                CpuAccessFlags = CpuAccessFlags.Write,
                SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0)
            };

            _nv12Texture = new Texture2D(d3d11Device, nv12Description);
        }

        /// <inheritdoc /> 
        public override unsafe void RenderFrame(MediaFrame frame)
        {
            base.RenderFrame(frame);

            // 按紧密排列上传 Y/UV 平面（当前未处理非零 stride）。
            var yPitch = frame.Linesize[0];
            var uvPitch = frame.Linesize[1];
            var deviceContext = _nv12Texture.Device.ImmediateContext;

            try
            {
                var mappedResource = deviceContext.MapSubresource(_nv12Texture, 0, MapMode.WriteDiscard, MapFlags.None);

                // Y
                var ySize = frame.Width * frame.Height;
                System.Buffer.MemoryCopy((byte*)frame.Data[0], (byte*)mappedResource.DataPointer, ySize, ySize);

                // UV
                var uvSize = frame.Width * frame.Height / 2;
                System.Buffer.MemoryCopy((byte*)frame.Data[1], (byte*)(mappedResource.DataPointer + ySize), uvSize, uvSize);
            }
            finally
            {
                deviceContext.UnmapSubresource(_nv12Texture, 0);
            }

            RenderNV12Texture2D(_nv12Texture, 0);
        }

        /// <inheritdoc /> 
        public override void Dispose()
        {
            base.Dispose();
            try { _nv12Texture?.Dispose(); } finally { _nv12Texture = null; }
            try { _d3d11Device?.Dispose(); } finally { _d3d11Device = null; }
        }
    }
}
