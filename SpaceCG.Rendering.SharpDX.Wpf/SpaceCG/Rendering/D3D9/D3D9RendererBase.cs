using System;
using System.Diagnostics;
using System.Windows.Media;
using SharpDX.Direct3D9;
using SharpDX.Mathematics.Interop;
using SpaceCG.Rendering.Core;
using SpaceCG.Rendering.Devices;
using Color = System.Windows.Media.Color;

namespace SpaceCG.Rendering.D3D9
{
    /// <summary>
    /// D3D9 渲染器基类，持有 A8R8G8B8 RenderTarget 供 WPF D3DImage 使用。
    /// </summary>
    public abstract class D3D9RendererBase : /*IPixelRenderer,*/ IDisposable
    {
        private volatile bool _disposed;

        /// <summary>是否已释放。</summary>
        public bool IsDisposed => _disposed;

        /// <summary>当前 RenderTarget 宽度，单位为像素。</summary>
        public int Width { get; }

        /// <summary>当前 RenderTarget 高度，单位为像素。</summary>
        public int Height { get; }

        /// <summary>当前渲染器接受的帧形态。</summary>
        public FrameKind FrameKind { get; }

        /// <summary>当前输出设备上下文；由调用方持有引用，本渲染器只借用。</summary>
        protected DeviceContext Context { get; }

        /// <summary>D3D9 共享设备；访问其 Device 或资源时必须持有 DeviceLock。</summary>
        protected D3D9SharedDevice D3D9 => Context.D3D9;

        /// <summary>D3D9 A8R8G8B8 RenderTarget 纹理。</summary>
        protected Texture D3D9RenderTargetTexture { get; private set; }

        /// <summary>D3D9 RenderTarget Surface（Level 0），也是 D3DImage 的后台缓冲区来源。</summary>
        protected Surface D3D9RenderTargetSurface { get; private set; }

        /// <summary> D3DImage 使用的后台缓冲区指针，即 RenderTarget Surface 的原生指针。</summary>
        /// <remarks> 该指针由本渲染器借用给 WPF，不由 WPF 拥有释放责任；RenderTarget 重建或渲染器释放后指针失效，不得继续缓存使用。</remarks>
        public IntPtr BackBuffer => D3D9RenderTargetSurface != null && !D3D9RenderTargetSurface.IsDisposed ? D3D9RenderTargetSurface.NativePointer : IntPtr.Zero;

        /// <summary>创建 D3D9 渲染器基类。</summary>
        /// <remarks>
        /// <paramref name="deviceContext"/> 是输出设备上下文，本渲染器只借用；调用方必须保持其 DeviceRegistry 引用直到本渲染器释放。
        /// 构造过程会在 <see cref="D3D9SharedDevice.DeviceLock"/> 内创建 RenderTarget。
        /// </remarks>
        protected D3D9RendererBase(DeviceContext deviceContext, int width, int height, FrameKind frameKind)
        {
            Context = deviceContext ?? throw new ArgumentNullException(nameof(deviceContext));

            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));

