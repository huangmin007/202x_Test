using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO.Ports;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NModbus;
using NModbus.Serial;
using SharpDX.Direct3D11;
using SharpDX.Direct3D9;
using SharpDX.MediaFoundation;
using SpaceCG.Extensions;
using SpaceCG.Media;

namespace SDX.MF
{
    /// <summary>
    /// MainWindow.xaml 的交互逻辑
    /// </summary>
    public partial class MainWindow : Window
    {
        /// <summary>Example02 使用的测试视频（MF 可解码的编码格式，H.264/H.265 均可）</summary>
        //private const string TestVideoUrl = @"D:\Videos\TestVideo\1080P_Test2.mp4";
        //private const string TestVideoUrl = @"D:\Videos\TestVideo\HD.Club-4K.mp4";
        //private const string TestVideoUrl = @"D:\Videos\TestVideo\[4KH265] AOA_Miniskirt.mp4";
        //private const string TestVideoUrl = @"D:\Videos\TestVideo\(Live)[Girls' Generation] 140814 UMAX UHD M!Countdown in LA - Mr.Mr. + Mr.Taxi + Gee (HEVC 4K60fps 10bit).ts";
        //private const string TestVideoUrl = @"D:\Videos\TestVideo\8K PATAGONIA.mp4";
        //private const string TestVideoUrl = @"D:\Videos\TestVideo\h265\3.工况3 - 雪境弯道（赛道前馈控制）.mp4";
        //private const string TestVideoUrl = @"D:\Videos\TestVideo\bottom_H265.mp4";
        //private const string TestVideoUrl = @"D:\Videos\TestVideo\1.mov";
        //private const string TestVideoUrl = @"D:\Videos\TestVideo\4K_Alpha.mov";
        //private const string TestVideoUrl = @"D:\Videos\TestVideo\Brain.mov";
        private const string TestVideoUrl = @"D:\Videos\TestVideo\video\loop\1_1.mp4";

        private Example01 _example01;
        private Example02 _example02;
        private Example03 _example03;

        private Example05 _example05;
        private Example06 _example06;
        private Example07 _example07;
        private Example08 _example08;
        private Example09 _example09;
        private Example10 _example10;
        private Example11 _example11;
        private Example12 _example12;

        private SerialPort serialPort;
        private IModbusMaster modbusMaster;
        private Task loopTask;
        private CancellationTokenSource cancellationTokenSource;

        public MainWindow()
        {
            InitializeComponent();
            MediaManager.Startup();
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            StopAllExamples();
            base.OnClosing(e);
            MediaManager.Shutdown();

            cancellationTokenSource?.Dispose();
            loopTask?.Dispose();

            serialPort?.Dispose();
            modbusMaster?.Dispose();
        }

