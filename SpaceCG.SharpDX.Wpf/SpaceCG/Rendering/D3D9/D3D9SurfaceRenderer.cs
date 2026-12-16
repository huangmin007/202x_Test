using System;
using System.Diagnostics;
using SharpDX.Direct3D9;
using SpaceCG.Media;
using SpaceCG.Rendering;

namespace SpaceCG.Rendering.D3D9
{
    /// <summary>将 <see cref="PixelFormat.DXVA2_VLD"/> 格式的 D3D9 Surface 帧绘制到自有 RenderTarget；仅借用帧资源。</summary>
    public sealed class D3D9SurfaceRenderer : D3D9RendererBase
    {
        /// <summary>
        /// [GPU-GPU] D3D9 <see cref="PixelFormat.DXVA2_VLD"/> 像素格式的渲染器
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <param name="device">D3D9 Device</param>
        public D3D9SurfaceRenderer(int width, int height, Device device) : base(width, height, PixelFormat.DXVA2_VLD)
        {
            var sharedHandle = IntPtr.Zero;
            CreateD3D9RenderTargetTexture(device, ref sharedHandle);
        }

        /// <inheritdoc /> 
        public override unsafe void RenderFrame(MediaFrame frame)
        {
            base.RenderFrame(frame);

            var d3d9Surface = frame.GetResource<SharpDX.Direct3D9.Surface>();
            if (d3d9Surface == null || d3d9Surface.IsDisposed)
            {
                Trace.TraceWarning($"D3D9SurfaceRenderer: 帧资源不是有效的 Direct3D9.Surface（Resource={frame.Resource}）");
                return;
            }

            d3d9Surface.Device.StretchRectangle(d3d9Surface, D3D9RenderTargetSurface, TextureFilter.Linear);
        }
    }

}
