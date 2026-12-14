using System;
using System.Diagnostics;
using SpaceCG.MediaFoundation.Rendering.Devices;
using D3D9 = SharpDX.Direct3D9;

namespace SpaceCG.MediaFoundation.Rendering.Renderers
{
    /// <summary>
    /// CPU 帧渲染器：把 CPU 像素写入 SystemMem offscreen plain surface，再用 UpdateSurface 传到 Pool.Default 的 RenderTarget。
    /// <para>这是修正"RenderTarget 纹理不能 CPU Lock"的正确路径：CPU 绝不直接 Lock RT。</para>
    /// <para>UpdateSurface 要求：源 SystemMem、目标 Default、格式一致、尺寸一致、双方均未 Lock。</para>
    /// </summary>
    public sealed class CpuFrameRenderer : D3D9RenderTargetBase
    {
        private D3D9.Texture _stagingTexture;
        private D3D9.Surface _staging;
        private bool _stagingDisposed;

        public CpuFrameRenderer(RenderDevicePair devices, int width, int height, PixelFormat format)
            : base(devices, width, height, format)
        {
            // A8R8G8B8 对应 CPU 侧 Bgra32 内存布局，与 RenderTarget 格式一致（UpdateSurface 硬性要求）。
            // Pool.SystemMemory 纹理总是可 lock，是 CPU 写入的正确载体（Pool.Default 的 RT 纹理不可 lock）。
            // UpdateSurface 要求源为 SystemMemory、目标为 Default，双方格式/尺寸一致。
            _stagingTexture = new D3D9.Texture(
                Devices.Device9, width, height, 1,
                D3D9.Usage.None, D3D9.Format.A8R8G8B8, D3D9.Pool.SystemMemory);
            _staging = _stagingTexture.GetSurfaceLevel(0);
        }

        /// <inheritdoc />
        public override unsafe void RenderFrame(MediaFrame frame)
        {
            EnsureFrame(frame);
            if (_stagingDisposed || _staging == null || _staging.IsDisposed) return;

            int width = Width, height = Height;
            IntPtr src = frame.Data[0];
            int srcStride = frame.Stride[0];
            int bpp = Format.BytesPerPixel();

            lock (Devices.SyncRoot)
            {
                var locked = _staging.LockRectangle(D3D9.LockFlags.Discard);
                try
                {
                    byte* dst = (byte*)locked.DataPointer;
                    int dstPitch = locked.Pitch;

                    switch (Format)
                    {
                        case PixelFormat.Bgra32:
                            // 直接逐行拷贝（含 BGRA 布局一致）
                            NativeMethods.MFCopyImage(dst, dstPitch, (byte*)src, srcStride, width * 4, height);
                            break;

                        case PixelFormat.Rgba32:
                            // RGBA -> BGRA：交换 R/B
                            CopySwappedRb(dst, dstPitch, (byte*)src, srcStride, width, height);
                            break;

                        case PixelFormat.Rgb24:
                        case PixelFormat.Bgr24:
                            // 24bpp -> BGRA：逐像素展开，Rgb24 交换 R/B
                            Copy24ToBgra(dst, dstPitch, (byte*)src, srcStride, width, height, Format == PixelFormat.Rgb24);
                            break;

                        case PixelFormat.Gray8:
                            CopyGrayToBgra(dst, dstPitch, (byte*)src, srcStride, width, height);
                            break;

                        default:
                            throw new NotSupportedException($"CpuFrameRenderer 不支持的格式：{Format}");
                    }
                }
                finally
                {
                    _staging.UnlockRectangle();
                }

                // SystemMem staging -> Default RT，格式/尺寸一致，双方均未 Lock
                Devices.Device9.UpdateSurface(_staging, RenderSurface);
            }
        }

        private static unsafe void CopySwappedRb(byte* dst, int dstPitch, byte* src, int srcStride, int w, int h)
        {
            for (int y = 0; y < h; y++)
            {
                byte* d = dst + y * dstPitch;
                byte* s = src + y * srcStride;
                for (int x = 0; x < w; x++)
                {
                    d[0] = s[2]; d[1] = s[1]; d[2] = s[0]; d[3] = s[3];
                    d += 4; s += 4;
                }
            }
        }

        private static unsafe void Copy24ToBgra(byte* dst, int dstPitch, byte* src, int srcStride, int w, int h, bool swapRb)
        {
            for (int y = 0; y < h; y++)
            {
                byte* d = dst + y * dstPitch;
                byte* s = src + y * srcStride;
                for (int x = 0; x < w; x++)
                {
                    if (swapRb) { d[0] = s[2]; d[1] = s[1]; d[2] = s[0]; }
                    else { d[0] = s[0]; d[1] = s[1]; d[2] = s[2]; }
                    d[3] = 0xFF;
                    d += 4; s += 3;
                }
            }
        }

        private static unsafe void CopyGrayToBgra(byte* dst, int dstPitch, byte* src, int srcStride, int w, int h)
        {
            for (int y = 0; y < h; y++)
            {
                byte* d = dst + y * dstPitch;
                byte* s = src + y * srcStride;
                for (int x = 0; x < w; x++)
                {
                    byte v = s[x];
                    d[0] = v; d[1] = v; d[2] = v; d[3] = 0xFF;
                    d += 4;
                }
            }
        }

        public override void Dispose()
        {
            if (_stagingDisposed) return;
            try { _staging?.Dispose(); } catch { } finally { _staging = null; }
            try { _stagingTexture?.Dispose(); } catch { } finally { _stagingTexture = null; _stagingDisposed = true; }
            base.Dispose();
        }
    }
}
