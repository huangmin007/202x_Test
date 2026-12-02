using System;
using System.Diagnostics;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Dx9 = SharpDX.Direct3D9;

namespace SpaceCG.Renderer.D3D11
{
    /// <summary>
    /// D3D11 渲染器基类：D3D11 共享纹理（生产者写入）→ D3D9 按共享句柄打开为源纹理 →
    /// StretchRectangle → 独立 RenderTarget → D3DImage。
    /// <para>与参考项目 SpaceCG.D3DImageRender 一致：共享纹理只作为输入源，D3DImage 绑定的是
    /// 本设备独占的 RenderTarget，而不是共享纹理本身。</para>
    /// </summary>
    /// <remarks>
    /// 锁顺序固定为 ContextLock → DeviceLock，禁止反向获取，避免与 D3D9 渲染器互相等待。
    /// </remarks>
    public abstract class D3D11RendererBase : D3D9.D3D9RendererBase
    {
        /// <summary>D3D11 BGRA 渲染共享纹理（生产者写入的 GPU 帧源）</summary>
        protected Texture2D D3D11BGRASharedTexture { get; private set; }

        /// <summary>按共享句柄在 D3D9 侧打开的源纹理（只读输入，不是 D3DImage 后台缓冲）</summary>
        private Dx9.Texture _d3d9SharedSourceTexture;
        private Dx9.Surface _d3d9SharedSourceSurface;

        protected D3D11RendererBase(int width, int height) : base(width, height)
        {
        }

        /// <summary>
        /// 创建 D3D11 BGRA 共享纹理，并通过共享句柄在 D3D9 侧打开。
        /// 内部按 ContextLock → DeviceLock 顺序加锁，调用方无需额外持锁。
        /// </summary>
        protected void CreateD3D11SharedTexture()
        {
            if (D3D11BGRASharedTexture != null)
                throw new InvalidOperationException("共享纹理已创建");

            var description = new Texture2DDescription
            {
                Width = Width,
                Height = Height,
                Format = Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = ResourceUsage.Default,
                // ResourceOptionFlags.Shared：KMT 全局共享句柄（D3D11→D3D9 互操作必需）
                OptionFlags = ResourceOptionFlags.Shared,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                SampleDescription = new SampleDescription(1, 0),
            };

            lock (D3D11Shared.ContextLock)
            {
                Texture2D texture = new Texture2D(D3D11Shared.Device, description);
                try
                {
                    IntPtr sharedHandle = texture.GetSharedHandle();
                    lock (D3D9.D3D9Shared.DeviceLock)
                    {
                        // 独立 RenderTarget：D3DImage 绑定它，而不是直接绑定共享纹理
                        CreateD3D9RenderTexture();

                        // 共享句柄在 D3D9 侧打开为源纹理（Usage.None，与参考实现一致）
                        _d3d9SharedSourceTexture = new Dx9.Texture(D3D9.D3D9Shared.Device, Width, Height, 1, Dx9.Usage.None, Dx9.Format.A8R8G8B8, Dx9.Pool.Default, ref sharedHandle);
                        _d3d9SharedSourceSurface = _d3d9SharedSourceTexture.GetSurfaceLevel(0);
                    }
                }
                catch
                {
                    DisposeSharedSource();
                    texture.Dispose();
                    throw;
                }

                D3D11BGRASharedTexture = texture;
            }
        }

        /// <summary>
        /// 把共享纹理当前内容 Blit 到独立 RenderTarget。外部直接写入共享纹理后必须调用本方法。
        /// </summary>
        internal void BlitSharedToRenderTarget()
        {
            lock (D3D9.D3D9Shared.DeviceLock)
            {
                Dx9.Surface source = _d3d9SharedSourceSurface;
                Dx9.Surface target = D3D9RenderTargetSurface;
                if (source == null || source.IsDisposed || target == null || target.IsDisposed) return;

                // 同尺寸 A8R8G8B8，None 不要求驱动滤波能力
                D3D9.D3D9Shared.Device.StretchRectangle(source, target, Dx9.TextureFilter.None);
            }
        }

        private void DisposeSharedSource()
        {
            try { _d3d9SharedSourceSurface?.Dispose(); } finally { _d3d9SharedSourceSurface = null; }
            try { _d3d9SharedSourceTexture?.Dispose(); } finally { _d3d9SharedSourceTexture = null; }
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            lock (D3D11Shared.ContextLock)
            {
                lock (D3D9.D3D9Shared.DeviceLock)
                {
                    DisposeSharedSource();
                    base.Dispose();
                }

                try { D3D11BGRASharedTexture?.Dispose(); } finally { D3D11BGRASharedTexture = null; }
            }
        }

        /// <summary>自检用：回读独立 RenderTarget 像素（走 D3D9 GetRenderTargetData）。</summary>
        internal bool TryReadbackRenderTargetPixel(int x, int y, out byte b, out byte g, out byte r, out byte a)
        {
            return base.TryReadbackPixel(x, y, out b, out g, out r, out a);
        }

        /// <summary>
        /// 自检用：从 D3D11 共享纹理回读单个像素（CopyResource → Staging → Map）。
        /// </summary>
        internal new unsafe bool TryReadbackPixel(int x, int y, out byte b, out byte g, out byte r, out byte a)
        {
            b = g = r = a = 0;
            Texture2D texture = D3D11BGRASharedTexture;
            if (texture == null || texture.IsDisposed || x < 0 || y < 0 || x >= Width || y >= Height) return false;

            var stagingDesc = new Texture2DDescription
            {
                Width = Width,
                Height = Height,
                Format = Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CpuAccessFlags = CpuAccessFlags.Read,
                SampleDescription = new SampleDescription(1, 0),
            };

            lock (D3D11Shared.ContextLock)
            {
                using (Texture2D staging = new Texture2D(D3D11Shared.Device, stagingDesc))
                {
                    DeviceContext context = D3D11Shared.Device.ImmediateContext;
                    // SharpDX 托管签名为 CopyResource(source, destination)，与原生 pDst/pSrc 顺序相反
                    context.CopyResource(texture, staging);
                    context.Flush();

                    DataBox box = context.MapSubresource(staging, 0, MapMode.Read, SharpDX.Direct3D11.MapFlags.None);
                    try
                    {
                        byte* pixel = (byte*)box.DataPointer + y * box.RowPitch + x * 4;
                        b = pixel[0];
                        g = pixel[1];
                        r = pixel[2];
                        a = pixel[3];
                        return true;
                    }
                    finally
                    {
                        context.UnmapSubresource(staging, 0);
                    }
                }
            }
        }
    }
}
