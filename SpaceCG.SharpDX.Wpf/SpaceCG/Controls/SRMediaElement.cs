using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Controls;
using SharpDX.MediaFoundation;

namespace SpaceCG.Controls
{
    /// <summary>
    /// 基于 MediaFoundation <see cref="SharpDX.MediaFoundation.SourceReader"/> 解码模式的 WPF 多媒体播放控件。(注意：网络媒体资源暂时还没有测试完善！！！)
    /// </summary>
    /// <remarks>
    /// <para>渲染链路：？？？(DXVA2/rgb32/argb) → D3D9Ex A8R8G8B8 RenderTarget → D3DImage。</para>
    /// <para>支持媒体：持本地图片、本地媒体文件和网络媒体源；实际解码能力取决于系统安装的 MediaFoundation 解码器。</para>
    /// <para>图片源使用 WPF 解码后写入 D3D9 RenderTarget；音视频源使用 SourceReader 解码，并通过独立渲染线程送帧。</para>
    /// </remarks>
    public sealed class SRMediaElement : Image
    {
        private SourceReader _sourceReader;
    }
}
