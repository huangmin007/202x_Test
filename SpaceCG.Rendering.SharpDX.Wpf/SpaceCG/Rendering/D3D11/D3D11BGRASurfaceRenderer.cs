using System;
using System.Diagnostics;
using SharpDX.Direct3D11;
using SpaceCG.Rendering.Core;

namespace SpaceCG.Rendering.D3D11
{
    /// <summary>
    /// [GPU-GPU] D3D11 渲染 <see cref="PixelFormat.BGRA"/>（B8G8R8A8_UNorm GPU 纹理）像素格式的渲染器。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 典型生产者：MF MediaEngine 帧服务器模式（TransferVideoFrame 输出 B8G8R8A8_UNorm 纹理）。
    /// BGRA 纹理无需 VideoProcessor 色彩转换，直接 CopyResource 进 D3D11 BGRA 共享纹理
    /// （共享纹理与帧纹理同设备创建，保证 CopyResource 合法），随后经基类的
    /// D3D9 共享句柄链路送 D3DImage 上屏。
    /// </para>
    /// <para>
    /// 注意：帧纹理对象的生命周期由生产者管理，本渲染器每帧通过 <see cref="FrameView.Resource"/>
    /// 临时借用，不缓存、不释放。
    /// </para>
    /// </remarks>
    public sealed class D3D11BGRASurfaceRenderer : D3D11RendererBase
    {
        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <param name="format"></param>
        public D3D11BGRASurfaceRenderer(int width, int height, PixelFormat format) : base(width, height, format)
        {
        }

        /// <inheritdoc />
        public override void RenderFrame(FrameView frame)
        {
            base.RenderFrame(frame);
            Trace.WriteLine($"render.....");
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
            }

            // 共享纹理按首帧纹理所在的设备创建，保证 CopyResource 源/目标同设备
            if (D3D11BGRASharedTexture == null)
            {
                CreateD3D11SharedTexture(texture.Device);
            }
            
            var context = texture.Device.ImmediateContext;
            context.CopyResource(texture, D3D11BGRASharedTexture);

            // 生产者设备上 Flush，保证 D3D9 经共享句柄读到最新内容
            context.Flush();
        }
    }
}
