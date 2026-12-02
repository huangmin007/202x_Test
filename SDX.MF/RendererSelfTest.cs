using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using SharpDX;
using SpaceCG.Renderer;
using SpaceCG.Renderer.D3D11;
using SpaceCG.Renderer.D3D9;
using Dx9 = SharpDX.Direct3D9;
using Dx11 = SharpDX.Direct3D11;
using Dxgi = SharpDX.DXGI;

namespace SDX.MF
{
    /// <summary>
    /// 渲染器自检：向每条路径输入合成帧（四象限固定色），再从 GPU 资源回读像素比对。
    /// <para>命令行：SDX.MF.exe --renderer-selftest（无需窗口，结果写入 trace.log）。</para>
    /// </summary>
    /// <remarks>线程安全：所有用例在同一线程串行执行；D3D9/D3D11 设备操作均按渲染器约定持锁。</remarks>
    public static class RendererSelfTest
    {
        private const int Size = 64;
        private const int Tolerance = 6;

        // 四象限期望颜色（R,G,B,A）
        private static readonly byte[][] QuadrantColors =
        {
            new byte[] { 220, 30, 40, 255 },
            new byte[] { 30, 220, 40, 255 },
            new byte[] { 40, 30, 220, 255 },
            new byte[] { 230, 230, 30, 255 },
        };

        private delegate bool ReadPixel(int x, int y, out byte b, out byte g, out byte r, out byte a);

        private static int _passed;
        private static int _failed;

        /// <summary>运行全部用例，返回是否全部通过。</summary>
        public static bool RunAll()
        {
            _passed = 0;
            _failed = 0;
            Trace.WriteLine("==== RendererSelfTest START ====");

            try
            {
                TestCpuBgra32PositiveStride();
                TestCpuBgra32NegativeStride();
                TestD3D9GpuSurface();
                TestD3D11GpuTexture();
                TestFacadeFrameKindSwitch();
            }
            catch (Exception ex)
            {
                Trace.TraceError("RendererSelfTest 未捕获异常：{0}", ex);
                _failed++;
            }
            finally
            {
                Trace.WriteLine($"==== RendererSelfTest END: passed={_passed}, failed={_failed} ====");
                D3D11Shared.Shutdown();
                D3D9Shared.Shutdown();
            }

            return _failed == 0 && _passed > 0;
        }

        /// <summary>用例1：D3D9 CPU BGRA32 帧，正 stride。</summary>
        private static void TestCpuBgra32PositiveStride()
        {
            D3D9Shared.EnsureInitialized();
            byte[] pattern = CreatePattern(Size, false);
            GCHandle pinned = GCHandle.Alloc(pattern, GCHandleType.Pinned);
            try
            {
                using (var renderer = new D3D9ARGBRenderer(Size, Size))
                {
                    renderer.Render(MediaFrame.FromBgra32(Size, Size, pinned.AddrOfPinnedObject(), Size * 4));
                    Verify("D3D9 CPU / positive stride", renderer.TryReadbackPixel);
                }
            }
            finally
            {
                pinned.Free();
            }
        }

        /// <summary>用例2：D3D9 CPU BGRA32 帧，负 stride（自底向上）。</summary>
        private static void TestCpuBgra32NegativeStride()
        {
            D3D9Shared.EnsureInitialized();
            byte[] pattern = CreatePattern(Size, true); // 行序已经反转
            GCHandle pinned = GCHandle.Alloc(pattern, GCHandleType.Pinned);
            try
            {
                IntPtr lastRow = pinned.AddrOfPinnedObject() + (Size - 1) * Size * 4;
                using (var renderer = new D3D9ARGBRenderer(Size, Size))
                {
                    renderer.Render(MediaFrame.FromBgra32(Size, Size, lastRow, -Size * 4));
                    Verify("D3D9 CPU / negative stride", renderer.TryReadbackPixel);
                }
            }
            finally
            {
                pinned.Free();
            }
        }

