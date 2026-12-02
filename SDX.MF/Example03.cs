using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SpaceCG.Renderer;
using SpaceCG.Renderer.D3D11;

namespace SDX.MF
{
    /// <summary>
    /// 示例3：DXGI Desktop Duplication 桌面捕获 → D3D11 共享纹理 → D3DImage 上屏。
    /// <para>全程 GPU 路径：捕获帧是 D3D11 BGRA 纹理，CopyResource 进共享纹理（零 CPU 拷贝），</para>
    /// <para>经 KMT 共享句柄由 D3D9/D3DImage 显示。</para>
    /// </summary>
    public class Example03 : IDisposable
    {
        private readonly Image _image;
        private D3DImageRenderer _renderer;

        private Task _captureTask;
        private CancellationTokenSource _captureCts;

        /// <summary>AcquireNextFrame 超时（ms）；小于刷新周期即可，超时说明无新帧</summary>
        private const int AcquireTimeoutMs = 16;

        public Example03(Image image)
        {
            _image = image;
        }

        /// <summary>启动桌面捕获</summary>
        public void Start()
        {
            if (_captureTask != null) return;

            //D3D11Shared.EnsureInitialized();

            _renderer = new D3DImageRenderer();
            _image.Source = _renderer.Source;

            _captureCts = new CancellationTokenSource();
            _captureTask = Task.Factory.StartNew(() => CaptureLoop(_captureCts.Token), _captureCts.Token, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        /// <summary>
        /// 捕获循环：AcquireNextFrame 拿桌面帧纹理 → RenderTexture（CopyResource 进共享纹理）→ UI 刷新。
        /// </summary>
        private void CaptureLoop(CancellationToken token)
        {
            try
            {
                CaptureLoopCore(token);
            }
            catch (Exception ex)
            {
                // 输出完整调用栈，定位线程问题
                Trace.TraceError("==== Example03 CaptureLoop Exception ====\r\n{0}", ex);
                throw;
            }
        }

        private void CaptureLoopCore(CancellationToken token)
        {
            using (Factory1 factory = new Factory1())
            using (Adapter1 adapter = factory.GetAdapter1(0))
            {
                if (adapter.Outputs == null || adapter.Outputs.Length == 0)
                {
                    Trace.TraceError("Example03: no output found.");
                    return;
                }

                using (Output output = adapter.Outputs[0])
                using (Output1 output1 = output.QueryInterface<Output1>())
                {
                    OutputDescription outputDesc = output.Description;
                    int width = outputDesc.DesktopBounds.Right - outputDesc.DesktopBounds.Left;
                    int height = outputDesc.DesktopBounds.Bottom - outputDesc.DesktopBounds.Top;
                    Trace.WriteLine($"Example03: capture {width}x{height}");

                    var device = D3D11Shared.Device;
                    OutputDuplication duplication = null;

                    try
                    {
                        while (!token.IsCancellationRequested)
                        {
                            // ---- 获取重复器（模式切换/UAC 安全桌面会导致 AccessLost，需要重建）----
                            if (duplication == null || duplication.IsDisposed)
                            {
                                try
                                {
                                    duplication?.Dispose();
                                    duplication = output1.DuplicateOutput(device);
                                }
                                catch (SharpDX.SharpDXException ex)
                                {
                                    Trace.TraceWarning($"Example03 DuplicateOutput failed: {ex.Message}");
                                    Thread.Sleep(1000);
                                    continue;
                                }
                            }

                            // ---- 取一帧 ----
                            SharpDX.DXGI.Resource frameResource;
                            try
                            {
                                duplication.AcquireNextFrame(AcquireTimeoutMs, out _, out frameResource);
                            }
                            catch (SharpDX.SharpDXException ex)
                            {
                                if (ex.ResultCode == SharpDX.DXGI.ResultCode.WaitTimeout)
                                {
                                    continue; // 无新帧，正常
                                }

                                if (ex.ResultCode == SharpDX.DXGI.ResultCode.AccessLost)
                                {
                                    Trace.TraceWarning("Example03: access lost, re-creating duplication.");
                                    duplication.Dispose();
                                    continue;
                                }

                                Trace.TraceError($"Example03 AcquireNextFrame: {ex.Message}");
                                Thread.Sleep(100);
                                continue;
                            }

                            try
                            {
                                // 捕获帧纹理 → 渲染器共享纹理（同设备，CopyResource GPU 拷贝）
                                using (Texture2D frameTexture = frameResource.QueryInterface<Texture2D>())
                                {
                                    _renderer.RenderTexture(frameTexture);
                                }

                                _image.Dispatcher.BeginInvoke(new Action(() => _renderer?.UpdateDisplay()));
                            }
                            finally
                            {
                                // 必须释放帧，否则重复器内部缓冲耗尽后 AcquireNextFrame 永远超时
                                duplication.ReleaseFrame();
                            }
                        }
                    }
                    finally
                    {
                        duplication?.Dispose();
                    }
                }
            }
        }

        public void Dispose()
        {
            try { _captureCts?.Cancel(); } catch { }
            try { _captureTask?.Wait(1000); } catch { }
            try { _captureTask?.Dispose(); } catch { }
            try { _captureCts?.Dispose(); } catch { }
            _captureTask = null;
            _captureCts = null;

            try { _renderer?.Dispose(); } finally { _renderer = null; }
        }
    }
}
