using System;
using SharpDX;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using D3D9Format = SharpDX.Direct3D9.Format;

namespace SpaceCG.Rendering.D3D11
{
    /// <summary>
    /// D3D11 资源辅助扩展。
    /// </summary>
    public static class D3D11ResourceExtensions
    {
        /// <summary>判断纹理是否创建为跨设备共享资源。</summary>
        public static bool IsShareable(this Texture2D texture)
        {
            return texture != null && texture.Description.OptionFlags.HasFlag(ResourceOptionFlags.Shared);
        }

        /// <summary>将 D3D11 纹理格式映射为 D3D9 纹理格式。</summary>
        public static D3D9Format GetD3D9Format(this Texture2D texture)
        {
            if (texture == null) return D3D9Format.Unknown;

            switch (texture.Description.Format)
            {
                case Format.R10G10B10A2_UNorm: return D3D9Format.A2B10G10R10;
                case Format.R16G16B16A16_Float: return D3D9Format.A16B16G16R16F;
                case Format.B8G8R8A8_UNorm: return D3D9Format.A8R8G8B8;
                default: return D3D9Format.Unknown;
            }
        }

        /// <summary>获取纹理的共享句柄。</summary>
        public static IntPtr GetSharedHandle(this Texture2D texture)
        {
            if (texture == null) return IntPtr.Zero;

            using (var resource = texture.QueryInterface<SharpDX.DXGI.Resource>())
            {
                return resource.SharedHandle;
            }
        }
    }
}
