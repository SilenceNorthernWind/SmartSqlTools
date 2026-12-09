using System;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using Microsoft.CSharp;
using SmartSqlTools.Helper;

namespace SmartSqlTools.Tools3000
{
    /// <summary>
    /// 手势动作执行器：内置动作 + 本机 C# 片段脚本。
    /// NLua 不在当前离线依赖中，脚本能力用 .NET 自带编译器实现，接口保持简单。
    /// </summary>
    public sealed class GestureActionExecutor
    {
        private readonly Action<string> _actionHandler;
        private static readonly object CacheLock = new object();
        private static readonly Dictionary<string, MethodInfo> ScriptCache = new Dictionary<string, MethodInfo>();

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private const uint KeyEventKeyUp = 0x0002;

        public GestureActionExecutor(Action<string> actionHandler)
        {
            _actionHandler = actionHandler;
        }

        public void Execute(GestureConfig gesture)
        {
            if (gesture == null)
            {
                return;
            }
            if (!string.IsNullOrWhiteSpace(gesture.Script))
            {
                RunScript(gesture.Script.Trim(), new GestureScriptHost(this, gesture.Pattern));
                return;
            }

            switch ((gesture.Action ?? string.Empty).Trim().ToLowerInvariant())
            {
                case "launcher":
                    _actionHandler?.Invoke("launcher");
                    break;
                case "screenshot":
                case "capture":
                    _actionHandler?.Invoke("capture");
                    break;
                case "back":
                    SendCombo("Alt+Left");
                    break;
                case "forward":
                    SendCombo("Alt+Right");
                    break;
                case "copy":
                    SendCombo("Ctrl+C");
                    break;
                case "paste":
                    SendCombo("Ctrl+V");
                    break;
                case "showdesktop":
                    SendCombo("Win+D");
                    break;
                case "openpath":
                    if (!string.IsNullOrWhiteSpace(gesture.Argument))
                    {
                        Open(gesture.Argument);
                    }
                    break;
                case "noop":
                case "":
                    break;
                default:
                    Oops.Oh("未知手势动作：" + gesture.Action);
                    break;
            }
        }

        public void Open(string path)
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Oops.God("打开失败：" + ex.Message);
            }
        }

        public void Toast(string message)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                return;
            }
            dispatcher.BeginInvoke(new Action(() => Oops.Success(message ?? string.Empty)));
        }

        public void SendCombo(string combo)
        {
            if (string.IsNullOrWhiteSpace(combo))
            {
                return;
            }
            var alt = false;
            var ctrl = false;
            var shift = false;
            var win = false;
            byte vk = 0;
            foreach (var raw in combo.Split('+'))
            {
                var part = raw.Trim();
                if (part.Length == 0)
                {
                    continue;
                }
                switch (part.ToUpperInvariant())
                {
                    case "ALT": alt = true; continue;
                    case "CTRL":
                    case "CONTROL": ctrl = true; continue;
                    case "SHIFT": shift = true; continue;
                    case "WIN":
                    case "WINDOWS": win = true; continue;
                }
                if (Enum.TryParse(part, true, out Key key))
                {
                    vk = (byte)KeyInterop.VirtualKeyFromKey(key);
                }
            }
            if (vk == 0)
            {
                return;
            }

            var modifiers = new List<byte>();
            if (ctrl) { keybd_event(0x11, 0, 0, UIntPtr.Zero); modifiers.Add(0x11); }
            if (alt) { keybd_event(0x12, 0, 0, UIntPtr.Zero); modifiers.Add(0x12); }
            if (shift) { keybd_event(0x10, 0, 0, UIntPtr.Zero); modifiers.Add(0x10); }
            if (win) { keybd_event(0x5B, 0, 0, UIntPtr.Zero); modifiers.Add(0x5B); }

            keybd_event(vk, 0, 0, UIntPtr.Zero);
            keybd_event(vk, 0, KeyEventKeyUp, UIntPtr.Zero);

            for (var i = modifiers.Count - 1; i >= 0; i--)
            {
                keybd_event(modifiers[i], 0, KeyEventKeyUp, UIntPtr.Zero);
            }
        }

        private static void RunScript(string script, GestureScriptHost host)
        {
            try
            {
                var method = GetScriptMethod(script);
                method.Invoke(null, new object[] { host });
            }
            catch (TargetInvocationException ex)
            {
                Oops.God("手势脚本执行失败：" + (ex.InnerException?.Message ?? ex.Message));
            }
            catch (Exception ex)
            {
                Oops.God("手势脚本编译失败：" + ex.Message);
            }
        }

        private static MethodInfo GetScriptMethod(string script)
        {
            lock (CacheLock)
            {
                if (ScriptCache.TryGetValue(script, out var cached))
                {
                    return cached;
                }

                var source =
                    "using System;\r\n" +
                    "public static class GestureScript\r\n" +
                    "{\r\n" +
                    "    public static void Run(object arg)\r\n" +
                    "    {\r\n" +
                    "        dynamic host = arg;\r\n" +
                    script + "\r\n" +
                    "    }\r\n" +
                    "}";

                var provider = new CSharpCodeProvider(new Dictionary<string, string> { { "CompilerVersion", "v4.0" } });
                var parameters = new CompilerParameters
                {
                    GenerateInMemory = true,
                    GenerateExecutable = false,
                    TreatWarningsAsErrors = false
                };
                parameters.ReferencedAssemblies.Add("System.dll");
                parameters.ReferencedAssemblies.Add("System.Core.dll");
                parameters.ReferencedAssemblies.Add("Microsoft.CSharp.dll");

                var result = provider.CompileAssemblyFromSource(parameters, source);
                if (result.Errors.HasErrors)
                {
                    var message = string.Join("；", result.Errors.Cast<CompilerError>()
                        .Select(x => $"第 {x.Line} 行：{x.ErrorText}"));
                    throw new InvalidOperationException(message);
                }
                var type = result.CompiledAssembly.GetType("GestureScript");
                var method = type?.GetMethod("Run");
                if (method == null)
                {
                    throw new InvalidOperationException("脚本缺少 Run 方法");
                }
                ScriptCache[script] = method;
                return method;
            }
        }
    }

    /// <summary>
    /// 脚本可用的宿主对象（dynamic 调用）。
    /// </summary>
    public sealed class GestureScriptHost
    {
        private readonly GestureActionExecutor _executor;

        public GestureScriptHost(GestureActionExecutor executor, string pattern)
        {
            _executor = executor;
            Pattern = pattern;
        }

        public string Pattern { get; }

        public void Launcher()
        {
            _executor.Execute(new GestureConfig { Pattern = Pattern, Action = "Launcher" });
        }

        public void Screenshot()
        {
            _executor.Execute(new GestureConfig { Pattern = Pattern, Action = "Screenshot" });
        }

        public void Open(string path)
        {
            _executor.Open(path);
        }

        public void Keys(string combo)
        {
            _executor.SendCombo(combo);
        }

        public void Toast(string message)
        {
            _executor.Toast(message);
        }
    }
}
