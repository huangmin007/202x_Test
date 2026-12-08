using System;
using System.Diagnostics;
using SharpDX;
using SharpDX.Direct3D9;

namespace SpaceCG.Rendering.Devices
{
    /// <summary>已禁用：单个适配器上的 D3D9 共享设备。</summary>
    /// <remarks>当前渲染器各自创建设备，不要使用本类。</remarks>
    [Obsolete("不可使用", true)]
    public sealed class D3D9SharedDevice
    {
        private readonly object _initLock = new object();

        private readonly int _adapterIndex;
        private readonly long _adapterLuid;

        private Direct3DEx _direct3DEx;
        private DeviceEx _deviceEx;

        private bool _disposed;
        private volatile bool _initialized;

        internal D3D9SharedDevice(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= GetAdapterCount())
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            _adapterIndex = adapterIndex;
            _adapterLuid = GetAdapterLuid(adapterIndex);
        }

        /// <summary>D3D9 设备操作锁。</summary>
        public object DeviceLock { get; } = new object();

        /// <summary>适配器索引。</summary>
        public int AdapterIndex => _adapterIndex;

        /// <summary>适配器 LUID，供 D3D11 设备内部对齐使用。</summary>
        public long AdapterLuid => _adapterLuid;

        /// <summary>是否已初始化。</summary>
        public bool IsInitialized => _initialized;

        /// <summary>共享 DeviceEx。</summary>
        public DeviceEx Device
        {
            get
            {
                EnsureInitialized();
                return _deviceEx;
            }
        }

        /// <summary>共享 Direct3DEx。</summary>
        public Direct3DEx Direct3D
        {
            get
            {
                EnsureInitialized();
                return _direct3DEx;
            }
        }

        internal void EnsureInitialized()
        {
            if (_initialized) return;

            lock (_initLock)
            {
                if (_initialized) return;
                if (_disposed) throw new ObjectDisposedException(nameof(D3D9SharedDevice));

                Trace.TraceInformation($"D3D9Shared Initialize (adapterIndex={_adapterIndex}, luid=0x{_adapterLuid:X}).");

                Direct3DEx direct3D = null;
                DeviceEx device = null;
                try
                {
                    direct3D = new Direct3DEx();
                    DisplayMode displayMode = direct3D.GetAdapterDisplayMode(_adapterIndex);

                    var parameters = new PresentParameters
                    {
                        Windowed = true,
                        DeviceWindowHandle = NativeMethods.GetDesktopWindow(),
                        SwapEffect = SwapEffect.Discard,
                        PresentFlags = PresentFlags.Video,
                        PresentationInterval = PresentInterval.Immediate,
                        EnableAutoDepthStencil = false,
                        BackBufferCount = 1,
                        BackBufferWidth = displayMode.Width,
                        BackBufferHeight = displayMode.Height,
                        BackBufferFormat = displayMode.Format,
                    };

                    var flags = CreateFlags.Multithreaded | CreateFlags.FpuPreserve;
                    try
                    {
                        device = new DeviceEx(direct3D, _adapterIndex, DeviceType.Hardware, IntPtr.Zero, flags | CreateFlags.HardwareVertexProcessing, parameters);
                    }
                    catch (SharpDXException ex)
                    {
                        Trace.TraceWarning($"D3D9Shared hardware vertex processing unavailable: {ex.Message}");
                        device = new DeviceEx(direct3D, _adapterIndex, DeviceType.Hardware, IntPtr.Zero, flags | CreateFlags.SoftwareVertexProcessing, parameters);
                    }

                    Result result = device.TestCooperativeLevel();
                    if (result.Failure)
                        throw new InvalidOperationException($"D3D9 设备协作级别异常：{result}");

                    _direct3DEx = direct3D;
                    _deviceEx = device;
                    _initialized = true;
                }
                catch
                {
                    device?.Dispose();
                    direct3D?.Dispose();
                    throw;
                }
            }
        }

        /// <summary>释放共享设备（由 DeviceRegistry 调用）。</summary>
        internal void Dispose()
        {
            lock (_initLock)
            {
                if (_disposed) return;
                _disposed = true;

                try { _deviceEx?.Dispose(); } finally { _deviceEx = null; }
                try { _direct3DEx?.Dispose(); } finally { _direct3DEx = null; }
                _initialized = false;
            }
        }

        /// <summary>返回设备状态摘要。</summary>
        public override string ToString()
        {
            return $"IsInitialized:{_initialized} AdapterIndex:{_adapterIndex} AdapterLuid:{_adapterLuid}";
        }

        internal static int GetAdapterCount()
        {
            using (var direct3D = new Direct3D())
                return direct3D.AdapterCount;
        }

        internal static long GetAdapterLuid(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= GetAdapterCount())
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            using (var direct3D = new Direct3DEx())
                return direct3D.GetAdapterLuid(adapterIndex);
        }
    }
}
