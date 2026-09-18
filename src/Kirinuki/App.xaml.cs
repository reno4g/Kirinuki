using System.Windows;
using System.Windows.Threading;
using Kirinuki.Shell;

namespace Kirinuki;

public partial class App : Application
{
    private AppController? _controller;

    internal void Start(SingleInstance instance)
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Error("unhandled exception", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Error("unobserved task exception", e.Exception);
            e.SetObserved();
        };

        _controller = new AppController(this);
        instance.Listen(() => Dispatcher.BeginInvoke(() => _controller.ShowMainWindow()));
        _controller.Start();
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("unhandled UI exception", e.Exception);
        _controller?.NotifyError("エラーが発生しました", $"{e.Exception.Message}\n詳細はログを確認してください。");
        e.Handled = true;
    }
}
