using System;
using System.Runtime.InteropServices;
using System.Threading;
using Bliss.Id;
using CommandLine;
using ET;

namespace Bliss
{
    public static class Program
    {
        public static void Main()
        {
            if (OperatingSystem.IsWindows())
            {
                // Windows console defaults to a legacy code page; Unix is already UTF-8.
                // The E2E evidence reads the Chinese Gate/Map log markers from stdout.
                Console.OutputEncoding = new System.Text.UTF8Encoding(false);
            }

            RootManager rootManager = null;
            bool fatalLifecycleConfigured = false;
            try
            {
                AppDomain.CurrentDomain.UnhandledException += (sender, e) =>
                {
                    Log.Error(e.ExceptionObject.ToString());
                };
            
                Parser.Default.ParseArguments<Options>(Environment.GetCommandLineArgs())
                    .WithNotParsed(error => Log.Error($"{error}"))
                    .WithParsed(options => World.Instance.AddSingleton(options));

                Log.Logger = new NLogger(Options.Instance.AppName, Options.Instance.Process, 0);
                Log.LogLevel = Options.Instance.LogLevel;
                ETTask.ExceptionHandler += Log.Error;
                Log.Info($"Use Logger:{Log.Logger.GetType()}"); 
                Log.Info($"Process:{Options.Instance.Process}"); 

                IdGenerator.Instance.ConfigureProcess(Options.Instance.Process);
                TimeInfo.Instance.Init();
                rootManager = World.Instance.AddSingleton<RootManager>();
                rootManager.ConfigureFatalLifecycle(ServerFatalWatchdog.Arm, ServerFatalWatchdog.CompleteCleanup);
                fatalLifecycleConfigured = true;
                World.Instance.AddSingleton<CodeLoader>();
            }
            catch (Exception exception)
            {
                if (rootManager == null || !fatalLifecycleConfigured)
                {
                    Log.Error(exception);
                    Environment.ExitCode = 1;
                    return;
                }

                rootManager.ReportFatal(exception);
            }

            ServerShutdownSignal shutdownSignal = new ServerShutdownSignal();
            using PosixSignalRegistration sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                shutdownSignal.Request();
            });
            using PosixSignalRegistration sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
            {
                context.Cancel = true;
                shutdownSignal.Request();
            });
            ConsoleCancelEventHandler cancelHandler = (sender, eventArgs) =>
            {
                eventArgs.Cancel = true;
                shutdownSignal.Request();
            };
            Console.CancelKeyPress += cancelHandler;
            ServerShutdownCoordinator shutdownCoordinator = new ServerShutdownCoordinator(
                rootManager, shutdownSignal, exitCode => Environment.ExitCode = exitCode, ServerFatalWatchdog.Arm);
            try
            {
                while (true)
                {
                    Thread.Sleep(1);
                    if (shutdownCoordinator.TryCompletePendingShutdown())
                    {
                        return;
                    }

                    try
                    {
                        World.Instance.EarlyUpdate();
                        World.Instance.Update();
                        World.Instance.LateUpdate();
                    }
                    catch (Exception e)
                    {
                        rootManager.ReportFatal(e);
                    }

                    if (rootManager.FatalCleanupCompleted)
                    {
                        Environment.ExitCode = 1;
                        return;
                    }
                }
            }
            finally
            {
                Console.CancelKeyPress -= cancelHandler;
            }
        }
    }
}