using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Elka.VoiceMeeterFxHost.App;

public partial class MainWindow
{
    private RemoteSettings? _remoteSettings;
    private RemoteController? _remote;
    private string? _remoteProblem;

    private void StartRemote()
    {
        try
        {
            _remoteSettings = new RemoteSettings(AppDataPaths.LocalRoot);
            if (_remoteSettings.Options.Enabled) ConfigureRemote(_remoteSettings.Options);
        }
        catch (Exception e)
        {
            _remoteProblem = e.Message;
            AppendLog($"Remote API disabled: {_remoteProblem}");
        }
    }

    private void ConfigureRemote(RemoteOptions options)
    {
        var settings = _remoteSettings!;
        _remote?.Dispose();
        _remote = null;
        _remoteProblem = null;
        try
        {
            if (options.Enabled) _remote = new RemoteController(this, settings, options);
            if (settings.Options != options) settings.Configure(options);
        }
        catch (Exception e)
        {
            _remote?.Dispose();
            _remote = null;
            _remoteProblem = e.Message;
            throw;
        }
    }

    private void ShowRemoteSettings(Window owner)
    {
        if (_remoteSettings is not { } config)
        {
            MessageBox.Show(owner, _remoteProblem ?? "Remote API unavailable.", "Remote API");
            return;
        }
        var options = config.Options;
        var panel = new StackPanel { Margin = new Thickness(16) };
        var dialog = new Window
        {
            Owner = owner, Title = "FX Host Remote", Width = 490, MaxHeight = SystemParameters.WorkArea.Height,
            SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = ThemeBrushOr("PanelBrush", "#1A2025"),
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = panel }
        };
        T Add<T>(T control) where T : FrameworkElement
        {
            control.Margin = new Thickness(0, 3, 0, 4);
            panel.Children.Add(control);
            return control;
        }
        TextBlock Label(string text) => Add(new TextBlock { Text = text, Style = (Style)FindResource("MutedText"),
            TextWrapping = TextWrapping.Wrap });
        Button Toggle(string name, bool on, Action<bool> set)
        {
            var b = Add(CreateSaveManagerToggleButton(name, on));
            b.Click += (_, _) => { on = !on; set(on); ApplySaveManagerToggleState(b, on); };
            return b;
        }
        Toggle("Enable Remote API", options.Enabled, value => options = options with { Enabled = value });
        Label("Allowed network interface");
        var adapters = Add(new ComboBox { ItemsSource = RemoteAdapter.Available().ToArray() });
        adapters.SelectedItem = adapters.Items.OfType<RemoteAdapter>().FirstOrDefault(a => a.Address.ToString() == options.Address);
        var ports = Add(new System.Windows.Controls.Primitives.UniformGrid { Columns = 2 });
        TextBox Port(string title, int value)
        {
            var column = new StackPanel { Margin = new Thickness(0, 0, 6, 0) };
            column.Children.Add(new TextBlock { Text = title, Style = (Style)FindResource("MutedText") });
            var box = new TextBox { Text = value.ToString(), MaxLength = 5 };
            column.Children.Add(box);
            ports.Children.Add(column);
            return box;
        }
        var discovery = Port("Discovery (UDP)", options.DiscoveryPort);
        var control = Port("Control (TLS)", options.ControlPort);
        var editors = Toggle("Remote graphical editors", options.Editors, value => options = options with { Editors = value });
        editors.IsEnabled = RemoteController.EditorAvailable;
        var offscreen = Toggle("Hide remote editors on PC", options.OffscreenEditors,
            value => options = options with { OffscreenEditors = value });
        offscreen.IsEnabled = editors.IsEnabled;
        offscreen.ToolTip = "Affects newly opened editors only. Turn off for plugins that require a visible window.";
        Label("Maximum simultaneous editors");
        var maximum = Add(new ComboBox { ItemsSource = Enumerable.Range(1, 8), SelectedItem = options.MaxEditors,
            IsEnabled = editors.IsEnabled });
        var apply = Add(CreateSaveManagerButton("Apply"));
        var status = Label("");
        Label("TLS certificate SHA-256");
        var fingerprint = Add(new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap });
        var pair = Add(CreateSaveManagerButton("Pair device (2 minutes)"));
        var code = Add(new TextBox { IsReadOnly = true, Visibility = Visibility.Collapsed });
        Label("Paired devices");
        var devices = Add(new ComboBox());
        var askFirst = Add(CreateSaveManagerToggleButton("Ask before opening editors", false));
        askFirst.ToolTip = "Off: the selected paired device can open and control editors without another prompt.";
        void ShowApproval()
        {
            askFirst.IsEnabled = devices.SelectedItem is RemoteDevice;
            ApplySaveManagerToggleState(askFirst, devices.SelectedItem is RemoteDevice { AskBeforeEditor: true });
        }
        devices.SelectionChanged += (_, _) => ShowApproval();
        var revoke = Add(CreateSaveManagerButton("Revoke selected device"));
        var expiry = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        void CancelCode()
        {
            expiry.Stop();
            config.StopPairing();
            code.Clear();
            code.Visibility = Visibility.Collapsed;
        }
        void Refresh()
        {
            CancelCode();
            string? selected = (devices.SelectedItem as RemoteDevice)?.Id;
            devices.ItemsSource = config.Devices;
            devices.SelectedItem = config.Devices.FirstOrDefault(d => d.Id == selected) ?? config.Devices.LastOrDefault();
            ShowApproval();
            revoke.IsEnabled = devices.Items.Count > 0;
            fingerprint.Text = _remote?.Server.Fingerprint ?? "";
            pair.IsEnabled = _remote != null && devices.Items.Count < 32;
            status.Text = _remoteProblem ?? (_remote == null ? "Off" :
                $"Listening on {config.Options.Address} / UDP {config.Options.DiscoveryPort} / TLS {config.Options.ControlPort}");
        }
        expiry.Tick += (_, _) => CancelCode();
        askFirst.Click += (_, _) =>
        {
            if (devices.SelectedItem is not RemoteDevice device) return;
            try
            {
                config.SetEditorApproval(device.Id, !device.AskBeforeEditor);
                if (!device.AskBeforeEditor) _remote?.StopSharing(device.Id);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { status.Text = e.Message; }
        };
        pair.Click += (_, _) =>
        {
            CancelCode();
            code.Text = config.StartPairing();
            code.Visibility = Visibility.Visible;
            expiry.Start();
        };
        revoke.Click += (_, _) =>
        {
            if (devices.SelectedItem is not RemoteDevice device) return;
            try { config.Revoke(device.Id); }
            catch (IOException e) { status.Text = e.Message; }
            catch (UnauthorizedAccessException e) { status.Text = e.Message; }
        };
        apply.Click += (_, _) =>
        {
            if (options.Enabled)
            {
                if (adapters.SelectedItem is not RemoteAdapter adapter ||
                    !int.TryParse(discovery.Text, out var udp) || udp is < 1024 or > 65535 ||
                    !int.TryParse(control.Text, out var tcp) || tcp is < 1024 or > 65535 || maximum.SelectedItem is not int count)
                {
                    status.Text = "Select an interface and ports between 1024 and 65535.";
                    return;
                }
                options = options with { Address = adapter.Address.ToString(), ControlPort = tcp,
                    DiscoveryPort = udp, MaxEditors = count, Editors = editors.IsEnabled && options.Editors };
            }
            try { ConfigureRemote(options); }
            catch (Exception e) { AppendLog("Remote API disabled: " + e.Message); }
            Refresh();
        };
        void Changed() => Dispatcher.BeginInvoke(Refresh);
        config.Changed += Changed;
        dialog.Closed += (_, _) => { config.Changed -= Changed; CancelCode(); };
        Refresh();
        dialog.ShowDialog();
    }
}
