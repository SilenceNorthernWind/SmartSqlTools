using System;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Navigation;
using System.Windows.Threading;
using HandyControl.Controls;
using NLog.Config;
using NLog.Targets;
using NLog;
using SmartSqlTools.Helper;
using SmartSqlTools.Tools3000;

namespace SmartSqlTools
{
    public partial class App
    {
        private static readonly Logger Logger = LogManager.GetCurrentClassLogger();
        private const string InstanceMutexPrefix = "SmartSqlTools_Unique_Application_Mutex_";
        private const string InstancePipePrefix = "SmartSqlTools_Instance_Pipe_";
        private static Mutex _instanceMutex;

        public App()
        {

        }

        protected override void OnStartup(StartupEventArgs e)
        {
            //初始化日志配置
            ConfigureNLog();
            //var splashScreen = new SplashScreen("/Resources/Img/Readme/Cover.png");
            //splashScreen.Show(true);
            //splashScreen.Close(new TimeSpan(0, 0, 23));
            //UI线程未捕获异常处理事件
            this.DispatcherUnhandledException += App_DispatcherUnhandledException;
            base.OnStartup(e);

            var args = e.Args ?? new string[0];
            bool firstInstance;
            _instanceMutex = new Mutex(true, InstanceMutexPrefix + Environment.UserName, out firstInstance);
            if (!firstInstance)
            {
                // 参考 Flow Launcher：第二个实例把参数通过命名管道发给已运行实例
                SendToFirstInstance(args);
                Shutdown();
                return;
            }

            StartPipeServer();

            var config = Tools3000ConfigService.Load();
            // 配置与注册表不一致时（移动目录/外部清理）按配置重新注册。
            if (config.StartWithWindows != StartupManager.IsEnabled)
            {
                StartupManager.SetEnabled(config.StartWithWindows);
            }
            try
            {
                // 参考 PowerToys：只维护 HKCU 下自己的谓词，启动时按设置对齐注册表。
                ShellIntegrationService.Apply(config.ShellIntegrationEnabled, config.ShellPreviewVerbEnabled);
            }
            catch
            {
            }
            var minimized = HasArgument(args, StartupManager.MinimizedArgument) || config.StartMinimized;
            var launcherPath = GetOption(args, "--launcher-path");
            var previewPath = GetOption(args, "--preview");
            var showLauncher = HasArgument(args, "--launcher") || !string.IsNullOrWhiteSpace(launcherPath);
            var window = new MainWindow { StartHidden = minimized };
            if (minimized)
            {
                // 避免启动时窗口闪现
                window.Opacity = 0;
            }
            MainWindow = window;
            window.Show();
            if (showLauncher)
            {
                Dispatcher.BeginInvoke(new Action(() => window.OpenLauncher(launcherPath)), DispatcherPriority.ApplicationIdle);
            }
            if (!string.IsNullOrWhiteSpace(previewPath))
            {
                Dispatcher.BeginInvoke(new Action(() => window.OpenPreview(previewPath)), DispatcherPriority.ApplicationIdle);
            }
        }

