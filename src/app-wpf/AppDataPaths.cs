using System.IO;

namespace Elka.VoiceMeeterFxHost.App;

internal static class AppDataPaths
{
    private const string CompanyFolder = "ElkaSoft";
#if FXHOST_REWORKED
    private const string AppFolder = "VoiceMeeterFxHost-Reworked";
#else
    private const string AppFolder = "VoiceMeeterFxHost";
#endif

    public static string RoamingRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        CompanyFolder,
        AppFolder);

    public static string LocalRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        CompanyFolder,
        AppFolder);

    public static string LegacyLocalRoot => Path.Combine(
#if FXHOST_REWORKED
        // The settings store imports this file only when its own file does not exist.
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        CompanyFolder, "VoiceMeeterFxHost");
#else
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ElkaVoiceMeeterFxHost");
#endif
}
