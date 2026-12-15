using System;
using System.Diagnostics;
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
        /// <summary> D3D11 VideoDevice </summary>
        protected VideoDevice D3D11VideoDevice => _videoDevice;
        /// <summary> D3D11 VideoContext </summary>
        protected VideoContext D3D11VideoContext => _videoContext;

        private VideoDevice _videoDevice;
        private VideoContext _videoContext;

        private VideoProcessor _videoProcessor;
        private VideoProcessorEnumerator _videoProcessorEnumerator;
        private VideoProcessorOutputView _videoProcessorOutputView;

        private VideoProcessorStream _videoProcessorStream;
        private VideoProcessorInputViewDescription _inputViewDescription;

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
        protected void CreateD3D11VideoProcessor(Device d3d11Device)
        {
            if (d3d11Device == null || d3d11Device.IsDisposed) 
                throw new ArgumentNullException(nameof(d3d11Device));

            if (_videoDevice != null && !_videoDevice.IsDisposed)
            {
                //throw new InvalidOperationException($"D3D11 视频处理设备已经创建");
                Trace.TraceWarning($"请勿重复创建 D3D11 VideoDevice/VideoContext.");
                return;
            }

            // 创建 D3D11 共享纹理
            CreateD3D11SharedTexture(d3d11Device);

            #region 创建 D3D11 VideoProcessor
            try { _videoProcessorOutputView?.Dispose(); } finally { _videoProcessorOutputView = null; }
            try { _videoProcessorEnumerator?.Dispose(); } finally { _videoProcessorEnumerator = null; }
            try { _videoProcessor?.Dispose(); } finally { _videoProcessor = null; }
            try { _videoContext?.Dispose(); } finally { _videoContext = null; }
            try { _videoDevice?.Dispose(); } finally { _videoDevice = null; }

            _videoDevice = d3d11Device.QueryInterface<VideoDevice>();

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
            _videoDevice.CreateVideoProcessorEnumerator(ref contentDescription, out _videoProcessorEnumerator);
            // 创建 videoProcessor
            _videoDevice.CreateVideoProcessor(_videoProcessorEnumerator, 0, out _videoProcessor);

#if false
            // 确认 NV12 输入 / BGRA 输出被支持
            int nv12Caps = 0, bgraCaps = 0;
            _videoProcessorEnumerator.CheckVideoProcessorFormat(SharpDX.DXGI.Format.NV12, out nv12Caps);
            _videoProcessorEnumerator.CheckVideoProcessorFormat(SharpDX.DXGI.Format.B8G8R8A8_UNorm, out bgraCaps);
            Trace.WriteLine($"format caps: NV12=0x{nv12Caps:X8}, BGRA=0x{bgraCaps:X8}");
            if ((nv12Caps & (int)VideoProcessorFormatSupport.Input) == 0)
                throw new InvalidOperationException("VideoProcessor 不支持 NV12 输入。");
            if ((bgraCaps & (int)VideoProcessorFormatSupport.Output) == 0)
                throw new InvalidOperationException("VideoProcessor 不支持 BGRA 输出。");
#endif

            // VideoContext
            _videoContext = d3d11Device.ImmediateContext.QueryInterface<VideoContext>();
            _videoContext.VideoProcessorSetStreamColorSpace(_videoProcessor, 0, new VideoProcessorColorSpace()
            {
                Usage = false,
                RgbRange = false,
                YCbCrMatrix = true,
                YCbCrXvYCC = false,
                NominalRange = 1,
            });
            var rect = new RawRectangle(0, 0, Width, Height);
            _videoContext.VideoProcessorSetStreamDestRect(_videoProcessor, 0, true, rect);
            _videoContext.VideoProcessorSetStreamSourceRect(_videoProcessor, 0, true, rect);

            // 创建输出视图
            var outputViewDescription = new VideoProcessorOutputViewDescription()
            {
                Dimension = VpovDimension.Texture2D,
                Texture2D = new Texture2DVpov() { MipSlice = 0, }
            };
            _videoDevice.CreateVideoProcessorOutputView(D3D11BGRASharedTexture, _videoProcessorEnumerator, outputViewDescription, out _videoProcessorOutputView);

            // 创建输入视图
            _inputViewDescription = new VideoProcessorInputViewDescription()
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
            _videoProcessorStream = new VideoProcessorStream()
            {
                Enable = true,
                PastFrames = 0,
                FutureFrames = 0,
                InputFrameOrField = 0,
                //PInputSurface = videoProcessorInputView
            };
            #endregion
        }

        /// <summary>
        /// 渲染 NV12 纹理
        /// </summary>
        /// <param name="nv12Texture"></param>
        /// <param name="arraySlice"></param>
        protected void RenderNV12Texture2D(Texture2D nv12Texture, int arraySlice)
        {
            if (nv12Texture == null || nv12Texture.IsDisposed) 
                throw new ArgumentNullException(nameof(nv12Texture));

            _inputViewDescription.Texture2D.ArraySlice = arraySlice;
            VideoProcessorInputView videoProcessorInputView = null;

            try
            {
                _videoDevice.CreateVideoProcessorInputView(nv12Texture, _videoProcessorEnumerator, _inputViewDescription, out videoProcessorInputView);
                _videoProcessorStream.PInputSurface = videoProcessorInputView;

                _videoContext.VideoProcessorBlt(_videoProcessor, _videoProcessorOutputView, 0, 1, new[] { _videoProcessorStream });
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
            try { _videoProcessorOutputView?.Dispose(); } finally { _videoProcessorOutputView = null; }
            try { _videoProcessorEnumerator?.Dispose(); } finally { _videoProcessorEnumerator = null; }
            try { _videoProcessor?.Dispose(); } finally { _videoProcessor = null; }
            try { _videoContext?.Dispose(); } finally { _videoContext = null; }
            try { _videoDevice?.Dispose(); } finally { _videoDevice = null; }

            base.Dispose();
        }
    }
}
