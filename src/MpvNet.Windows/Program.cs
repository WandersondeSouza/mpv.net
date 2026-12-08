
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;
using System.Text;

using MpvNet.Windows.Native;
using MpvNet.Help;
using MpvNet.Windows.UI;
using MpvNet.Windows.Help;
using MpvNet.Windows.WPF;

namespace MpvNet.Windows;

static class Program
{
    static readonly CancellationTokenSource _applicationCancellation = new();
    static Task? _componentBootstrapTask;

    [STAThread]
    static void Main()
    {
        string[] args = Environment.GetCommandLineArgs().Skip(1).ToArray();
        if (args is ["--update-yt-dlp"])
        {
            Environment.ExitCode = UpdateYtDlpFromCommandLine();
            return;
        }

        try
        {
            if (args.Contains("--diagnose-paths"))
            {
                if (App.IsTerminalAttached)
                    WinApi.AttachConsole(-1 /*ATTACH_PARENT_PROCESS*/);
                Console.WriteLine(AppPaths.DiagnosePaths(args));
                return;
            }
            AppPaths.EnsureLocalDirectories();
            RuntimeComponents.EnsureComponentsFolderOnPath();
            RuntimeComponents.RegisterNativeResolver();
            Log.Debug("Application starting.");
            RegistryHelp.ProductName = AppInfo.Product;
            TranslationProvider.Current = new WpfTranslator();

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
            {
                if (e.ExceptionObject is Exception ex)
                    Log.Error(ex, "Unhandled application domain exception.");
                else
                    Log.Error("Unhandled application domain exception: " + e.ExceptionObject);

                Terminal.WriteError(e.ExceptionObject);
            };
            Application.ThreadException += (sender, e) =>
            {
                Log.Error(e.Exception, "Unhandled Windows Forms thread exception.");
                Terminal.WriteError(e.Exception);
            };
            TaskScheduler.UnobservedTaskException += (sender, e) =>
            {
                Log.Error(e.Exception, "Unobserved task exception.");
                Terminal.WriteError(e.Exception);
            };

            if (App.IsTerminalAttached)
                WinApi.AttachConsole(-1 /*ATTACH_PARENT_PROCESS*/);

            Log.Debug($"Command line arguments received: count={args.Length}, args={Log.SafeValues(args)}");

            if (args.Length == 1 && args[0] == "--diagnose-libmpv")
            {
                Console.WriteLine(RuntimeComponents.DiagnoseLibMpv());
                return;
            }

            if (args.Length == 1 && args[0] == "--diagnose-components")
            {
                Console.WriteLine(RuntimeComponents.DiagnoseComponents());
                return;
            }

            if (args.Length > 1 && args[0] == "--register-file-associations")
            {
                Log.Debug($"Registering file associations from command line. perceivedType='{Log.SafeValue(args[1])}', extensions={Log.SafeValues(args.Skip(2))}");
                FileAssociation.Register(args[1], args.Skip(2).ToArray());
                return;
            }

            App.Init();
            Theme.Init();
            Log.Debug("Application initialized.");
            using Mutex mutex = new Mutex(true, StringHelp.GetMD5Hash(App.ConfPath), out bool isFirst);

            if (Control.ModifierKeys == Keys.Shift ||
                App.CommandLine.Contains("--process-instance=multi") ||
                App.CommandLine.Contains("--o="))
            {
                App.ProcessInstance = "multi";
                Log.Debug($"Process instance forced to multi. shift={Control.ModifierKeys == Keys.Shift}, containsMulti={App.CommandLine.Contains("--process-instance=multi")}, containsOutputOption={App.CommandLine.Contains("--o=")}");
            }

            if ((App.ProcessInstance == "single" || App.ProcessInstance == "queue") && !isFirst)
            {
                Log.Debug($"Forwarding command line to existing mpv.net instance. mode={App.ProcessInstance}");
                List<string> args2 = new List<string> { App.ProcessInstance };

                foreach (string arg in args)
                {
                    if (CommandLine.IsLoadableFileArgument(arg))
                    {
                        Log.Debug($"Forwarding loadable argument to existing instance: '{Log.SafeValue(arg)}'");
                        args2.Add(arg);
                    }
                    else if (arg == "--queue")
                    {
                        Log.Debug("Forwarding request switches existing instance mode to queue.");
                        args2[0] = "queue";
                    }
                    else if (arg.StartsWith("--command="))
                    {
                        args2[0] = "command";
                        args2.Add(arg[10..]);
                        Log.Debug($"Forwarding command to existing instance: '{Log.SafeValue(arg[10..])}'");
                    }
                }

                Process[] processes = Process.GetProcessesByName("mpvnet");
                try
                {
                    for (int i = 0; i < 20; i++)
                    {
                        foreach (Process process in processes)
                        {
                            if (process.MainWindowHandle != IntPtr.Zero)
                            {
                                WinApi.AllowSetForegroundWindow(process.Id);
                                var data = new WinApi.CopyDataStruct();
                                data.lpData = MediaIpcMessage.Serialize(args2[0], args2.Skip(1));
                                data.cbData = Encoding.Unicode.GetByteCount(data.lpData) + 2;
                                WinApi.SendMessage(process.MainWindowHandle, 0x004A /*WM_COPYDATA*/, IntPtr.Zero, ref data);

                                if (App.IsTerminalAttached)
                                    WinApi.FreeConsole();

                                Log.Debug("Command line forwarded to existing instance.");
                                return;
                            }
                        }

                        Thread.Sleep(50);
                    }
                }
                finally
                {
                    foreach (Process process in processes)
                        process.Dispose();
                }

                return;
            }

            if (ProcessCommandLineArguments())
            {
                Log.Debug("Processed informational command line argument.");
                Environment.GetCommandLineArgs();
            }
            else if (App.CommandLine.Contains("--o="))
            {
                Log.Debug("Starting headless output mode because --o= was supplied.");
                App.AutoLoadFolder = false;
                Player.Init(IntPtr.Zero, true);
                StartComponentBootstrap();
                CommandLine.ProcessCommandLineArgsPostInit();
                CommandLine.ProcessCommandLineFiles();
                CommandLine.ProcessCommandLineArgsPostFile();
                Log.Debug("Headless output mode sets idle=no before entering mpv event loop.");
                Player.SetPropertyString("idle", "no");
                Player.EventLoop();
            }
            else
            {
                Native.ApplicationIdentity.Initialize();
                WpfApplication.Init();
                using WinForms.MainForm mainForm = new();
                Application.Run(mainForm);
            }

            if (App.IsTerminalAttached)
                WinApi.FreeConsole();

            Log.Debug("Application shutting down.");
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Application startup failed.");
            Terminal.WriteError(ex);
        }
        finally
        {
            try
            {
                _applicationCancellation.Cancel();
                _componentBootstrapTask?.GetAwaiter().GetResult();
            }
            finally
            {
                try
                {
                    Player.Destroy();
                }
                finally
                {
                    try
                    {
                        App.Dispose();
                    }
                    finally
                    {
                        _applicationCancellation.Dispose();
                    }
                }
            }
        }
    }

