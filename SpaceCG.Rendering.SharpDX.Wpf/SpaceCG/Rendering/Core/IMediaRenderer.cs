using System.Windows.Media;

namespace SpaceCG.Rendering.Core
{
    /// <summary>
    /// 媒体渲染门面接口，表示 WPF 显示出口。
    /// </summary>
    /// <remarks>
    /// 在 <see cref="IFrameRenderer"/> 基础上提供 WPF 图像源和显示刷新方法。
    /// </remarks>
    public interface IMediaRenderer : IFrameRenderer
    {
        /// <summary>可绑定到 WPF Image.Source 的图像源。</summary>
        ImageSource Source { get; }

        /// <summary>提交显示更新。</summary>
        void UpdateDisplay();
    }
}
