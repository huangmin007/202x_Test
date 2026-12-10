using System;
#nullable disable
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace MF.WPF
{
    /// <summary>
    /// SpaceCG.Rendering.SharpDX.Wpf 库渲染测试窗口：
    ///   1. 窗口加载后自动以 Example02（MediaEngine 帧服务器 + 库 D3DImageRenderer）播放自带测试视频；
    ///   2. 同时保留 SharpMediaFoundationInterop.WPF 的 VideoControl 示例用法（见 XAML xmlns）。
    /// </summary>
    public partial class MainWindow : Window
    {
        private Example02 _example02;

        public MainWindow()
        {
            InitializeComponent();
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            // MF 全局初始化（与 SDX.MF 相同约定，进程内执行一次）
            MediaManagerStartup();

            // 默认播放项目自带测试视频（csproj 已配置拷贝到输出目录）
            //var file = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Media", "bunny.mp4");
            var file = "D:\\Videos\\TestVideo\\LoopVideoB.mp4";
            if (!File.Exists(file))
            {
                MessageBox.Show($"测试视频不存在：{file}");
                return;
            }

            _example02 = new Example02(Player);
            try
            {
                _example02.Open(file);
            }
            catch (Exception ex)
            {
                Trace.TraceError($"Example02 Open failed: {ex}");
                MessageBox.Show($"Example02 打开失败：{ex.Message}");
                _example02.Dispose();
                _example02 = null;
            }
        }

        /// <summary>MediaManager.Startup 的防御性调用：已初始化时忽略异常。</summary>
        private static void MediaManagerStartup()
        {
            try { SharpDX.MediaFoundation.MediaManager.Startup(); }
            catch (Exception ex) { Trace.WriteLine($"MediaManager.Startup: {ex.Message}"); }
        }

        protected override void OnClosed(EventArgs e)
        {
            _example02?.Dispose();
            _example02 = null;
            base.OnClosed(e);
        }
    }
}
