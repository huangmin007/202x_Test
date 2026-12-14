using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using SpaceCG.MediaFoundation.Rendering;
using MfPixelFormat = SpaceCG.MediaFoundation.Rendering.PixelFormat;

namespace SDX.MF
{
    /// <summary>
    /// 示例9：中立渲染层（Space.MediaFoundation.Wpf）自测。
    /// <para>验证三件事：1) 纯色填充上屏；2) CPU BGRA 帧经 staging+UpdateSurface 上屏；
    /// 3) 后台渲染线程 + UI 线程 D3DImage 上屏的线程模型是否稳定。</para>
    /// </summary>
    public sealed class Example09 : IDisposable
    {
        private readonly Image _image;
        private D3DImageRenderer _view;
        private CancellationTokenSource _cts;
        private Task _feedTask;
        private bool _disposed;

        private const int Width = 640;
        private const int Height = 360;

        public Example09(Image image)
        {
            _image = image ?? throw new ArgumentNullException(nameof(image));
        }

        /// <summary>启动：先纯色，再切换到动态 CPU 帧。</summary>
        public void Start()
        {
            _view = new D3DImageRenderer(queueCapacity: 3);
            _view.Start();
            _image.Source = _view.Source;

            // 第一步：纯色填充（验证 D3DImage 上屏链路）
            _view.FillColor(Width, Height, MfPixelFormat.Bgra32, Colors.CornflowerBlue);
            Trace.WriteLine("Example09: FillColor(CornflowerBlue) submitted.");

            // 第二步：后台线程喂 CPU BGRA 帧（验证 staging+UpdateSurface + 线程模型）
            _cts = new CancellationTokenSource();
            _feedTask = Task.Factory.StartNew(() => FeedFrames(_cts.Token), _cts.Token,
                TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        private unsafe void FeedFrames(CancellationToken token)
        {
            const int bpp = 4;
            int stride = Width * bpp;
            int frameBytes = stride * Height;
            long seq = 0;
            var sw = Stopwatch.StartNew();

            try
            {
                while (!token.IsCancellationRequested)
                {
                    // 每帧用非托管内存：CPU 帧数据必须活到渲染线程消费完成，
                    // 托管数组在 fixed 块结束后可能被 GC 移动，绝不能交给渲染线程。
                    IntPtr dataPtr = System.Runtime.InteropServices.Marshal.AllocHGlobal(frameBytes);
                    byte* pBase = (byte*)dataPtr;

                    int shift = (int)(sw.ElapsedMilliseconds / 20) & 0xFF;
                    for (int y = 0; y < Height; y++)
                    {
                        byte* row = pBase + y * stride;
                        for (int x = 0; x < Width; x++)
                        {
                            byte* px = row + x * bpp;
                            px[0] = (byte)(x & 0xFF);            // B
                            px[1] = (byte)((x + shift) & 0xFF);  // G
                            px[2] = (byte)(y & 0xFF);            // R
                            px[3] = 0xFF;                        // A
                        }
                    }

                    var frame = MediaFrame.CreateCpu(
                        Width, Height, MfPixelFormat.Bgra32,
                        new[] { dataPtr }, new[] { stride },
                        pts: sw.Elapsed.TotalSeconds, sequence: seq++);

                    // 租约回调：渲染完成（或入队失败）后归还非托管内存
                    frame.SetRelease(() => System.Runtime.InteropServices.Marshal.FreeHGlobal(dataPtr));

                    if (!_view.Submit(frame, 1000))
                        frame.Dispose();

                    Thread.Sleep(16);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Trace.TraceError($"Example09 FeedFrames: {ex}");
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _cts?.Cancel(); } catch { }
            if (_feedTask != null)
            {
                try { _feedTask.Wait(500); } catch { }
                try { _feedTask.Dispose(); } catch { }
                _feedTask = null;
            }
            try { _cts?.Dispose(); } catch { } finally { _cts = null; }
            try { _view?.Dispose(); } catch { } finally { _view = null; }
            _image.Source = null;
            Trace.WriteLine("Example09 disposed.");
        }
    }
}
