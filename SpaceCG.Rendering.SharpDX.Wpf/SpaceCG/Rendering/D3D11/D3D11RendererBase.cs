using System;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using SpaceCG.Rendering.Core;
using SpaceCG.Rendering.D3D9;
using SpaceCG.Rendering.Devices;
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
    public abstract class D3D11RendererBase : D3D9RendererBase
    {
        /// <summary>D3D11 BGRA8 共享纹理，供生产者写入。</summary>
        protected Texture2D D3D11BGRASharedTexture { get; private set; }

        protected RenderDeviceContext Context { get; private set; } 

        /// <summary>创建 D3D11 共享纹理渲染器基类。</summary>
        protected D3D11RendererBase(int width, int height, PixelFormat format) : base(width, height, format)
        {
            Context = DeviceRegistry.AcquireDefault();
        }

        /// <summary>
        /// 创建 D3D11 BGRA 渲染共享纹理、并绑定到 D3D9 纹理
        /// </summary>
        /// <param name="d3d11Device"></param>
        /// <exception cref="InvalidOperationException"></exception>
        protected void CreateD3D11SharedTexture(SharpDX.Direct3D11.Device d3d11Device)
        {
            if (D3D11BGRASharedTexture != null)
                throw new InvalidOperationException("Shared texture already created");

            var sharedDescription = new Texture2DDescription()
            {
                Width = Width,
                Height = Height,
                Format = SharpDX.DXGI.Format.B8G8R8A8_UNorm,
                ArraySize = 1,
                MipLevels = 1,
                Usage = ResourceUsage.Default,
                OptionFlags = ResourceOptionFlags.Shared,
                BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
                SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
            };

            D3D11BGRASharedTexture = new Texture2D(d3d11Device, sharedDescription);

            // 创建 D3D9 纹理，用于输出显示
            IntPtr sharedHandle = D3D11BGRASharedTexture.GetSharedHandle();

            lock (Context.D3D9.DeviceLock)
            {
                CreateD3D9RenderTexture(Context.D3D9.Device, ref sharedHandle);
            }
        }

        /// <inheritdoc /> 
        public override void Dispose()
        {
            base.Dispose();
            try { D3D11BGRASharedTexture?.Dispose(); } finally { D3D11BGRASharedTexture = null; }

            DeviceRegistry.Release(Context);
        }
    }
}
