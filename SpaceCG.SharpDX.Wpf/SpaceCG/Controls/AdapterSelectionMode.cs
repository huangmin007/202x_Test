using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace SpaceCG.Controls
{
    /// <summary>
    /// D3D 适配器选择模式。
    /// </summary>
    public enum AdapterSelectionMode
    {
        /// <summary>
        /// 使用默认适配器，即适配器索引 0。
        /// </summary>
        Default,

        /// <summary>
        /// 自动选择适配器，优先级为 NVIDIA → AMD → Intel。
        /// </summary>
        Auto,

        /// <summary>
        /// 优先选择 NVIDIA 适配器，未找到时回退到适配器 0。
        /// </summary>
        Nvidia,

        /// <summary>
        /// 优先选择 AMD 适配器，未找到时回退到适配器 0。
        /// </summary>
        Amd,

        /// <summary>
        /// 优先选择 Intel 适配器，未找到时回退到适配器 0。
        /// </summary>
        Intel,
    }

}
