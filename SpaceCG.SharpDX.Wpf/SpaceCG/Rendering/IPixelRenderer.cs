using System;
using SpaceCG.Media;

namespace SpaceCG.Rendering
{
    /// <summary>
    /// 像素级渲染器接口，负责把帧写入后台缓冲区。
    /// </summary>
    public interface IPixelRenderer : IDisposable
    {
        /// <summary>当前渲染目标宽度，单位为像素。</summary>
        int Width { get; }

        /// <summary>当前渲染目标高度，单位为像素。</summary>
        int Height { get; }

        /// <summary>当前渲染目标的像素格式。</summary>
        PixelFormat Format { get; }

        /// <summary>当前后台缓冲区的 Direct3D 9 Surface 指针。</summary>
        IntPtr BackBuffer { get; }

        /// <summary>渲染一帧。</summary>
        /// <param name="frame">待渲染帧。</param>
        void RenderFrame(MediaFrame frame);

        /// <summary>用纯色填充当前渲染目标，主要用于测试。</summary>
        /// <param name="color">填充颜色。</param>
        void RenderColor(System.Windows.Media.Color color);
    }
}
