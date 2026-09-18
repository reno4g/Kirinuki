using Kirinuki.Shell;
using Velopack;

namespace Kirinuki;

public static class Program
{
    [STAThread]
    public static void Main()
    {
        // Must run first: handles installer/uninstaller hooks and exits in those cases.
        VelopackApp.Build().Run();

        using var instance = SingleInstance.TryAcquire();
        if (instance is null) return;

        Log.Info($"start {typeof(Program).Assembly.GetName().Version}");
        var app = new App();
        app.InitializeComponent();
        app.Start(instance);
        app.Run();
    }
}
