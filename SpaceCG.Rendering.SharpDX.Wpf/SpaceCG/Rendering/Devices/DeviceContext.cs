using System;

namespace SpaceCG.Rendering.Devices
{
    /// <summary>
    /// 同一适配器上的 D3D9 / D3D11 共享设备组合。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 一个 DeviceContext 可被多个窗口和多个播放实例共享；不同适配器使用不同上下文。
    /// 本类只管理共享设备与引用计数，自身不替代设备操作锁。
    /// </para>
    /// <para>
    /// D3D9 操作必须持有 <see cref="D3D9SharedDevice.DeviceLock"/>；
    /// D3D11 ImmediateContext 操作必须持有 <see cref="D3D11SharedDevice.ContextLock"/>。
    /// 跨 D3D9 / D3D11 操作时统一按「业务锁 → D3D11.ContextLock → D3D9.DeviceLock」加锁，禁止反向嵌套。
    /// 注册表引用计数的生命周期方法由 <see cref="DeviceRegistry"/> 内部加锁，调用方不要在设备锁内调用。
    /// </para>
    /// <para>本库仅面向 Windows 10 或更高版本。</para>
    /// </remarks>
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
