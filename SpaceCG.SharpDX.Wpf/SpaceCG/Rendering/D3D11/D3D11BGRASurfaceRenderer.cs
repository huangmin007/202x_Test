using System;
using System.Diagnostics;
using SharpDX.Direct3D11;
using SpaceCG.Media;
using SpaceCG.Rendering;

namespace SpaceCG.Rendering.D3D11
{
    /// <summary>
    /// [GPU?-GPU?] D3D11 渲染 <see cref="PixelFormat.BGRA"/>（B8G8R8A8_UNorm GPU 纹理）像素格式的渲染器。
    /// </summary>
    /// <remarks>BGRA8 纹理无需色彩转换，直接复制到共享纹理；仅借用输入纹理，不缓存、不释放。</remarks>
    public sealed class D3D11BGRASurfaceRenderer : D3D11RendererBase
    {
        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <param name="d3d11Device">D3D11 Device</param>
        public D3D11BGRASurfaceRenderer(int width, int height, SharpDX.Direct3D11.Device d3d11Device) : base(width, height, PixelFormat.BGRA)
        {
            CreateD3D11SharedTexture(d3d11Device);
        }

        /// <inheritdoc />
        public override void RenderFrame(MediaFrame frame)
        {
            base.RenderFrame(frame);
            
            var texture = frame.GetResource<Texture2D>();
            if (texture == null || texture.IsDisposed)
            {
                Trace.TraceWarning($"D3D11BGRASurfaceRenderer: 帧资源不是有效的 Texture2D（Resource={frame.Resource}）");
                return;
            }

            var format = texture.Description.Format;
            if (format != SharpDX.DXGI.Format.B8G8R8A8_UNorm)
            {
                Trace.TraceWarning($"D3D11BGRASurfaceRenderer: 帧纹理格式为 {format}，期望 B8G8R8A8_UNorm，可能花屏");
                return;
            }
                        
            var context = texture.Device.ImmediateContext;
            context.CopyResource(texture, D3D11BGRASharedTexture);

            // Flush 保证 D3D9 经共享句柄读到最新内容。
            context.Flush();
        }
    }
}
