using System;
using System.Diagnostics;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;

namespace SpaceCG.Rendering.Devices
{
    /// <summary>已禁用：单个适配器上的 D3D11 共享设备。</summary>
    /// <remarks>当前渲染器各自创建设备，不要使用本类。</remarks>
    [Obsolete("不可使用", true)]
    public sealed class D3D11SharedDevice
    {
        private readonly object _initLock = new object();

        private readonly int _adapterIndex;
        private readonly long _adapterLuid;

        private SharpDX.Direct3D11.Device _device;

        private bool _disposed;
        private volatile bool _initialized;

        internal D3D11SharedDevice(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= D3D9SharedDevice.GetAdapterCount())
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            _adapterIndex = adapterIndex;
            _adapterLuid = D3D9SharedDevice.GetAdapterLuid(adapterIndex);
        }

        /// <summary>ImmediateContext 操作锁。</summary>
        public object ContextLock { get; } = new object();

        /// <summary>适配器索引。</summary>
        public int AdapterIndex => _adapterIndex;

        /// <summary>适配器 LUID。</summary>
        public long AdapterLuid => _adapterLuid;

        /// <summary>当前 Feature Level。</summary>
        public FeatureLevel FeatureLevel => IsInitialized ? _device.FeatureLevel : FeatureLevel.Level_9_1;

        /// <summary>是否已初始化。</summary>
        public bool IsInitialized => _initialized;

        /// <summary>共享 D3D11 设备。</summary>
        public SharpDX.Direct3D11.Device Device
        {
            get
            {
                EnsureInitialized();
                return _device;
            }
        }

        internal void EnsureInitialized()
        {
            if (_initialized) return;

            lock (_initLock)
            {
                if (_initialized) return;
                if (_disposed) throw new ObjectDisposedException(nameof(D3D11SharedDevice));

                Trace.TraceInformation($"D3D11Shared Initialize (adapterIndex={_adapterIndex}, luid=0x{_adapterLuid:X}).");

                const DeviceCreationFlags flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;

                FeatureLevel[][] levelGroups =
                {
                    new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                    new[] { FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 },
                    new[] { FeatureLevel.Level_9_3, FeatureLevel.Level_9_2, FeatureLevel.Level_9_1 },
                };

                using (var factory = new Factory4())
                using (var adapter = factory.GetAdapterByLuid(_adapterLuid))
                {
                    if (adapter == null)
                        throw new InvalidOperationException($"找不到 DXGI 适配器 LUID 0x{_adapterLuid:X}。");

                    SharpDX.Direct3D11.Device device = null;
                    try
                    {
                        foreach (FeatureLevel[] levels in levelGroups)
                        {
                            try
                            {
                                device = new SharpDX.Direct3D11.Device(adapter, flags, levels);
                                break;
                            }
                            catch (SharpDXException ex)
                            {
                                Trace.TraceWarning($"D3D11Shared feature level {levels[0]} unavailable: {ex.Message}");
                            }
                        }

                        if (device == null)
                            throw new InvalidOperationException("无法创建任何可用 feature level 的 D3D11 硬件设备。");

                        using (var multithread = device.QueryInterface<SharpDX.Direct3D11.Multithread>())
                        {
                            multithread.SetMultithreadProtected(true);
                        }

                        _device = device;
                        _initialized = true;
                        Trace.TraceInformation($"D3D11Shared ready: adapterIndex={_adapterIndex}, featureLevel={device.FeatureLevel}.");
                    }
                    catch
                    {
                        device?.Dispose();
                        throw;
                    }
                }
            }
        }

        internal void Dispose()
        {
            lock (_initLock)
            {
                if (_disposed) return;
                _disposed = true;

                try { _device?.Dispose(); } finally { _device = null; }
                _initialized = false;
            }
        }

        /// <inheritdoc /> 
        public override string ToString()
        {
            return $"IsInitialized:{_initialized} AdapterIndex:{_adapterIndex} AdapterLuid:{_adapterLuid}";
        }
    }
}
