using System;
using SharpDX;
using SharpDX.Direct3D9;

namespace SpaceCG.Renderer
{
    /// <summary>
    /// D3D9 渲染器基类：把外部传入的帧数据绘制到调用方提供的 A8R8G8B8 RenderTarget Surface。
    /// <para>注意：本类（包括派生类）只借用（borrow）外部 D3D9 设备与 RenderTarget，不负责创建或释放它们；</para>
    /// <para>派生类通过重写 <see cref="Render"/> 定义具体帧来源（如 PNG 字节流、D3D9 Surface 指针）， 并在 <see cref="DisposeCore"/> 中释放自己创建的临时资源。</para>
    /// </summary>
    /// <remarks>
    /// 线程安全级别：线程不安全。D3D9 设备与 RenderTarget 由调用方持有，本类内部无锁，所有 Render / Dispose 调用必须由调用方在同一同步上下文（或同一把锁）内串行执行。
    /// </remarks>
    public abstract class D3D9RendererBase : IDisposable
    {
        /// <summary>借用的 D3D9 设备（来自 RenderTarget Surface），派生类用于创建临时纹理/资源；不由本类释放。</summary>
        protected Device D3d9Device { get; private set; }

        /// <summary>借用的 D3D9 RenderTarget Surface（Level 0 目标图面），派生类绘制目标；不由本类释放。</summary>
        protected Surface D3D9RTSurface { get; private set; }

        /// <summary>渲染目标宽度（像素），从 RenderTarget Description 读取。</summary>
        public int Width { get; private set; }

        /// <summary>渲染目标高度（像素），从 RenderTarget Description 读取。</summary>
        public int Height { get; private set; }

        /// <summary>RT 像素格式，从 Description 读取（固定为 <see cref="Format.A8R8G8B8"/>）。</summary>
        public Format TargetFormat { get; private set; }

        /// <summary>RT 的完整描述（Usage / MultiSample 等），供派生做能力判断。</summary>
        public SurfaceDescription TargetDescription { get; private set; }

        private bool _disposed;
        /// <summary>是否已释放。</summary>
        public bool IsDisposed => _disposed;

        /// <summary>校验并借用外部 D3D9 RenderTarget Surface，读取其尺寸与格式元数据。</summary>
        /// <param name="d3d9RTSurface">外部持有的 RenderTarget Surface；必须为未释放、A8R8G8B8、Usage.RenderTarget</param>
        /// <exception cref="ArgumentNullException">Surface 为 null 或已释放</exception>
        /// <exception cref="ArgumentException">格式不是 A8R8G8B8、Usage 不是 RenderTarget，或尺寸非法</exception>
        public D3D9RendererBase(Surface d3d9RTSurface)
        {
            if (d3d9RTSurface == null || d3d9RTSurface.IsDisposed)
                throw new ArgumentNullException(nameof(d3d9RTSurface));

            var description = d3d9RTSurface.Description;
            if (description.Format != Format.A8R8G8B8)
                throw new ArgumentException("必须是 Format.A8R8G8B8 Surface", nameof(d3d9RTSurface));
            if (description.Usage != Usage.RenderTarget)
                throw new ArgumentException("必须是 Usage.RenderTarget Surface", nameof(d3d9RTSurface));
            if (description.Width < 0 || description.Height < 0)
                throw new ArgumentException($"RenderTarget Surface Size Exception");

            this.D3d9Device = d3d9RTSurface.Device;
            this.D3D9RTSurface = d3d9RTSurface;

            Width = description.Width;
            Height = description.Height;

            TargetFormat = description.Format;
            TargetDescription = description;
        }

        /// <summary>渲染一帧数据到 <see cref="D3D9RTSurface"/>；具体参数含义由派生类约定。</summary>
        /// <param name="data">输入数据指针数组（如 <c>data[0]</c> 为帧内存或 Source Surface 指针）</param>
        /// <param name="values">附加整型参数数组（如 <c>values[0]</c> 为数据字节长度，或是 stride 值，由子类注释说明）</param>
        public abstract void Render(IntPtr[] data, int[] values);

        /// <summary>派生类只在这里释放 <b>自己创建的</b> 表面/纹理/Effect/CPU 缓冲等资源；不得释放外部借用的设备与 RenderTarget。</summary>
        protected abstract void DisposeCore();

        /// <summary>释放渲染器：置空借用的设备与 RenderTarget 引用，并调用 <see cref="DisposeCore"/>；幂等。</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            D3d9Device = null;
            D3D9RTSurface = null;

            DisposeCore();
        }
    }

    /// <summary>PNG 字节流渲染器：把内存中的 PNG 解码为 A8R8G8B8 纹理后 StretchRectangle 到 RenderTarget。</summary>
    public sealed class PngRenderer : D3D9RendererBase
    {
        /// <summary>以外部 RenderTarget Surface 初始化。</summary>
        /// <param name="d3d9RTSurface">外部持有的 A8R8G8B8 RenderTarget Surface</param>
        public PngRenderer(Surface d3d9RTSurface) : base(d3d9RTSurface)
        {
        }

        /// <summary>解码 PNG 并绘制到 RenderTarget。values[0] 为字节长度值。</summary>
        /// <param name="data"><c>data[0]</c> 为 PNG 编码字节流内存指针</param>
        /// <param name="values"><c>values[0]</c> 为 PNG 字节流长度</param>
        public override void Render(IntPtr[] data, int[] values)
        {
            if (data == null || data.Length == 0) throw new ArgumentNullException(nameof(data));
            if (values == null || values.Length == 0) throw new ArgumentNullException(nameof(values));

            // 使用 DataStream 可以减少一次内部的内存拷贝
            var currentLength = values[0];
            using (var stream = new DataStream(data[0], currentLength, true, false))
            {
                using (var texture = Texture.FromStream(D3d9Device, stream, currentLength, Width, Height, 1, Usage.None, Format.A8R8G8B8, Pool.Default, Filter.None, Filter.None, 0))
                {
                    using (var srcSurface = texture.GetSurfaceLevel(0))
                    {
                        D3d9Device.StretchRectangle(srcSurface, D3D9RTSurface, TextureFilter.None);
                    }
                }
            }
        }

        /// <inheritdoc />
        protected override void DisposeCore() { }
    }

    /// <summary>D3D9 Surface 指针渲染器：借用外部 Surface 指针并 StretchRectangle 到 RenderTarget。</summary>
    public sealed class D3D9SurfacePtrRenderer : D3D9RendererBase
    {
        /// <summary>以外部 RenderTarget Surface 初始化。</summary>
        /// <param name="d3d9RTSurface">外部持有的 A8R8G8B8 RenderTarget Surface</param>
        public D3D9SurfacePtrRenderer(Surface d3d9RTSurface) : base(d3d9RTSurface)
        {
        }

        /// <summary>把外部源 Surface 拷贝到 RenderTarget。</summary>
        /// <param name="data"><c>data[0]</c> 为 IDirect3DSurface9 原生指针</param>
        /// <param name="values">未使用</param>
        public override void Render(IntPtr[] data, int[] values)
        {
            if (data == null || data.Length == 0) throw new ArgumentNullException(nameof(data));

            using (var d3d9Surface = Surface.FromPointer<Surface>(data[0]))
            {
                D3d9Device.StretchRectangle(d3d9Surface, D3D9RTSurface, TextureFilter.None);
            }
        }

        /// <inheritdoc />
        protected override void DisposeCore() { }
    }
}
