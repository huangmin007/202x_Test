using System;
using System.Diagnostics;
using System.Windows.Media;
using SharpDX;
using SharpDX.Direct3D9;
using SharpDX.Mathematics.Interop;
using Color = System.Windows.Media.Color;

namespace SpaceCG.Renderer.D3D9
{
    /// <summary>
    /// D3D9 渲染器基类：持有 A8R8G8B8 RenderTarget 纹理（D3DImage 的 BackBuffer 出处）。
    /// </summary>
    /// <remarks>
    /// 线程安全级别：Render / RenderColor 可在任意工作线程调用，实现内部必须 lock (D3D9Shared.DeviceLock)；
    /// Dispose 不得与渲染调用并发。跨 D3D11 时锁顺序固定为 ContextLock → DeviceLock。
    /// </remarks>
    public abstract class D3D9RendererBase : IPixelRenderer
    {
        /// <inheritdoc />
        public abstract FrameKind FrameKind { get; }

        /// <inheritdoc />
        public int Width { get; private set; }

        /// <inheritdoc />
        public int Height { get; private set; }

        /// <inheritdoc />
        public IntPtr BackBuffer => D3D9RenderTargetSurface != null && !D3D9RenderTargetSurface.IsDisposed
            ? D3D9RenderTargetSurface.NativePointer
            : IntPtr.Zero;

        /// <summary>D3D9 A8R8G8B8 渲染纹理（RenderTarget，D3D11 共享纹理经由它进入 D3DImage）</summary>
        protected Texture D3D9RenderTargetTexture { get; private set; }

        /// <summary>D3D9 A8R8G8B8 渲染纹理的 Surface（Level 0）</summary>
        protected Surface D3D9RenderTargetSurface { get; private set; }

        /// <summary>性能测试计时器（诊断用）</summary>
        protected readonly Stopwatch Stopwatch = new Stopwatch();

        protected D3D9RendererBase(int width, int height)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "帧尺寸必须为正数。");
            Width = width;
            Height = height;
        }

        /// <summary>
        /// 创建 D3D9 渲染纹理（独立分配）。必须在 lock (D3D9Shared.DeviceLock) 内调用。
        /// </summary>
        protected void CreateD3D9RenderTexture()
        {
            DisposeRenderTexture();

            D3D9RenderTargetTexture = new Texture(D3D9Shared.Device, Width, Height, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default);
            D3D9RenderTargetSurface = D3D9RenderTargetTexture.GetSurfaceLevel(0);
        }

        /// <summary>
        /// 用共享句柄创建 D3D9 渲染纹理（打开 D3D11 侧创建的 BGRA 共享纹理）。
        /// 必须在 lock (D3D9Shared.DeviceLock) 内调用。
        /// </summary>
        protected void CreateD3D9RenderTexture(IntPtr sharedHandle)
        {
            if (sharedHandle == IntPtr.Zero)
            {
                CreateD3D9RenderTexture();
                return;
            }

            DisposeRenderTexture();

            D3D9RenderTargetTexture = new Texture(D3D9Shared.Device, Width, Height, 1, Usage.RenderTarget, Format.A8R8G8B8, Pool.Default, ref sharedHandle);
            D3D9RenderTargetSurface = D3D9RenderTargetTexture.GetSurfaceLevel(0);
        }

        private void DisposeRenderTexture()
        {
            try { D3D9RenderTargetSurface?.Dispose(); } finally { D3D9RenderTargetSurface = null; }
            try { D3D9RenderTargetTexture?.Dispose(); } finally { D3D9RenderTargetTexture = null; }
        }

        /// <inheritdoc />
        public virtual void RenderColor(Color color)
        {
            lock (D3D9Shared.DeviceLock)
            {
                Surface surface = D3D9RenderTargetSurface;
                if (surface == null || surface.IsDisposed) return;

                // RawColorBGRA 的字节序为 B,G,R,A，正好与 WPF Color 分量对应
                surface.Device.ColorFill(surface, new RawColorBGRA(color.B, color.G, color.R, color.A));
            }
        }

        /// <inheritdoc />
        public abstract void Render(MediaFrame frame);

        /// <inheritdoc />
        public virtual void Dispose()
        {
            DisposeRenderTexture();
        }

        /// <summary>
        /// 将 CPU 内存数据按行拷贝到已锁定的 D3D9 Surface。
        /// stride 为负值（自底向上）时自动按行反转，与 MF RGB32 默认输出兼容。
        /// </summary>
        /// <param name="lockedPointer">已 LockRectangle 的目标 Surface 数据指针</param>
        /// <param name="dstPitch">目标 Surface 行步幅（字节）</param>
        /// <param name="source">源数据指针</param>
        /// <param name="srcStride">源行步幅（字节），负值 = 自底向上，0 = 紧密排列</param>
        /// <param name="width">帧宽（像素）</param>
        /// <param name="height">帧高（像素）</param>
        /// <param name="bytesPerPixel">每像素字节数</param>
        protected static unsafe void CopyPixelsToLockedSurface(IntPtr lockedPointer, int dstPitch, IntPtr source, int srcStride, int width, int height, int bytesPerPixel)
        {
            int lineBytes = checked(width * bytesPerPixel);
            int absStride = srcStride == 0 ? lineBytes : Math.Abs(srcStride);
            if (absStride < lineBytes || dstPitch < lineBytes)
                throw new InvalidOperationException($"Stride 不足：srcStride={srcStride}, dstPitch={dstPitch}, lineBytes={lineBytes}");

            byte* dst = (byte*)lockedPointer;
            byte* src = (byte*)source;
            bool bottomUp = srcStride < 0;
            int effectiveStride = srcStride == 0 ? lineBytes : srcStride;

            // MFCopyImage 原生支持负 stride（自底向上），优先走系统优化路径；失败则逐行回退
            int hr = NativeMethods.MFCopyImage(dst, dstPitch, src, effectiveStride, lineBytes, height);
            if (hr == 0) return;

            for (int y = 0; y < height; y++)
            {
                byte* srcRow = bottomUp ? src + (height - 1 - y) * absStride : src + y * absStride;
                Buffer.MemoryCopy(srcRow, dst + y * dstPitch, lineBytes, lineBytes);
            }
        }

        /// <summary>
        /// 自检用：从 RenderTarget 回读单个像素（GetRenderTargetData → 系统内存 Surface）。
        /// <para>复杂度 O(1) 像素 + 一次整帧回读，仅用于测试，不进入渲染热路径。</para>
        /// </summary>
        internal unsafe bool TryReadbackPixel(int x, int y, out byte b, out byte g, out byte r, out byte a)
        {
            b = g = r = a = 0;
            lock (D3D9Shared.DeviceLock)
            {
                Surface target = D3D9RenderTargetSurface;
                if (target == null || target.IsDisposed || x < 0 || y < 0 || x >= Width || y >= Height) return false;

                using (Surface sysmem = Surface.CreateOffscreenPlainEx(D3D9Shared.Device, Width, Height, Format.A8R8G8B8, Pool.SystemMemory, Usage.None))
                {
                    D3D9Shared.Device.GetRenderTargetData(target, sysmem);

                    DataRectangle rect = sysmem.LockRectangle(LockFlags.ReadOnly);
                    try
                    {
                        byte* pixel = (byte*)rect.DataPointer + y * rect.Pitch + x * 4;
                        b = pixel[0];
                        g = pixel[1];
                        r = pixel[2];
                        a = pixel[3];
                        return true;
                    }
                    finally
                    {
                        sysmem.UnlockRectangle();
                    }
                }
            }
        }
    }
}
