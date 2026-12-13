using System;
using System.IO;
using Microsoft.UI.Xaml;

namespace BlankCast.App;

public partial class App : Application
{
    private Window? _mainWindow;
    private static readonly object LogLock = new();

    public static string LogFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BlankCast",
        "blankcast.log");

    public App()
    {
        InitializeComponent();
        UnhandledException += OnAppUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
    }

    public static void WriteLog(string message)
    {
        try
        {
            lock (LogLock)
            {
                string? dir = Path.GetDirectoryName(LogFilePath);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(LogFilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
            }
        }
        catch
        {
            // Logging must never throw
        }
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        WriteLog($"[FATAL XAML] {e.Message}\n{e.Exception}");
    }

    private void OnDomainUnhandledException(object sender, System.UnhandledExceptionEventArgs e)
    {
        WriteLog($"[FATAL DOMAIN] {e.ExceptionObject}");
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        bool startInBackground = false;
        foreach (string arg in Environment.GetCommandLineArgs())
        {
            if (string.Equals(arg, "--background", StringComparison.OrdinalIgnoreCase))
            {
                startInBackground = true;
                break;
            }
        }

        WriteLog($"BlankCast starting... (background={startInBackground})");
        var window = new MainWindow(startInBackground);
        _mainWindow = window;
        if (!window.StartHiddenInTray)
        {
            _mainWindow.Activate();
        }
    }
}
