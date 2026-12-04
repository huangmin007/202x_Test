using System;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using D3D9Surface = SharpDX.Direct3D9.Surface;
using D3D9Format = SharpDX.Direct3D9.Format;
using D3D9Pool = SharpDX.Direct3D9.Pool;

namespace SpaceCG.Renderer
{
    /// <summary>
    /// 统一的输入帧描述：CPU 内存帧 / D3D9 GPU 图面 / D3D11 GPU 纹理。
    /// <para>仅使用 SharpDX 类型，不引入 FFmpeg / MediaFoundation 解码层类型；</para>
    /// <para>后续扩展 NV12 / YUV 平面帧时，可在此增加平面指针与色度步长字段，渲染器分发逻辑不变。</para>
    /// </summary>
    /// <remarks>
    /// GPU 帧只持有借用（borrowed）的 COM 对象引用，本类不负责释放；
    /// 调用方必须在渲染调用返回后才可释放对应纹理/图面。
    /// </remarks>
    public sealed class MediaFrame
    {
        private MediaFrame()
        {
        }

        /// <summary>帧来源类型</summary>
        public FrameKind Kind { get; private set; }

        /// <summary>帧宽（像素）</summary>
        public int Width { get; private set; }

        /// <summary>帧高（像素）</summary>
        public int Height { get; private set; }

        /// <summary>CPU / D3D11 帧的 DXGI 像素格式；GPU D3D9 帧为 Unknown</summary>
        public Format Format { get; private set; }

        /// <summary>D3D9 图面帧的像素格式；其它帧为 Unknown</summary>
        public D3D9Format D3D9Format { get; private set; }

        /// <summary>CPU 帧数据首行指针（仅 <see cref="FrameKind.Cpu"/> 有效）</summary>
        public IntPtr Data { get; private set; }

        /// <summary>CPU 帧行步幅（字节，负值 = 自底向上；仅 <see cref="FrameKind.Cpu"/> 有效）</summary>
        public int Stride { get; private set; }

        /// <summary>D3D9 GPU 图面（仅 <see cref="FrameKind.D3D9Surface"/> 有效）</summary>
        public D3D9Surface Surface9 { get; private set; }

        /// <summary>D3D11 GPU 纹理（仅 <see cref="FrameKind.D3D11Texture"/> 有效）</summary>
        public Texture2D Texture11 { get; private set; }

        /// <summary>D3D11 纹理数组切片（当前仅支持 0）</summary>
        public int ArraySlice { get; private set; }

        /// <summary>
        /// 创建 CPU 内存帧。
        /// </summary>
        /// <param name="width">帧宽（像素）</param>
        /// <param name="height">帧高（像素）</param>
        /// <param name="data">首行像素指针；负 stride 时应指向最后一行</param>
        /// <param name="stride">行步幅（字节），负值为自底向上</param>
        /// <param name="format">DXGI 像素格式（当前仅 B8G8R8A8_UNorm）</param>
        public static MediaFrame FromCpu(int width, int height, IntPtr data, int stride, Format format)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "帧尺寸必须为正数。");
            if (data == IntPtr.Zero) throw new ArgumentNullException(nameof(data));
            if (format != Format.B8G8R8A8_UNorm)
                throw new NotSupportedException($"当前 CPU 路径仅支持 B8G8R8A8_UNorm，收到：{format}");
            if (Math.Abs(stride) < width * 4)
                throw new ArgumentOutOfRangeException(nameof(stride), $"步幅 {stride} 小于一行字节数 {width * 4}。");

