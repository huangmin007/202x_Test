namespace SpaceCG.Renderer
{
    /// <summary>
    /// 帧数据来源类型。渲染器按此类型分发，避免同尺寸 CPU / GPU 帧误用同一渲染器。
    /// </summary>
    public enum FrameKind
    {
        /// <summary>CPU 系统内存帧（指针 + 行步幅 + 像素格式）</summary>
        Cpu = 0,

        /// <summary>D3D9 GPU 图面帧（IDirect3DSurface9，如 DXVA2 解码表面）</summary>
        D3D9Surface = 1,

        /// <summary>D3D11 GPU 纹理帧（Texture2D，如桌面捕获 / MF 硬件帧）</summary>
        D3D11Texture = 2,
#if HAP_GPU_RENDER
        /// <summary>Hap DXT 压缩纹理帧（Tier 2 GPU 路径：Snappy 解压后的 BC1/BC3 块数据）</summary>
        HapDxt = 3,
#endif
    }
}
