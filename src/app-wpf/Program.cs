namespace Elka.VoiceMeeterFxHost.App;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        StartupCrashLogger.InstallProcessHandlers();

        try
        {
            if (PluginProbeCli.IsProbeCommand(args))
            {
                return PluginProbeCli.Run(args);
            }

            if (!ApplicationRestart.WaitForPreviousProcess(args))
                return -1;

#if FXHOST_REWORKED
            const HostEdition edition = HostEdition.Reworked;
#else
            const HostEdition edition = HostEdition.Standard;
#endif
            using var singleInstance = SingleInstanceCoordinator.Acquire(edition,
                EditionChoiceWindow.Choose, EditionChoiceWindow.WaitForSwitch);
            if (singleInstance == null) return 0;

            StartupTrayOptions.Configure(args);
            PluginWorkerLocator.ConfigureForCurrentProcess();

            var app = new App
            {
                HostReady = window => singleInstance.StartListening(window.Dispatcher, window.ActivateFromSecondInstance,
                    window.ShutdownFromTray, () => EditionChoiceWindow.HandleLegacyLaunch(window.ActivateFromSecondInstance,
                        window.ShutdownFromTray))
            };
            app.InitializeComponent();
            return app.Run();
        }
        catch (Exception ex)
        {
            StartupCrashLogger.Write(ex);
            StartupCrashLogger.ShowStartupError(ex);
            return -1;
        }
    }
}

internal static class StartupTrayOptions
{
    private static readonly string[] HiddenTrayArguments =
    [
        "--tray",
        "--hidden",
        "--start-tray",
        "/tray",
        "/hidden",
        "/start-tray"
    ];

    public static bool StartHiddenToTray { get; private set; }

    public static string? MatchedArgument { get; private set; }

    public static void Configure(string[] args)
    {
        StartHiddenToTray = false;
        MatchedArgument = null;

        foreach (var arg in args)
        {
            if (HiddenTrayArguments.Any(flag => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase)))
            {
                StartHiddenToTray = true;
                MatchedArgument = arg;
                return;
            }
        }
    }
}
