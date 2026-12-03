namespace SpaceCG.Rendering.Core
{
    /// <summary>
    /// 标识 <see cref="FrameView"/> 中帧数据的资源形态。
    /// </summary>
    /// <remarks>
    /// 渲染器根据此值决定从 CPU 指针还是资源对象读取帧数据。
    /// </remarks>
    public enum FrameKind
    {
        /// <summary>未指定帧形态。</summary>
        None = 0,

        /// <summary>CPU 打包像素帧，Data[0] 和 LineSize[0] 描述像素数据。</summary>
        CpuPacked = 1,

        /// <summary>CPU 平面像素帧，Data/LineSize 按平面顺序描述数据。</summary>
        CpuPlanar = 2,

        /// <summary>D3D9 Surface 帧，资源从 Resource 获取。</summary>
        D3D9Surface = 10,

        /// <summary>D3D11 Texture2D 帧，SubresourceIndex 指定数组纹理切片。</summary>
        D3D11Texture2D = 11,

        /// <summary>D3D12 Resource 帧；WPF D3DImage 不直接支持此形态。</summary>
        D3D12Resource = 12,

        /// <summary>WIC 位图帧，Resource 持有位图源。</summary>
        WicBitmap = 20,

        /// <summary>外部帧对象，需要先由适配器转换或解释。</summary>
        UnknownExternal = 99,
    }
}
