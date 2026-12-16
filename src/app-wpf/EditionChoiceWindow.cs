using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Elka.VoiceMeeterFxHost.App;

// This dialog runs before App.Run, so the second edition never creates a
// main window, registers a tray icon or opens a VoiceMeeter callback.
internal sealed class EditionChoiceWindow : Window
{
    private readonly StackPanel _body = new() { Margin = new Thickness(22) };
    private readonly TextBlock _message;
    private HostEdition? _choice;
    private static bool _handlingLegacyLaunch;

    private EditionChoiceWindow(string heading, string message)
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Themes/ElkaTheme.xaml", UriKind.Absolute)
        });
        Title = "Elka FX Host";
        Width = 488;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = (System.Windows.Media.Brush)FindResource("WindowBackgroundBrush");
        _body.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold,
            FontSize = 19, TextWrapping = TextWrapping.Wrap });
        _message = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap,
            FontSize = 14, Margin = new Thickness(0, 10, 0, 20) };
        _body.Children.Add(_message);
        Content = _body;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private static string NameOf(HostEdition edition) =>
        edition == HostEdition.Reworked ? "FX Host for Reworked" : "FX Host";

    internal static EditionChoiceWindow Create(HostEdition running)
    {
        var dialog = new EditionChoiceWindow("Which FX Host do you want to run?",
            $"{NameOf(running)} is running. You cannot run both editions at the same time. " +
            "Switching saves the current setup and briefly interrupts FX processing.");
        var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 };
        foreach (var edition in new[] { HostEdition.Standard, HostEdition.Reworked })
        {
            var button = new Button { Content = NameOf(edition), IsDefault = edition == running,
                Style = (Style)dialog.FindResource(edition == HostEdition.Standard ? "RouteButton" : "VstButton"),
                Margin = new Thickness(edition == HostEdition.Standard ? 0 : 5, 0, edition == HostEdition.Standard ? 5 : 0, 0) };
            button.Click += (_, _) => { dialog._choice = edition; dialog.Close(); };
            row.Children.Add(button);
        }
        dialog._body.Children.Add(row);
        return dialog;
    }

    internal static HostEdition? Choose(HostEdition running)
    {
        var dialog = Create(running);
        dialog.ShowDialog();
        return dialog._choice;
    }

    internal static void WaitForSwitch(bool automatic, Func<bool> tryEnter)
    {
        if (tryEnter()) return;
        var dialog = new EditionChoiceWindow(automatic ? "Switching FX Host editions" : "Close FX Host to continue",
            automatic ? "Waiting for the current edition to save and release VoiceMeeter..." :
            "This older FX Host needs to be closed manually. Right-click its tray icon and choose Shutdown. " +
            "FX Host for Reworked will start automatically when it closes.");
        var close = new Button { Content = "Cancel launch", HorizontalAlignment = HorizontalAlignment.Right };
        close.Click += (_, _) => dialog.Close();
        dialog._body.Children.Add(close);
        var clock = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) =>
        {
            if (tryEnter()) dialog.Close();
            else if (automatic && clock.Elapsed >= TimeSpan.FromSeconds(30))
            {
                timer.Stop();
                dialog._message.Text = "The running edition has not closed. No second host was started. " +
                    "Check its tray menu and try again after it shuts down.";
                close.Content = "Close";
            }
        };
        timer.Start();
        try { dialog.ShowDialog(); }
        finally { timer.Stop(); }
    }

    // Old standard launchers signal Activate and exit without passing their
    // path. Only restart an installed copy, never a path supplied by the sender.
    internal static void HandleLegacyLaunch(Action activate, Action shutdown)
    {
        if (_handlingLegacyLaunch) return;
        _handlingLegacyLaunch = true;
        try
        {
            var choice = Choose(HostEdition.Reworked);
            if (choice == HostEdition.Reworked) activate();
            if (choice != HostEdition.Standard) return;
            using var key = Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\{35D7677D-46D7-46E7-A5B4-C54D3E442F55}_is1");
            var install = key?.GetValue("InstallLocation") as string;
            if (string.IsNullOrWhiteSpace(install))
                install = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "ElkaSoft", "VoiceMeeter FX Host");
            var exe = Path.Combine(install, "Elka.VoiceMeeterFxHost.App.exe");
            if (!File.Exists(exe))
            {
                MessageBox.Show("The installed FX Host was not found. Choose Shutdown in the Reworked tray menu, " +
                    "then start your copy of FX Host.", "Elka FX Host");
                return;
            }
            using var child = Process.Start(ApplicationRestart.CreateStartInfo(exe, Environment.ProcessId));
            if (child != null) shutdown();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show("Could not launch FX Host. Reworked is still running.\n\n" + ex.Message, "Elka FX Host");
        }
        finally { _handlingLegacyLaunch = false; }
    }
}
