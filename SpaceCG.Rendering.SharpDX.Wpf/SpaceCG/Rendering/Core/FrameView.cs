using System;
using SharpDX.DXGI;

namespace SpaceCG.Rendering.Core
{
    /// <summary>
    /// 统一帧视图，供渲染器读取一帧数据。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 根据 <see cref="Kind"/> 从 <see cref="Data"/>、<see cref="LineSize"/> 或 <see cref="Resource"/> 读取数据。
    /// 本对象不拥有源对象生命周期，渲染器不得在 Render 返回后继续持有该视图。
    /// </para>
    /// </remarks>
    public sealed class FrameView
    {
        /// <summary>帧资源形态。</summary>
        public FrameKind Kind { get; }

        /// <summary>帧宽，单位为像素。</summary>
        public int Width { get; }

        /// <summary>帧高，单位为像素。</summary>
        public int Height { get; }

        /// <summary>帧的 DXGI 渲染格式。</summary>
        public Format Format { get; }

        /// <summary>CPU 帧的数据平面指针。</summary>
        public IntPtr[] Data { get; }

        /// <summary>CPU 帧的行步幅，单位为字节。</summary>
        public int[] LineSize { get; }

        /// <summary>GPU/WIC/外部帧资源对象。</summary>
        public object Resource { get; }

        /// <summary>D3D11 Texture2D Array 的子资源索引。</summary>
        public int SubresourceIndex { get; }

        /// <summary>显示时间戳，单位为秒。</summary>
        public double Pts { get; }

        /// <summary>帧序号。</summary>
        public long Sequence { get; }

        /// <summary>保留字段。</summary>
        public long Reserved { get; set; }

        private FrameView(FrameKind kind, int width, int height, Format format, IntPtr[] data, int[] lineSize, object resource, int subresourceIndex, double pts, long sequence)
        {
            Kind = kind;
            Width = width;
            Height = height;
            Format = format;
            Data = data;
            LineSize = lineSize;
            Resource = resource;
            SubresourceIndex = subresourceIndex;
            Pts = pts;
            Sequence = sequence;
        }

        /// <summary>将 <see cref="Resource"/> 转换为指定引用类型。</summary>
        /// <typeparam name="T">目标资源类型。</typeparam>
        /// <returns>强类型资源对象。</returns>
        public T GetResource<T>() where T : class
        {
            T result = Resource as T;
            if (result == null)
                throw new InvalidCastException($"资源无法转换为 {typeof(T).FullName}。");
            return result;
        }

        /// <summary>创建 CPU 帧视图。</summary>
        /// <param name="kind">只能为 CpuPacked 或 CpuPlanar。</param>
        /// <param name="width">帧宽，单位为像素。</param>
        /// <param name="height">帧高，单位为像素。</param>
        /// <param name="format">DXGI 渲染格式。</param>
        /// <param name="data">数据平面指针数组。</param>
        /// <param name="lineSize">行步幅数组。</param>
        /// <param name="pts">显示时间戳，单位为秒。</param>
        /// <param name="sequence">帧序号。</param>
        /// <returns>CPU 帧视图。</returns>
        public static FrameView CreateCpuFrame(FrameKind kind, int width, int height, Format format, IntPtr[] data, int[] lineSize, double pts = 0, long sequence = 0)
        {
            if (kind != FrameKind.CpuPacked && kind != FrameKind.CpuPlanar)
                throw new ArgumentException("CPU 帧只能使用 CpuPacked 或 CpuPlanar。", nameof(kind));
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (lineSize == null) throw new ArgumentNullException(nameof(lineSize));
            if (data.Length == 0 || data.Length != lineSize.Length)
                throw new ArgumentException("data 与 lineSize 必须数量一致且至少一个元素。", nameof(data));

            for (int i = 0; i < data.Length; i++)
            {
                if (data[i] == IntPtr.Zero) throw new ArgumentException("数据指针不能为零。", nameof(data));
                if (lineSize[i] == 0) throw new ArgumentException("行步幅不能为 0。", nameof(lineSize));
            }

            return new FrameView(kind, width, height, format, (IntPtr[])data.Clone(), (int[])lineSize.Clone(), null, 0, pts, sequence);
        }

        /// <summary>创建资源帧视图。</summary>
        /// <param name="kind">D3D9Surface / D3D11Texture2D / D3D12Resource / WicBitmap / UnknownExternal。</param>
        /// <param name="width">帧宽，单位为像素。</param>
        /// <param name="height">帧高，单位为像素。</param>
        /// <param name="format">DXGI 渲染格式。</param>
        /// <param name="resource">GPU/WIC/外部资源对象。</param>
        /// <param name="subresourceIndex">D3D11 数组纹理子资源索引。</param>
        /// <param name="pts">显示时间戳，单位为秒。</param>
        /// <param name="sequence">帧序号。</param>
        /// <returns>资源帧视图。</returns>
        public static FrameView CreateResourceFrame(FrameKind kind, int width, int height, Format format, object resource, int subresourceIndex = 0, double pts = 0, long sequence = 0)
        {
            if (!IsResourceKind(kind))
                throw new ArgumentException("该工厂仅接受 GPU/WIC/外部资源帧类型。", nameof(kind));
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (resource == null) throw new ArgumentNullException(nameof(resource));
            if (subresourceIndex < 0) throw new ArgumentOutOfRangeException(nameof(subresourceIndex));

            return new FrameView(kind, width, height, format, Array.Empty<IntPtr>(), Array.Empty<int>(), resource, subresourceIndex, pts, sequence);
        }

        private static bool IsResourceKind(FrameKind kind)
        {
            return kind == FrameKind.D3D9Surface
                || kind == FrameKind.D3D11Texture2D
                || kind == FrameKind.D3D12Resource
                || kind == FrameKind.WicBitmap
                || kind == FrameKind.UnknownExternal;
        }
    }
}