        /// <summary>数字键 1/2/3 切换示例：1=摄像头(SourceReader) 2=MediaEngine播放 3=桌面捕获</summary>
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            Trace.WriteLine($"OnKeyDown::{e.Key}");
            switch (e.Key)
            {
                case Key.D1:
                    StopAllExamples();
                    StartExample01();
                    break;

                case Key.D2:
                    StopAllExamples();
                    StartExample02();
                    break;

                case Key.D3:
                    StopAllExamples();
                    StartExample03();
                    break;

                case Key.D6:
                    StopAllExamples();
                    StartExample06();
                    break;

                case Key.D7:
                    StopAllExamples();
                    StartExample07();
                    break;

                case Key.D8:
                    StopAllExamples();
                    StartExample08();
                    break;

                case Key.D9:
                    StopAllExamples();
                    StartExample09();
                    break;

                case Key.D5:
                    StopAllExamples();
                    StartExample10();
                    break;

                case Key.D4:
                    StopAllExamples();
                    StartExample11();
                    break;

                case Key.D0:
                    StopAllExamples();
                    StartExample12();
                    break;

                case Key.NumPad0:
                    //meElement.Test();
                    meElement.RenderColor(Colors.Green);
                    break;
                case Key.NumPad1:
                    meElement.MFSource = new Uri("D:\\Videos\\TestVideo\\video\\loop\\2_1.mp4");
                    break;
                case Key.NumPad2:
                    meElement.MFSource = new Uri("D:\\Videos\\TestVideo\\Brain.mov");
                    //meElement.MFSource = new Uri("D:\\Videos\\TestVideo\\video\\loop\\3_1.mp4");
                    break;
                case Key.NumPad3:
                    //meElement.MFSource = new Uri("D:\\Videos\\TestVideo\\1080P_Test2.mp4");                
                    meElement.MFSource = new Uri("D:\\Videos\\TestVideo\\1080P_Test2.mp4");
                    break;
                case Key.NumPad4:
                    meElement.MFSource = new Uri("D:\\Pictures\\Resources\\zh-CN.jpg\\0.Page_Content_CN.jpg");
                    break;
                case Key.NumPad5:
                    meElement.MFSource = new Uri("D:\\Videos\\TestVideo\\images\\test_8192.jpg");
                    break;
                case Key.NumPad6:
                    meElement.MFSource = new Uri("D:\\Videos\\TestVideo\\images\\拼图.png");
                    break;
                case Key.NumPad7:
                    meElement.MFSource = new Uri("C:\\Users\\Public\\Music\\281089.mp3");
                    break;
                case Key.NumPad8:
                    meElement.MFSource = new Uri("C:\\Users\\Public\\Music\\281116.mp3");
                    break;
                case Key.NumPad9:
                    meElement.MFSource = new Uri("C:\\Users\\Public\\Music\\3600801.wav");
                    break;

                case Key.Space:
                    if (meElement.IsPaused) meElement.Play();
                    else meElement.Pause();
                    break;

                case Key.T:
                    meElement.Stop();
                    break;

                case Key.R:
                    meElement.Play();
                    break;

                case Key.E:
                    meElement.Seek(TimeSpan.FromSeconds(3.0));
                    break;

                case Key.W:
                    meElement.PlaybackRate = 1.0;
                    break;

                case Key.Y:
                    //meElement.Test();
                    //meElement.RenderColor(Color.FromArgb(0x70, 0x00, 0xFF, 0x00));
                    break;

                case Key.Right:
                    meElement.FrameStep(true);
                    break;
                case Key.Left:
                    meElement.FrameStep(false);
                    break;

                case Key.Enter:
                    //meElement.SaveCurrentFrame("D:/test.png");
                    var bmp = meElement.CaptureCurrentFrame();
                    Image_test.Source = bmp;
                    //bmp.Save("D:/test.png");
                    break;

                case Key.P:
                    //if (Image_test.Source is BitmapSource bs)
                    //    meElement.RenderBitmapSource(bs);
                    meElement.CancelTimelineMarkerTimer();
                    break;
            }
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // 默认启动桌面捕获；按 1 / 2 / 3 切换其它示例
            //StartExample02();
            //var dc = DeviceRegistry.AcquireDefault();
            //Trace.WriteLine(dc);

            //StartExample08();

            //_example05 = new Example05(Image_View);
            //_example05.Open(TestVideoUrl);

            var uri = new Uri($"https://h66.net/1.mp4/1.jpg");
            Trace.WriteLine($"{uri.IsFile},,{uri.LocalPath},,{uri.AbsoluteUri}");

            meElement.MarkerTimes.AddRange(new double[] { 2.0, 4.5, 5.5 });

            using (var direct3D = new Direct3DEx())
            {
                var count = direct3D.AdapterCount;
                Trace.WriteLine($"AdapterCount:{count}");
                for (var i = 0; i < count; i++)
                {
                    var id = direct3D.GetAdapterIdentifier(i);
                    var luid = direct3D.GetAdapterLuid(i);
                    Trace.WriteLine($"  {i}:{luid}  id:{id.VendorId:X4}");
                }
                //return direct3D.GetAdapterLuid(adapterIndex);
            }

            //StartExample02();
            //StartExample05();
            //StartExample06();
            //StartExample09();
            //StartExample10();
            //StartExample11();
            //StartExample12();

#if false
            Trace.WriteLine($"--");

            serialPort = new SerialPort("COM63", 38400);
            serialPort.Open();
            var mf = new ModbusFactory();
            modbusMaster = mf.CreateRtuMaster(serialPort);
            cancellationTokenSource = new CancellationTokenSource();
            loopTask = Task.Run(()=> ModbusLoopSync(cancellationTokenSource.Token), cancellationTokenSource.Token);
#endif
        }

        private void ModbusLoopSync(CancellationToken token)
        {
            var count = 0;
            var stopwatch = Stopwatch.StartNew();

            bool[] lastValues = { };

            while (!token.IsCancellationRequested)
            {
                if (stopwatch.ElapsedMilliseconds >= 1000)
                {
                    Trace.WriteLine($"Sample Count:{count}");

                    count = 0;
                    stopwatch.Restart();
                }
                try
                {
                    var values = modbusMaster.ReadInputs(0x01, 0x00, 2);
                    count++;
                    if (!lastValues.SequenceEqual(values))
                    {
                        Trace.WriteLine($"New Values: {string.Join(",", values)}");
                        lastValues = values;
                    }
                }
                catch (Exception ex)
                {
                    Trace.WriteLine($"ReadInputs Exception:{ex.Message}");
                    Thread.Sleep(10);
                }
                if (count % 2 == 0) Thread.Sleep(1);
            }
        }

