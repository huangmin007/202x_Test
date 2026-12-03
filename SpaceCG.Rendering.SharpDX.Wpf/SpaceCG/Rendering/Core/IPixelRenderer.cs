using System;

namespace SpaceCG.Rendering.Core
{
    /// <summary>
    /// 像素级渲染器接口，负责把帧写入后台缓冲区。
    /// </summary>
    /// <remarks>
    /// 在 <see cref="IFrameRenderer"/> 基础上提供 D3D9 后台缓冲区指针，供 WPF D3DImage 绑定。
    /// </remarks>
    public interface IPixelRenderer : IFrameRenderer
    {
        /// <summary>当前后台缓冲区的 Direct3D 9 Surface 指针。</summary>
        IntPtr BackBuffer { get; }
    }
}
