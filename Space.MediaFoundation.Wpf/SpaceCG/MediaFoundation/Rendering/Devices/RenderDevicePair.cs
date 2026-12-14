using System;
using System.Diagnostics;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using D3D9 = SharpDX.Direct3D9;
using D3D11Device = SharpDX.Direct3D11.Device;

namespace SpaceCG.MediaFoundation.Rendering.Devices
{
    /// <summary>
    /// 一对共享同一物理适配器（LUID 对齐）的 D3D11 / D3D9Ex 设备。
    /// <para>每个播放实例独占一对，实例间不共享 device/context，从根上消除跨实例锁竞争。</para>
    /// <para>这是 D3D11 纹理 → D3D9 共享纹理 → D3DImage 上屏链路的设备基础。</para>
    /// </summary>
    public sealed class RenderDevicePair : IDisposable
    {
        private bool _disposed;

        /// <summary>D3D9Ex 工厂对象；必须比 DeviceEx 晚释放，故单独持有。</summary>
        public D3D9.Direct3DEx D3D9Factory { get; private set; }
        /// <summary>D3D9Ex 设备（D3DImage 后台缓冲的来源设备）。</summary>
        public D3D9.DeviceEx Device9 { get; private set; }
        /// <summary>D3D11 设备（视频处理 / 共享纹理的来源设备）。</summary>
        public D3D11Device Device11 { get; private set; }
        /// <summary>两台设备所在适配器的 LUID。</summary>
        public long AdapterLuid { get; private set; }
        /// <summary>适配器索引。</summary>
        public int AdapterIndex { get; private set; }
        /// <summary>D3D11 设备的多线程保护接口（需在初始化时打开）。</summary>
        public Multithread Multithread { get; private set; }

        /// <summary>渲染设备上下文锁：需要同时操作 D3D11 与 D3D9 资源时持有。</summary>
        public object SyncRoot { get; } = new object();

        /// <summary>以 D3D9Ex 为基准创建设备对：先选适配器拿 LUID，再按 LUID 创建 D3D11 设备。</summary>
        /// <param name="adapterIndex">适配器索引；-1 表示按独显优先策略自动选择。</param>
        public RenderDevicePair(int adapterIndex = -1)
        {
            D3D9Factory = new D3D9.Direct3DEx();
            AdapterIndex = adapterIndex < 0 ? SelectDiscreteAdapter(D3D9Factory) : adapterIndex;
            if (AdapterIndex < 0 || AdapterIndex >= D3D9Factory.AdapterCount)
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            AdapterLuid = D3D9Factory.GetAdapterLuid(AdapterIndex);

            try
            {
                Device9 = CreateD3D9Device(D3D9Factory, AdapterIndex);
                Device11 = CreateD3D11Device(AdapterLuid);

                // 官方推荐的 D3D11 多线程访问机制：比"注释掉 Flush"更规范
                Multithread = Device11.QueryInterface<Multithread>();
                Multithread.SetMultithreadProtected(true);

                Trace.WriteLine($"RenderDevicePair created: adapter={AdapterIndex}, luid=0x{AdapterLuid:X}, MT protected.");
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        private static D3D9.DeviceEx CreateD3D9Device(D3D9.Direct3DEx factory, int adapterIndex)
        {
            var mode = factory.GetAdapterDisplayMode(adapterIndex);
            var pp = new D3D9.PresentParameters
            {
                Windowed = true,
                DeviceWindowHandle = NativeMethods.GetDesktopWindow(),
                SwapEffect = D3D9.SwapEffect.Discard,
                PresentFlags = D3D9.PresentFlags.Video,
                PresentationInterval = D3D9.PresentInterval.Immediate,
                EnableAutoDepthStencil = false,
                BackBufferCount = 1,
                BackBufferWidth = mode.Width,
                BackBufferHeight = mode.Height,
                BackBufferFormat = mode.Format,
            };
            var flags = D3D9.CreateFlags.Multithreaded |
                        D3D9.CreateFlags.FpuPreserve |
                        D3D9.CreateFlags.HardwareVertexProcessing;
            return new D3D9.DeviceEx(factory, adapterIndex, D3D9.DeviceType.Hardware, IntPtr.Zero, flags, pp);
        }

        private D3D11Device CreateD3D11Device(long luid)
        {
            using (var factory = new Factory4())
            using (var adapter = factory.GetAdapterByLuid(luid))
            {
                if (adapter == null)
                    throw new InvalidOperationException($"DXGI 找不到与 LUID=0x{luid:X} 匹配的适配器，无法对齐 D3D9Ex 设备。");

                var flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;
                var levels = new[]
                {
                    FeatureLevel.Level_11_1,
                    FeatureLevel.Level_11_0,
                    FeatureLevel.Level_10_0,
                    FeatureLevel.Level_9_1,
                };
                return new D3D11Device(adapter, flags, levels);
            }
        }

        /// <summary>独显优先策略：NVIDIA → AMD → 非 Intel → adapter 0。</summary>
        private static int SelectDiscreteAdapter(D3D9.Direct3DEx factory)
        {
            int count = factory.AdapterCount;
            for (int i = 0; i < count; i++)
                if (factory.GetAdapterIdentifier(i).VendorId == 0x10DE) return i;
            for (int i = 0; i < count; i++)
                if (factory.GetAdapterIdentifier(i).VendorId == 0x1002) return i;
            for (int i = 0; i < count; i++)
                if (factory.GetAdapterIdentifier(i).VendorId != 0x8086) return i;
            return 0;
        }

        /// <summary>获取 D3D11 设备对应适配器的 LUID（用于帧设备对齐检查）。</summary>
        public static long GetD3D11AdapterLuid(D3D11Device device)
        {
            using (var dxgiDevice = device.QueryInterface<SharpDX.DXGI.Device>())
            using (var adapter = dxgiDevice.GetParent<Adapter>())
                return adapter.Description.Luid;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { Multithread?.Dispose(); } catch { } finally { Multithread = null; }
            try { Device11?.Dispose(); } catch { } finally { Device11 = null; }
            try { Device9?.Dispose(); } catch { } finally { Device9 = null; }
            try { D3D9Factory?.Dispose(); } catch { } finally { D3D9Factory = null; }
        }
    }
}
