using System;
using System.Diagnostics;
using SharpDX.Direct3D9;
using SharpDX.Direct3D11;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.DXGI;

namespace SpaceCG.Rendering.Core
{
    /// <summary>D3D9 / D3D11 设备与适配器 LUID、D3D9 适配器索引之间的转换。</summary>
    /// <remarks>LUID 是跨 API 的适配器标识；D3D9 适配器索引只在 D3D9Ex 枚举内有效。</remarks>
    public static class DxResourceExtensions
    {
        /// <summary>
        /// Direct3DEx Instance
        /// </summary>
        static readonly SharpDX.Direct3D9.Direct3DEx _direct3DEx = new SharpDX.Direct3D9.Direct3DEx();

        #region Device Adapter Index/Luid
        /// <summary> 适配器数量 </summary>
        public static int AdapterCount => _direct3DEx.AdapterCount;

        /// <summary>按 LUID 查找 D3D9 适配器索引，找不到返回 -1。</summary>
        public static int GetAdapterIndex(long adapterLuid)
        {
            var adapterCount = _direct3DEx.AdapterCount;
            for (var i = 0; i < adapterCount; i++)
            {
                if (_direct3DEx.GetAdapterLuid(i) == adapterLuid) return i;
            }
            return -1;
        }
        /// <summary>获取 D3D9 设备所在适配器索引（CreationParameters.AdapterOrdinal）。</summary>
        public static int GetAdapterIndex(SharpDX.Direct3D9.Device d3d9Device)
        {
            if (d3d9Device == null || d3d9Device.IsDisposed)
                throw new ArgumentNullException(nameof(d3d9Device));
            return d3d9Device.CreationParameters.AdapterOrdinal;
        }
        /// <summary>获取 D3D11 设备所在适配器的 D3D9 索引，找不到返回 -1。</summary>
        public static int GetAdapterIndex(SharpDX.Direct3D11.Device d3d11Device)
        {
            return GetAdapterIndex(GetAdapterLuid(d3d11Device));
        }

