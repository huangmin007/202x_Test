using SharpDX.Direct3D11;
using SpaceCG.Rendering.Core;
using SpaceCG.Rendering.D3D9;

namespace SpaceCG.Rendering.D3D11
{
    /// <summary>
    /// [CPU(Planar)-GPU] D3D11 渲染 <see cref="PixelFormat.NV12"/> 像素格式的渲染器
    /// </summary>
    public class D3D11NV12Renderer : D3D11VideoProcessorRenderer
    {
        /// <summary>
        /// D3D11 NV12 纹理
        /// </summary>
        protected Texture2D D3D11NV12Texture { get; private set; }

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        public D3D11NV12Renderer(int width, int height) : base(width, height, PixelFormat.NV12)
        {
            var adapterIndex = D3D9Extensions.SelectAdapterIndex();
            var adapterLuid = D3D9Extensions.GetAdapterLuid(adapterIndex);
            CreateD3D11Device(adapterLuid);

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
            D3D11NV12Texture = new Texture2D(D3D11Device, nv12Description);
        }

        /// <inheritdoc /> 
        public override unsafe void RenderFrame(MediaFrame frame)
        {
            base.RenderFrame(frame);

            // 按紧密排列上传 Y/UV 平面（当前未处理非零 stride）。
            var yPitch = frame.Linesize[0];
            var uvPitch = frame.Linesize[1];
            var deviceContext = D3D11Device.ImmediateContext;

            try
            {
                var mappedResource = deviceContext.MapSubresource(D3D11NV12Texture, 0, MapMode.WriteDiscard, MapFlags.None);

                // Y
                var ySize = frame.Width * frame.Height;
                System.Buffer.MemoryCopy((byte*)frame.Data[0], (byte*)mappedResource.DataPointer, ySize, ySize);

                // UV
                var uvSize = frame.Width * frame.Height / 2;
                System.Buffer.MemoryCopy((byte*)frame.Data[1], (byte*)(mappedResource.DataPointer + ySize), uvSize, uvSize);
            }
            finally
            {
                deviceContext.UnmapSubresource(D3D11NV12Texture, 0);
            }

            RenderNV12Texture2D(D3D11NV12Texture, 0);
        }

        /// <inheritdoc /> 
        public override void Dispose()
        {
            base.Dispose();
            try { D3D11NV12Texture?.Dispose(); } finally { D3D11NV12Texture = null; }
        }
    }
}
