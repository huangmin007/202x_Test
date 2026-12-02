using System;
using System.Diagnostics;
using SharpDX;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;

namespace SpaceCG.Renderer.D3D11
{
    /// <summary>
    /// D3D11 共享设备（进程级单例）。
    /// <para>SharpDX, SharpDX.Direct3D11</para>
    /// </summary>
    /// <remarks>
    /// 线程安全级别：初始化/销毁由 _initLock 串行；所有 ImmediateContext 操作必须额外持有
    /// <see cref="ContextLock"/>。锁顺序固定为「业务锁 → ContextLock → DeviceLock」。
    /// </remarks>
    public static class D3D11Shared
    {
        private static SharpDX.Direct3D11.Device _device;
        private static readonly object _initLock = new object();
        private static volatile bool _initialized;

        /// <summary>
        /// 立即上下文操作锁：所有使用 ImmediateContext 的操作
        /// （CopyResource / MapSubresource / UnmapSubresource / Flush 等）都必须持有它。
        /// </summary>
        public static readonly object ContextLock = new object();

        /// <summary>当前是否已初始化（volatile，供工作线程无锁读取）</summary>
        public static bool IsInitialized => _initialized;

        /// <summary>获取共享 D3D11 设备（首次访问时自动初始化）</summary>
        public static SharpDX.Direct3D11.Device Device
        {
            get
            {
                EnsureInitialized();
                return _device;
            }
        }

        /// <summary>确保 D3D11 设备已初始化（幂等、线程安全）</summary>
        public static void EnsureInitialized()
        {
            if (_initialized) return;

            lock (_initLock)
            {
                if (_initialized) return;

                Trace.TraceInformation("D3D11Shared Initialize.");

                // BgraSupport：D3D9 互操作 / MF DXGI Manager 必需；
                // VideoSupport：VideoProcessor / 硬件解码相关 QI 校验。
                const DeviceCreationFlags flags = DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport;

                // 不启用 SingleThreaded：参考实现一边声明「立即上下文只能单线程使用」，
                // 一边被解码/渲染/UI 多线程调用，属于未定义行为。这里由 ContextLock 显式串行化。
                // 能力分组逐级降级，保证老显卡/虚拟机上至少能拿到 9_3 或 10_0 设备。
                FeatureLevel[][] levelGroups =
                {
                    new[] { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
                    new[] { FeatureLevel.Level_10_1, FeatureLevel.Level_10_0 },
                    new[] { FeatureLevel.Level_9_3, FeatureLevel.Level_9_2, FeatureLevel.Level_9_1 },
                };

                SharpDX.Direct3D11.Device device = null;
                try
                {
                    foreach (FeatureLevel[] levels in levelGroups)
                    {
                        try
                        {
                            device = new SharpDX.Direct3D11.Device(DriverType.Hardware, flags, levels);
                            break;
                        }
                        catch (SharpDXException ex)
                        {
                            Trace.TraceWarning($"D3D11Shared feature level {levels[0]} 不可用：{ex.Message}");
                        }
                    }

                    if (device == null)
                        throw new InvalidOperationException("无法创建任何可用 feature level 的 D3D11 硬件设备。");

                    // MediaEngine 会在自己的线程写设备资源；官方示例要求启用多线程保护，
                    // 否则跨线程访问容易造成设备移除 / 帧内容异常。
                    using (var multithread = device.QueryInterface<Multithread>())
                    {
                        multithread.SetMultithreadProtected(true);
                    }

                    _device = device;
                    Trace.TraceInformation($"D3D11Shared device ready: featureLevel={device.FeatureLevel}");
                    AppDomain.CurrentDomain.ProcessExit += Uninitialize;
                    _initialized = true;
                }
                catch
                {
                    device?.Dispose();
                    throw;
                }
            }
        }

        /// <summary>显式释放 D3D11 设备（幂等）。仅供进程退出或渲染全部停止后调用。</summary>
        public static void Shutdown()
        {
            Uninitialize(null, EventArgs.Empty);
        }

        /// <summary>释放 D3D11 设备资源（进程退出时自动调用）</summary>
        private static void Uninitialize(object sender, EventArgs e)
        {
            lock (_initLock)
            {
                if (!_initialized) return;

                AppDomain.CurrentDomain.ProcessExit -= Uninitialize;

                // ImmediateContext 由 Device 拥有，随 Device 一起释放，不得单独 Dispose。
                try { _device?.Dispose(); } finally { _device = null; }

                _initialized = false;
                Trace.TraceInformation("D3D11Shared Uninitialize Finished.");
            }
        }

        /// <summary>判断纹理是否为跨设备共享纹理</summary>
        public static bool IsShareable(this Texture2D texture)
        {
            return texture != null && texture.Description.OptionFlags.HasFlag(ResourceOptionFlags.Shared);
        }

        /// <summary>D3D11 纹理格式 → D3D9 纹理格式对应关系</summary>
        public static SharpDX.Direct3D9.Format GetTranslatedFormat(this Texture2D texture)
        {
            switch (texture.Description.Format)
            {
                case Format.R10G10B10A2_UNorm: return SharpDX.Direct3D9.Format.A2B10G10R10;
                case Format.R16G16B16A16_Float: return SharpDX.Direct3D9.Format.A16B16G16R16F;
                case Format.B8G8R8A8_UNorm: return SharpDX.Direct3D9.Format.A8R8G8B8;
                default: return SharpDX.Direct3D9.Format.Unknown;
            }
        }

        /// <summary>获取共享纹理的 KMT 共享句柄（供 D3D9 / D3DImage 互操作打开）</summary>
        public static IntPtr GetSharedHandle(this Texture2D texture)
        {
            using (var resource = texture.QueryInterface<SharpDX.DXGI.Resource>())
            {
                return resource.SharedHandle;
            }
        }
    }
}
