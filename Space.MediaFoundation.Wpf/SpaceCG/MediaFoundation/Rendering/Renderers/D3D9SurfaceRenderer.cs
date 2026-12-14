using System;
using System.Diagnostics;
using SpaceCG.MediaFoundation.Rendering.Devices;
using D3D9 = SharpDX.Direct3D9;

namespace SpaceCG.MediaFoundation.Rendering.Renderers
{
    /// <summary>
    /// D3D9 Surface 帧渲染器：用 StretchRectangle 把输入 surface 拷到 RenderTarget。
    /// <para>约束：输入 surface 必须与 RenderTarget 属同一 D3D9 设备，否则 StretchRectangle 抛 D3DERR_INVALIDCALL。</para>
    /// </summary>
    public sealed class D3D9SurfaceRenderer : D3D9RenderTargetBase
    {
        public D3D9SurfaceRenderer(RenderDevicePair devices, int width, int height) : base(devices, width, height, PixelFormat.D3D9Surface)
        {
        }

        public override void RenderFrame(MediaFrame frame)
        {
            EnsureFrame(frame);
            var source = frame.GetResource<D3D9.Surface>();
            if (source == null || source.IsDisposed)
            {
                Trace.TraceWarning("D3D9SurfaceRenderer: 帧资源不是有效的 D3D9 Surface。");
                return;
            }

            // 同设备校验：跨设备 StretchRectangle 必然失败，提前给出清晰诊断。
            if (source.Device != Devices.Device9)
            {
                Trace.TraceError("D3D9SurfaceRenderer: 输入 Surface 与 RenderTarget 不在同一 D3D9 设备；请先同步到渲染设备。");
                return;
            }

            lock (Devices.SyncRoot)
            {
                Devices.Device9.StretchRectangle(source, RenderSurface, D3D9.TextureFilter.None);
            }
        }
    }
}
