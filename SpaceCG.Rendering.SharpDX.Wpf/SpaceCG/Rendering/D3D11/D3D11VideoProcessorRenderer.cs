using System;
using System.Collections.Generic;
using System.Linq;
using SharpDX.Direct3D11;
using SharpDX.Mathematics.Interop;
using SpaceCG.Rendering.Core;

namespace SpaceCG.Rendering.D3D11
{
    /// <summary>
    /// D3D11 视频处理渲染器基类
    /// </summary>
    public abstract class D3D11VideoProcessorRenderer : D3D11RendererBase
    {
        protected VideoDevice D3D11VideoDevice { get; private set; }
        protected VideoContext D3D11VideoContext { get; private set; }

        private VideoProcessor videoProcessor;
        private VideoProcessorEnumerator videoProcessorEnumerator;
        private VideoProcessorOutputView videoProcessorOutputView;

        private VideoProcessorStream videoProcessorStream;
        private VideoProcessorInputViewDescription inputViewDescription;

        /// <summary>
        /// 构造函数
        /// </summary>
        /// <param name="width"></param>
        /// <param name="height"></param>
        /// <param name="format"></param>
        protected D3D11VideoProcessorRenderer(int width, int height, PixelFormat format) : base(width, height, format)
        {
        }

        /// <summary>
        /// 创建 D3D11 视频处理器
        /// </summary>
        /// <param name="d3d11Device"></param>
        /// <exception cref="InvalidOperationException"></exception>
        private void CreateD3D11VideoProcessor(Device d3d11Device)
        {
            if (D3D11BGRASharedTexture == null)
                throw new InvalidOperationException("需要先创建 D3D11 渲染显示纹理");

            if (D3D11VideoDevice != null)
                throw new InvalidOperationException($"D3D11 视频处理设备已经创建");

            D3D11VideoDevice = d3d11Device.QueryInterface<VideoDevice>();

            // 创建 enumerator
            var contentDescription = new VideoProcessorContentDescription
            {
                InputFrameFormat = VideoFrameFormat.Progressive,
                InputWidth = Width,
                InputHeight = Height,
                OutputWidth = Width,
                OutputHeight = Height,
                Usage = VideoUsage.PlaybackNormal
            };
            // 创建 videoProcessorEnumerator
            D3D11VideoDevice.CreateVideoProcessorEnumerator(ref contentDescription, out videoProcessorEnumerator);
            // 创建 videoProcessor
            D3D11VideoDevice.CreateVideoProcessor(videoProcessorEnumerator, 0, out videoProcessor);

            // VideoContext
            D3D11VideoContext = d3d11Device.ImmediateContext.QueryInterface<VideoContext>();
            D3D11VideoContext.VideoProcessorSetStreamColorSpace(videoProcessor, 0, new VideoProcessorColorSpace()
            {
                Usage = false,
                RgbRange = false,
                YCbCrMatrix = true,
                YCbCrXvYCC = false,
                NominalRange = 1,
            });
            var rect = new RawRectangle(0, 0, Width, Height);
            D3D11VideoContext.VideoProcessorSetStreamDestRect(videoProcessor, 0, true, rect);
            D3D11VideoContext.VideoProcessorSetStreamSourceRect(videoProcessor, 0, true, rect);

            // 创建输出视图
            var outputViewDescription = new VideoProcessorOutputViewDescription()
            {
                Dimension = VpovDimension.Texture2D,
                Texture2D = new Texture2DVpov() { MipSlice = 0, }
            };
            D3D11VideoDevice.CreateVideoProcessorOutputView(D3D11BGRASharedTexture, videoProcessorEnumerator, outputViewDescription, out videoProcessorOutputView);

            // 创建输入视图
            inputViewDescription = new VideoProcessorInputViewDescription()
            {
                FourCC = 0,
                Dimension = VpivDimension.Texture2D,
                Texture2D = new Texture2DVpiv()
                {
                    MipSlice = 0,
                    ArraySlice = 0,
                },
            };

            // 创建 VideoProcessor Stream
            videoProcessorStream = new VideoProcessorStream()
            {
                Enable = true,
                PastFrames = 0,
                FutureFrames = 0,
                InputFrameOrField = 0,
                //PInputSurface = videoProcessorInputView
            };
        }

        /// <summary>
        /// 渲染 NV12 纹理
        /// </summary>
        /// <param name="nv12Texture"></param>
        /// <param name="arraySlice"></param>
        protected void RenderNV12Texture2D(Texture2D nv12Texture, int arraySlice)
        {
            if (D3D11BGRASharedTexture == null) CreateD3D11SharedTexture(nv12Texture.Device);
            if (D3D11VideoDevice == null) CreateD3D11VideoProcessor(nv12Texture.Device);

            inputViewDescription.Texture2D.ArraySlice = arraySlice;
            VideoProcessorInputView videoProcessorInputView = null;

            try
            {
                D3D11VideoDevice.CreateVideoProcessorInputView(nv12Texture, videoProcessorEnumerator, inputViewDescription, out videoProcessorInputView);
                videoProcessorStream.PInputSurface = videoProcessorInputView;

                D3D11VideoContext.VideoProcessorBlt(videoProcessor, videoProcessorOutputView, 0, 1, new[] { videoProcessorStream });
                nv12Texture.Device.ImmediateContext.Flush();
            }
            finally
            {
                videoProcessorInputView?.Dispose();
            }
        }

        /// <inheritdoc /> 
        public override void Dispose()
        {
            base.Dispose();

            try { videoProcessorOutputView?.Dispose(); } finally { videoProcessorOutputView = null; }
            try { videoProcessorEnumerator?.Dispose(); } finally { videoProcessorEnumerator = null; }
            try { videoProcessor?.Dispose(); } finally { videoProcessor = null; }
            try { D3D11VideoContext?.Dispose(); } finally { D3D11VideoContext = null; }
            try { D3D11VideoDevice?.Dispose(); } finally { D3D11VideoDevice = null; }
        }
    }
}
