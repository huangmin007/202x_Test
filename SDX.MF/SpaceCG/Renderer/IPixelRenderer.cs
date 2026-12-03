using System;
using System.Windows.Media;

namespace SpaceCG.Renderer
{
    /// <summary>
    /// 像素渲染器接口：一种实现只处理一种 <see cref="FrameKind"/>，由门面按帧类型分发。
    /// <para>线程安全级别：Render / RenderColor 可在任意工作线程调用（实现类内部自同步）；</para>
    /// <para>BackBuffer 只读访问安全；Dispose 不得与渲染调用并发。</para>
    /// </summary>
    public interface IPixelRenderer : IDisposable
    {
        /// <summary>本渲染器接受的帧类型V（分发键）</summary>
        FrameKind FrameKind { get; }

        /// <summary>渲染宽度（像素）</summary>
        int Width { get; }

        /// <summary>渲染高度（像素）</summary>
        int Height { get; }

        /// <summary>
        /// 后台缓冲区分配的 Direct3D 图面指针（D3D9 A8R8G8B8 RenderTarget Surface），
        /// 用于 D3DImage.SetBackBuffer。
        /// </summary>
        IntPtr BackBuffer { get; }

        /// <summary>填充纯色（清屏 / 自检用）</summary>
        void RenderColor(Color color);

        /// <summary>渲染一帧；帧类型不符时实现应抛出 <see cref="NotSupportedException"/>。</summary>
        void Render(MediaFrame frame);
    }
}
