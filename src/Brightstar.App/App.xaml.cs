using System.Windows;
using Brightstar.Core.Diagnostics;

namespace Brightstar.App;

public partial class App : Application
{
    private BrightstarRuntime? _runtime;
    private bool _shuttingDown;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        AppLog.Initialize();

        DispatcherUnhandledException += (_, args) =>
        {
            AppLog.Error("Unbehandelte UI-Ausnahme", args.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            AppLog.Error("Unbehandelte Ausnahme", args.ExceptionObject as Exception);
        };

        var options = StartupOptions.Parse(e.Args);

        try
        {
            _runtime = new BrightstarRuntime(Dispatcher);
            _runtime.ExitRequested += OnExitRequested;
            _runtime.Start(options);
        }
        catch (Exception ex)
        {
            AppLog.Error("Start fehlgeschlagen", ex);
            MessageBox.Show(
                "Brightstar konnte nicht gestartet werden.\n\n" + ex.Message,
                "Brightstar",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnExitRequested()
    {
        if (_shuttingDown) return;
        _shuttingDown = true;

        _runtime?.Dispose();
        Shutdown(0);
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        _runtime?.Dispose();
        base.OnSessionEnding(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _runtime?.Dispose();
        base.OnExit(e);
    }
}
