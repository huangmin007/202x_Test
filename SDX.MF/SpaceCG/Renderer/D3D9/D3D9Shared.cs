using System;
using System.Diagnostics;
using SharpDX;
using SharpDX.Direct3D9;

namespace SpaceCG.Renderer.D3D9
{
    /// <summary>
    /// D3D9 共享设备（进程级单例）。
    /// <para>SharpDX, SharpDX.Direct3D9</para>
    /// </summary>
    /// <remarks>
    /// 线程安全级别：初始化/销毁由 _initLock 串行；所有设备操作必须额外持有 <see cref="DeviceLock"/>。
    /// 锁顺序固定为「业务锁 → ContextLock（D3D11）→ DeviceLock」，本类内部只使用 _initLock，
    /// 因此不会与 DeviceLock 形成死锁环。<see cref="Shutdown"/> 必须在渲染线程停止后调用。
    /// </remarks>
    public static class D3D9Shared
    {
        private static Direct3DEx _direct3DEx;
        private static DeviceEx _deviceEx;
        private static readonly object _initLock = new object();
        private static volatile bool _initialized;
        private static int _adapterOrdinal;

        /// <summary>
        /// 设备操作锁：所有使用 DeviceEx 的操作（创建纹理、ColorFill、UpdateSurface、LockRectangle 等）
        /// 都必须 lock (D3D9Shared.DeviceLock)。
        /// </summary>
        public static readonly object DeviceLock = new object();

        /// <summary>当前是否已初始化（volatile，供工作线程无锁读取）</summary>
        public static bool IsInitialized => _initialized;

        /// <summary>获取共享 DeviceEx 对象（首次访问时以主适配器自动初始化）</summary>
        public static DeviceEx Device
        {
            get
            {
                EnsureInitialized();
                return _deviceEx;
            }
        }

        /// <summary>获取共享 Direct3DEx 对象（CheckDeviceFormat 等查询用）</summary>
        public static Direct3DEx Direct3D
        {
            get
            {
                EnsureInitialized();
                return _direct3DEx;
            }
        }

        /// <summary>确保 D3D9 设备已初始化（幂等、线程安全，使用主适配器 0）</summary>
        public static void EnsureInitialized()
        {
            //EnsureInitialized(0);
        }

        /// <summary>
        /// 确保 D3D9 设备在指定适配器上初始化。
        /// 已初始化时若适配器序号不同则抛异常（本单例不支持运行期切换适配器，需先 Shutdown）。
        /// </summary>
        /// <param name="adapterOrdinal">适配器序号，0 为主适配器</param>
        public static void EnsureInitialized(int adapterOrdinal)
        {
            if (adapterOrdinal < 0) 
                throw new ArgumentOutOfRangeException(nameof(adapterOrdinal));

            if (_initialized)
            {
                if (_adapterOrdinal != adapterOrdinal)
                    throw new InvalidOperationException($"D3D9Shared 已在适配器 {_adapterOrdinal} 上初始化，无法切换到 {adapterOrdinal}。");
                return;
            }

            lock (_initLock)
            {
                if (_initialized)
                {
                    if (_adapterOrdinal != adapterOrdinal)
                        throw new InvalidOperationException($"D3D9Shared 已在适配器 {_adapterOrdinal} 上初始化，无法切换到 {adapterOrdinal}。");
                    return;
                }

                Trace.TraceInformation($"D3D9Shared Initialize (adapter={adapterOrdinal}).");

                Direct3DEx direct3D = null;
                DeviceEx device = null;
                try
                {
                    direct3D = new Direct3DEx();
                    DisplayMode displayMode = direct3D.GetAdapterDisplayMode(adapterOrdinal);

                    var parameters = new PresentParameters
                    {
                        Windowed = true,
                        DeviceWindowHandle = NativeMethods.GetDesktopWindow(),
                        SwapEffect = SwapEffect.Discard,
                        PresentFlags = PresentFlags.Video,
                        PresentationInterval = PresentInterval.Immediate,
                        EnableAutoDepthStencil = false, // 视频渲染不需要深度缓冲
                        BackBufferCount = 1,
                        BackBufferWidth = displayMode.Width,
                        BackBufferHeight = displayMode.Height,
                        BackBufferFormat = displayMode.Format,
                    };

                    // Multithreaded：D3D9 内部对调用做全局串行化（配合 DeviceLock 双保险）；
                    // FpuPreserve：避免 D3D9 破坏 WPF/托管代码的 FPU 控制字。
                    var flags = CreateFlags.Multithreaded | CreateFlags.FpuPreserve;
                    try
                    {
                        device = new DeviceEx(direct3D, adapterOrdinal, DeviceType.Hardware, IntPtr.Zero,
                            flags | CreateFlags.HardwareVertexProcessing, parameters);
                    }
                    catch (SharpDXException ex)
                    {
                        Trace.TraceWarning($"D3D9Shared hardware vertex processing 不可用，降级为软件顶点处理：{ex.Message}");
                        device = new DeviceEx(direct3D, adapterOrdinal, DeviceType.Hardware, IntPtr.Zero,
                            flags | CreateFlags.SoftwareVertexProcessing, parameters);
                    }

                    // TestCooperativeLevel 返回 Result 而非抛异常，必须显式检查；
                    // 否则设备丢失时仍标记初始化成功，后续所有渲染静默失败。
                    Result result = device.TestCooperativeLevel();
                    if (result.Failure)
                        throw new InvalidOperationException($"D3D9 设备创建后协作级别异常：{result}");

                    _direct3DEx = direct3D;
                    _deviceEx = device;
                    _adapterOrdinal = adapterOrdinal;

                    // Application 是 DispatcherObject（UI 线程亲和），工作线程订阅 Application.Current.Exit
                    // 会抛 InvalidOperationException；因此只挂 AppDomain.ProcessExit（跨线程安全）。
                    AppDomain.CurrentDomain.ProcessExit += Uninitialize;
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

        /// <summary>
        /// 显式释放 D3D9 设备（幂等）。仅供进程退出或渲染全部停止后调用。
        /// </summary>
        public static void Shutdown()
        {
            Uninitialize(null, EventArgs.Empty);
        }

        /// <summary>释放 D3D9 设备资源（进程退出时自动调用）</summary>
        private static void Uninitialize(object sender, EventArgs e)
        {
            lock (_initLock)
            {
                if (!_initialized) return;

                AppDomain.CurrentDomain.ProcessExit -= Uninitialize;

                try { _deviceEx?.Dispose(); } finally { _deviceEx = null; }
                try { _direct3DEx?.Dispose(); } finally { _direct3DEx = null; }

                _initialized = false;
                Trace.TraceInformation("D3D9Shared Uninitialize Finished.");
            }
        }
    }
}
