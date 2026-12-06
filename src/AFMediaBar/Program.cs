using AFMediaBar.Classes.Services;

namespace AFMediaBar;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        bool interactive = !args.Contains(StartupRegistrationPolicy.BackgroundArgument, StringComparer.OrdinalIgnoreCase);
        using var instance = SingleInstanceActivation.StartOrNotify(interactive);
        if (instance is null)
            return 0;

        var app = new App { InstanceActivation = instance };
        app.InitializeComponent();
        return app.Run();
    }
}
