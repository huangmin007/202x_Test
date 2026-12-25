using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SpaceCG.Controls
{
    /// <summary>MF Source Type </summary>
    public enum MFSourceType
    {
        /// <summary>未知类型。</summary>
        Unknown = 0,

        /// <summary>图像类型。</summary>
        Image,

        /// <summary>视频类型（可能包括音频）。</summary>
        Video,

        /// <summary>纯音频类型（无 Video 流）。</summary>
        Audio,
    }
}
