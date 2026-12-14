using System;

namespace SpaceCG.MediaFoundation.Rendering
{
    /// <summary>帧数据载体类型。</summary>
    public enum FrameKind : int
    {
        /// <summary>CPU 系统内存帧，数据由 <see cref="MediaFrame.Data"/> 指向。</summary>
        Cpu = 0,
        /// <summary>GPU 资源帧，数据由 <see cref="MediaFrame.Resource"/> 持有。</summary>
        Gpu = 1,
    }

    /// <summary>
    /// 渲染层中立的帧模型：解码层产出它，渲染层消费它。
    /// <para>CPU 帧用 <see cref="Data"/>+<see cref="Stride"/>；GPU 帧用 <see cref="Resource"/>（D3D9 Surface / D3D11 Texture2D 等）。</para>
    /// <para>采用租约语义：渲染完成后调用 <see cref="Dispose"/> 触发 <see cref="SetRelease"/> 登记的回调归还资源；仅借用，不负责释放 Resource 本身。</para>
    /// </summary>
    public sealed class MediaFrame : IDisposable
    {
        private Action _release;
        private bool _disposed;

        /// <summary>帧宽（像素）。</summary>
        public int Width { get; private set; }
        /// <summary>帧高（像素）。</summary>
        public int Height { get; private set; }
        /// <summary>像素格式。</summary>
        public PixelFormat Format { get; private set; }
        /// <summary>数据载体类型。</summary>
        public FrameKind Kind { get; private set; }

        /// <summary>CPU 帧：每个平面的首行指针。空数组表示非 CPU 帧。</summary>
        public IntPtr[] Data { get; private set; } = Array.Empty<IntPtr>();
        /// <summary>CPU 帧：每个平面的行步幅（字节，可为负表示自底向上）。</summary>
        public int[] Stride { get; private set; } = Array.Empty<int>();

        /// <summary>GPU 帧：底层资源对象（如 SharpDX.Direct3D11.Texture2D）。</summary>
        public object Resource { get; private set; }
        /// <summary>GPU 帧：数组纹理的子资源索引。</summary>
        public int SubresourceIndex { get; private set; }
        /// <summary>
        /// GPU 帧：帧资源所属设备（SharpDX.Direct3D11.Device 等）。由解码层填入，
        /// 渲染器据此校验与自身设备是否一致；null 表示未声明、跳过校验。
        /// </summary>
        public object DeviceOwner { get; private set; }

        /// <summary>显示时间戳（秒）。</summary>
        public double Pts { get; set; }
        /// <summary>帧序号。</summary>
        public long Sequence { get; set; }
        /// <summary>租约归还时传回解码层的原始对象（由解码层定义含义）。</summary>
        public object Tag { get; set; }
        /// <summary>是否已释放。</summary>
        public bool IsDisposed => _disposed;

        private MediaFrame() { }

        /// <summary>创建 CPU 帧。data 与 stride 数量必须一致且至少一个元素。</summary>
        public static MediaFrame CreateCpu(int width, int height, PixelFormat format, IntPtr[] data, int[] stride, double pts = 0, long sequence = 0)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (data == null || stride == null) throw new ArgumentNullException(data == null ? nameof(data) : nameof(stride));
            if (data.Length == 0 || data.Length != stride.Length)
                throw new ArgumentException("data 与 stride 数量必须一致且至少一个元素。");

            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] == IntPtr.Zero) throw new ArgumentException("数据指针不能为零。", nameof(data));
                if (stride[i] == 0) throw new ArgumentException("行步幅不能为 0。", nameof(stride));
            }

            return new MediaFrame
            {
                Width = width,
                Height = height,
                Format = format,
                Kind = FrameKind.Cpu,
                Data = (IntPtr[])data.Clone(),
                Stride = (int[])stride.Clone(),
                Pts = pts,
                Sequence = sequence,
            };
        }

        /// <summary>设置帧资源所属设备（解码层在 CreateGpu 后链式调用）。</summary>
        public MediaFrame SetDeviceOwner(object deviceOwner)
        {
            DeviceOwner = deviceOwner;
            return this;
        }

        /// <summary>创建 GPU 帧。resource 不能为空。</summary>
        public static MediaFrame CreateGpu(int width, int height, PixelFormat format, object resource, int subresourceIndex = 0, double pts = 0, long sequence = 0, object deviceOwner = null)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (resource == null) throw new ArgumentNullException(nameof(resource));
            if (subresourceIndex < 0) throw new ArgumentOutOfRangeException(nameof(subresourceIndex));

            return new MediaFrame
            {
                Width = width,
                Height = height,
                Format = format,
                Kind = FrameKind.Gpu,
                Resource = resource,
                SubresourceIndex = subresourceIndex,
                Pts = pts,
                Sequence = sequence,
                DeviceOwner = deviceOwner,
            };
        }

        /// <summary>将 GPU 资源转换为指定引用类型。</summary>
        public T GetResource<T>() where T : class => Resource as T;

        /// <summary>设置租约释放回调（渲染线程完成后调用）。</summary>
        public MediaFrame SetRelease(Action onRelease)
        {
            _release = onRelease;
            return this;
        }

        /// <summary>归还帧租约；幂等。</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Action release = _release;
            _release = null;
            release?.Invoke();
        }
    }
}
