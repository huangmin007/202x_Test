using System;
using System.Diagnostics;
using SharpDX.Direct3D9;
using SpaceCG.Rendering.Core;

namespace SpaceCG.Rendering.D3D9
{
    /// <summary>将 <see cref="PixelFormat.DXVA2_VLD"/> 格式的 D3D9 Surface 帧绘制到自有 RenderTarget；仅借用帧资源。</summary>
    public sealed class D3D9SurfaceRenderer : D3D9RendererBase
    {
        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        public D3D9SurfaceRenderer(int width, int height) : base(width, height, PixelFormat.DXVA2_VLD)
        {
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

            if (D3D9RenderTargetSurface == null)
            {
                CreateD3D9RenderTexture(d3d9Surface.Device);
            }

            d3d9Surface.Device.StretchRectangle(d3d9Surface, D3D9RenderTargetSurface, TextureFilter.Linear);
        }
    }

}
