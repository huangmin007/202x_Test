using System;
using System.Windows.Media;

namespace SpaceCG.MediaFoundation.Rendering
{
    /// <summary>
    /// 像素渲染器：把一帧 <see cref="MediaFrame"/> 写入自有 RenderTarget，并向宿主暴露 D3D9 后台缓冲指针。
    /// <para>渲染层按帧格式选择具体实现；实例与 D3DImageHost 的 RenderTarget 生命周期绑定。</para>
    /// </summary>
    public interface IFrameRenderer : IDisposable
    {
        /// <summary>渲染目标宽度。</summary>
        int Width { get; }
        /// <summary>渲染目标高度。</summary>
        int Height { get; }
        /// <summary>本渲染器接受的帧格式。</summary>
        PixelFormat Format { get; }
        /// <summary>可交给 D3DImage.SetBackBuffer 的 D3D9 A8R8G8B8 Surface 指针。</summary>
        IntPtr BackBuffer { get; }
        /// <summary>后台缓冲是否就绪（RT 可能延迟到首帧创建）。</summary>
        bool IsBackBufferReady { get; }

        /// <summary>渲染一帧到 RenderTarget（由渲染线程调用）。</summary>
        void RenderFrame(MediaFrame frame);

        /// <summary>用纯色填充 RenderTarget（测试/占位用）。</summary>
        void RenderColor(Color color);

        /// <summary>
        /// 把当前 RenderTarget 内容拷到调用方提供的 BGRA 缓冲区（每行 stride 字节）。
        /// <para>必须在持有设备锁的渲染线程调用；实现经 SystemMem staging + GetRenderTargetData，因为 RT 不可 CPU Lock。</para>
        /// </summary>
        void CopyBackBufferTo(IntPtr dest, int destStride);
    }
}
