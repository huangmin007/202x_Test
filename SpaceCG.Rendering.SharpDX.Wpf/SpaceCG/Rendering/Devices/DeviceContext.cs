using System;

namespace SpaceCG.Rendering.Devices
{
    /// <summary>已禁用：同一适配器上的 D3D9/D3D11 共享设备组合。</summary>
    /// <remarks>当前渲染器各自创建设备，不要使用本类。</remarks>
    [Obsolete("不可使用", true)]
    public sealed class DeviceContext
    {
        private int _references;
        private bool _disposed;

        internal DeviceContext(int adapterIndex, D3D9SharedDevice d3d9, D3D11SharedDevice d3d11)
        {            
            D3D9 = d3d9 ?? throw new ArgumentNullException(nameof(d3d9));
            D3D11 = d3d11 ?? throw new ArgumentNullException(nameof(d3d11));

            AdapterIndex = adapterIndex;
            AdapterLuid = D3D9SharedDevice.GetAdapterLuid(adapterIndex);

            _references = 1;
        }

        /// <summary>适配器索引。</summary>
        public int AdapterIndex { get; }

        /// <summary>适配器 LUID。</summary>
        public long AdapterLuid { get; }

        /// <summary>D3D9 共享设备。</summary>
        public D3D9SharedDevice D3D9 { get; }

        /// <summary>D3D11 共享设备。</summary>
        public D3D11SharedDevice D3D11 { get; }

        /// <summary>当前引用数。</summary>
        internal int References => _references;

        /// <summary>是否已释放。</summary>
        internal bool IsDisposed => _disposed;

        internal bool AddReference()
        {
            if (_disposed) return false;
            _references++;
            return true;
        }

        internal bool ReleaseReference()
        {
            if (_disposed) return true;
            return --_references <= 0;
        }

        /// <summary>释放 D3D9 / D3D11 共享设备。</summary>
        internal void Dispose()
        {
            if (_disposed) return;

            D3D9.Dispose();
            D3D11.Dispose();
            _disposed = true;
        }

        /// <inheritdoc /> 
        public override string ToString()
        {
            return $"DeviceContext D3D9:{{{D3D9}}} D3D11:{{{D3D11}}}";
        }
    }
}