            Width = width;
            Height = height;
            FrameKind = frameKind;
        }

        /// <summary> 在共享 D3D9 Device 上重建独立的 A8R8G8B8 RenderTarget。 </summary>
        protected void CreateD3D9RenderTexture()
        {
            lock (D3D9.DeviceLock)
            {
                CreateD3D9RenderTexture(D3D9.Device);
            }
        }
        /// <summary> 使用指定共享句柄创建 D3D9 RenderTarget。</summary>
        protected void CreateD3D9RenderTexture(ref IntPtr sharedHandle)
        {
            lock (D3D9.DeviceLock)
            {
                CreateD3D9RenderTexture(D3D9.Device, ref sharedHandle);
            }
        }

        #region 暂时不开放
        /// <summary>使用共享 D3D9 Device 创建独立 RenderTarget。</summary>
        private void CreateD3D9RenderTexture(DeviceEx device)
        {
            var sharedHandle = IntPtr.Zero;
            CreateD3D9RenderTexture(device, ref sharedHandle);
        }
        /// <summary> 创建 D3D9 RenderTarget 内部实现。</summary>
        /// <param name="device">用于创建纹理的 D3D9 Device。</param>
        /// <param name="sharedHandle">共享句柄；为零时创建独立纹理，非零时按共享资源创建。</param>
        /// <exception cref="ObjectDisposedException">渲染器已释放。</exception>
        /// <exception cref="ArgumentNullException"><paramref name="device"/> 为空或已释放。</exception>
        private void CreateD3D9RenderTexture(DeviceEx device, ref IntPtr sharedHandle)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
            if (device == null || device.IsDisposed) throw new ArgumentNullException(nameof(device));

            try { D3D9RenderTargetTexture?.Dispose(); } finally { D3D9RenderTargetTexture = null; }
            try { D3D9RenderTargetSurface?.Dispose(); } finally { D3D9RenderTargetSurface = null; }

            if (sharedHandle == null || sharedHandle == IntPtr.Zero)
            {
                D3D9RenderTargetTexture = new Texture(device, Width, Height, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default);
            }
            else
            {
                D3D9RenderTargetTexture = new Texture(device, Width, Height, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default, ref sharedHandle);
            }
            D3D9RenderTargetSurface = D3D9RenderTargetTexture.GetSurfaceLevel(0);
        }
        #endregion

        /// <summary>
        /// 判断当前渲染器是否可以渲染指定帧。
        /// </summary>
        /// <remarks>
        /// 基类只检查 <see cref="FrameView.Kind"/>、宽高；资源类型、设备一致性和格式由派生类补充检查。
        /// 对 D3D9 Surface 输入，派生类必须确认源 Surface 与当前 RenderTarget 位于同一个 D3D9 Device。
        /// </remarks>
        public virtual bool CanRender(FrameView frame)
        {
            return frame != null && frame.Kind == FrameKind && frame.Width == Width && frame.Height == Height;
        }

        /// <summary>用 WPF <see cref="Color"/> 填充当前 RenderTarget。</summary>
        public void RenderColor(Color color)
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);

            Surface surface = D3D9RenderTargetSurface;
            if (surface == null || surface.IsDisposed) return;

            if (surface.Device == D3D9.Device)
            {
                lock (D3D9.DeviceLock)
                {
                    surface.Device.ColorFill(surface, new RawColorBGRA(color.B, color.G, color.R, color.A));
                }
            }
        }

        /// <summary>
        /// 渲染一帧到当前 D3D9 RenderTarget。
        /// </summary>
        /// <remarks>
        /// 派生实现必须在 <see cref="D3D9SharedDevice.DeviceLock"/> 内访问 D3D9 资源；
        /// <see cref="FrameView"/> 是借用视图，Render 返回后不得继续持有 frame.Data、frame.Resource 或 SubresourceIndex。
        /// </remarks>
        public abstract void RenderFrame(FrameView frame);

        /// <inheritdoc /> 
        public virtual void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { D3D9RenderTargetTexture?.Dispose(); } finally { D3D9RenderTargetTexture = null; }
            try { D3D9RenderTargetSurface?.Dispose(); } finally { D3D9RenderTargetSurface = null; }
        }

        /// <summary>
        /// 将 CPU 像素数据复制到已锁定的目标缓冲区指针。
        /// </summary>
        /// <param name="lockedPointer">目标 Surface 已锁定后的第 0 行数据指针，即 DataBox.DataPointer；不能为零。</param>
        /// <param name="dstPitch">目标 Surface 的行步幅，单位为字节；D3D9 通常传 DataBox.Pitch，必须为正且不小于一行字节数。</param>
        /// <param name="source">源图像 scan line 0 的指针，即显示顺序第 0 行；不能为零。</param>
        /// <param name="srcStride">源图像行步幅，单位为字节；0 表示紧密排列，正数表示向下移动时地址递增，负数表示向下移动时地址递减。</param>
        /// <param name="width">图像宽度，单位为像素。</param>
        /// <param name="height">图像高度，单位为像素行数。</param>
        /// <param name="bytesPerPixel">每像素字节数。</param>
        /// <remarks>
        /// <para>
        /// 本方法不负责 LockRectangle / UnlockRectangle，也不加锁；
        /// 调用方必须保证目标 Surface 已锁定，并在持有 <see cref="D3D9SharedDevice.DeviceLock"/> 期间调用。
        /// </para>
        /// <para>
        /// 源指针 <paramref name="source"/> 必须指向显示顺序第 0 行，而不是把底层缓冲区最低地址当成第 0 行。
        /// 当 <paramref name="srcStride"/> 为负数时，后续行位于更低地址：source + y * srcStride。
        /// 这一步与 FFmpeg 的负 linesize 和 Media Foundation 的 bottom-up stride 语义一致。
        /// </para>
        /// <para>
        /// 方法先调用 MFCopyImage；失败时逐行回退。目标 padding 不会被覆盖。
        /// </para>
        /// </remarks>
        /// <exception cref="ArgumentException">目标或源指针为零。</exception>
        /// <exception cref="ArgumentOutOfRangeException">宽高或每像素字节数无效。</exception>
        /// <exception cref="InvalidOperationException">源或目标 stride 不足以容纳一行像素。</exception>
        public static unsafe void CopyPixelsToIntPtr(IntPtr lockedPointer, int dstPitch, IntPtr source, int srcStride, int width, int height, int bytesPerPixel)
        {
            if (lockedPointer == IntPtr.Zero) throw new ArgumentException("目标指针不能为零。", nameof(lockedPointer));
            if (source == IntPtr.Zero) throw new ArgumentException("源指针不能为零。", nameof(source));
            if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width));
            if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height));
            if (bytesPerPixel <= 0) throw new ArgumentOutOfRangeException(nameof(bytesPerPixel));

            long lineBytes64 = (long)width * bytesPerPixel;
            if (lineBytes64 > int.MaxValue)
                throw new InvalidOperationException($"单行字节数超过 int 范围：width={width}, bytesPerPixel={bytesPerPixel}。");

            int lineBytes = (int)lineBytes64;
            int effectiveSrcStride = srcStride == 0 ? lineBytes : srcStride;
            long absSrcStride = Math.Abs((long)effectiveSrcStride);

            if (absSrcStride < lineBytes || dstPitch < lineBytes)
                throw new InvalidOperationException($"Stride 不足：srcStride={srcStride}, dstPitch={dstPitch}, lineBytes={lineBytes}。");

            int hr = NativeMethods.MFCopyImage((byte*)lockedPointer, dstPitch, (byte*)source, effectiveSrcStride, lineBytes, height);
            if (hr == 0) return;

            byte* dst = (byte*)lockedPointer;
            byte* src = (byte*)source;

            for (int y = 0; y < height; y++)
            {
                byte* srcRow = src + (long)y * effectiveSrcStride;
                byte* dstRow = dst + (long)y * dstPitch;
                Buffer.MemoryCopy(srcRow, dstRow, lineBytes, lineBytes);
            }
        }

        /// <summary>
        /// 将 CPU 紧密像素数据拷贝到 D3D9 Surface。
        /// </summary>
        /// <remarks>
        /// 本方法内部执行 LockRectangle / UnlockRectangle，但不负责 <see cref="D3D9SharedDevice.DeviceLock"/>；
        /// 调用方必须持有设备锁，且源文件尺寸、格式应与目标 Surface 一致。
        /// 拷贝失败时记录 Trace，不抛出异常。
        /// </remarks>
        public static unsafe void CopyPixelsToTexture(byte* source, int srcLinesize, Surface target)
        {
            if (source == null || srcLinesize <= 0 || target == null) return;

            var width = target.Description.Width;
            var height = target.Description.Height;

            try
            {
                var surfaceData = target.LockRectangle(LockFlags.Discard);

                var dstLineSize = surfaceData.Pitch;
                var dataPointer = (byte*)surfaceData.DataPointer;

                //int hr = NativeMethods.MFCopyImage(dataPointer, dstLineSize, source, srcLinesize, width, height);
                //if (hr == 0) return;

                if (dstLineSize == srcLinesize || dstLineSize % srcLinesize == 0)
                {
                    var packetSize = srcLinesize * height;
                    Buffer.MemoryCopy(source, dataPointer, packetSize, packetSize);
                }
                else
                {
                    var lineSize = Math.Min(dstLineSize, srcLinesize);
                    for (int y = 0; y < height; y++)
                    {
                        Buffer.MemoryCopy((source + y * srcLinesize), dataPointer + y * dstLineSize, lineSize, lineSize);
                    }
                }
            }
            catch (Exception ex)
            {
                Trace.TraceError($"像素拷贝异常：{ex.Message}");
            }
            finally
            {
                target.UnlockRectangle();
            }
        }
        /// <summary>将 CPU 像素数据拷贝到 D3D9 Texture 的 Level 0 Surface。</summary>
        /// <remarks>行为与 <see cref="CopyPixelsToTexture(byte*, int, Surface)"/> 一致；调用方必须持有设备锁。</remarks>
        public static unsafe void CopyPixelsToTexture(byte* source, int srcLinesize, Texture target)
        {
            if (source == null || srcLinesize <= 0 || target == null) return;

            using (Surface surface = target.GetSurfaceLevel(0))
            {
                CopyPixelsToTexture(source, srcLinesize, surface);
            }
        }
    }
}
