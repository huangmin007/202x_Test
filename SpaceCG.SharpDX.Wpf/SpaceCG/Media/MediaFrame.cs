using System;
using SpaceCG.Rendering;

namespace SpaceCG.Media
{
    /// <summary>
    /// 统一帧视图，供渲染器读取一帧数据。
    /// </summary>
    /// <remarks>按 Format 决定从 Data/Linesize 还是 Resource 读取；仅借用源资源，不负责释放。</remarks>
    public sealed class MediaFrame : IDisposable
    {       
        /// <summary>帧宽，单位为像素。</summary>
        public int Width { get; }

        /// <summary>帧高，单位为像素。</summary>
        public int Height { get; }

        /// <summary>帧的像素格式。</summary>
        public PixelFormat Format { get; }

        /// <summary>CPU 帧的数据平面指针。</summary>
        public IntPtr[] Data { get; }

        /// <summary>CPU 帧的行步幅，单位为字节。</summary>
        public int[] Linesize { get; }

        /// <summary> D3D9/D3D11/D3D12 等外部 GPU 帧资源对象。</summary>
        public object Resource { get; }

        /// <summary>显示时间戳，单位为秒。</summary>
        public double Pts { get; }

        /// <summary>帧序号。</summary>
        public long Sequence { get; }

        /// <summary> Batch Number </summary>
        public int BatchNum { get; set; }

        /// <summary>保留字段。</summary>
        /// <remarks>
        /// <para>可用于 D3D11 Texture2D Array 的子资源索引。</para>
        /// </remarks>
        public long Reserved { get; set; }

        /// <summary>租约归还时传回解码层的原始对象（由解码层定义含义）。</summary>
        public object Tag { get; set; }

        /// <summary>是否已释放。</summary>
        public bool IsDisposed => _disposed;

        /// <summary>释放帧租约时调用；未设置时无需释放。</summary>
        public Action<object> Release { get; set; }

        private bool _disposed;

        private MediaFrame(int width, int height, PixelFormat format, IntPtr[] data, int[] linesize, object resource, int subresourceIndex, double pts, long sequence)
        {
            Width = width;
            Height = height;
            Format = format;
            Data = data;
            Linesize = linesize;
            Resource = resource;
            Reserved = subresourceIndex;
            Pts = pts;
            Sequence = sequence;
        }

        /// <summary>将 <see cref="Resource"/> 转换为指定引用类型。</summary>
        /// <typeparam name="T">目标资源类型。</typeparam>
        /// <returns>强类型资源对象。</returns>
        public T GetResource<T>() where T : class
        {
            if (Resource is T resource) 
                return resource;

            return null;
        }

        /// <summary>释放帧租约：调用 Release 并标记已释放，不释放 Resource 本身。</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            Release?.Invoke(Tag);
            Release = null;
        }

        /// <summary>创建 CPU 帧视图。</summary>
        /// <param name="width">帧宽，单位为像素。</param>
        /// <param name="height">帧高，单位为像素。</param>
        /// <param name="format">像素格式。</param>
        /// <param name="data">数据平面指针数组。</param>
        /// <param name="linesize">行步幅数组。</param>
        /// <param name="pts">显示时间戳，单位为秒。</param>
        /// <param name="sequence">帧序号。</param>
        /// <returns>CPU 帧视图。</returns>
        public static MediaFrame CreateCPUFrame(int width, int height, PixelFormat format, IntPtr[] data, int[] linesize, double pts = 0, long sequence = 0)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (linesize == null) throw new ArgumentNullException(nameof(linesize));
            if (data.Length == 0 || data.Length != linesize.Length)
                throw new ArgumentException("data 与 lineSize 必须数量一致且至少一个元素。", nameof(data));

            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] == IntPtr.Zero) throw new ArgumentException("数据指针不能为零。", nameof(data));
                if (linesize[i] == 0) throw new ArgumentException("行步幅不能为 0。", nameof(linesize));
            }

            return new MediaFrame(width, height, format, (IntPtr[])data.Clone(), (int[])linesize.Clone(), null, 0, pts, sequence);
        }

        /// <summary>创建 GPU(D3D9Surface / D3D11Texture2D / D3D12Resource /) 资源帧视图。</summary>
        /// <param name="width">帧宽，单位为像素。</param>
        /// <param name="height">帧高，单位为像素。</param>
        /// <param name="format">像素格式。</param>
        /// <param name="resource">GPU/WIC/外部资源对象。</param>
        /// <param name="subresourceIndex">D3D11 数组纹理子资源索引。</param>
        /// <param name="pts">显示时间戳，单位为秒。</param>
        /// <param name="sequence">帧序号。</param>
        /// <returns>资源帧视图。</returns>
        public static MediaFrame CreateGPUFrame(int width, int height, PixelFormat format, object resource, int subresourceIndex = 0, double pts = 0, long sequence = 0)
        {
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (resource == null) throw new ArgumentNullException(nameof(resource));
            if (subresourceIndex < 0) throw new ArgumentOutOfRangeException(nameof(subresourceIndex));

            return new MediaFrame(width, height, format, Array.Empty<IntPtr>(), Array.Empty<int>(), resource, subresourceIndex, pts, sequence);
        }

    }
}