            return new MediaFrame
            {
                Kind = FrameKind.Cpu,
                Width = width,
                Height = height,
                Format = format,
                Data = data,
                Stride = stride,
            };
        }

        /// <summary>创建 BGRA32 CPU 内存帧（便捷重载）</summary>
        public static MediaFrame FromBgra32(int width, int height, IntPtr data, int stride)
        {
            return FromCpu(width, height, data, stride, Format.B8G8R8A8_UNorm);
        }

        /// <summary>
        /// 创建 D3D9 GPU 图面帧。图面必须位于 Pool.Default 且格式为 A8R8G8B8，
        /// 才能由 StretchRectangle 拷入 D3DImage 的 RenderTarget。
        /// </summary>
        /// <param name="surface">借用的 D3D9 图面（解码器/上游管线持有）</param>
        public static MediaFrame FromD3D9Surface(D3D9Surface surface)
        {
            if (surface == null || surface.IsDisposed) throw new ArgumentNullException(nameof(surface));

            var description = surface.Description;
            if (description.Format != D3D9Format.A8R8G8B8)
                throw new NotSupportedException($"D3D9 GPU 帧仅支持 A8R8G8B8，收到：{description.Format}");
            if (description.Pool != D3D9Pool.Default)
                throw new NotSupportedException($"StretchRectangle 要求源图面位于 Pool.Default，当前：{description.Pool}");

            return new MediaFrame
            {
                Kind = FrameKind.D3D9Surface,
                Width = description.Width,
                Height = description.Height,
                D3D9Format = description.Format,
                Surface9 = surface,
            };
        }

        /// <summary>
        /// 创建 D3D11 GPU 纹理帧。纹理必须来自 D3D11Shared.Device，
        /// 否则 CopyResource 会失败（跨设备拷贝非法）。
        /// </summary>
        /// <param name="texture">借用的 D3D11 纹理（上游管线持有）</param>
        public static MediaFrame FromD3D11Texture(Texture2D texture)
        {
            if (texture == null || texture.IsDisposed) throw new ArgumentNullException(nameof(texture));

            Texture2DDescription description = texture.Description;
            if (description.Format != Format.B8G8R8A8_UNorm)
                throw new NotSupportedException($"D3D11 GPU 帧仅支持 B8G8R8A8_UNorm，收到：{description.Format}");
            if (description.ArraySize != 1 || description.MipLevels != 1)
                throw new NotSupportedException("D3D11 GPU 帧当前仅支持单切片、单 mip 纹理。");
            if (texture.Device.NativePointer != D3D11.D3D11Shared.Device.NativePointer)
                throw new ArgumentException("纹理不属于 D3D11Shared.Device，不能跨设备 CopyResource。", nameof(texture));

            return new MediaFrame
            {
                Kind = FrameKind.D3D11Texture,
                Width = description.Width,
                Height = description.Height,
                Format = description.Format,
                Texture11 = texture,
            };
        }
#if HAP_GPU_RENDER
        /// <summary>Hap DXT 压缩纹理帧的块数据（仅 <see cref="FrameKind.HapDxt"/> 有效；
        /// 行步幅 = (Width/4) × (IsDxt1 ? 8 : 16)，紧密排列）</summary>
        public byte[] Dxt { get; private set; }

        /// <summary>Hap DXT 压缩格式：true = DXT1（Hap1），false = DXT5（Hap5）</summary>
        public bool IsDxt1 { get; private set; }

        /// <summary>
        /// 创建 Hap DXT 压缩纹理帧（Tier 2 GPU 路径）。数据为 Snappy 解压后的整帧 DXT 块。
        /// </summary>
        public static MediaFrame FromHapDxt(int width, int height, byte[] dxt, bool isDxt1)
        {
            if (width <= 0 || height <= 0 || (width & 3) != 0 || (height & 3) != 0)
                throw new ArgumentOutOfRangeException(nameof(width), $"DXT 尺寸需为 4 的倍数: {width}x{height}");

            int bytesPerBlock = isDxt1 ? 8 : 16;
            int expected = (width >> 2) * (height >> 2) * bytesPerBlock;
            if (dxt == null || dxt.Length != expected)
                throw new ArgumentException($"DXT 数据大小不符：实际 {dxt?.Length ?? 0}，期望 {expected}。", nameof(dxt));

            return new MediaFrame
            {
                Kind = FrameKind.HapDxt,
                Width = width,
                Height = height,
                Dxt = dxt,
                IsDxt1 = isDxt1,
            };
        }
#endif
    }
}
