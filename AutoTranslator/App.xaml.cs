using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace AutoTranslator;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        RegisterGlobalExceptionHandlers();
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Serilog.Log.CloseAndFlush();
        }
        catch
        {
            // ignore
        }

        base.OnExit(e);
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private static void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        AppendCrashLog("DispatcherUnhandledException", e.Exception);
        try
        {
            Serilog.Log.Fatal(e.Exception, "UI 线程未处理异常");
            Serilog.Log.CloseAndFlush();
        }
        catch
        {
            // ignore
        }

        var crashPath = Path.Combine(Path.GetTempPath(), "AutoTranslator_crash.log");
        MessageBox.Show(
            e.Exception.Message + "\n\n" + e.Exception.StackTrace + $"\n\n崩溃日志：{crashPath}",
            "AutoTranslator — 未处理异常",
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    private static void OnUnhandledException(object? sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
            AppendCrashLog("AppDomain.UnhandledException", ex);
        try
        {
            if (e.ExceptionObject is Exception ex2)
                Serilog.Log.Fatal(ex2, "AppDomain 未处理异常");
            Serilog.Log.CloseAndFlush();
        }
        catch
        {
            // ignore
        }
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        e.SetObserved();
        AppendCrashLog("TaskScheduler.UnobservedTaskException", e.Exception);
        try
        {
            Serilog.Log.Fatal(e.Exception, "未观察到的 Task 异常");
        }
        catch
        {
            // ignore
        }
    }

    private static void AppendCrashLog(string kind, Exception ex)
    {
        try
        {
            var path = Path.Combine(Path.GetTempPath(), "AutoTranslator_crash.log");
            File.AppendAllText(
                path,
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{kind}]\n{ex}\n\n");
        }
        catch
        {
            // ignore
        }
    }
}
