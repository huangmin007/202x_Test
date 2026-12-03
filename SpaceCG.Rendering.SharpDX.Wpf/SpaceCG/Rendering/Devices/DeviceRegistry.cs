using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace SpaceCG.Rendering.Devices
{
    /// <summary>
    /// 按适配器索引管理 DeviceContext。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 多窗口、多播放实例应通过本类获取同一适配器上的设备上下文；不同适配器使用不同上下文。
    /// 每个使用者获取后必须调用 <see cref="Release"/>。
    /// </para>
    /// <para>
    /// <c>Acquire</c>、<c>Release</c> 和 <c>Shutdown</c> 由注册表内部锁保护，调用方不需要额外加锁；
    /// 不要在持有 <see cref="D3D9SharedDevice.DeviceLock"/> 或 <see cref="D3D11SharedDevice.ContextLock"/> 时调用这些生命周期方法。
    /// </para>
    /// <para>本库仅面向 Windows 10 或更高版本。</para>
    /// </remarks>
    public static class DeviceRegistry
    {
        private static readonly object SyncRoot = new object();
        private static readonly Dictionary<int, DeviceContext> Contexts = new Dictionary<int, DeviceContext>();

        static DeviceRegistry()
        {
            AppDomain.CurrentDomain.ProcessExit += Uninitialize;
        }

        private static void Uninitialize(object sender, EventArgs e)
        {
            AppDomain.CurrentDomain.ProcessExit -= Uninitialize;
            Shutdown();
        }

        /// <summary>获取适配器数量。</summary>
        public static int GetAdapterCount()
        {
            return D3D9SharedDevice.GetAdapterCount();
        }

        /// <summary>获取默认适配器上的设备上下文。</summary>
        public static DeviceContext AcquireDefault()
        {
            return AcquireByAdapterIndex(0);
        }

        /// <summary>按适配器索引获取设备上下文，不存在时创建。</summary>
        public static DeviceContext AcquireByAdapterIndex(int adapterIndex)
        {
            if (adapterIndex < 0 || adapterIndex >= GetAdapterCount())
                throw new ArgumentOutOfRangeException(nameof(adapterIndex));

            lock (SyncRoot)
            {
                DeviceContext context;
                if (Contexts.TryGetValue(adapterIndex, out context) && context.AddReference())
                    return context;

                if (context != null)
                {
                    context.Dispose();
                    Contexts.Remove(adapterIndex);
                }

                var d3d9 = new D3D9SharedDevice(adapterIndex);
                var d3d11 = new D3D11SharedDevice(adapterIndex);
                context = new DeviceContext(adapterIndex, d3d9, d3d11);

                Contexts[adapterIndex] = context;
                Trace.TraceInformation($"DeviceContext created: adapterIndex={adapterIndex}.");
                return context;
            }
        }

        /// <summary>释放设备上下文引用；引用归零时释放设备。</summary>
        public static void Release(DeviceContext context)
        {
            if (context == null) return;

            lock (SyncRoot)
            {
                DeviceContext current;
                if (!Contexts.TryGetValue(context.AdapterIndex, out current) || !ReferenceEquals(current, context))
                    return;

                if (!context.ReleaseReference()) return;

                context.Dispose();
                Contexts.Remove(context.AdapterIndex);
                Trace.TraceInformation($"DeviceContext released: adapterIndex={context.AdapterIndex}.");
            }
        }

        /// <summary>释放所有设备上下文。</summary>
        public static void Shutdown()
        {
            lock (SyncRoot)
            {
                foreach (DeviceContext context in Contexts.Values)
                    context.Dispose();
                Contexts.Clear();
            }
        }
    }
}
