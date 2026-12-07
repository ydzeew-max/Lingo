using System;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using Lingo.Services;

namespace Lingo
{
    public partial class App : System.Windows.Application
    {
        private const string MutexName = "Lingo_SingleInstance_App_Mutex_b55e";
        private const string EventName = "Lingo_SingleInstance_Show_Event_b55e";
        private const string PipeName = "Lingo_SingleInstance_Pipe_b55e";

        private static Mutex? _mutex;
        private static EventWaitHandle? _showEvent;
        private static RegisteredWaitHandle? _showEventWaitHandle;
        private static CancellationTokenSource? _pipeCts;
        private static bool _isExiting;

        public static SettingsService Settings { get; private set; } = null!;
        public static TranslationEngine Translator { get; private set; } = null!;

        public static bool IsStartingWithImage { get; private set; }

        protected override void OnStartup(System.Windows.StartupEventArgs e)
        {
            DispatcherUnhandledException += (s, args) =>
            {
                LogError($"Dispatcher exception: {args.Exception}");
                args.Handled = true;
            };

            AppDomain.CurrentDomain.UnhandledException += (s, args) =>
            {
                LogError($"Domain exception: {args.ExceptionObject}");
            };

            string? imageArg = ExtractImageArgument(e.Args);
            IsStartingWithImage = !string.IsNullOrEmpty(imageArg);

            // Single Instance Enforcement
            _mutex = new Mutex(true, MutexName, out bool isNewInstance);

            if (!isNewInstance)
            {
                // Send signal to existing instance via Named Pipe or Event
                try
                {
                    using var pipeClient = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
                    pipeClient.Connect(1500);
                    using var writer = new StreamWriter(pipeClient, System.Text.Encoding.UTF8);
                    string payload = !string.IsNullOrEmpty(imageArg) ? $"IMAGE:{imageArg}" : "SHOW";
                    writer.WriteLine(payload);
                    writer.Flush();
                }
                catch
                {
                    // Fallback to EventWaitHandle if pipe server isn't responsive yet
                    try
                    {
                        using var existingEvent = EventWaitHandle.OpenExisting(EventName);
                        existingEvent.Set();
                    }
                    catch { }
                }

                // Exit second instance immediately
                Environment.Exit(0);
                return;
            }

            // Create global event for fallback wake-up
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, EventName);

            // Start Named Pipe listener for inter-process communication
            StartPipeServer();

            // Also keep event listener as secondary fallback
            StartEventListener();

            Settings = new SettingsService();
            Translator = new TranslationEngine();

            base.OnStartup(e);

            if (!string.IsNullOrEmpty(imageArg))
            {
                Current.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
                {
                    OpenImageFileForTranslation(imageArg);
                });
            }
        }

        private static void StartPipeServer()
        {
            _pipeCts = new CancellationTokenSource();
            var token = _pipeCts.Token;

            Task.Run(async () =>
            {
                while (!token.IsCancellationRequested && !_isExiting)
                {
                    try
                    {
                        using var pipeServer = new NamedPipeServerStream(
                            PipeName,
                            PipeDirection.In,
                            1,
                            PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous);

                        await pipeServer.WaitForConnectionAsync(token);

                        using var reader = new StreamReader(pipeServer, System.Text.Encoding.UTF8);
                        string? message = await reader.ReadLineAsync(token);

                        if (string.IsNullOrEmpty(message)) continue;

                        Current?.Dispatcher?.Invoke(() =>
                        {
                            if (message.StartsWith("IMAGE:", StringComparison.OrdinalIgnoreCase))
                            {
                                string targetPath = message.Substring("IMAGE:".Length).Trim();
                                if (File.Exists(targetPath))
                                {
                                    OpenImageFileForTranslation(targetPath);
                                    return;
                                }
                            }

                            if (Current.MainWindow is MainWindow win)
                            {
                                win.ShowAndActivate();
                            }
                        });
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        break;
                    }
                    catch { }
                }
            }, token);
        }

        private static void StartEventListener()
        {
            if (_showEvent == null) return;
            _showEventWaitHandle = ThreadPool.RegisterWaitForSingleObject(
                _showEvent,
                (state, timedOut) =>
                {
                    if (_isExiting || timedOut) return;
                    try
                    {
                        Current?.Dispatcher?.Invoke(() =>
                        {
                            if (Current.MainWindow is MainWindow win)
                            {
                                win.ShowAndActivate();
                            }
                        });
                    }
                    catch { }
                },
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }

        private static string GetLogPath()
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Lingo");
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "error.log");
        }

        public static void LogError(string message)
        {
            try
            {
                File.AppendAllText(GetLogPath(), $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\n");
            }
            catch { }
        }

        private static string? ExtractImageArgument(string[]? args)
        {
            var allArgs = new System.Collections.Generic.List<string>();
            if (args != null) allArgs.AddRange(args);
            try
            {
                var cmdLine = Environment.GetCommandLineArgs();
                if (cmdLine != null && cmdLine.Length > 1)
                {
                    for (int i = 1; i < cmdLine.Length; i++)
                    {
                        if (!allArgs.Contains(cmdLine[i])) allArgs.Add(cmdLine[i]);
                    }
                }
            }
            catch { }

            foreach (var arg in allArgs)
            {
                if (string.IsNullOrWhiteSpace(arg)) continue;
                if (arg.Equals("--image", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("-i", StringComparison.OrdinalIgnoreCase) ||
                    arg.Equals("--translate", StringComparison.OrdinalIgnoreCase))
                    continue;

                string clean = arg.Trim('"', '\'', ' ');
                if (File.Exists(clean))
                {
                    return Path.GetFullPath(clean);
                }
            }

            return null;
        }

        public static void OpenImageFileForTranslation(string filePath)
        {
            try
            {
                using var detached = ImageHelper.LoadBitmapSafely(filePath);
                if (detached != null)
                {
                    Lingo.MainWindow.OpenImageTranslateWindow(detached);
                }
            }
            catch (Exception ex)
            {
                LogError($"Failed to open image file {filePath}: {ex.Message}");
            }
        }

        protected override void OnExit(System.Windows.ExitEventArgs e)
        {
            _isExiting = true;
            try
            {
                _pipeCts?.Cancel();
                _pipeCts?.Dispose();
                _showEventWaitHandle?.Unregister(null);
                _showEventWaitHandle = null;
                _showEvent?.Set();
                _showEvent?.Dispose();
                _mutex?.ReleaseMutex();
                _mutex?.Dispose();
            }
            catch { }

            base.OnExit(e);
        }
    }
}
