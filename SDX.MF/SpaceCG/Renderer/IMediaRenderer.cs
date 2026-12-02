using System;
using System.Windows.Media;
using SharpDX.Direct3D11;
using SharpDX.DXGI;

namespace SpaceCG.Renderer
{
    /// <summary>
    /// 媒体渲染器门面接口（WPF 侧出口）。
    /// <para>线程安全级别：Render / RenderFrame / RenderTexture 可在任意工作线程调用；</para>
    /// <para>UpdateDisplay 必须在 UI 线程调用（内部操作 D3DImage）；Source 只读。</para>
    /// </summary>
    public interface IMediaRenderer : IDisposable
    {
        /// <summary>渲染源（D3DImage），绑定到 Image.Source</summary>
        ImageSource Source { get; }

        /// <summary>当前后台缓冲区指针（D3D9 Surface），诊断用</summary>
        IntPtr BackBuffer { get; }

        /// <summary>填充纯色</summary>
        void RenderColor(Color color);

        /// <summary>统一帧入口：按 <see cref="MediaFrame.Kind"/> 自动选择渲染器</summary>
        void Render(MediaFrame frame);

        /// <summary>
        /// 渲染 CPU 内存帧（兼容入口，当前仅支持 B8G8R8A8_UNorm）。
        /// </summary>
        /// <param name="width">帧宽（像素）</param>
        /// <param name="height">帧高（像素）</param>
        /// <param name="data">像素数据首行指针</param>
        /// <param name="stride">行步幅（字节），负值表示自底向上</param>
        /// <param name="format">像素格式（DXGI.Format）</param>
        void RenderFrame(int width, int height, IntPtr data, int stride, Format format);

        /// <summary>渲染 D3D11 GPU 纹理帧（兼容入口，要求纹理来自 D3D11Shared.Device）</summary>
        void RenderTexture(Texture2D texture);

        /// <summary>刷新显示（仅 UI 线程调用：D3DImage.AddDirtyRect）</summary>
        void UpdateDisplay();

        /// <summary>清除当前渲染器并重置后台缓冲区</summary>
        void ClearRenderer();
    }
}