        private void StopAllExamples()
        {
            try { _example01?.Close(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
            _example01 = null;

            try { _example02?.Dispose(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
            _example02 = null;

            try { _example03?.Dispose(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
            _example03 = null;

            try { _example05?.Dispose(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
            _example05 = null;

            try { _example06?.Dispose(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
            _example06 = null;

            try { _example07?.Close(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
            _example07 = null;

            try { _example08?.Close(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
            _example08 = null;

            try { _example09?.Dispose(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
            _example09 = null;

            try { _example10?.Dispose(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
            _example10 = null;

            try { _example11?.Dispose(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
            _example11 = null;

            try { _example12?.Dispose(); } catch (Exception ex) { Trace.TraceError(ex.Message); }
            _example12 = null;

            Image_View.Source = null;
        }

        private void StartExample01()
        {
            _example01 = new Example01(Image_View);
            _example01.Open(new Uri(TestVideoUrl));
            //_example01.Open(new Uri("device://Camera/0"));
            Trace.WriteLine("Started Example01: Camera (SourceReader)");
        }

        private void StartExample02()
        {
            _example02 = new Example02(Image_View);
            _example02.Open(TestVideoUrl);
            Trace.WriteLine("Started Example02: MediaEngine");
        }

        private void StartExample03()
        {
            _example03 = new Example03(Image_View);
            _example03.Start();
            Trace.WriteLine("Started Example03: Desktop Duplication");
        }
        private void StartExample05()
        {
            _example05 = new Example05(Image_View);
            _example05.Open(TestVideoUrl);
            Trace.WriteLine("Started Example06: D3D11VA SourceReader");
        }
        private void StartExample06()
        {
            _example06 = new Example06(Image_View);
            _example06.Open(TestVideoUrl);
            Trace.WriteLine("Started Example06: D3D11VA SourceReader");
        }

        /// <summary>Example07：SourceReader 原生模式 + PngBitmapDecoder，用于 PNG-in-MOV（1.mov / 4K_Alpha.mov）</summary>
        private void StartExample07()
        {
            _example07 = new Example07(Image_View);
            _example07.Open(new Uri(TestVideoUrl));
            Trace.WriteLine("Started Example07: Native SourceReader + WIC PNG decode");
        }

        /// <summary>Example08：SourceReader 原生模式 + HapDecoder 自解，用于 Hap1/Hap5-in-MOV（Brain.mov）</summary>
        private void StartExample08()
        {
            _example08 = new Example08(Image_View);
            _example08.Open(new Uri(TestVideoUrl));
            Trace.WriteLine("Started Example08: Native SourceReader + Hap decode");
        }

        /// <summary>Example09：中立渲染层自测（纯色 + CPU BGRA 帧上屏）</summary>
        private void StartExample09()
        {
            _example09 = new Example09(Image_View);
            _example09.Start();
            Trace.WriteLine("Started Example09: Neutral rendering layer self-test");
        }

        /// <summary>Example10：MF DXVA2 硬解 → SpaceCG.SharpDX.Wpf 的 D3DImageRenderer 渲染</summary>
        private void StartExample10()
        {
            _example10 = new Example10(Image_View);
            _example10.Open(@"D:\Videos\TestVideo\bottom_H265.mp4");
            //_example10.Open(@"D:\Videos\TestVideo\HD.Club-4K.mp4");
            Trace.WriteLine("Started Example10: MF DXVA2 + SharpDX.Wpf renderer");
        }

        /// <summary>Example11：MF D3D11VA 硬解 → SpaceCG.SharpDX.Wpf 的 D3DImageRenderer 渲染 D3D11 纹理</summary>
        private void StartExample11()
        {
            _example11 = new Example11(Image_View);
            _example11.Open(@"D:\Videos\TestVideo\bottom_H265.mp4");
            //_example11.Open(@"D:\Videos\TestVideo\Demo_4k.mp4");
            //_example11.Open(@"D:\Videos\TestVideo\1080P_Test2.mp4");
            Trace.WriteLine("Started Example11: MF D3D11VA + SharpDX.Wpf renderer");
        }

        /// <summary>Example12：MediaEngine 帧服务器输出 BGRA Surface → 新库 D3DImageRenderer.BGRA 分支渲染（按键 D0）</summary>
        private void StartExample12()
        {
            _example12 = new Example12(Image_View);
            _example12.Open(TestVideoUrl);
            Trace.WriteLine("Started Example12: MediaEngine BGRA surface + SharpDX.Wpf renderer");
        }


    }
}
