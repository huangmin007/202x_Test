// ============================================================================
// 调用示例（摄像头 / 采集卡 / MF Sample 的 YUY2 帧）
//
//   // RT 尺寸必须与采集尺寸一致；stride 用 native MediaType 的 DefaultStride，为 0 时按 Width*2 兜底
//   using (var r = new Yuy2HardwareRenderer(rt))
//   {
//       // sample 用 ConvertToContiguousBuffer + Lock 拿到 (p, length) 后：
//       r.Render(new IntPtr[] { p }, new int[] { stride });
//   }
//
// 能力探测（选择本类型还是 CPU 兜底/Yuy2ShaderRenderer）由调用方在构造前做：
//   using (var d3d = new Direct3D())
//       d3d.CheckDeviceFormatConversion(0, DeviceType.Hardware, Format.Yuy2, Format.A8R8G8B8, out hr);
// ============================================================================

using System;
using SharpDX;
using SharpDX.Direct3D9;
using SpaceCG.Extensions;

namespace SpaceCG.Renderer
{
    /// <summary>
    /// YUY2 硬件渲染器：offscreen plain surface 两段式上传 + StretchRectangle，由驱动完成 YUV->RGB 颜色空间转换。
    /// <para>线程安全级别与基类一致：线程不安全，Render / Dispose 由调用方串行执行。</para>
    /// </summary>
    public sealed class Yuy2HardwareRenderer : D3D9RendererBase
    {
        /// <summary>CPU 写入端：YUY2 / Pool.SystemMemory。useSystemMemoryStage=false 时不创建。</summary>
        private Surface _sys;

        /// <summary>StretchRectangle 的源：YUY2 / Pool.Default（必须是 Default）。</summary>
        private Surface _gpu;

        /// <summary>
        /// 以外部 RT 初始化并准备临时 surface。
        /// </summary>
        /// <param name="d3d9RTSurface">外部持有的 A8R8G8B8 / Usage.RenderTarget Surface，尺寸须等于采集尺寸</param>
        /// <param name="useSystemMemoryStage">
        /// 默认 true：两段式（SysMem 写入 → UpdateSurface → Default → Stretch），避开直接锁
        /// uncached 显存。false：只建 Default 面并直接锁它写入，少一次上传，但按 pitch 逐行拷更慢。
        /// </param>
        /// <exception cref="ArgumentException">RT 宽度为奇数</exception>
        /// <exception cref="NotSupportedException">驱动不支持 Yuy2 -> 本 RT 格式的硬件转换</exception>
        public Yuy2HardwareRenderer(Surface d3d9RTSurface, bool useSystemMemoryStage = true) : base(d3d9RTSurface)
        {
            if ((Width & 1) != 0)
                throw new ArgumentException("YUY2 要求偶数宽度", nameof(d3d9RTSurface));

            // 基类已将 RT 固定为 A8R8G8B8；这里自己向驱动确认一次颜色空间转换能力
            using (var d3d = new Direct3D())
            {
                SharpDX.Result hr;
                if (!d3d.CheckDeviceFormatConversion(0, DeviceType.Hardware, Format.Yuy2, TargetFormat, out hr))
                    throw new NotSupportedException("驱动不支持 Yuy2 -> " + TargetFormat + " 的硬件转换");
            }

            _gpu = Surface.CreateOffscreenPlain(D3d9Device, Width, Height, Format.Yuy2, Pool.Default);
            if (useSystemMemoryStage)
                _sys = Surface.CreateOffscreenPlain(D3d9Device, Width, Height,  Format.Yuy2, Pool.SystemMemory);
        }

        /// <summary>渲染一帧 YUY2 到 RT。 values[0] 为 stride 值。 </summary>
        /// <param name="data"><c>data[0]</c> 为 YUY2 帧内存首地址；至少 1 块</param>
        /// <param name="values"><c>values[0]</c> 为行跨距（每行字节数），下限 <c>Width*2</c></param>
        public override void Render(IntPtr[] data, int[] values)
        {
            // 本地基类的 Render 是 abstract void，没有模板方法做结构校验，本类自己挡：
            // Dispose 之后基类会把 D3d9Device / D3D9RTSurface 置 null，必须先用 IsDisposed 拦住。
            if (IsDisposed) return;
            if (data == null || values == null || data.Length < 1 || values.Length < 1) return;

            IntPtr src = data[0];
            int stride = values[0];
            if (src == IntPtr.Zero || stride < Width * 2) return;

            if (_sys != null)
            {
                // 两段式：先写 SystemMemory，再由驱动上传到 Default
                var copied = false;
                DataRectangle dr = _sys.LockRectangle(LockFlags.None);
                try
                {
                    copied = NativeMethods.MFCopyImage(dr.DataPointer, dr.Pitch, src, stride, stride, Height) == 0;
                }
                finally
                {
                    _sys.UnlockRectangle();
                }

                if (!copied) return;
                D3d9Device.UpdateSurface(_sys, _gpu);
            }
            else
            {
                // 单段式：直接写 Default 面。pitch 可能不等于 stride，仍须逐行拷
                var copied = false;
                DataRectangle dr = _gpu.LockRectangle(LockFlags.None);
                try
                {
                    copied = NativeMethods.MFCopyImage(dr.DataPointer, dr.Pitch, src, stride, stride, Height) == 0;
                }
                finally
                {
                    _gpu.UnlockRectangle();
                }

                if (!copied) return;
            }

            // 驱动硬件 blit + YUV->RGB 转换；不可缩放，故 RT 尺寸必须等于采集尺寸
            D3d9Device.StretchRectangle(_gpu, D3D9RTSurface, TextureFilter.None);
        }

        /// <summary>只释放本类型自己创建的两张 surface；不得释放借用的设备与 RT。</summary>
        protected override void DisposeCore()
        {
            if (_gpu != null) { _gpu.Dispose(); _gpu = null; }
            if (_sys != null) { _sys.Dispose(); _sys = null; }
        }
    }
}