        /// <summary>用例3：D3D9 GPU 图面帧（StretchRectangle 全 GPU 拷贝）。</summary>
        private static unsafe void TestD3D9GpuSurface()
        {
            D3D9Shared.EnsureInitialized();
            byte[] pattern = CreatePattern(Size, false);
            GCHandle pinned = GCHandle.Alloc(pattern, GCHandleType.Pinned);
            try
            {
                lock (D3D9Shared.DeviceLock)
                {
                    using (var sourceTexture = new Dx9.Texture(D3D9Shared.Device, Size, Size, 1,  Dx9.Usage.RenderTarget, Dx9.Format.A8R8G8B8, Dx9.Pool.Default))
                    using (Dx9.Surface sourceSurface = sourceTexture.GetSurfaceLevel(0))
                    using (Dx9.Surface sysmem = Dx9.Surface.CreateOffscreenPlainEx(D3D9Shared.Device, Size, Size, Dx9.Format.A8R8G8B8, Dx9.Pool.SystemMemory, Dx9.Usage.None))
                    {
                        // 先用 CPU 数据填充 GPU 源图面（上传方式不属本用例验证范围）
                        DataRectangle rect = sysmem.LockRectangle(Dx9.LockFlags.None);
                        try
                        {
                            byte* dst = (byte*)rect.DataPointer;
                            byte* src = (byte*)pinned.AddrOfPinnedObject();
                            for (int y = 0; y < Size; y++)
                                Buffer.MemoryCopy(src + y * Size * 4, dst + y * rect.Pitch, Size * 4, Size * 4);
                        }
                        finally
                        {
                            sysmem.UnlockRectangle();
                        }
                        D3D9Shared.Device.UpdateSurface(sysmem, sourceSurface);

                        using (var renderer = new D3D9SurfaceRenderer(Size, Size))
                        {
                            renderer.Render(MediaFrame.FromD3D9Surface(sourceSurface));
                            Verify("D3D9 GPU surface", renderer.TryReadbackPixel);
                        }
                    }
                }
            }
            finally
            {
                pinned.Free();
            }
        }

        /// <summary>用例4：D3D11 GPU 纹理帧（CopyResource 到共享纹理后回读）。</summary>
        private static unsafe void TestD3D11GpuTexture()
        {
            D3D11Shared.EnsureInitialized();
            byte[] pattern = CreatePattern(Size, false);

            var stagingDescription = new Dx11.Texture2DDescription
            {
                Width = Size,
                Height = Size,
                Format = Dxgi.Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = Dx11.ResourceUsage.Staging,
                BindFlags = Dx11.BindFlags.None,
                CpuAccessFlags = Dx11.CpuAccessFlags.Write,
                SampleDescription = new Dxgi.SampleDescription(1, 0),
            };
            var sourceDescription = new Dx11.Texture2DDescription
            {
                Width = Size,
                Height = Size,
                Format = Dxgi.Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = Dx11.ResourceUsage.Default,
                BindFlags = Dx11.BindFlags.RenderTarget,
                SampleDescription = new Dxgi.SampleDescription(1, 0),
            };

            using (var staging = new Dx11.Texture2D(D3D11Shared.Device, stagingDescription))
            using (var source = new Dx11.Texture2D(D3D11Shared.Device, sourceDescription))
            {
                lock (D3D11Shared.ContextLock)
                {
                    DataBox box = D3D11Shared.Device.ImmediateContext.MapSubresource(staging, 0,
                        Dx11.MapMode.Write, Dx11.MapFlags.None);
                    try
                    {
                        fixed (byte* src = pattern)
                        {
                            byte* dst = (byte*)box.DataPointer;
                            for (int y = 0; y < Size; y++)
                                Buffer.MemoryCopy(src + y * Size * 4, dst + y * box.RowPitch, Size * 4, Size * 4);
                        }
                    }
                    finally
                    {
                        D3D11Shared.Device.ImmediateContext.UnmapSubresource(staging, 0);
                    }

                    // 真实 GPU 帧都是 Default 纹理；Staging 只作为输入数据的搬运工具
                    D3D11Shared.Device.ImmediateContext.CopyResource(staging, source);
                }

                using (var renderer = new D3D11TextureRenderer(Size, Size))
                {
                    renderer.Render(MediaFrame.FromD3D11Texture(source));
                    Verify("D3D11 GPU texture", renderer.TryReadbackPixel);
                    Verify("D3D11 -> D3D9 render target", renderer.TryReadbackRenderTargetPixel);
                }
            }
        }

