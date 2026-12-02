using System.IO;
using Microsoft.Win32;
using SharpMediaFoundationInterop.WPF;
using System.Windows;

namespace MF.WPF
{
    /// <summary>
    /// SharpMediaFoundationInterop.WPF 播放视频示例：
    ///   1. 媒体源实现 IVideoSource（本示例用 VideoFileSource 打开本地 MP4）；
    ///   2. VideoControl.Source 赋值后，控件内部完成解码、按帧率渲染和音频输出；
    ///   3. 媒体源实现 IDisposable，切换文件/关闭窗口时必须释放。
    /// </summary>
    public partial class MainWindow : Window
    {
        private VideoFileSource? _source;

        public MainWindow()
        {
            InitializeComponent();
        }

        private void OpenVideo_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog
            {
                Title = "打开视频",
                Filter = "视频|*.mp4;*.mov;*.m4v;*.3gp|所有文件|*.*"
            };

            if (dialog.ShowDialog(this) != true)
                return;

            _source?.Dispose();
            _source = null;

            try
            {
                _source = new VideoFileSource(dialog.FileName);
                Player.Source = _source;    // AutoPlay 默认 true，赋值后自动开始播放
                StatusText.Text = $"正在播放：{Path.GetFileName(dialog.FileName)}";
                Title = $"MF.WPF - {Path.GetFileName(dialog.FileName)}";
            }
            catch (NotSupportedException ex)
            {
                MessageBox.Show(this, ex.Message, "无法播放", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void Looping_Changed(object sender, RoutedEventArgs e)
        {
            if (!this.IsLoaded) return;
            Player.Looping = LoopingCheckBox.IsChecked == true;
        }

        protected override void OnClosed(EventArgs e)
        {
            _source?.Dispose();
            _source = null;
            base.OnClosed(e);
        }
    }
}
