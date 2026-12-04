using System;
using System.Windows.Media;

namespace SpaceCG.Rendering.Core
{
    /// <summary>
    /// 渲染器公共契约。
    /// </summary>
    /// <remarks>
    /// 提供帧匹配、帧渲染、纯色填充和清理渲染目标的统一方法。
    /// </remarks>
    public interface IFrameRenderer
    {
        /// <summary>当前渲染器接受的帧形态。</summary>
        FrameKind FrameKind { get; }

        /// <summary>当前渲染目标宽度，单位为像素。</summary>
        int Width { get; }

        /// <summary>当前渲染目标高度，单位为像素。</summary>
        int Height { get; }

        /// <summary>判断当前渲染器是否可以渲染指定帧。</summary>
        /// <param name="frame">待渲染帧。</param>
        /// <returns>可以渲染返回 true；否则返回 false。</returns>
        bool CanRender(FrameView frame);

        /// <summary>渲染一帧。</summary>
        /// <param name="frame">待渲染帧。</param>
        void RenderFrame(FrameView frame);

        /// <summary>用纯色填充当前渲染目标。</summary>
        /// <param name="color">填充颜色。</param>
        void RenderColor(Color color);

        /// <summary>清理当前渲染目标。</summary>
        void Clear();
    }
}
