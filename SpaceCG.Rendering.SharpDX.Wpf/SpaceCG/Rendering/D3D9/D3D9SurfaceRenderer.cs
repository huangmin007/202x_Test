using System;
using System.Diagnostics;
using SharpDX.Direct3D9;
using SpaceCG.Rendering.Core;

namespace SpaceCG.Rendering.D3D9
{
    /// <summary>
    /// [GPU->GPU] D3D9 渲染 <see cref="PixelFormat.DXVA2_VLD"/> 像素格式的渲染器
    /// <para>参考：https://www.cnblogs.com/judgeou/p/14724951.html </para>
    /// </summary>
    public sealed class D3D9SurfaceRenderer : D3D9RendererBase
    {
        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <param name="format"></param>
        public D3D9SurfaceRenderer(int width, int height, PixelFormat format) : base(width, height, format)
        {
        }

        /// <inheritdoc /> 
        public override unsafe void RenderFrame(FrameView frame)
        {
            base.RenderFrame(frame);

            var d3d9Surface = frame.GetResource<SharpDX.Direct3D9.Surface>();
            if (d3d9Surface == null) return;

            if (D3D9RenderTargetTexture == null || D3D9RenderTargetSurface == null)
                CreateD3D9RenderTexture(d3d9Surface.Device);

            d3d9Surface.Device.StretchRectangle(d3d9Surface, D3D9RenderTargetSurface, TextureFilter.Linear);
        }
    }

}
