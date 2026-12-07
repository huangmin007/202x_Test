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

        /// <summary>
        /// 渲染颜色
        /// </summary>
        /// <param name="color"></param>
        void RenderColor(Color color);

        /// <summary>
        /// 渲染视频帧
        /// </summary>
        /// <param name="frame"></param>
        void RenderFrame(FrameView frame);

        /// <summary>提交显示更新。</summary>
        void UpdateDisplay();

        /// <summary>
        /// 清除渲染器
        /// </summary>
        void ClearRenderer();
    }
}
