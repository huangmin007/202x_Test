using System;
using System.Windows.Media;

namespace SpaceCG.Rendering.Core
{
    /// <summary>
    /// 媒体渲染门面接口，表示 WPF 显示出口。
    /// </summary>
    public interface IMediaRenderer : IDisposable
    {
        /// <summary>可绑定到 WPF Image.Source 的图像源。</summary>
        ImageSource Source { get; }

        /// <summary>用纯色填充渲染目标。</summary>
        /// <param name="color">填充颜色。</param>
        void RenderColor(Color color);

        /// <summary>提交一帧进行渲染。</summary>
        /// <param name="frame">待渲染帧。</param>
        void RenderFrame(MediaFrame frame);

        /// <summary>提交显示更新。</summary>
        void UpdateDisplay();

        /// <summary>
        /// 清除渲染器
        /// </summary>
        void ClearRenderer();
    }
}
