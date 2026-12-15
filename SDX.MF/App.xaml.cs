using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace SDX.MF
{
    /// <summary>
    /// App.xaml 的交互逻辑
    /// </summary>
    public partial class App : Application
    {
        /// <summary>Trace 日志文件（bin 目录下 trace.log）</summary>
        public const string TraceLogFile = "trace.log";

        protected override void OnStartup(StartupEventArgs e)
        {
            // 全量输出到文件，方便脱离调试器定位异常。
            // 注意：只追加文件监听器——DefaultTraceListener（VS 输出窗口）保持唯一控制台出口，
            // 不要再加 ConsoleTraceListener，否则 VS 输出窗口每条日志会显示两遍。
            Trace.AutoFlush = true;
            Trace.Listeners.Add(new TextWriterTraceListener(TraceLogFile));

            DispatcherUnhandledException += App_DispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
            TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;

            // 无窗口自检模式：命令行 SDX.MF.exe --renderer-selftest
            foreach (string arg in e.Args)
            {
                if (!string.Equals(arg, "--renderer-selftest", StringComparison.OrdinalIgnoreCase)) continue;

                base.OnStartup(e);
                //bool passed = RendererSelfTest.RunAll();
                //Dispatcher.BeginInvoke(new Action(() => Shutdown(passed ? 0 : 1)));
                return;
            }

            base.OnStartup(e);

            // App.xaml 不再声明 StartupUri：自检模式不创建任何窗口
            var window = new MainWindow();
            window.Show();
        }

        private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            Trace.TraceError("==== DispatcherUnhandledException ====\r\n{0}", e.Exception);
            e.Handled = true; // 测试工程：不让 WPF 直接崩溃，继续观察
        }

        private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            Trace.TraceError("==== AppDomain UnhandledException (terminating={0}) ====\r\n{1}", e.IsTerminating, e.ExceptionObject);
        }

        private void TaskScheduler_UnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            Trace.TraceError("==== UnobservedTaskException ====\r\n{0}", e.Exception);
            e.SetObserved();
        }
    }
}