        /// <summary>获取 D3D9 适配器索引对应的 LUID。</summary>
        public static long GetAdapterLuid(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= _direct3DEx.AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));
            return _direct3DEx.GetAdapterLuid(adapterIndex);
        }
        /// <summary>获取 D3D9 设备所在适配器的 LUID。</summary>
        public static long GetAdapterLuid(SharpDX.Direct3D9.Device d3d9Device)
        {
            return GetAdapterLuid(GetAdapterIndex(d3d9Device));
        }
        /// <summary>获取 D3D11 设备所在适配器的 LUID（DXGI AdapterDescription.Luid）。</summary>
        public static long GetAdapterLuid(SharpDX.Direct3D11.Device d3d11Device)
        {
            if (d3d11Device == null || d3d11Device.IsDisposed)
                throw new ArgumentNullException(nameof(d3d11Device));

            using (var dxgiDevice = d3d11Device.QueryInterface<SharpDX.DXGI.Device>())
            using (var adapter = dxgiDevice.GetParent<SharpDX.DXGI.Adapter>())
            {
                return adapter.Description.Luid;
            }
        }

        /// <summary>获取独立设备适配器索引。独显优先策略：NVIDIA → AMD → 非 Intel → adapter 0。</summary>
        public static int GetDiscreteAdapterIndex()
        {
            var adapterCount = _direct3DEx.AdapterCount;

            for (int i = 0; i < adapterCount; i++)
            {
                var id = _direct3DEx.GetAdapterIdentifier(i);
                Trace.WriteLine($"Adapter[{i}] {id.Description}, VendorId=0x{id.VendorId:X4}");
            }

            for (int i = 0; i < adapterCount; i++)
                if (_direct3DEx.GetAdapterIdentifier(i).VendorId == 0x10DE) return i;

            for (int i = 0; i < adapterCount; i++)
                if (_direct3DEx.GetAdapterIdentifier(i).VendorId == 0x1002) return i;

            for (int i = 0; i < adapterCount; i++)
                if (_direct3DEx.GetAdapterIdentifier(i).VendorId != 0x8086) return i;

            return 0;
        }

        /// <summary>
        /// 跟据适配器 Index 创建 Direct3D9 设备
        /// </summary>
        /// <param name="adapterIndex"></param>
        /// <returns></returns>
        /// <exception cref="InvalidOperationException"></exception>
        public static SharpDX.Direct3D9.Device CreateD3D9Device(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= _direct3DEx.AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            var flags = CreateFlags.Multithreaded | CreateFlags.FpuPreserve;
            var displayMode = _direct3DEx.GetAdapterDisplayMode(adapterIndex);

            var parameters = new SharpDX.Direct3D9.PresentParameters
            {
                Windowed = true,
                DeviceWindowHandle = NativeMethods.GetDesktopWindow(),
                SwapEffect = SharpDX.Direct3D9.SwapEffect.Discard,
                PresentFlags = SharpDX.Direct3D9.PresentFlags.Video,
                PresentationInterval = PresentInterval.Immediate,
                EnableAutoDepthStencil = false,
                BackBufferCount = 1,
                BackBufferWidth = displayMode.Width,
                BackBufferHeight = displayMode.Height,
                BackBufferFormat = displayMode.Format,
            };

            SharpDX.Direct3D9.Device d3d9Device;
            try
            {
                d3d9Device = new DeviceEx(_direct3DEx, adapterIndex, DeviceType.Hardware, IntPtr.Zero, flags | CreateFlags.HardwareVertexProcessing, parameters);
            }
            catch (SharpDXException ex)
            {
                Trace.TraceWarning($"D3D9 Device hardware vertex processing unavailable: {ex.Message}");
                d3d9Device = new DeviceEx(_direct3DEx, adapterIndex, DeviceType.Hardware, IntPtr.Zero, flags | CreateFlags.SoftwareVertexProcessing, parameters);
            }

            Result result = d3d9Device.TestCooperativeLevel();
            if (result.Failure)
                throw new InvalidOperationException($"D3D9 设备协作级别异常：{result}");

            return d3d9Device;
        }

        /// <summary>
        /// 创建 Direct3D11 设备
        /// </summary>
        /// <param name="adapterLuid"></param>
        /// <returns></returns>
        /// <exception cref="ArgumentException"></exception>
        /// <exception cref="InvalidOperationException"></exception>
        public static SharpDX.Direct3D11.Device CreateD3D11Device(long adapterLuid)
        {
            if (adapterLuid <= 0) throw new ArgumentException(nameof(adapterLuid));

            var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
            FeatureLevel[][] levelGroups =
            {
                new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                new[] { FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 },
                new[] { FeatureLevel.Level_9_3, FeatureLevel.Level_9_2, FeatureLevel.Level_9_1 },
            };

            SharpDX.Direct3D11.Device d3d11device = null;

            using (var factory = new Factory4())
            using (var adapter = factory.GetAdapterByLuid(adapterLuid))
            {
                foreach (var levels in levelGroups)
                {
                    try
                    {
                        d3d11device = new SharpDX.Direct3D11.Device(adapter, flags, levels);
                        //d3d11device = new SharpDX.Direct3D11.Device(DriverType.Hardware, flags, levels);
                        break;
                    }
                    catch (SharpDXException ex)
                    {
                        Trace.TraceWarning($"D3D11 Device feature level {levels[0]} unavailable: {ex.Message}");
                    }
                }

                if (d3d11device == null)
                    throw new InvalidOperationException("无法创建任何可用 feature level 的 D3D11 硬件设备。");

                using (var multithread = d3d11device.QueryInterface<SharpDX.Direct3D11.Multithread>())
                {
                    multithread.SetMultithreadProtected(true);
                }
            }

            return d3d11device;
        }
        /// <inheritdoc cref="CreateD3D11Device(long)"/> 
        public static SharpDX.Direct3D11.Device CreateD3D11Device(int adapterIndex)
        {
            if (adapterIndex < 0 && adapterIndex >= AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            var adapterLuid = GetAdapterLuid(adapterIndex);
            return CreateD3D11Device(adapterLuid);
        }
        #endregion


        #region D3D9/D3D11 Resources
        /// <summary>判断纹理是否创建为跨设备共享资源。</summary>
        public static bool IsShareable(this SharpDX.Direct3D11.Texture2D texture)
        {
            return texture != null && texture.Description.OptionFlags.HasFlag(ResourceOptionFlags.Shared);
        }

        /// <summary>将 D3D11 纹理格式映射为 D3D9 纹理格式。</summary>
        public static SharpDX.Direct3D9.Format GetD3D9Format(this Texture2D texture)
        {
            if (texture == null) return SharpDX.Direct3D9.Format.Unknown;

            switch (texture.Description.Format)
            {
                case SharpDX.DXGI.Format.R10G10B10A2_UNorm: return SharpDX.Direct3D9.Format.A2B10G10R10;
                case SharpDX.DXGI.Format.R16G16B16A16_Float: return SharpDX.Direct3D9.Format.A16B16G16R16F;
                case SharpDX.DXGI.Format.B8G8R8A8_UNorm: return SharpDX.Direct3D9.Format.A8R8G8B8;
                default: return SharpDX.Direct3D9.Format.Unknown;
            }
        }

        /// <summary>获取纹理的共享句柄。</summary>
        public static IntPtr GetSharedHandle(this SharpDX.Direct3D11.Texture2D texture)
        {
            if (texture == null) return IntPtr.Zero;

            using (var resource = texture.QueryInterface<SharpDX.DXGI.Resource>())
            {
                return resource.SharedHandle;
            }
        }
        #endregion


        #region CopyPixels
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
                System.Buffer.MemoryCopy(srcRow, dstRow, lineBytes, lineBytes);
            }
        }

        /// <summary>将 CPU 像素拷贝到 Surface（内部 Lock/Unlock，同一设备的调用需串行）。</summary>
        public static unsafe void CopyPixelsToTexture(byte* source, int srcLinesize, SharpDX.Direct3D9.Surface target)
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
                    System.Buffer.MemoryCopy(source, dataPointer, packetSize, packetSize);
                }
                else
                {
                    var lineSize = Math.Min(dstLineSize, srcLinesize);
                    for (int y = 0; y < height; y++)
                    {
                        System.Buffer.MemoryCopy((source + y * srcLinesize), dataPointer + y * dstLineSize, lineSize, lineSize);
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

            using (SharpDX.Direct3D9.Surface surface = target.GetSurfaceLevel(0))
            {
                CopyPixelsToTexture(source, srcLinesize, surface);
            }
        }

        #endregion

    }
}
