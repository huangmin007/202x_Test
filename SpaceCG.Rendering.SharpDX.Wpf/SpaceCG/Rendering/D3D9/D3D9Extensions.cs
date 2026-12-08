using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using SharpDX.Direct3D9;

namespace SpaceCG.Rendering.D3D9
{
    /// <summary>D3D9 辅助扩展：像素复制与适配器选择。</summary>
    public static class D3D9Extensions
    {

        /// <summary>将 CPU 像素复制到已锁定的目标缓冲区（不负责 Lock/Unlock）。</summary>
        /// <param name="lockedPointer">目标第 0 行指针（DataBox.DataPointer）。</param>
        /// <param name="dstPitch">目标行步幅（字节）。</param>
        /// <param name="source">源第 0 行指针，必须指向显示顺序第 0 行。</param>
        /// <param name="srcStride">源行步幅（字节）；0 为紧密排列，负数为自底向上（source + y*srcStride）。</param>
        /// <param name="width">宽度（像素）。</param>
        /// <param name="height">高度（行数）。</param>
        /// <param name="bytesPerPixel">每像素字节数。</param>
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

        /// <summary>将 CPU 像素拷贝到 Surface（内部 Lock/Unlock，同一设备的调用需串行）。</summary>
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
        /// <summary>将 CPU 像素拷贝到 Texture 的 Level 0 Surface。</summary>
        public static unsafe void CopyPixelsToTexture(byte* source, int srcLinesize, Texture target)
        {
            if (source == null || srcLinesize <= 0 || target == null) return;

            using (Surface surface = target.GetSurfaceLevel(0))
            {
                CopyPixelsToTexture(source, srcLinesize, surface);
            }
        }

        /// <summary>选择适配器索引：NVIDIA → AMD → 其他非 Intel → 主适配器。</summary>
        public static int SelectAdapterIndex()
        {
            using (var direct3dEx = new Direct3DEx())
            {
                var adadpterCount = direct3dEx.AdapterCount;

                for (int i = 0; i < adadpterCount; i++)
                {
                    var id = direct3dEx.GetAdapterIdentifier(i);
                    Trace.WriteLine($"Adapter[{i}] {id.Description}, VendorId=0x{id.VendorId:X4}");
                }

                for (int i = 0; i < adadpterCount; i++)
                    if (direct3dEx.GetAdapterIdentifier(i).VendorId == 0x10DE)
                        return i;

                for (int i = 0; i < adadpterCount; i++)
                    if (direct3dEx.GetAdapterIdentifier(i).VendorId == 0x1002)
                        return i;

                for (int i = 0; i < adadpterCount; i++)
                    if (direct3dEx.GetAdapterIdentifier(i).VendorId != 0x8086)
                        return i;

                return 0;
            }
        }

        /// <summary>获取适配器 LUID。</summary>
        public static long GetAdapterLuid(int adapterIndex)
        {
            using (var direct3DEx = new Direct3DEx())
            {
                return direct3DEx.GetAdapterLuid(adapterIndex);
            }
        }

        /// <summary>按 LUID 查找适配器索引，找不到返回 -1。</summary>
        public static int GetAdapterIndex(long adapterLuid)
        {
            using (var direct3DEx = new Direct3DEx())
            {
                var adadpterCount = direct3DEx.AdapterCount;

                for (int i = 0; i < adadpterCount; i++)
                {
                    if (direct3DEx.GetAdapterLuid(i) == adapterLuid) return i;
                }
            }

            return -1;
        }
    }
}
