using System;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SpaceCG.Rendering.Core;
using SpaceCG.Rendering.D3D9;
using Dx9 = SharpDX.Direct3D9;
using RenderDeviceContext = SpaceCG.Rendering.Devices.DeviceContext;

namespace SpaceCG.Rendering.D3D11
{
    /// <summary>
    /// D3D11 共享纹理渲染器基类。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 本类继承 <see cref="D3D9RendererBase"/>，因为 WPF D3DImage 最终绑定的是 D3D9 RenderTarget Surface。
    /// D3D11 侧创建 BGRA8 共享纹理供生产者写入，D3D9 侧通过共享句柄打开为源纹理，再 Blit 到独立 D3D9 RenderTarget。
    /// </para>
    /// <para>
    /// 共享纹理只作为输入源，D3DImage 不直接绑定共享纹理。
    /// 所有 D3D11 操作必须持有 <c>ContextLock</c>，所有 D3D9 操作必须持有 <c>DeviceLock</c>；
    /// 跨 D3D11 / D3D9 操作统一按「业务锁 → ContextLock → DeviceLock」加锁，禁止反向嵌套。
    /// </para>
    /// </remarks>
    public abstract class D3D11RenderBase : D3D9RendererBase
    {
        /// <summary>D3D11 BGRA8 共享纹理，供生产者写入。</summary>
        protected Texture2D D3D11SharedTexture { get; private set; }

        /// <summary>D3D11 共享纹理句柄。</summary>
        protected IntPtr SharedHandle { get; private set; }

        private Dx9.Texture _d3d9SharedSourceTexture;
        private Dx9.Surface _d3d9SharedSourceSurface;

        /// <summary>创建 D3D11 共享纹理渲染器基类。</summary>
        protected D3D11RenderBase(RenderDeviceContext deviceContext, int width, int height) : base(deviceContext, width, height, FrameKind.D3D11Texture2D)
        {
            CreateD3D9RenderTexture();
            CreateSharedTexture();
        }

        /// <summary>创建 D3D11 BGRA8 共享纹理，并在 D3D9 侧按共享句柄打开源纹理。</summary>
        protected void CreateSharedTexture()
        {
            if (D3D11SharedTexture != null)
                throw new InvalidOperationException("D3D11 共享纹理已创建。");

            var description = new Texture2DDescription
            {
                Width = Width,
                Height = Height,
                Format = Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                CpuAccessFlags = CpuAccessFlags.None,
                SampleDescription = new SampleDescription(1, 0),
                OptionFlags = ResourceOptionFlags.Shared,
            };

            lock (Context.D3D11.ContextLock)
            {
                Texture2D texture = null;
                try
                {
                    texture = new Texture2D(Context.D3D11.Device, description);

                    IntPtr sharedHandle = texture.GetSharedHandle();
                    if (sharedHandle == IntPtr.Zero)
                        throw new InvalidOperationException("无法获取 D3D11 共享纹理句柄。");

                    lock (D3D9.DeviceLock)
                    {
                        DisposeSharedSourceCore();

                        _d3d9SharedSourceTexture = new Dx9.Texture(D3D9.Device, Width, Height, 1, Dx9.Usage.None, Dx9.Format.A8R8G8B8, Dx9.Pool.Default, ref sharedHandle);
                        _d3d9SharedSourceSurface = _d3d9SharedSourceTexture.GetSurfaceLevel(0);
                    }

                    D3D11SharedTexture = texture;
                    SharedHandle = sharedHandle;
                }
                catch
                {
                    DisposeSharedSource();
                    texture?.Dispose();
                    base.Dispose();
                    throw;
                }
            }
        }

        /// <summary>将 D3D11 共享纹理当前内容 Blit 到 D3D9 RenderTarget。</summary>
        protected void CommitSharedTexture()
        {
            lock (Context.D3D11.ContextLock)
            {
                try { Context.D3D11.Device.ImmediateContext.Flush(); }
                catch (ObjectDisposedException) { return; }

                lock (D3D9.DeviceLock)
                {
                    Dx9.Surface source = _d3d9SharedSourceSurface;
                    Dx9.Surface target = D3D9RenderTargetSurface;
                    if (source == null || source.IsDisposed || target == null || target.IsDisposed) return;

                    D3D9.Device.StretchRectangle(source, target, Dx9.TextureFilter.None);
                }
            }
        }

        /// <summary>释放 D3D9 侧打开的共享源纹理。</summary>
        protected void DisposeSharedSource()
        {
            lock (D3D9.DeviceLock)
            {
                DisposeSharedSourceCore();
            }
        }

        private void DisposeSharedSourceCore()
        {
            try { _d3d9SharedSourceSurface?.Dispose(); } finally { _d3d9SharedSourceSurface = null; }
            try { _d3d9SharedSourceTexture?.Dispose(); } finally { _d3d9SharedSourceTexture = null; }
        }

        /// <inheritdoc />
        public override void Dispose()
        {
            lock (Context.D3D11.ContextLock)
            {
                lock (D3D9.DeviceLock)
                {
                    DisposeSharedSourceCore();
                    base.Dispose();
                }

                try { D3D11SharedTexture?.Dispose(); } finally { D3D11SharedTexture = null; }
                SharedHandle = IntPtr.Zero;
            }
        }
    }
}
