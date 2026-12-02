using System;
using System.Runtime.InteropServices;
using System.Security;

namespace SpaceCG.MediaFoundation
{
    /// <summary>
    /// Media Foundation 平台原生函数声明（Mfplat.dll / Mfreadwrite.dll）。
    /// 线程安全级别：均为平台 API，遵循 MSDN 各函数自身的线程安全说明。
    /// </summary>
    [SecurityCritical, SuppressUnmanagedCodeSecurity]
    internal static unsafe partial class NativeMethods
    {
        /// <summary>初始化 Media Foundation 平台对象，使用 MF 前必须调用；进程退出前须与 MFShutdown 配对调用；禁止在工作队列线程中调用。</summary>
        /// <param name="version">API 版本号，传 MF_API_VERSION（0x20070）。</param>
        /// <param name="dwFlags">标志位，一般为 0。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFStartup")]
        public static extern int MFStartup(uint version, uint dwFlags);

        /// <summary>关闭 Media Foundation 平台对象并释放全部资源（含线程）；须与 MFStartup 调用次数配对。</summary>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFShutdown")]
        public static extern int MFShutdown();

        /// <summary>在内存中创建一个 IMFMediaBuffer 缓冲区对象。</summary>
        /// <param name="cbMaxLength">缓冲区最大字节数。</param>
        /// <param name="ppBuffer">接收 IMFMediaBuffer 接口指针。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFCreateMemoryBuffer")]
        public static extern int MFCreateMemoryBuffer(uint cbMaxLength, IntPtr* ppBuffer);

        /// <summary>在已有 IMFMediaBuffer 的指定偏移和长度范围内创建一个包装缓冲区（IMFMediaBuffer）。</summary>
        /// <param name="pBuffer">被包装的原缓冲区接口指针。</param>
        /// <param name="cbOffset">偏移量（字节）。</param>
        /// <param name="dwLength">包装区长度（字节）。</param>
        /// <param name="ppBuffer">接收新缓冲区接口指针。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFCreateMediaBufferWrapper")]
        public static extern int MFCreateMediaBufferWrapper(IntPtr pBuffer, uint cbOffset, uint dwLength, IntPtr* ppBuffer);

        /// <summary>将 DXGI 表面（如 ID3D11Texture2D）包装为 IMFMediaBuffer，用于 GPU 纹理零拷贝。</summary>
        /// <param name="riid">表面接口 IID（如 IID_ID3D11Texture2D）。</param>
        /// <param name="punkSurface">DXGI 表面对象指针。</param>
        /// <param name="uSubresourceIndex">子资源索引。</param>
        /// <param name="fBottomUpWhenLinear">映射到系统内存时是否自底向上（非零为真）。</param>
        /// <param name="ppBuffer">接收 IMFMediaBuffer 接口指针。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFCreateDXGISurfaceBuffer")]
        public static extern int MFCreateDXGISurfaceBuffer(Guid* riid, IntPtr punkSurface, uint uSubresourceIndex, int fBottomUpWhenLinear, IntPtr* ppBuffer);

        /// <summary>创建一个空的 IMFAttributes 属性存储对象。</summary>
        /// <param name="ppMFAttributes">接收 IMFAttributes 接口指针。</param>
        /// <param name="cInitialSize">初始可存储的属性条目数估计值。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFCreateAttributes")]
        public static extern int MFCreateAttributes(IntPtr* ppMFAttributes, uint cInitialSize);

        /// <summary>创建一个空的 IMFSample 媒体样本对象（可挂载多个 IMFMediaBuffer）。</summary>
        /// <param name="ppIMFSample">接收 IMFSample 接口指针。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFCreateSample")]
        public static extern int MFCreateSample(IntPtr* ppIMFSample);

        /// <summary>创建一个空的 IMFMediaType 媒体类型对象。</summary>
        /// <param name="ppMFType">接收 IMFMediaType 接口指针。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFCreateMediaType")]
        public static extern int MFCreateMediaType(IntPtr* ppMFType);

