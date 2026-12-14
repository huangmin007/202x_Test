using System.Diagnostics;
using SharpDX.Direct3D11;
using SpaceCG.Rendering.Core;

namespace SpaceCG.Rendering.D3D11
{
    /// <summary>
    /// [GPU-GPU] D3D11 渲染 <see cref="PixelFormat.D3D11"/> 像素格式的渲染器
    /// </summary>
    public sealed class D3D11SurfaceRenderer : D3D11VideoProcessorRenderer
    {
        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        public D3D11SurfaceRenderer(int width, int height) : base(width, height, PixelFormat.D3D11)
        {
        }

        /// <inheritdoc /> 
        public override unsafe void RenderFrame(MediaFrame frame)
        {
            base.RenderFrame(frame);

            var texture2d = frame.GetResource<Texture2D>();
            if (texture2d == null || texture2d.IsDisposed)
            {
                Trace.TraceWarning($"D3D11SurfaceRenderer: 帧资源不是有效的 Direct3D11.Texture2D（Resource={frame.Resource}）");
                return;
            }

            RenderNV12Texture2D(texture2d, (int)frame.Reserved);
        }
    }
}