        private static bool HasArgument(string[] args, string value)
        {
            return args != null && args.Any(x => string.Equals((x ?? string.Empty).Trim(), value, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// 读取 --name value / --name=value；值可以包含空格。
        /// </summary>
        private static string GetOption(string[] args, string name)
        {
            if (args == null)
            {
                return null;
            }
            for (var i = 0; i < args.Length; i++)
            {
                var arg = (args[i] ?? string.Empty).Trim();
                if (string.Equals(arg, name, StringComparison.OrdinalIgnoreCase))
                {
                    return i + 1 < args.Length ? args[i + 1] : null;
                }
                if (arg.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                {
                    return arg.Substring(name.Length + 1).Trim('"');
                }
            }
            return null;
        }

        private static string PipeName
        {
            get { return InstancePipePrefix + Environment.UserName; }
        }

        private static void SendToFirstInstance(string[] args)
        {
            try
            {
                using (var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out))
                {
                    client.Connect(2000);
                    using (var writer = new StreamWriter(client, Encoding.UTF8))
                    {
                        // 用单元分隔符保留含空格的路径；旧实例仍兼容空格分隔。
                        writer.Write(string.Join("\u001f", args ?? new string[0]));
                        writer.Flush();
                    }
                }
            }
            catch
            {
                // 已运行实例可能正在退出，忽略即可
            }
        }

        private void StartPipeServer()
        {
            var thread = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        using (var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                                   PipeTransmissionMode.Byte, PipeOptions.None))
                        {
                            server.WaitForConnection();
                            string message;
                            using (var reader = new StreamReader(server, Encoding.UTF8))
                            {
                                message = reader.ReadToEnd();
                            }
                            Dispatcher.BeginInvoke(new Action(() => HandleSecondInstance(message)));
                        }
                    }
                    catch
                    {
                        Thread.Sleep(800);
                    }
                }
            })
            {
                IsBackground = true,
                Name = "SmartSqlTools.SingleInstance"
            };
            thread.Start();
        }

        private void HandleSecondInstance(string message)
        {
            var args = (message ?? string.Empty).Contains("\u001f")
                ? (message ?? string.Empty).Split(new[] { '\u001f' }, StringSplitOptions.RemoveEmptyEntries)
                : (message ?? string.Empty).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var window = MainWindow as MainWindow;
            if (window == null)
            {
                return;
            }
            var launcherPath = GetOption(args, "--launcher-path");
            var previewPath = GetOption(args, "--preview");
            if (!string.IsNullOrWhiteSpace(previewPath))
            {
                window.OpenPreview(previewPath);
                return;
            }
            if (HasArgument(args, "--launcher") || !string.IsNullOrWhiteSpace(launcherPath))
            {
                window.OpenLauncher(launcherPath);
                return;
            }
            if (HasArgument(args, StartupManager.MinimizedArgument))
            {
                // 开机自启的第二个实例不抢焦点
                return;
            }
            window.ShowMainWindow();
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                _instanceMutex?.ReleaseMutex();
            }
            catch
            {
            }
            _instanceMutex?.Dispose();
            _instanceMutex = null;
            base.OnExit(e);
        }

        void App_Startup(object sender, StartupEventArgs e)
        {
            //Task线程内未捕获异常处理事件
            TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
            //非UI线程未捕获异常处理事件
            AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;
        }

        void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            try
            {
                Logger.Info(e.Exception);
                //把 Handled 属性设为true，表示此异常已处理，程序可以继续运行，不会强制退出
                e.Handled = true;
                if (e.Exception is NotImplementedException)
                {
                    Oops.Oh("该功能暂未实现");
                    return;
                }
                Growl.Warning("程序异常，请稍后再试");
            }
            catch (Exception)
            {
                Growl.Warning("程序异常，请稍后再试");
            }
        }

        void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            //StringBuilder sbEx = new StringBuilder();
            //if (e.IsTerminating)
            //{
            //    sbEx.Append("非UI线程发生致命错误：");
            //}
            //sbEx.Append("非UI线程异常：");
            //if (e.ExceptionObject is Exception)
            //{
            //    sbEx.Append(((Exception)e.ExceptionObject).Message);
            //}
            //else
            //{
            //    sbEx.Append(e.ExceptionObject);
            //}
            Growl.WarningGlobal("程序异常，请稍后再试");
        }

        void TaskScheduler_UnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            //task线程内未处理捕获
            //Growl.WarningGlobal("Task线程异常：" + e.Exception.Message);
            Growl.WarningGlobal("程序异常，请稍后再试");
            e.SetObserved();//设置该异常已察觉（这样处理后就不会引起程序崩溃）
        }

        /// <summary>
        /// 日志配置
        /// </summary>
        private void ConfigureNLog()
        {
            #region MyRegion
            // 创建新的日志配置对象
            var config = new LoggingConfiguration();
            // 创建新的文件日志目标并配置你的需要
            var logfile = new FileTarget("logfile")
            {
                FileName = "logfile.txt",
                Layout = "${date:format=yyyy-MM-dd HH\\:mm\\:ss} [${level:uppercase=true}] ${message} ${exception:format=ToString}"
            };
            // 定义日志等级（例如，Info以上的日志等级）
            config.AddRule(LogLevel.Info, LogLevel.Fatal, logfile);
            // 应用配置设置
            LogManager.Configuration = config;
            #endregion
        }
    }
}