        /// <summary>根据输出 URL 创建 SinkWriter（媒体写入器），用于编码并写文件。</summary>
        /// <param name="pwszOutputURL">输出文件 URL（Unicode 宽字符，以 '\0' 结尾）。</param>
        /// <param name="pByteStream">可选字节流；为 IntPtr.Zero 时按 URL 创建。</param>
        /// <param name="pAttributes">可选属性存储（IMFAttributes）。</param>
        /// <param name="ppSinkWriter">接收 IMFSinkWriter 接口指针。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfreadwrite.dll", EntryPoint = "MFCreateSinkWriterFromURL")]
        public static extern int MFCreateSinkWriterFromURL(char* pwszOutputURL, IntPtr pByteStream, IntPtr pAttributes, IntPtr* ppSinkWriter);

        /// <summary>根据 URL 创建 SourceReader（媒体读取器），用于解码读取文件。</summary>
        /// <param name="pwszURL">媒体文件 URL（Unicode 宽字符，以 '\0' 结尾）。</param>
        /// <param name="pAttributes">可选属性存储（IMFAttributes），可配置视频处理模式等。</param>
        /// <param name="ppSourceReader">接收 IMFSourceReader 接口指针。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfreadwrite.dll", EntryPoint = "MFCreateSourceReaderFromURL")]
        public static extern int MFCreateSourceReaderFromURL(char* pwszURL, IntPtr pAttributes, IntPtr* ppSourceReader);

        /// <summary>按像素格式与宽高计算未压缩图像帧的大小（字节）。</summary>
        /// <param name="guidSubtype">FOURCC 或 D3DFMT 像素格式（MFMediaType.Video 子类型）。</param>
        /// <param name="unWidth">图像宽度（像素）。</param>
        /// <param name="unHeight">图像高度（像素）。</param>
        /// <param name="pcbImageSize">接收图像大小（字节）。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFCalculateImageSize")]
        public static extern int MFCalculateImageSize(Guid* guidSubtype, uint unWidth, uint unHeight, uint* pcbImageSize);

        /// <summary>由帧率（分子/分母）换算每帧平均时长（100ns 单位，与 IMFMediaType 帧率属性互逆）。</summary>
        /// <param name="unNumerator">帧率分子。</param>
        /// <param name="unDenominator">帧率分母。</param>
        /// <param name="punAverageTimePerFrame">接收每帧平均时长（100ns）。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFFrameRateToAverageTimePerFrame")]
        public static extern int MFFrameRateToAverageTimePerFrame(uint unNumerator, uint unDenominator, ulong* punAverageTimePerFrame);

        /// <summary>由每帧平均时长（100ns 单位）换算帧率（MFFrameRateToAverageTimePerFrame 的逆运算）。</summary>
        /// <param name="unAverageTimePerFrame">每帧平均时长（100ns）。</param>
        /// <param name="punNumerator">接收帧率分子。</param>
        /// <param name="punDenominator">接收帧率分母。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFAverageTimePerFrameToFrameRate")]
        public static extern int MFAverageTimePerFrameToFrameRate(ulong unAverageTimePerFrame, uint* punNumerator, uint* punDenominator);

        /// <summary>创建 IMFDXGIDeviceManager（DXGI 设备管理器），供 MF 管线与 D3D11 共享设备做 GPU 加速。</summary>
        /// <param name="resetToken">接收设备重置令牌（设备丢失重建后传给 ResetDevice）。</param>
        /// <param name="ppDeviceManager">接收 IMFDXGIDeviceManager 接口指针。</param>
        /// <returns>HRESULT</returns>
        [DllImport("Mfplat.dll", EntryPoint = "MFCreateDXGIDeviceManager")]
        public static extern int MFCreateDXGIDeviceManager(uint* resetToken, IntPtr* ppDeviceManager);
    }
}