    static bool ProcessCommandLineArguments()
    {
        foreach (string arg in Environment.GetCommandLineArgs().Skip(1))
        {
            Log.Debug($"Checking informational command line argument: '{Log.SafeValue(arg)}'");

            if (arg == "--profile=help")
            {
                Log.Debug("Processing --profile=help.");
                Player.Init(IntPtr.Zero, false);
                Console.WriteLine(Player.GetProfiles());
                Player.Destroy();
                return true;
            }
            else if (arg == "--vd=help" || arg == "--ad=help")
            {
                Log.Debug($"Processing decoder help argument: '{arg}'.");
                Player.Init(IntPtr.Zero, false);
                Console.WriteLine(Player.GetDecoders());
                Player.Destroy();
                return true;
            }
            else if (arg == "--audio-device=help")
            {
                Log.Debug("Processing --audio-device=help.");
                Player.Init(IntPtr.Zero, false);
                Console.WriteLine(Player.GetPropertyOsdString("audio-device-list"));
                Player.Destroy();
                return true;
            }
            else if (arg == "--input-keylist")
            {
                Log.Debug("Processing --input-keylist.");
                Player.Init(IntPtr.Zero, false);
                Console.WriteLine(Player.GetPropertyString("input-key-list").Replace(",", BR));
                Player.Destroy();
                return true;
            }
            else if (arg == "--version")
            {
                Log.Debug("Processing --version.");
                Player.Init(IntPtr.Zero, false);
                Console.WriteLine(AppClass.About);
                Player.Destroy();
                return true;
            }
        }

        return false;
    }

    internal static void StartComponentBootstrap()
    {
        Log.Debug("Starting runtime component bootstrap in background.");
        _componentBootstrapTask = BackgroundTaskRunner.RunAsync(
            cancellationToken => RuntimeComponents.EnsureComponentsAsync(
                () =>
                {
                    RuntimeComponents.EnsureComponentsFolderOnPath();
                    Player.RefreshYtDlpPathAfterComponentBootstrap();
                },
                cancellationToken),
            _applicationCancellation.Token,
            ex => Log.Error(ex, "Component bootstrap failed."));
    }

    static int UpdateYtDlpFromCommandLine()
    {
        if (App.IsTerminalAttached)
            WinApi.AttachConsole(-1 /*ATTACH_PARENT_PROCESS*/);

        try
        {
            using CancellationTokenSource cancellation = new();
            ConsoleCancelEventHandler onCancel = (_, args) =>
            {
                args.Cancel = true;
                cancellation.Cancel();
            };
            Console.CancelKeyPress += onCancel;
            try
            {
                bool updated = RuntimeComponentService.UpdateYtDlpAsync(cancellation.Token).GetAwaiter().GetResult();
                Console.WriteLine(updated ? "Managed yt-dlp updated." : "Managed yt-dlp is already current.");
                return 0;
            }
            finally
            {
                Console.CancelKeyPress -= onCancel;
            }
        }
        catch (Exception ex)
        {
            string message = StreamingFailureDiagnostics.SanitizeMessage(ex.Message);
            Log.Error($"Manual yt-dlp update failed: {message}");
            Console.Error.WriteLine($"Managed yt-dlp update failed: {message}");
            return 1;
        }
    }
}