        /// <summary>用例5：门面在同尺寸下依次切换三种帧类型，确认不会误用渲染器。</summary>
        private static unsafe void TestFacadeFrameKindSwitch()
        {
            D3D9Shared.EnsureInitialized();
            D3D11Shared.EnsureInitialized();

            byte[] pattern = CreatePattern(Size, false);
            GCHandle pinned = GCHandle.Alloc(pattern, GCHandleType.Pinned);
            try
            {
                using (var facade = new D3DImageRenderer())
                {
                    facade.Render(MediaFrame.FromBgra32(Size, Size, pinned.AddrOfPinnedObject(), Size * 4));
                    IntPtr cpuBackBuffer = facade.BackBuffer;
                    Check("Facade CPU back buffer", cpuBackBuffer != IntPtr.Zero);

                    var desc = new Dx11.Texture2DDescription
                    {
                        Width = Size, Height = Size, Format = Dxgi.Format.B8G8R8A8_UNorm,
                        ArraySize = 1, MipLevels = 1, Usage = Dx11.ResourceUsage.Default,
                        BindFlags = Dx11.BindFlags.RenderTarget,
                        SampleDescription = new Dxgi.SampleDescription(1, 0),
                    };
                    using (var source11 = new Dx11.Texture2D(D3D11Shared.Device, desc))
                    {
                        facade.Render(MediaFrame.FromD3D11Texture(source11));
                        IntPtr gpuBackBuffer = facade.BackBuffer;
                        Check("Facade D3D11 switch", gpuBackBuffer != IntPtr.Zero && gpuBackBuffer != cpuBackBuffer
                            && facade.GetSharedTexture() != null);
                    }

                    using (var sourceTexture = new Dx9.Texture(D3D9Shared.Device, Size, Size, 1,
                        Dx9.Usage.RenderTarget, Dx9.Format.A8R8G8B8, Dx9.Pool.Default))
                    using (Dx9.Surface sourceSurface = sourceTexture.GetSurfaceLevel(0))
                    {
                        facade.Render(MediaFrame.FromD3D9Surface(sourceSurface));
                        Check("Facade D3D9 surface switch", facade.BackBuffer != IntPtr.Zero && facade.GetSharedTexture() == null);
                    }
                }
            }
            finally
            {
                pinned.Free();
            }
        }

        /// <summary>生成四象限 BGRA32 帧；reverseRows=true 时行序反转，配合负 stride 使用。</summary>
        private static byte[] CreatePattern(int size, bool reverseRows)
        {
            var pattern = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                int quadrantY = y >= size / 2 ? 2 : 0;
                int targetRow = reverseRows ? size - 1 - y : y;
                for (int x = 0; x < size; x++)
                {
                    byte[] color = QuadrantColors[quadrantY + (x >= size / 2 ? 1 : 0)];
                    int offset = (targetRow * size + x) * 4;
                    pattern[offset] = color[2];     // B
                    pattern[offset + 1] = color[1]; // G
                    pattern[offset + 2] = color[0]; // R
                    pattern[offset + 3] = color[3]; // A
                }
            }
            return pattern;
        }

        private static void Verify(string name, ReadPixel read)
        {
            int[] xs = { Size / 4, Size * 3 / 4, Size / 4, Size * 3 / 4 };
            int[] ys = { Size / 4, Size / 4, Size * 3 / 4, Size * 3 / 4 };
            bool ok = true;

            for (int i = 0; i < xs.Length; i++)
            {
                bool available = read(xs[i], ys[i], out byte b, out byte g, out byte r, out byte a);
                byte[] expected = QuadrantColors[i];
                bool match = available && Math.Abs(r - expected[0]) <= Tolerance
                    && Math.Abs(g - expected[1]) <= Tolerance
                    && Math.Abs(b - expected[2]) <= Tolerance
                    && Math.Abs(a - expected[3]) <= Tolerance;
                if (!match)
                {
                    Trace.WriteLine($"  {name} sample({xs[i]},{ys[i]}) = {r},{g},{b},{a}, expected {expected[0]},{expected[1]},{expected[2]},{expected[3]}");
                    ok = false;
                }
            }

            Check(name, ok);
        }

        private static void Check(string name, bool ok)
        {
            if (ok)
            {
                _passed++;
                Trace.WriteLine($"[PASS] {name}");
            }
            else
            {
                _failed++;
                Trace.TraceError($"[FAIL] {name}");
            }
        }
    }
}
