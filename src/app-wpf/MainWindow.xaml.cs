using System.Globalization;
using System.Text;
using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace Elka.VoiceMeeterFxHost.App;

public partial class MainWindow : Window
{
    private const string DonationUrl = "https://ko-fi.com/msffixit";
    private readonly Dictionary<string, EndpointChannelSettings> _settingsByEndpoint = [];
    private readonly NativeEngineClient _engine = new();
    private readonly DispatcherTimer _saveTimer;
    private readonly DispatcherTimer _statusTimer;
    private readonly AudioThreadPriorityDiagnostics _audioThreadPriorityDiagnostics = new(RuntimeLog.Write);
    private readonly DispatcherTimer _channelApplyTimer;
    private readonly DispatcherTimer _pluginScanTimer;
    private DispatcherTimer? _startupDelayTimer;
    private VbanTextListener? _vbanTextListener;
    private VfxCommandsWindow? _vfxCommandsWindow;
    private PluginScanProgressWindow? _pluginScanWindow;
    private FxHostSettings _settings = new();
    private VoicemeeterKind _kind = VoicemeeterKind.Potato;
    private bool _voicemeeterKindDetectedFromApi;
    private VoicemeeterKind _workspaceSourceKind = VoicemeeterKind.Unknown;
    private bool _restoredSavedEditionWorkspace;
    private bool _normalizedEndpointLayout;
    private CallbackMode _selectedMode = CallbackMode.Input;
    private IoEndpoint? _selectedEndpoint;
    private EndpointChannelSettings? _selectedChannelSettings;
    private bool _loading;
    private Point _lastCanvasClick = new(430, 120);
    private readonly Dictionary<string, Point> _pinPositions = [];
    private CanvasPinInfo? _wireDragStart;
    private Path? _wirePreview;
    private WorkspaceView _workspaceView = WorkspaceView.Vst;
    private readonly Dictionary<string, Point> _crossRoutePinPositions = [];
    private readonly HashSet<string> _pendingChannelApplyKeys = [];
    private readonly Dictionary<int, List<FrameworkElement>> _nodeVisualElements = [];
    private readonly Dictionary<string, List<FrameworkElement>> _groupVisualElements = [];
    private readonly HashSet<DependencyObject> _pendingStableScrollHosts = [];
    private readonly Dictionary<FrameworkElement, Point> _dragElementOrigins = [];
    private readonly Dictionary<string, List<FrameworkElement>> _endpointVisualElements = [];
    private readonly Dictionary<string, Path> _canvasConnectionPaths = [];
    private CrossRoutePinInfo? _crossRouteDragStart;
    private Path? _crossRoutePreview;
    private string? _selectedCanvasConnectionKey;
    private readonly HashSet<int> _pluginNodesPendingSavedDataApply = [];
    private string? _selectedCrossRouteConnectionKey;
    private string? _selectedDirectChannelRouteKey;
    private int _expandedCrossRouteBusIndex = -1;
    private int _selectedCrossRouteBusIndex = -1;
    private bool? _lastSelectedPatchBypassState;
    private bool _updatingInsertAsioControls;
    private bool _insertAsioFormatRestartInProgress;
    private DateTimeOffset _lastInsertAsioPatchStateSyncAt;
    private string? _draggingEndpointKey;
    private CallbackMode _draggingEndpointMode = CallbackMode.None;
    private IoEndpoint? _draggingEndpoint;
    private Point _endpointDragStartPoint;
    private double _endpointDragStartOffset;
    private bool _endpointDragMoved;
    private int? _selectedPluginNodeSlot;
    private string? _selectedPluginGroupId;
    private bool _updatingChannelToggle;
    private CallbackMode _vstCanvasMode = CallbackMode.Input;
    private VstInputCanvasRouteView _vstInputCanvasRouteView = VstInputCanvasRouteView.InputReturn;
    private readonly DispatcherTimer _pluginRestoreTimer;
    private bool _savedPluginNodesRestored;
    private int _savedPluginRestoreAttempts;
    private Point _pluginListDragStartPoint;
    private PluginChoice? _pluginListDragChoice;
    private QuickGroupEndpoint? _quickGroupSourceEndpoint;
    private QuickGroupEndpoint? _quickGroupDestinationEndpoint;
    private readonly List<QuickGroupEndpoint> _quickConnectSourceEndpoints = [];
    private readonly List<QuickGroupEndpoint> _quickConnectDestinationEndpoints = [];
    private readonly List<int> _quickGroupNodeSlots = [];
    private readonly List<string> _quickGroupIds = [];
    private readonly List<PluginChoice> _quickGroupPluginChoices = [];
    private PluginStateCaptureSummary _lastPluginStateCapture;
    private bool _pluginScanInProgress;
    private string _pluginScanLabel = string.Empty;
    private int _pluginScanLastLogSecond;
    private DateTimeOffset _pluginScanStartedAt;
    private bool _pluginNodeLoadInProgress;
    private string _pluginNodeLoadName = string.Empty;
    private DateTimeOffset _pluginNodeLoadStartedAt;
    private bool _startupEngineDelayActive;
    private DateTimeOffset _startupEngineDelayEndsAt;
    private bool _realtimeCallbackMonitorInitialized;
    private ulong _lastRealtimeCallbackBufferCount;
    private int _lastRealtimeCallbackSampleRate;
    private int _lastRealtimeCallbackBlockSize;
    private DateTimeOffset _lastRealtimeCallbackActivityAt;
    private DateTimeOffset _lastRealtimeFormatChangeAt;
    private DateTimeOffset _lastRealtimeCallbackRearmAt;
    private DateTimeOffset _lastRealtimeFormatRecoveryAt;
    private DateTimeOffset _lastVoicemeeterParameterRefreshAt;
    private int _realtimeCallbackRecoveryAttempts;
    private bool _pendingRealtimeFormatRecovery;
    private TrayController? _trayController;
    private readonly ShutdownWatchdog _shutdownWatchdog = ShutdownWatchdog.Create();
    private WindowState _windowStateBeforeTray = WindowState.Normal;

    internal bool ShouldStartHiddenToTray { get; private set; }
    private bool _isShuttingDown;
    private bool _trayCloseHintShown;
    private HwndSource? _windowMessageSource;
    private IntPtr _voicemeeterCommandWindow;
    private readonly VoicemeeterButtonRegistration _voicemeeterButtonRegistration = new();
    private bool _voicemeeterCustomButtonRemovalStarted;
    private bool _voicemeeterCustomButtonUnavailable;
    private string _lastVoicemeeterCustomButtonFailure = string.Empty;

    private const double MinimumVisibleWindowWidth = 160.0;
    private const double MinimumVisibleWindowHeight = 48.0;

    private static readonly bool InsertAsioPatchControlEnabled = true;
    private const string InsertAsioPatchDisabledMessage = "ASIO Patch is disabled in this build.";
    private const int VoicemeeterCustomButtonIndex = 0;
    private const int VoicemeeterCustomButtonPushType = 1;
    private const int DefaultVbanControlPort = 6981;
    private const string DefaultVbanControlStreamName = "Command1";
    private const string PluginChoiceDragFormat = "ElkaVoiceMeeterFxHost.PluginChoice";
    private const string PinEndpointSource = "endpoint-source";
    private const string PinEndpointDestination = "endpoint-destination";
    private const string PinNodeInput = "node-input";
    private const string PinNodeOutput = "node-output";
    private const string PinGroupInput = "group-input";
    private const string PinGroupOutput = "group-output";
    private const string ConnectionEndpointToNode = "endpoint-to-node";
    private const string ConnectionNodeToEndpoint = "node-to-endpoint";
    private const string ConnectionNodeToNode = "node-to-node";
    private const string ConnectionEndpointToEndpoint = "endpoint-to-endpoint";
    private const string ConnectionGroupInputToNode = "group-input-to-node";
    private const string ConnectionNodeToGroupOutput = "node-to-group-output";
    private const string ConnectionEndpointToGroupInput = "endpoint-to-group-input";
    private const string ConnectionGroupOutputToEndpoint = "group-output-to-endpoint";
    private const string ConnectionNodeToGroupInput = "node-to-group-input";
    private const string ConnectionGroupOutputToNode = "group-output-to-node";
    private const string ConnectionGroupOutputToGroupInput = "group-output-to-group-input";
    private const int GroupSidechainPinBase = 100;
    private readonly RoutingCanvasViewport _vstCanvasViewport = new();
    private bool _canvasRebuildAfterDrag;
    private const double VstCanvasWallMargin = 24.0;
    private const double VstEndpointStackTop = 57.0;
    private const double VstEndpointCardWidth = 112.0;
    private const double VstNodeWidth = 108.0;
    private const double VstGroupWidth = VstNodeWidth;
    private const double VstCardPinInset = 12.0;
    private const double VstCardPinTopOffset = 38.0;
    private const double VstCardPinRowSpacing = 13.0;
    private const double VstPluginCardVerticalTrim = 3.0;
    private const double VstPinLabelOffset = 8.0;
    private const double VstPinLabelWidth = 16.0;
    private const double VstPinTextTopOffset = 7.0;
    private const double EndpointPinLabelOffset = 10.0;
    private const double EndpointPinLabelWidth = 8.0;
    private const double EndpointMeterLabelGap = 0.0;
    private const double EndpointMeterOuterInset = 8.0;
    private const int CollapsedVisiblePinCount = 2;
    private const int MaxPluginInstanceIds = 200;
    private const int MaxSavedPluginRestoreAttempts = 80;
    private const double DragPreviewXCorrection = 0.0;
    private static readonly TimeSpan RealtimeCallbackStaleThreshold = TimeSpan.FromSeconds(4);
    private static readonly TimeSpan RealtimeCallbackFormatSettleTime = TimeSpan.FromSeconds(1.25);
    private static readonly TimeSpan RealtimeCallbackRearmCooldown = TimeSpan.FromSeconds(1.5);
    private static readonly TimeSpan RealtimeCallbackRecoverySlowCooldown = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan VoicemeeterParameterRefreshInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan InsertAsioPatchStateSyncInterval = TimeSpan.FromSeconds(1);
    private static readonly RouteHueChoice[] RouteHueChoices =
    [
        new("Blue", "blue", "#4AA3FF", "#10243A"),
        new("Cyan", "cyan", "#22A6B3", "#102E33"),
        new("Amber", "amber", "#E2B84A", "#332A12"),
        new("Magenta", "magenta", "#D879FF", "#2D1738"),
        new("Red", "red", "#E15F5F", "#331817"),
        new("Green", "green", "#55C27A", "#14392F")
    ];

    private sealed record PluginFolderListItem(string Path, bool IsDefault)
    {
        public bool ScanEnabled { get; set; } = true;
        public string Label => IsDefault ? $"{Path}  (default)" : Path;

        public override string ToString()
        {
            return Label;
        }
    }

    private enum WorkspaceView
    {
        Channels,
        Vst
    }

    private enum VstInputCanvasRouteView
    {
        InputReturn,
        DirectOutput
    }

    private readonly record struct PluginStateCaptureSummary(
        int Captured,
        int Failed,
        long Characters,
        long PresetCharacters,
        long ParameterCharacters,
        int LooseCaptured,
        int LooseTotal);

    private readonly record struct PluginDisplayNameParts(string Product, string Suffix);

    public MainWindow()
    {
        NativeEngineClient.BeginSandboxLoad = choice => PluginProbeGuard.ShouldShowSandboxLoadProgress(choice, true)
            ? new SandboxLoadProgress() : null;
        InitializeComponent();
#if FXHOST_REWORKED
        Title = ProductTitle.Text = "Elka FX Host for Reworked";
#endif
        InitializeTrayIcon();

        _saveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(350)
        };
        _saveTimer.Tick += SaveTimer_Tick;

        _statusTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _statusTimer.Tick += (_, _) => UpdateLiveStatusText();

        _channelApplyTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(30)
        };
        _channelApplyTimer.Tick += (_, _) => ApplyQueuedChannelChanges();
        _pluginRestoreTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _pluginRestoreTimer.Tick += (_, _) => RestoreSavedPluginNodesWhenReady();
        _pluginScanTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _pluginScanTimer.Tick += (_, _) => UpdatePluginScanProgress(writeHeartbeat: true);
        VbanEnableCheckBox.Checked += VbanControl_Changed;
        VbanEnableCheckBox.Unchecked += VbanControl_Changed;
        VbanLocalOnlyCheckBox.Checked += VbanControl_Changed;
        VbanLocalOnlyCheckBox.Unchecked += VbanControl_Changed;
        VbanPortTextBox.LostFocus += VbanControl_LostFocus;
        VbanStreamTextBox.LostFocus += VbanControl_LostFocus;
        VbanPortTextBox.KeyDown += VbanControl_KeyDown;
        VbanStreamTextBox.KeyDown += VbanControl_KeyDown;
        PreviewKeyDown += MainWindow_PreviewKeyDown;
        PluginSearchTextBox.KeyDown += PluginSearchTextBox_KeyDown;
        PluginListBox.PreviewMouseLeftButtonDown += PluginListBox_PreviewMouseLeftButtonDown;
        PluginListBox.PreviewMouseDoubleClick += PluginListBox_PreviewMouseDoubleClick;
        PluginListBox.MouseMove += PluginListBox_MouseMove;
        RoutingCanvas.AllowDrop = true;
        RoutingCanvas.DragOver += RoutingCanvas_DragOver;
        RoutingCanvas.Drop += RoutingCanvas_Drop;
        VstWorkspaceView.SizeChanged += (_, _) =>
        {
            if (_workspaceView == WorkspaceView.Vst)
            {
                if (InitializeVstCanvasLayoutWidth())
                    RebuildRoutingCanvas();
                else
                    UpdateVstCanvasSize();
            }
        };

        LoadSettings();
        InitializeCanvasHistory();
        ApplyHostProcessPriority();
        ApplySavedWindowPlacement();
        ShouldStartHiddenToTray = StartupTrayOptions.StartHiddenToTray || _settings.StartToTray;
        if (ShouldStartHiddenToTray)
        {
            ShowInTaskbar = false;
        }

        if (!InsertAsioPatchControlEnabled)
        {
            _settings.InsertAsioAutoStart = false;
            _settings.InsertAsioEndpointKeys?.Clear();
        }
        var startupDelaySeconds = ConfiguredStartupDelaySeconds();
        _startupEngineDelayActive = startupDelaySeconds > 0;

        DetectStartupInsertAsioDriver();
        BuildInsertAsioEndpointToggles();
        SetInsertAsioAutoStartCheckBox(_settings.InsertAsioAutoStart);
        ApplyInsertAsioPatchAvailability();
        InsertAsioStatusTextBlock.Text = InsertAsioPatchControlEnabled ? _engine.InsertAsioStatus() : InsertAsioPatchDisabledMessage;
        UpdatePluginFormatButtons();
        PopulatePluginList();
        SelectMode(_selectedMode);
        SelectWorkspaceView(WorkspaceView.Vst);
        ApplyVbanControlSettingsFromUi(showErrors: false);
        AppendLog("Ready.");
        AppendLog(_voicemeeterKindDetectedFromApi
            ? $"Detected running {VoicemeeterKindInfo.DisplayName(_kind)} from the VoiceMeeter Remote API."
            : $"VoiceMeeter edition was not available from the Remote API; using saved {VoicemeeterKindInfo.DisplayName(_kind)} layout.");
        if (_workspaceSourceKind != VoicemeeterKind.Unknown && _workspaceSourceKind != _kind)
        {
            var action = _restoredSavedEditionWorkspace ? "Restored its saved workspace." : "Started a new workspace.";
            AppendLog(
                $"VoiceMeeter edition changed from {VoicemeeterKindInfo.DisplayName(_workspaceSourceKind)} to " +
                $"{VoicemeeterKindInfo.DisplayName(_kind)}. {action} The previous workspace remains stored and inactive.");
        }
        if (_normalizedEndpointLayout)
        {
            AppendLog("Reset overlapping endpoint positions to the default ordered layout.");
        }
        AppendLog($"Runtime log: {RuntimeLog.LogPath}");
        if (ShouldStartHiddenToTray)
        {
            AppendLog(StartupTrayOptions.StartHiddenToTray
                ? $"Started hidden to tray from {StartupTrayOptions.MatchedArgument}."
                : "Started hidden to tray from saved Start Tray setting.");
        }
        UpdateLiveStatusText();
        _statusTimer.Start();
        InitializeDspPerformance();
        InitializePluginFailureMonitor();
        InitializeEndpointMeters();
        StartStartupAudioEngineAfterConfiguredDelay(startupDelaySeconds);
        StartPluginStateAutosave();
#if FXHOST_REWORKED
        StartReworked();
#else
        _ = CheckStartupUpdatesAsync();
#endif
        if (_settings.FloatingPanel.Visible)
            Dispatcher.BeginInvoke(new Action(ShowFloatingPluginPanel));
    }

    private void InitializeTrayIcon()
    {
        _trayController ??= new TrayController(
            () => PostTrayAction(RestoreFromTray),
            () => PostTrayAction(ToggleFloatingPluginPanel),
            RequestShutdownFromTray,
            toggle: () => PostTrayAction(ToggleFxHostWindow));
    }

    private void PostTrayAction(Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        Dispatcher.BeginInvoke(new Action(() => { if (!_isShuttingDown) action(); }));
    }

    private void RequestShutdownFromTray()
    {
        // Arm on the independent tray thread BEFORE asking the main dispatcher.
        _shutdownWatchdog.Arm();
        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            Dispatcher.BeginInvoke(new Action(ShutdownFromTray), DispatcherPriority.Send);
    }

    private int ConfiguredStartupDelaySeconds()
    {
        return _settings.StartupDelayEnabled
            ? SanitizeStartupDelaySeconds(_settings.StartupDelaySeconds)
            : 0;
    }

    private void StartStartupAudioEngineAfterConfiguredDelay(int delaySeconds)
    {
        delaySeconds = Math.Clamp(delaySeconds, 0, 60);
        if (delaySeconds <= 0)
        {
            StartStartupAudioEngine();
            return;
        }

        _startupEngineDelayActive = true;
        _startupEngineDelayEndsAt = DateTimeOffset.Now.AddSeconds(delaySeconds);
        _engine.ForceDisconnectRealtimeCallback();
        AppendLog($"Startup delay enabled: waiting {delaySeconds}s before starting the audio engine.");

        _startupDelayTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(delaySeconds)
        };
        _startupDelayTimer.Tick += (_, _) =>
        {
            _startupDelayTimer?.Stop();
            _startupDelayTimer = null;
            StartStartupAudioEngine();
        };
        _startupDelayTimer.Start();
        UpdateLiveStatusText();
    }

    private void StartStartupAudioEngine()
    {
        _startupDelayTimer?.Stop();
        _startupDelayTimer = null;
        _startupEngineDelayActive = false;

        QueueSavedPluginNodeRestore();
        RefreshEngineCallbackMode();
        AppendLog(_engine.StatusText);
        UpdateLiveStatusText();

        if (InsertAsioPatchControlEnabled && _settings.InsertAsioAutoStart)
        {
            Dispatcher.BeginInvoke(
                new Action(() => StartInsertAsioFromUi(rememberRunning: true)),
                DispatcherPriority.ApplicationIdle);
        }
    }

    private void ApplyInsertAsioPatchAvailability()
    {
        if (InsertAsioPatchControlEnabled)
        {
            return;
        }

        AsioPatchToggleButton.Content = "ASIO Patch (parked)";
        AsioPatchToggleButton.IsEnabled = false;
        AsioPatchToggleButton.ToolTip = InsertAsioPatchDisabledMessage;
        AsioPatchContentGrid.Visibility = Visibility.Collapsed;
        InsertAsioAutoStartCheckBox.IsEnabled = false;
        InsertAsioEndpointTogglesPanel.IsEnabled = false;
    }

    private void HideToTray(bool showHint = true)
    {
        CaptureWindowPlacement();
        _windowStateBeforeTray = _settings.MainWindowMaximized ? WindowState.Maximized : WindowState.Normal;
        QueueSave();
        ShowInTaskbar = false;
        Hide();

        if (showHint && !_trayCloseHintShown)
        {
            _trayController?.ShowCloseHint();
            _trayCloseHintShown = true;
        }
    }

    private void RestoreFromTray()
    {
        var restoreState = _windowStateBeforeTray == WindowState.Maximized
            ? WindowState.Maximized
            : WindowState.Normal;
        WindowState = WindowState.Normal;
        ClampCurrentWindowPlacementToDesktop();
        ShowInTaskbar = true;
        Show();
        WindowState = restoreState;
        Activate();
    }

    private void ApplySavedWindowPlacement()
    {
        if (!TryGetSavedWindowBounds(out var savedBounds))
        {
            return;
        }

        var bounds = ClampWindowBoundsToDesktop(savedBounds);
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
        _windowStateBeforeTray = _settings.MainWindowMaximized ? WindowState.Maximized : WindowState.Normal;
        WindowState = _windowStateBeforeTray;
    }

    private void CaptureWindowPlacement()
    {
        if (!IsLoaded)
        {
            return;
        }

        var maximized = WindowState == WindowState.Maximized ||
            (!IsVisible && _windowStateBeforeTray == WindowState.Maximized);
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, ActualWidth, ActualHeight)
            : RestoreBounds;
        if (!IsValidWindowBounds(bounds))
        {
            return;
        }

        _settings.MainWindowLeft = bounds.Left;
        _settings.MainWindowTop = bounds.Top;
        _settings.MainWindowWidth = bounds.Width;
        _settings.MainWindowHeight = bounds.Height;
        _settings.MainWindowMaximized = maximized;
    }

    private bool TryGetSavedWindowBounds(out Rect bounds)
    {
        bounds = Rect.Empty;
        if (!_settings.MainWindowLeft.HasValue ||
            !_settings.MainWindowTop.HasValue ||
            !_settings.MainWindowWidth.HasValue ||
            !_settings.MainWindowHeight.HasValue)
        {
            return false;
        }

        bounds = new Rect(
            _settings.MainWindowLeft.Value,
            _settings.MainWindowTop.Value,
            Math.Max(MinWidth, _settings.MainWindowWidth.Value),
            Math.Max(MinHeight, _settings.MainWindowHeight.Value));
        return IsValidWindowBounds(bounds);
    }

    private void ClampCurrentWindowPlacementToDesktop()
    {
        var bounds = new Rect(Left, Top, Math.Max(MinWidth, Width), Math.Max(MinHeight, Height));
        if (!IsValidWindowBounds(bounds))
        {
            return;
        }

        bounds = ClampWindowBoundsToDesktop(bounds);
        Left = bounds.Left;
        Top = bounds.Top;
        Width = bounds.Width;
        Height = bounds.Height;
    }

    private static Rect ClampWindowBoundsToDesktop(Rect bounds)
    {
        var desktop = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        if (!IsValidWindowBounds(desktop))
        {
            return bounds;
        }

        var visibleWidth = Math.Min(MinimumVisibleWindowWidth, bounds.Width);
        var visibleHeight = Math.Min(MinimumVisibleWindowHeight, bounds.Height);
        var minimumLeft = desktop.Left - bounds.Width + visibleWidth;
        var maximumLeft = desktop.Right - visibleWidth;
        var minimumTop = desktop.Top;
        var maximumTop = desktop.Bottom - visibleHeight;
        return new Rect(
            Math.Clamp(bounds.Left, minimumLeft, maximumLeft),
            Math.Clamp(bounds.Top, minimumTop, maximumTop),
            bounds.Width,
            bounds.Height);
    }

    private static bool IsValidWindowBounds(Rect bounds)
    {
        return !bounds.IsEmpty &&
            IsFinite(bounds.Left) &&
            IsFinite(bounds.Top) &&
            IsFinite(bounds.Width) &&
            IsFinite(bounds.Height) &&
            bounds.Width > 0.0 &&
            bounds.Height > 0.0;
    }

    private static bool IsFinite(double value)
    {
        return !double.IsNaN(value) && !double.IsInfinity(value);
    }

    internal void ShutdownFromTray()
    {
        _shutdownWatchdog.Arm();
        if (_isShuttingDown) return;
        _isShuttingDown = true;
        Close();
    }

    private void DisposeTrayIcon()
    {
        DisposePluginFailureMonitor();
        _trayController?.Dispose();
        _trayController = null;
    }

    private sealed class CanvasPinInfo
    {
        public string Kind { get; init; } = string.Empty;
        public CallbackMode Mode { get; init; } = CallbackMode.None;
        public int Channel { get; init; } = -1;
        public PluginNodeSnapshot? Node { get; init; }
        public PluginGroupSnapshot? Group { get; init; }
        public int Pin { get; init; } = -1;
        public Point Point { get; set; }
        public string Label { get; init; } = string.Empty;
    }

    private sealed class CrossRoutePinInfo
    {
        public bool IsSource { get; init; }
        public int SourceOffset { get; init; } = -1;
        public int SourceChannel { get; init; } = -1;
        public int BusIndex { get; init; } = -1;
        public int DestinationOffset { get; init; } = -1;
        public int DestinationChannel { get; init; } = -1;
        public Point Point { get; init; }
        public string Label { get; init; } = string.Empty;
    }

    private sealed record CrossRouteConnectionInfo(int SourceOffset, int BusIndex, int DestinationOffset, string Label);

    private sealed record RouteHueChoice(string Name, string Key, string StrokeHex, string FillHex);

    private sealed record VstGraphChannelRoute(int SourceChannel, int DestinationChannel);

    private sealed record DirectChannelRouteInfo(int SourceChannel, int DestinationChannel, string Label);

    private sealed record QuickGroupEndpoint(CallbackMode Mode, IoEndpoint Endpoint, bool OutputSide);

    private sealed record EffectiveGroupRoute(
        string Kind,
        int SourceChannel,
        int DestinationChannel,
        int SourceSlot,
        int SourcePin,
        int DestinationSlot,
        int DestinationPin);

    private void InputModeButton_Click(object sender, RoutedEventArgs e) => SelectMode(CallbackMode.Input);

    private void OutputModeButton_Click(object sender, RoutedEventArgs e) => SelectMode(CallbackMode.Output);

    private void MainModeButton_Click(object sender, RoutedEventArgs e) => SelectMode(CallbackMode.Main);

    private void ChannelsWorkspaceButton_Click(object sender, RoutedEventArgs e) => SelectWorkspaceView(WorkspaceView.Channels);

    private void VstWorkspaceButton_Click(object sender, RoutedEventArgs e) => SelectWorkspaceView(WorkspaceView.Vst);

    private void VstInputReturnButton_Click(object sender, RoutedEventArgs e)
    {
        SelectVstInputCanvasRouteView(VstInputCanvasRouteView.InputReturn);
    }

    private void VstInputDirectButton_Click(object sender, RoutedEventArgs e)
    {
        SelectVstInputCanvasRouteView(VstInputCanvasRouteView.DirectOutput);
    }

    private void VstOutputReturnButton_Click(object sender, RoutedEventArgs e)
    {
        SelectVstOutputCanvasRouteView();
    }

    private void VstRoutingToggleButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleCardContent(VstRoutingContentGrid);
    }

    private void VbanTextToggleButton_Click(object sender, RoutedEventArgs e)
    {
        ToggleCardContent(VbanTextContentGrid);
    }

    private void AsioPatchToggleButton_Click(object sender, RoutedEventArgs e)
    {
        if (!InsertAsioPatchControlEnabled)
        {
            AppendLog(InsertAsioPatchDisabledMessage);
            return;
        }

        if (AsioPatchContentGrid.Visibility != Visibility.Visible)
        {
            AsioPatchControlsGrid.IsEnabled = false;
            AsioPatchControlsGrid.Visibility = Visibility.Collapsed;
            AsioPatchWarningPanel.Visibility = Visibility.Visible;
        }
        ToggleCardContent(AsioPatchContentGrid);
    }

    private void LogHeader_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var collapse = LogTextBox.Visibility == Visibility.Visible || RouteSummaryTextBlock.Visibility == Visibility.Visible;
        RouteSummaryTextBlock.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        LogTextBox.Visibility = collapse ? Visibility.Collapsed : Visibility.Visible;
        if (!collapse)
        {
            QueueStableVerticalScrollBarStyle(LogTextBox);
        }

        e.Handled = true;
    }

    private void StableScrollHost_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is DependencyObject host)
        {
            QueueStableVerticalScrollBarStyle(host);
        }
    }

    private void StableScrollHost_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        QueueStableVerticalScrollBarStyle(e.OriginalSource as DependencyObject ?? (DependencyObject)sender);
    }

    private void QueueStableVerticalScrollBarStyle(DependencyObject host)
    {
        if (!_pendingStableScrollHosts.Add(host))
        {
            return;
        }

        Dispatcher.BeginInvoke(
            new Action(() =>
            {
                _pendingStableScrollHosts.Remove(host);
                ApplyStableVerticalScrollBarStyle(host);
            }),
            DispatcherPriority.Render);
    }

    private void ApplyStableVerticalScrollBarStyle(DependencyObject host)
    {
        if (TryFindResource("StableVerticalScrollBar") is not Style stableStyle)
        {
            return;
        }

        foreach (var scrollBar in FindVisualDescendants<ScrollBar>(host))
        {
            if (scrollBar.Orientation != Orientation.Vertical)
            {
                continue;
            }

            if (!ReferenceEquals(scrollBar.Style, stableStyle))
            {
                scrollBar.Style = stableStyle;
            }

            scrollBar.ApplyTemplate();
            if (scrollBar.Template.FindName("PART_Track", scrollBar) is Track track)
            {
                track.ViewportSize = double.NaN;
                track.Thumb.Height = 36;
                track.Thumb.MinHeight = 36;
                track.Thumb.MaxHeight = 36;
            }
        }
    }

    private static IEnumerable<T> FindVisualDescendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualDescendants<T>(child))
            {
                yield return descendant;
            }
        }
    }

    private static void ToggleCardContent(UIElement content)
    {
        content.Visibility = content.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private async void AddNodeButton_Click(object sender, RoutedEventArgs e)
    {
        await AddPluginNodeAsync(SelectedPluginChoice());
    }

    private async void PluginListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (PluginBrowserBusy)
        {
            AppendLog(BusyPluginBrowserMessage());
            return;
        }

        await AddPluginNodeAsync(SelectedPluginChoice());
    }

    private void PluginSearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading || PluginBrowserBusy)
        {
            return;
        }

        PopulatePluginList();
        QueueSave();
    }

    private async void PluginSearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        e.Handled = true;
        if (PluginBrowserBusy)
        {
            AppendLog(BusyPluginBrowserMessage());
            return;
        }

        await AddPluginNodeAsync(SelectedPluginChoice());
    }

    private void PluginFormatFilterButton_Click(object sender, RoutedEventArgs e)
    {
        if (PluginBrowserBusy)
        {
            AppendLog(BusyPluginBrowserMessage());
            return;
        }

        if (sender is not Button { Tag: string tag }
            || !Enum.TryParse<PluginFormatFilter>(tag, ignoreCase: true, out var filter))
        {
            return;
        }

        _settings.PluginFormatFilter = filter;
        UpdatePluginFormatButtons();
        PopulatePluginFolderList();
        PopulatePluginList();
        QueueSave();
    }

    private void AddPluginFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (PluginBrowserBusy)
        {
            AppendLog(BusyPluginBrowserMessage());
            return;
        }

        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Select a VST plugin folder to scan"
        };

        if (dialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            return;
        }

        AddPluginScanFolder(dialog.FolderName);
    }

    private void RemovePluginFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (PluginBrowserBusy)
        {
            AppendLog(BusyPluginBrowserMessage());
            return;
        }

        if (PluginFoldersListBox.SelectedItem is not PluginFolderListItem { IsDefault: false } folderItem)
        {
            return;
        }

        var folder = folderItem.Path;
        _settings.PluginScanFolders.RemoveAll(item => string.Equals(item, folder, StringComparison.OrdinalIgnoreCase));
        _settings.DisabledPluginScanFolders.RemoveAll(item => string.Equals(item, folder, StringComparison.OrdinalIgnoreCase));
        PopulatePluginFolderList();
        QueueSave();
        AppendLog($"Removed plugin scan folder: {folder}");
    }

    private void PluginFoldersListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RemovePluginFolderButton.IsEnabled = !PluginBrowserBusy &&
                                             PluginFoldersListBox.SelectedItem is PluginFolderListItem { IsDefault: false };
    }

    private void PluginFolderScanCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox { DataContext: PluginFolderListItem folder } checkBox)
        {
            return;
        }

        if (_loading || PluginBrowserBusy)
        {
            folder.ScanEnabled = !_settings.DisabledPluginScanFolders.Contains(folder.Path, StringComparer.OrdinalIgnoreCase);
            checkBox.IsChecked = folder.ScanEnabled;
            return;
        }

        folder.ScanEnabled = checkBox.IsChecked == true;
        _settings.DisabledPluginScanFolders.RemoveAll(path => string.Equals(path, folder.Path, StringComparison.OrdinalIgnoreCase));
        if (!folder.ScanEnabled)
        {
            _settings.DisabledPluginScanFolders.Add(folder.Path);
        }

        SelectPluginFolder(folder.Path);
        QueueSave();
    }

    private string[] EnabledPluginScanFolders() => PluginFolderListBoxItems()
        .Where(static folder => folder.ScanEnabled)
        .Select(static folder => folder.Path)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private async void ScanButton_Click(object sender, RoutedEventArgs e)
    {
        if (_pluginScanInProgress)
        {
            AppendLog("Plugin scan is already running.");
            return;
        }

        if (_pluginNodeLoadInProgress)
        {
            AppendLog($"{_pluginNodeLoadName}: still loading. Wait for this VST before scanning.");
            return;
        }

        var folders = EnabledPluginScanFolders();
        if (folders.Length == 0)
        {
            AppendLog("No scan folders are enabled. Check a folder before scanning; the existing VST list has been kept.");
            return;
        }

        var formatFilter = SanitizePluginFormatFilter(_settings.PluginFormatFilter);
        _pluginScanInProgress = true;
        _pluginScanLabel = PluginFormatFilterLabel(formatFilter);
        _pluginScanStartedAt = DateTimeOffset.Now;
        _pluginScanLastLogSecond = 0;
        _pluginListDragChoice = null;
        SetPluginScanControlsEnabled(false);
        ShowPluginScanWindow();
        UpdatePluginScanProgress(writeHeartbeat: false);
        _pluginScanTimer.Start();
        AppendLog($"Plugin scan started ({_pluginScanLabel}). Reading VST names and individual WaveShell plugins; WaveShell discovery runs in an isolated worker.");

        try
        {
            var result = await Task.Run(() => _engine.ScanPlugins(folders, formatFilter));
            AppendLog(result);
            PopulatePluginList(_engine.PluginChoices(), logSummary: true);
            QueueSavedPluginNodeRestore();
        }
        catch (Exception ex)
        {
            AppendLog($"Plugin scan failed: {ex.Message}");
        }
        finally
        {
            var elapsed = DateTimeOffset.Now - _pluginScanStartedAt;
            _pluginScanTimer.Stop();
            _pluginScanInProgress = false;
            _pluginScanLabel = string.Empty;
            SetPluginScanControlsEnabled(true);
            UpdatePluginFormatButtons();
            PopulatePluginFolderList();
            UpdateLiveStatusText();
            _pluginScanWindow?.UpdateProgress(_engine.PluginScanProgress(), elapsed, finished: true);
            AppendLog($"Plugin scan finished in {elapsed.TotalSeconds:0.0}s.");
        }
    }


    private void ProbeInsertAsioButton_Click(object sender, RoutedEventArgs e)
    {
        if (!InsertAsioPatchControlEnabled)
        {
            AppendLog(InsertAsioPatchDisabledMessage);
            return;
        }

        if (!SupportsInsertAsio || _engine.IsInsertAsioRunning || _engine.IsInsertAsioOpen)
            return;
        var status = _engine.DetectInsertAsio(_kind);
        InsertAsioStatusTextBlock.Text = status;
        UpdateInsertAsioDriverDisplay();
        AppendLog(status);
    }

    private void StartInsertAsioButton_Click(object sender, RoutedEventArgs e)
    {
        StartInsertAsioFromUi(rememberRunning: true);
    }

    private void StartInsertAsioFromUi(bool rememberRunning)
    {
        if (!InsertAsioPatchControlEnabled || !SupportsInsertAsio)
        {
            _settings.InsertAsioAutoStart = false;
            SetInsertAsioAutoStartCheckBox(false);
            var message = SupportsInsertAsio ? InsertAsioPatchDisabledMessage
                : "ASIO Patch requires VoiceMeeter Banana or Potato.";
            InsertAsioStatusTextBlock.Text = message;
            AppendLog(message);
            QueueSave();
            return;
        }

        ForceDisconnectRealtimeCallbackForInsertAsio("start");
        var status = _engine.StartInsertAsio(_kind);
        InsertAsioStatusTextBlock.Text = status;
        AppendLog(status);
        if (_engine.IsInsertAsioRunning)
        {
            ApplyInsertAsioPatchSelection();
            if (rememberRunning)
            {
                _settings.InsertAsioAutoStart = true;
                SetInsertAsioAutoStartCheckBox(true);
                QueueSave();
            }
        }

        RefreshAfterInsertAsioStateChange();
    }

    private void StopInsertAsioButton_Click(object sender, RoutedEventArgs e)
    {
        if (!InsertAsioPatchControlEnabled)
        {
            AppendLog(InsertAsioPatchDisabledMessage);
            return;
        }

        var status = _engine.StopInsertAsio();
        DisableAllInsertAsioPatchChannels(clearEndpointKeys: true);
        InsertAsioStatusTextBlock.Text = status;
        AppendLog(status);
        _settings.InsertAsioAutoStart = false;
        SetInsertAsioAutoStartCheckBox(false);
        QueueSave();
        RefreshAfterInsertAsioStateChange();
    }

    private void InsertAsioAutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _updatingInsertAsioControls)
        {
            return;
        }

        if (!InsertAsioPatchControlEnabled)
        {
            _settings.InsertAsioAutoStart = false;
            SetInsertAsioAutoStartCheckBox(false);
            QueueSave();
            return;
        }

        _settings.InsertAsioAutoStart = InsertAsioAutoStartCheckBox.IsChecked == true;
        QueueSave();
    }

    private void SetInsertAsioAutoStartCheckBox(bool value)
    {
        _updatingInsertAsioControls = true;
        try
        {
            InsertAsioAutoStartCheckBox.IsChecked = value;
        }
        finally
        {
            _updatingInsertAsioControls = false;
        }
    }

    private void BuildInsertAsioEndpointToggles()
    {
        SyncInsertAsioEndpointKeysFromPatchInsertState(updateToggles: false, queueSave: false);
        _updatingInsertAsioControls = true;
        try
        {
            InsertAsioEndpointTogglesPanel.Children.Clear();
            _insertAsioToggles.Clear();
            _settings.InsertAsioEndpointKeys ??= [];
            if (!InsertAsioPatchControlEnabled)
            {
                InsertAsioEndpointTogglesPanel.Children.Add(new TextBlock
                {
                    Text = InsertAsioPatchDisabledMessage,
                    TextWrapping = TextWrapping.Wrap,
                    Style = (Style)FindResource("MutedText")
                });
                return;
            }

            foreach (var endpoint in VoicemeeterIoLayout.GetEndpoints(CallbackMode.Input, _kind))
            {
                var key = endpoint.Key(CallbackMode.Input);
                var liveState = PatchInsertStateForEndpoint(endpoint);
                var toggle = new CheckBox
                {
                    Content = PatchInsertLabel(endpoint, liveState),
                    Tag = endpoint,
                    IsThreeState = false,
                    IsChecked = liveState == true,
                    Foreground = (Brush)FindResource("RouteAccentBrush"),
                    Margin = new Thickness(0, 0, 12, 6),
                    ToolTip = "Live VoiceMeeter Patch.insert state for this input. Checked routes the input through ASIO Patch; unchecked leaves it on the normal callback path."
                };

                toggle.Checked += InsertAsioEndpointToggle_Changed;
                toggle.Unchecked += InsertAsioEndpointToggle_Changed;
                _insertAsioToggles[key] = toggle;
                InsertAsioEndpointTogglesPanel.Children.Add(toggle);
            }
        }
        finally
        {
            _updatingInsertAsioControls = false;
        }
    }

    private void InsertAsioEndpointToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _updatingInsertAsioControls || !InsertAsioPatchControlEnabled || sender is not CheckBox { Tag: IoEndpoint endpoint } toggle)
        {
            return;
        }

        var enabled = toggle.IsChecked == true;
        SetInsertAsioEndpointArmed(endpoint, enabled);
        QueueSave();
        if (!InsertAsioPatchClient.IsInsertAsioRunning && enabled)
        {
            AppendLog($"{endpoint.Name}: Patch.insert enabled while ASIO Patch is stopped; normal callback audio for this input is routed through VoiceMeeter's insert path until ASIO Patch is started or this is unchecked.");
        }

        ApplyInsertAsioPatchSelection(endpoint);
        RefreshAfterInsertAsioStateChange();
    }

    private void SetInsertAsioEndpointArmed(IoEndpoint endpoint, bool armed)
    {
        _settings.InsertAsioEndpointKeys ??= [];
        var key = endpoint.Key(CallbackMode.Input);
        _settings.InsertAsioEndpointKeys.RemoveAll(existing => string.Equals(existing, key, StringComparison.OrdinalIgnoreCase));
        if (armed)
        {
            _settings.InsertAsioEndpointKeys.Add(key);
        }
    }

    private bool IsEndpointArmedForInsertAsio(IoEndpoint endpoint)
    {
        _settings.InsertAsioEndpointKeys ??= [];
        var key = endpoint.Key(CallbackMode.Input);
        return _settings.InsertAsioEndpointKeys.Contains(key, StringComparer.OrdinalIgnoreCase);
    }

    private bool? PatchInsertStateForEndpoint(IoEndpoint endpoint)
    {
        return _insertAsioEndpointStates.TryGetValue(endpoint.Key(CallbackMode.Input), out var state)
            ? state : IsEndpointArmedForInsertAsio(endpoint);
    }

    private bool TryReadPatchInsertState(IoEndpoint endpoint, out bool? state)
    {
        state = null;
        var mixed = false;
        for (var channel = endpoint.Range.Start; channel <= endpoint.Range.End; channel++)
        {
            var value = InsertAsioPatchClient.GetPatchInsertEnabled(channel);
            if (value < 0)
            {
                return false;
            }

            var enabled = value != 0;
            state ??= enabled;
            if (state.Value != enabled)
            {
                mixed = true;
            }
        }

        if (mixed) state = null;
        return true;
    }

    private void SetPatchInsertForEndpoint(IoEndpoint endpoint, bool enabled)
    {
        var key = endpoint.Key(CallbackMode.Input);
        _pendingInsertAsioStates[key] = (enabled, Environment.TickCount64);
        UpdatePatchInsertToggle(endpoint, enabled);
        var suppressCallback = InsertAsioPatchClient.IsInsertAsioRunning && enabled;
        for (var channel = endpoint.Range.Start; channel <= endpoint.Range.End; channel++)
        {
            InsertAsioPatchClient.SetInputCallbackSuppressedChannel(channel, suppressCallback);
            InsertAsioPatchClient.SetPatchInsertEnabled(channel, enabled);
        }
    }

    private void DisableAllInsertAsioPatchChannels(bool clearEndpointKeys)
    {
        if (clearEndpointKeys)
        {
            _settings.InsertAsioEndpointKeys?.Clear();
        }

        foreach (var endpoint in VoicemeeterIoLayout.GetEndpoints(CallbackMode.Input, _kind))
        {
            SetPatchInsertForEndpoint(endpoint, false);
        }
    }

    private bool SyncInsertAsioEndpointKeysFromPatchInsertState(bool updateToggles, bool queueSave, long? nowMilliseconds = null)
    {
        // Refresh once for the entire read batch; never instantiate UI controls here.
        if (!InsertAsioPatchControlEnabled || !SupportsInsertAsio)
        {
            return false;
        }

        _settings.InsertAsioEndpointKeys ??= [];
        var refreshed = InsertAsioPatchClient.RefreshVoicemeeterParameters();
        var changed = false;
        var now = nowMilliseconds ?? Environment.TickCount64;
        foreach (var endpoint in VoicemeeterIoLayout.GetEndpoints(CallbackMode.Input, _kind))
        {
            var key = endpoint.Key(CallbackMode.Input);
            bool? liveState = null;
            var hasLiveState = refreshed && TryReadPatchInsertState(endpoint, out liveState);
            if (hasLiveState) _insertAsioLiveStates[key] = liveState;
            if (_pendingInsertAsioStates.TryGetValue(key, out var pending))
            {
                if (hasLiveState && liveState == pending.Desired)
                    _pendingInsertAsioStates.Remove(key);
                else if (now - pending.MarkedAt < 2000)
                    continue;
                else
                {
                    _pendingInsertAsioStates.Remove(key);
                    AppendLog($"VoiceMeeter did not accept Patch.insert for {endpoint.Name}");
                    // A disconnected Remote API must not keep a request pending forever.
                    if (!hasLiveState) hasLiveState = _insertAsioLiveStates.TryGetValue(key, out liveState);
                }
            }
            if (!hasLiveState) continue;

            if (updateToggles) UpdatePatchInsertToggle(endpoint, liveState);
            else _insertAsioEndpointStates[key] = liveState;

            var currentlySaved = _settings.InsertAsioEndpointKeys.Contains(key, StringComparer.OrdinalIgnoreCase);
            if ((liveState == true) == currentlySaved)
            {
                continue;
            }

            SetInsertAsioEndpointArmed(endpoint, liveState == true);
            changed = true;
        }

        if (changed && queueSave)
        {
            QueueSave();
        }

        return changed;
    }
    private void ApplyInsertAsioPatchSelection(IoEndpoint? changedEndpoint = null)
    {
        if (!InsertAsioPatchControlEnabled)
        {
            DisableAllInsertAsioPatchChannels(clearEndpointKeys: true);
            return;
        }

        foreach (var endpoint in VoicemeeterIoLayout.GetEndpoints(CallbackMode.Input, _kind))
        {
            if (changedEndpoint is not null && endpoint != changedEndpoint) continue;
            SetPatchInsertForEndpoint(endpoint, IsEndpointArmedForInsertAsio(endpoint));
        }
    }

    private void SyncInputCallbackSuppression()
    {
        if (!InsertAsioPatchControlEnabled)
        {
            foreach (var endpoint in VoicemeeterIoLayout.GetEndpoints(CallbackMode.Input, _kind))
            {
                for (var channel = endpoint.Range.Start; channel <= endpoint.Range.End; channel++)
                {
                    _engine.SetInputCallbackSuppressedChannel(channel, false);
                }
            }

            return;
        }

        var insertAsioRunning = _engine.IsInsertAsioRunning;
        foreach (var endpoint in VoicemeeterIoLayout.GetEndpoints(CallbackMode.Input, _kind))
        {
            var armed = insertAsioRunning && IsEndpointArmedForInsertAsio(endpoint);
            for (var channel = endpoint.Range.Start; channel <= endpoint.Range.End; channel++)
            {
                _engine.SetInputCallbackSuppressedChannel(channel, armed);
            }
        }
    }

    private void RefreshAfterInsertAsioStateChange()
    {
        SyncInsertAsioEndpointKeysFromPatchInsertState(updateToggles: true, queueSave: true);
        _lastSelectedPatchBypassState = null;
        UpdateInsertAsioDriverDisplay();
        ApplyEngineState();
        var rebuildEndpointButtons = false;
        if (IsInsertAsioPatchExclusiveActive() && _selectedMode != CallbackMode.Input)
        {
            _vstCanvasMode = CallbackMode.Input;
            _vstInputCanvasRouteView = VstInputCanvasRouteView.InputReturn;
            SetSelectedSideMode(CallbackMode.Input);
            rebuildEndpointButtons = true;
        }
        if (CoerceVstRouteViewForInsertAsio())
        {
            rebuildEndpointButtons = true;
        }
        if (rebuildEndpointButtons)
        {
            BuildEndpointButtons();
        }
        RefreshVstRouteViewButtons();
        RefreshEndpointButtonSelection();
        BuildChannelStrips();
        RebuildRoutingCanvas();
        UpdateLiveStatusText();
    }

    private void OpenVfxCommandsButton_Click(object sender, RoutedEventArgs e)
    {
        OpenVfxCommandsWindow();
    }

    private void OpenVfxCommandsWindow()
    {
        if (_vfxCommandsWindow is { IsVisible: true } existingWindow)
        {
            existingWindow.Activate();
            return;
        }

        _vfxCommandsWindow = new VfxCommandsWindow
        {
            Owner = this
        };
        _vfxCommandsWindow.Closed += (_, _) => _vfxCommandsWindow = null;
        _vfxCommandsWindow.Show();
        _vfxCommandsWindow.Activate();
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        ShowSaveManagerWindow();
    }

    private void DonateButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(DonationUrl)
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppendLog($"Could not open the donation page: {ex.Message}");
            var owner = sender is DependencyObject source ? Window.GetWindow(source) ?? this : this;
            MessageBox.Show(owner, $"Could not open your browser. You can visit {DonationUrl} directly.",
                "Donate", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void ShowSaveManagerWindow()
    {
        var window = new Window
        {
            Title = "Menu",
            Owner = this,
            Width = 410,
            SizeToContent = SizeToContent.Height,
            MaxHeight = SystemParameters.WorkArea.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ThemeBrushOr("WindowBackgroundBrush", "#11171B")
        };

        var shell = new Border
        {
            Background = ThemeBrushOr("PanelBrush", "#172128"),
            BorderBrush = ThemeBrushOr("BorderBrush", "#2A3A42"),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18)
        };
        window.Content = shell;

        var stack = new StackPanel { Orientation = Orientation.Vertical };
        shell.Child = new ScrollViewer
        {
            Content = stack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };

        stack.Children.Add(new TextBlock
        {
            Text = "Menu",
            FontWeight = FontWeights.SemiBold,
            FontSize = 16,
            Foreground = ThemeBrushOr("TextBrush", "#EAF2F5"),
            Margin = new Thickness(0, 0, 0, 12)
        });

        var actions = CreateMenuColumns();
        for (var i = 0; i < 4; i++)
            actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stack.Children.Add(actions);

        var save = CreateSaveManagerButton("Save");
        save.Click += async (_, _) => await RunSaveManagerActionAsync(save, async () => await SaveCurrentLayoutAsync());
        AddMenuCell(actions, save, 0, 2);

        var export = CreateSaveManagerButton("Save As");
        export.Click += async (_, _) => await RunSaveManagerActionAsync(export, ExportSaveAsync);
        AddMenuCell(actions, export, 1, 2);

        var load = CreateSaveManagerButton("Load");
        load.Click += async (_, _) => await RunSaveManagerActionAsync(load, LoadSaveAsync);
        AddMenuCell(actions, load, 2, 2);

        var autoStart = CreateSaveManagerToggleButton("Start with Windows", WindowsAutoStart.IsEnabled());
        autoStart.Click += (_, _) =>
        {
            var enable = !WindowsAutoStart.IsEnabled();
            if (!WindowsAutoStart.TrySetEnabled(enable, out var error))
            {
                ApplySaveManagerToggleState(autoStart, WindowsAutoStart.IsEnabled());
                AppendLog($"Start with Windows update failed: {error}");
                MessageBox.Show(this, error, "Start with Windows", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            ApplySaveManagerToggleState(autoStart, enable);
            AppendLog(enable
                ? "Start with Windows enabled. FX Host will launch when this Windows account signs in."
                : "Start with Windows disabled.");
        };
        AddMenuCell(actions, autoStart, 0, 0);

        var startTray = CreateSaveManagerToggleButton("Start to Tray", _settings.StartToTray);
        startTray.Click += (_, _) =>
        {
            _settings.StartToTray = !_settings.StartToTray;
            ApplySaveManagerToggleState(startTray, _settings.StartToTray);
            QueueSave();
            AppendLog(_settings.StartToTray
                ? "Start to Tray enabled. The next launch will start hidden in the tray."
                : "Start to Tray disabled.");
        };
        AddMenuCell(actions, startTray, 1, 0);

        var closeToTray = CreateSaveManagerToggleButton("Close to Tray", _settings.CloseToTray);
        closeToTray.Click += (_, _) =>
        {
            _settings.CloseToTray = !_settings.CloseToTray;
            ApplySaveManagerToggleState(closeToTray, _settings.CloseToTray);
            QueueSave();
            AppendLog(_settings.CloseToTray
                ? "Close to Tray enabled. The X button will hide the app to the tray."
                : "Close to Tray disabled. The X button will shut down the app.");
        };
        AddMenuCell(actions, closeToTray, 2, 0);

        var startupDelay = CreateSaveManagerToggleButton("Delay Start", _settings.StartupDelayEnabled);

        startupDelay.Click += (_, _) =>
        {
            _settings.StartupDelayEnabled = !_settings.StartupDelayEnabled;
            ApplySaveManagerToggleState(startupDelay, _settings.StartupDelayEnabled);
            QueueSave();
            AppendLog(_settings.StartupDelayEnabled
                ? $"Startup delay enabled ({_settings.StartupDelaySeconds}s, applies next launch)."
                : "Startup delay disabled.");
        };
        AddMenuCell(actions, startupDelay, 3, 0);

        var startupDelaySeconds = CreateSaveManagerTextBox(_settings.StartupDelaySeconds.ToString(CultureInfo.InvariantCulture));
        startupDelaySeconds.Margin = new Thickness(0, 0, 0, 8);
        startupDelaySeconds.ToolTip = "Startup delay in seconds (0-60). Applies on next launch.";
        startupDelaySeconds.LostFocus += (_, _) => CommitStartupDelaySeconds(startupDelaySeconds);
        startupDelaySeconds.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter)
            {
                CommitStartupDelaySeconds(startupDelaySeconds);
                Keyboard.ClearFocus();
                args.Handled = true;
            }
        };
        AddMenuCell(actions, startupDelaySeconds, 3, 2);

        var modeActions = CreateMenuColumns();
        modeActions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        modeActions.Margin = new Thickness(0, 6, 0, 0);
        var advanced = CreateSaveManagerButton(_advancedModeActive ? "Go Simple" : "Go Advanced");
        advanced.Background = ThemeBrushOr(_advancedModeActive ? "RouteActiveBrush" : "VstActiveBrush", _advancedModeActive ? "#14392F" : "#3A2115");
        advanced.BorderBrush = ThemeBrushOr(_advancedModeActive ? "RouteAccentBrush" : "VstAccentBrush", _advancedModeActive ? "#55C27A" : "#F08A3E");
        advanced.BorderThickness = new Thickness(1.5);
        advanced.ToolTip = _advancedModeActive
            ? "Switch to Simple mode. Saves the session and restarts FX Host."
            : "Show In -> Out and Channels in Advanced mode. Saves the session and restarts FX Host.";
        advanced.Click += (_, _) => RestartWithAdvancedMode(window, advanced);
        AddMenuCell(modeActions, advanced, 0, 0);
        var close = CreateSaveManagerButton("Close");
        close.Click += (_, _) => window.Close();
        AddMenuCell(modeActions, close, 0, 2);
        stack.Children.Add(modeActions);
#if FXHOST_REWORKED
        stack.Children.Add(CreateChainPicker(window));
#else
        stack.Children.Add(CreateUpdateMenuSection(window));
#endif

        var footer = CreateMenuColumns();
        footer.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var settings = CreateSaveManagerButton("Settings");
        settings.Style = (Style)FindResource("VbanButton");
        settings.Margin = new Thickness(0);
        settings.Click += (_, _) => ShowHostSettings(window);
        AddMenuCell(footer, settings, 0, 0);
        var donate = CreateSaveManagerButton("Donate");
        donate.Style = (Style)FindResource("VstButton");
        donate.Margin = new Thickness(0);
        donate.ToolTip = "Open the ElkaSoft Ko-fi page in your browser.";
        donate.Click += DonateButton_Click;
        AddMenuCell(footer, donate, 0, 2);
        stack.Children.Add(footer);
        stack.Children.Add(new TextBlock
        {
            Text = CurrentApplicationVersionText(),
            Style = (Style)FindResource("MutedText"),
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 10, 0, 0)
        });
        window.ShowDialog();
    }

    private static string CurrentApplicationVersionText()
    {
        return $"Version {CurrentApplicationVersion()}";
    }

    private static string CurrentApplicationVersion()
    {
        string? version = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(Environment.ProcessPath))
            {
                version = System.Diagnostics.FileVersionInfo
                    .GetVersionInfo(Environment.ProcessPath)
                    .ProductVersion;
            }
        }
        catch
        {
        }

        if (!string.IsNullOrWhiteSpace(version))
        {
            var metadataSeparator = version.IndexOf('+');
            if (metadataSeparator > 0)
            {
                version = version[..metadataSeparator];
            }
        }

        version ??= typeof(MainWindow).Assembly.GetName().Version?.ToString();
        return version ?? "unknown";
    }

    private static Grid CreateMenuColumns()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        return grid;
    }

    private static void AddMenuCell(Grid grid, UIElement element, int row, int column)
    {
        Grid.SetRow(element, row);
        Grid.SetColumn(element, column);
        grid.Children.Add(element);
    }

    private Button CreateSaveManagerButton(string text)
    {
        return new Button
        {
            Content = text,
            MinHeight = 34,
            Margin = new Thickness(0, 0, 0, 8),
            Padding = new Thickness(12, 4, 12, 4),
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
    }

    private TextBox CreateSaveManagerTextBox(string text)
    {
        return new TextBox
        {
            Text = text,
            MinHeight = 34,
            Margin = new Thickness(0),
            Padding = new Thickness(10, 4, 10, 4),
            Background = ThemeBrushOr("FieldBrush", "#0E1B1F"),
            BorderBrush = ThemeBrushOr("SubtleBorderBrush", "#24343C"),
            BorderThickness = new Thickness(1),
            Foreground = ThemeBrushOr("TextBrush", "#EAF2F5"),
            HorizontalContentAlignment = HorizontalAlignment.Right,
            VerticalContentAlignment = VerticalAlignment.Center
        };
    }

    private Button CreateSaveManagerToggleButton(string text, bool active)
    {
        var button = CreateSaveManagerButton(text);
        ApplySaveManagerToggleState(button, active);
        return button;
    }

    private void ApplySaveManagerToggleState(Button button, bool active)
    {
        button.Background = active
            ? ThemeBrushOr("RouteActiveBrush", "#14392F")
            : ThemeBrushOr("FieldBrush", "#0E1B1F");
        button.BorderBrush = active
            ? ThemeBrushOr("RouteAccentBrush", "#55C27A")
            : ThemeBrushOr("SubtleBorderBrush", "#24343C");
        button.BorderThickness = active ? new Thickness(1.5) : new Thickness(1);
        button.Foreground = ThemeBrushOr("TextBrush", "#EAF2F5");
        button.FontWeight = active ? FontWeights.SemiBold : FontWeights.Normal;
    }

    private void CommitStartupDelaySeconds(TextBox textBox)
    {
        var previous = _settings.StartupDelaySeconds;
        var seconds = ParseStartupDelaySeconds(textBox.Text);
        _settings.StartupDelaySeconds = seconds;
        textBox.Text = seconds.ToString(CultureInfo.InvariantCulture);
        QueueSave();

        if (previous != seconds)
        {
            AppendLog($"Startup delay set to {seconds}s. Applies on next launch.");
        }
    }

    private static int ParseStartupDelaySeconds(string? text)
    {
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? SanitizeStartupDelaySeconds(seconds)
            : 0;
    }

    private static int SanitizeStartupDelaySeconds(int seconds)
    {
        return Math.Clamp(seconds, 0, 60);
    }

    private async Task RunSaveManagerActionAsync(Button button, Func<Task> action)
    {
        button.IsEnabled = false;
        try
        {
            await action();
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    private async Task<bool> SaveCurrentLayoutAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(250);

        var saved = SaveSettings();
        var capture = _lastPluginStateCapture;
        AppendLog(saved
            ? $"Saved layout, routes, and {capture.Captured} VST state(s) ({capture.Characters:n0} state chars, {capture.PresetCharacters:n0} preset chars, {capture.ParameterCharacters:n0} parameter chars, {capture.Failed} failed, {capture.LooseCaptured}/{capture.LooseTotal} loose)."
            : "Save failed: settings file could not be written.");
        return saved;
    }

    private async Task ExportSaveAsync()
    {
        if (!await SaveCurrentLayoutAsync())
        {
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export FX Host Save",
            Filter = "Elka FX Host Save (*.json)|*.json|All files (*.*)|*.*",
            FileName = $"VoiceMeeterFxHost-{DateTime.Now:yyyyMMdd-HHmmss}.json",
            AddExtension = true,
            DefaultExt = ".json",
            OverwritePrompt = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        if (FxHostSettingsStore.Export(_settings, dialog.FileName, out var error))
        {
            AppendLog($"Exported save: {dialog.FileName}");
            return;
        }

        AppendLog($"Export save failed: {error}");
        MessageBox.Show(this, error, "Save As", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private async Task LoadSaveAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Load FX Host Save",
            Filter = "Elka FX Host Save (*.json)|*.json|All files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        if (!FxHostSettingsStore.TryLoadFrom(dialog.FileName, out var imported, out var error))
        {
            AppendLog($"Load save failed: {error}");
            MessageBox.Show(this, error, "Load", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        var result = MessageBox.Show(
            this,
            "Load this save and replace the current layout?",
            "Load",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (result != MessageBoxResult.Yes)
        {
            return;
        }

        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        ApplyImportedSave(imported);
        AppendLog($"Loaded save: {dialog.FileName}");
    }

    private async void RefreshCanvasButton_Click(object sender, RoutedEventArgs e)
    {
        var reloadButton = sender as Button;
        if (reloadButton is not null)
        {
            reloadButton.IsEnabled = false;
            reloadButton.Content = "Reloading";
        }

        try
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            ReloadAllVstNodes();
        }
        finally
        {
            if (reloadButton is not null)
            {
                reloadButton.Content = "Reload";
                reloadButton.IsEnabled = true;
            }
        }
    }

    private void ReloadAllVstNodes()
    {
        CapturePluginNodeStates();

        var savedNodes = _settings.PluginNodes
            .Select(ClonePluginNodeSnapshot)
            .ToList();
        if (savedNodes.Count == 0)
        {
            AppendLog("Reload skipped: no VST nodes are on the canvas.");
            RebuildVstNodeList();
            RebuildRoutingCanvas();
            return;
        }

        var savedConnections = _settings.CanvasConnections
            .Select(CloneConnection)
            .ToList();
        var savedGroups = _settings.PluginGroups
            .Select(ClonePluginGroupSnapshot)
            .ToList();
        var pluginChoices = _engine.PluginChoices();
        if (pluginChoices.Count == 0)
        {
            AppendLog("Reload skipped: plugin list is empty. Scan VST folders first.");
            return;
        }

        foreach (var node in _settings.PluginNodes.ToArray())
        {
            if (!node.MissingPlugin)
            {
                _engine.RemovePluginNode(node.Slot);
            }
        }

        ClearPendingPluginRestores();
        _settings.PluginNodes = savedNodes;
        ClearPluginFailures();
        _settings.PluginGroups = savedGroups;
        _settings.CanvasConnections = savedConnections;
        _savedPluginNodesRestored = false;
        _savedPluginRestoreAttempts = 0;
        AppendLog($"Reloading {savedNodes.Count} VST node(s)...");
        RestoreSavedPluginNodes(pluginChoices);
        AppendLog("Reloaded VST graph.");
    }

    private void RoutingCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (FinishCanvasBox()) { e.Handled = true; return; }
        _lastCanvasClick = e.GetPosition(RoutingCanvas);
        ClearWirePreview();
    }

    private void RoutingWorkspaceBorder_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not Border workspace || !double.IsNaN(workspace.Height) || workspace.ActualHeight <= 0)
        {
            return;
        }

        workspace.Height = workspace.ActualHeight;
        workspace.VerticalAlignment = VerticalAlignment.Top;
    }

    private void VstCanvasScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.OriginalSource is OutputBoostBadge) return;
        e.Handled = RoutingCanvasViewport.ScrollWheel(VstCanvasScrollViewer, MainPageScrollViewer,
            e.Delta, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift));
    }

    private void VstCanvasScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_workspaceView == WorkspaceView.Vst &&
            (e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0 || e.HorizontalChange != 0 || e.VerticalChange != 0))
            UpdateVstCanvasSize();
    }

    private void RoutingCanvas_RequestBringIntoView(object sender, RequestBringIntoViewEventArgs e)
    {
        e.Handled = true;
    }

    private void RoutingCanvas_MouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (_workspaceView != WorkspaceView.Vst || CanvasChildHasContextMenu(e.OriginalSource as DependencyObject))
        {
            return;
        }

        _lastCanvasClick = e.GetPosition(RoutingCanvas);
        var menu = new ContextMenu
        {
            PlacementTarget = RoutingCanvas
        };
        menu.Items.Add(CreateNodeMenuItem("Create VST Group", CreatePluginGroupAtLastCanvasClick));
        menu.IsOpen = true;
        e.Handled = true;
    }

    private bool CanvasChildHasContextMenu(DependencyObject? source)
    {
        while (source is not null && source != RoutingCanvas)
        {
            if (ContextMenuService.GetContextMenu(source) is not null)
            {
                return true;
            }

            // Inline text can be the mouse source, but is not part of the visual tree.
            source = source switch
            {
                Visual or System.Windows.Media.Media3D.Visual3D => VisualTreeHelper.GetParent(source),
                ContentElement content => ContentOperations.GetParent(content) ?? LogicalTreeHelper.GetParent(content),
                _ => LogicalTreeHelper.GetParent(source)
            };
        }

        return false;
    }

    private void RoutingCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_boxStart is not null && e.LeftButton == MouseButtonState.Pressed && UpdateCanvasBox(e.GetPosition(RoutingCanvas)))
        { e.Handled = true; return; }
        if (_wireDragStart is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        UpdateWirePreview(e.GetPosition(RoutingCanvas));
    }

    private void CrossRouteCanvas_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        ClearCrossRoutePreview();
    }

    private void CrossRouteCanvas_MouseMove(object sender, MouseEventArgs e)
    {
        if (_crossRouteDragStart is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        UpdateCrossRoutePreview(e.GetPosition(CrossRouteCanvas));
    }

    private void LoadSettings()
    {
        _loading = true;
        try
        {
            ApplyLoadedSettings(FxHostSettingsStore.Load());
        }
        finally
        {
            _loading = false;
        }
    }

    private void ApplyLoadedSettings(FxHostSettings settings)
    {
        CloseFloatingPluginPanel();
        _settings = settings ?? new FxHostSettings();
        _settings.Endpoints ??= [];
        _settings.PluginNodes ??= [];
        _settings.PluginGroups ??= [];
        _settings.CanvasConnections ??= [];
        _settings.PluginScanFolders ??= [];
        _settings.DisabledPluginScanFolders ??= [];
        _settings.EndpointCanvasYOffsets ??= [];
        _settings.EndpointRouteHues ??= [];
        _settings.CustomRouteColors = RouteHueColor.NormalizePalette(_settings.CustomRouteColors);
        _settings.EditorHotkeys ??= [];
        _settings.FloatingPanel ??= new();
        _settings.FloatingPanel.Tiles ??= [];
        _settings.EditionWorkspaces ??= [];
        _settings.InsertAsioEndpointKeys ??= [];
        _settings.StartupDelaySeconds = SanitizeStartupDelaySeconds(_settings.StartupDelaySeconds);
        _pendingInsertAsioStates.Clear();
        _insertAsioEndpointStates.Clear();
        _insertAsioLiveStates.Clear();

        var savedKind = _settings.Kind == VoicemeeterKind.Unknown
            ? VoicemeeterKind.Potato
            : _settings.Kind;
        var runningKind = _engine.GetRunningVoicemeeterKind();
        _voicemeeterKindDetectedFromApi = runningKind != VoicemeeterKind.Unknown;
        _workspaceSourceKind = savedKind;
        _kind = _voicemeeterKindDetectedFromApi ? runningKind : savedKind;
        _restoredSavedEditionWorkspace = ActivateVoicemeeterEditionWorkspace(_settings, savedKind, _kind);
        _settings.Kind = _kind;
        _advancedModeActive = _settings.AdvancedModeEnabled;
        AdvancedModeState.PrepareWorkspace(_settings);
        _engine.AdvancedModeEnabled = _advancedModeActive;
        ApplyAdvancedModeVisibility();

        _settingsByEndpoint.Clear();
        NormalizePluginScanFolders();
        NormalizePluginInstanceIds();
        NormalizePluginGroups();
        _selectedMode = _settings.SelectedMode == CallbackMode.None ||
            (!_advancedModeActive && _settings.SelectedMode == CallbackMode.Main)
            ? CallbackMode.Input : _settings.SelectedMode;
        if (!string.IsNullOrWhiteSpace(_settings.SelectedEndpointName))
        {
            if (_selectedMode == CallbackMode.Output)
            {
                _settings.SelectedOutputEndpointName ??= _settings.SelectedEndpointName;
            }
            else
            {
                _settings.SelectedInputEndpointName ??= _settings.SelectedEndpointName;
            }
        }
        PluginSearchTextBox.Text = _settings.PluginSearchText;
        PopulatePluginFolderList();
        VbanEnableCheckBox.IsChecked = _settings.VbanControlEnabled;
        VbanPortTextBox.Text = SanitizeVbanControlPort(_settings.VbanControlPort).ToString(CultureInfo.InvariantCulture);
        VbanStreamTextBox.Text = string.IsNullOrWhiteSpace(_settings.VbanControlStreamName)
            ? DefaultVbanControlStreamName
            : _settings.VbanControlStreamName.Trim();
        VbanLocalOnlyCheckBox.IsChecked = _settings.VbanControlLocalOnly;
        MixerTypeTextBlock.Text = VoicemeeterKindInfo.DisplayName(_kind);
        UpdateHostStatusDisplay();

        foreach (var snapshot in _settings.Endpoints)
        {
            var endpoint = VoicemeeterIoLayout
                .GetEndpoints(snapshot.Mode, _kind)
                .FirstOrDefault(candidate => candidate.Name == snapshot.EndpointName);
            if (endpoint is null)
            {
                continue;
            }

            var endpointSettings = new EndpointChannelSettings(snapshot.Mode, endpoint);
            endpointSettings.ApplySnapshot(snapshot);
            _settingsByEndpoint[endpointSettings.Key] = endpointSettings;
        }

        _normalizedEndpointLayout = NormalizeOverlappingEndpointCanvasOffsets();
        if (IsLoaded && _settings.FloatingPanel.Visible)
            Dispatcher.BeginInvoke(new Action(ShowFloatingPluginPanel));
        MigratePlainInputOutputCanvasRoutesToSharedChannelRoutes();
    }

    private bool NormalizeOverlappingEndpointCanvasOffsets()
    {
        var normalized = false;
        foreach (var mode in new[] { CallbackMode.Input, CallbackMode.Output })
        {
            var endpoints = VoicemeeterIoLayout.GetEndpoints(mode, _kind);
            var baseY = VstEndpointStackTop;
            var previousBottom = double.NegativeInfinity;
            var overlaps = false;
            foreach (var endpoint in endpoints)
            {
                var pinCount = CanvasPinCount(mode, endpoint, outputSide: mode == CallbackMode.Output);
                var top = baseY + EndpointCanvasYOffset(endpoint.Key(mode));
                if (top < previousBottom + 8.0)
                {
                    overlaps = true;
                    break;
                }

                previousBottom = top + VstEndpointCardHeight(mode, endpoint, pinCount);
                baseY += VstEndpointCardSpacing(pinCount);
            }

            if (!overlaps)
            {
                continue;
            }

            foreach (var endpoint in endpoints)
            {
                _settings.EndpointCanvasYOffsets.Remove(endpoint.Key(mode));
            }
            normalized = true;
        }

        return normalized;
    }

    private static bool ActivateVoicemeeterEditionWorkspace(
        FxHostSettings settings,
        VoicemeeterKind sourceKind,
        VoicemeeterKind destinationKind)
    {
        if (sourceKind == destinationKind)
        {
            return true;
        }

        RemoveEditionWorkspace(settings, sourceKind);
        settings.EditionWorkspaces[EditionWorkspaceKey(sourceKind)] = CaptureEditionWorkspace(settings);

        if (TryTakeEditionWorkspace(settings, destinationKind, out var workspace))
        {
            ApplyEditionWorkspace(settings, workspace);
            return true;
        }

        ApplyEditionWorkspace(settings, new VoicemeeterEditionWorkspace());
        return false;
    }

    private static VoicemeeterEditionWorkspace CaptureEditionWorkspace(FxHostSettings settings)
    {
        return new VoicemeeterEditionWorkspace
        {
            SelectedMode = settings.SelectedMode,
            SelectedEndpointName = settings.SelectedEndpointName,
            SelectedInputEndpointName = settings.SelectedInputEndpointName,
            SelectedOutputEndpointName = settings.SelectedOutputEndpointName,
            InsertAsioAutoStart = settings.InsertAsioAutoStart,
            InsertAsioEndpointKeys = settings.InsertAsioEndpointKeys,
            InactiveAdvancedGraph = settings.InactiveAdvancedGraph,
            Endpoints = settings.Endpoints,
            PluginNodes = settings.PluginNodes,
            PluginGroups = settings.PluginGroups,
            CanvasConnections = settings.CanvasConnections,
            EndpointCanvasYOffsets = settings.EndpointCanvasYOffsets,
            EndpointRouteHues = settings.EndpointRouteHues
        };
    }

    private static void ApplyEditionWorkspace(FxHostSettings settings, VoicemeeterEditionWorkspace workspace)
    {
        settings.SelectedMode = workspace.SelectedMode == CallbackMode.None
            ? CallbackMode.Input
            : workspace.SelectedMode;
        settings.SelectedEndpointName = workspace.SelectedEndpointName;
        settings.SelectedInputEndpointName = workspace.SelectedInputEndpointName;
        settings.SelectedOutputEndpointName = workspace.SelectedOutputEndpointName;
        settings.InsertAsioAutoStart = workspace.InsertAsioAutoStart;
        settings.InsertAsioEndpointKeys = workspace.InsertAsioEndpointKeys ?? [];
        settings.InactiveAdvancedGraph = workspace.InactiveAdvancedGraph;
        settings.Endpoints = workspace.Endpoints ?? [];
        settings.PluginNodes = workspace.PluginNodes ?? [];
        settings.PluginGroups = workspace.PluginGroups ?? [];
        settings.CanvasConnections = workspace.CanvasConnections ?? [];
        settings.EndpointCanvasYOffsets = workspace.EndpointCanvasYOffsets ?? [];
        settings.EndpointRouteHues = workspace.EndpointRouteHues ?? [];
    }

    private static bool TryTakeEditionWorkspace(
        FxHostSettings settings,
        VoicemeeterKind kind,
        out VoicemeeterEditionWorkspace workspace)
    {
        var key = settings.EditionWorkspaces.Keys.FirstOrDefault(
            candidate => string.Equals(candidate, EditionWorkspaceKey(kind), StringComparison.OrdinalIgnoreCase));
        if (key is null)
        {
            workspace = new VoicemeeterEditionWorkspace();
            return false;
        }

        workspace = settings.EditionWorkspaces[key] ?? new VoicemeeterEditionWorkspace();
        settings.EditionWorkspaces.Remove(key);
        return true;
    }

    private static void RemoveEditionWorkspace(FxHostSettings settings, VoicemeeterKind kind)
    {
        var key = settings.EditionWorkspaces.Keys.FirstOrDefault(
            candidate => string.Equals(candidate, EditionWorkspaceKey(kind), StringComparison.OrdinalIgnoreCase));
        if (key is not null)
        {
            settings.EditionWorkspaces.Remove(key);
        }
    }

    private static string EditionWorkspaceKey(VoicemeeterKind kind) => kind.ToString();

    private void NormalizePluginInstanceIds()
    {
        var assigned = new HashSet<int>();
        var workspaceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in AdvancedModeState.AllNodes(_settings))
        {
            if (string.IsNullOrWhiteSpace(node.WorkspaceId) || !workspaceIds.Add(node.WorkspaceId))
            {
                node.WorkspaceId = Guid.NewGuid().ToString("N");
                workspaceIds.Add(node.WorkspaceId);
            }
            if (node.InstanceId >= 0 &&
                node.InstanceId < MaxPluginInstanceIds &&
                assigned.Add(node.InstanceId))
            {
                continue;
            }

            node.InstanceId = -1;
            for (var candidate = 0; candidate < MaxPluginInstanceIds; candidate++)
            {
                if (assigned.Add(candidate))
                {
                    node.InstanceId = candidate;
                    break;
                }
            }
        }
    }

    private int NextAvailablePluginInstanceId()
    {
        var assigned = AdvancedModeState.AllNodes(_settings)
            .Where(static node => node.InstanceId >= 0 && node.InstanceId < MaxPluginInstanceIds)
            .Select(static node => node.InstanceId)
            .ToHashSet();

        for (var candidate = 0; candidate < MaxPluginInstanceIds; candidate++)
        {
            if (!assigned.Contains(candidate))
            {
                return candidate;
            }
        }

        return -1;
    }

    private void ApplyImportedSave(FxHostSettings imported)
    {
        ResetCanvasHistory();
        // A save file must not change the process's startup mode without a restart.
        imported.AdvancedModeEnabled = _advancedModeActive;
        _loading = true;
        try
        {
            ClearLoadedPluginGraph();
            ApplyLoadedSettings(imported);
            if (!InsertAsioPatchControlEnabled)
            {
                _settings.InsertAsioAutoStart = false;
                _settings.InsertAsioEndpointKeys?.Clear();
            }

            _savedPluginNodesRestored = false;
            _savedPluginRestoreAttempts = 0;
            BuildInsertAsioEndpointToggles();
            SetInsertAsioAutoStartCheckBox(_settings.InsertAsioAutoStart);
            ApplyInsertAsioPatchAvailability();
            InsertAsioStatusTextBlock.Text = InsertAsioPatchControlEnabled ? _engine.InsertAsioStatus() : InsertAsioPatchDisabledMessage;
            UpdatePluginFormatButtons();
            PopulatePluginList();
            SelectMode(_selectedMode);
            SelectWorkspaceView(WorkspaceView.Vst);
            ApplyVbanControlSettingsFromUi(showErrors: false);
            ApplyEngineState();
            QueueSavedPluginNodeRestore();
            FxHostSettingsStore.Save(_settings);
            UpdateLiveStatusText();
        }
        finally
        {
            _loading = false;
        }
    }

    private void ClearLoadedPluginGraph()
    {
        ResetCanvasHistory();
        _saveTimer.Stop();
        _pluginRestoreTimer.Stop();
        foreach (var node in _settings.PluginNodes.ToArray())
        {
            if (!node.MissingPlugin)
            {
                _engine.RemovePluginNode(node.Slot);
            }
        }

        ClearPendingPluginRestores();
        ClearPluginFailures();
        _selectedPluginNodeSlot = null;
        _selectedPluginGroupId = null;
        ClearSelectedConnectionKeys();
    }

    private bool SaveSettings()
    {
        CapturePluginNodeStates();
        PrepareSettingsForSave();
        return FxHostSettingsStore.Save(_settings);
    }

    private void PrepareSettingsForSave()
    {
        CaptureWindowPlacement();
        _settings.Kind = _kind;
        _settings.SelectedMode = _selectedMode;
        _settings.SelectedEndpointName = _selectedEndpoint?.Name;
        _settings.PluginSearchText = PluginSearchTextBox.Text;
        _settings.PluginFormatFilter = SanitizePluginFormatFilter(_settings.PluginFormatFilter);
        NormalizePluginScanFolders();
        _settings.VbanControlEnabled = VbanEnableCheckBox.IsChecked == true;
        _settings.VbanControlPort = ParseVbanControlPortOrDefault();
        _settings.VbanControlStreamName = string.IsNullOrWhiteSpace(VbanStreamTextBox.Text)
            ? DefaultVbanControlStreamName
            : VbanStreamTextBox.Text.Trim();
        _settings.VbanControlLocalOnly = VbanLocalOnlyCheckBox.IsChecked != false;
        _settings.StartupDelaySeconds = SanitizeStartupDelaySeconds(_settings.StartupDelaySeconds);
        _settings.Endpoints = _settingsByEndpoint.Values
            .Select(static settings => settings.ToSnapshot())
            .ToList();
    }

    private PluginStateCaptureSummary CapturePluginNodeStates()
    {
        return CapturePluginNodeStates(skipLoadSettingsOnce: false, out _);
    }

    private PluginStateCaptureSummary CapturePluginNodeStates(bool skipLoadSettingsOnce, out int changed)
    {
        changed = 0;
        var captured = 0;
        var failed = 0;
        var looseCaptured = 0;
        var looseTotal = 0;
        long characters = 0;
        long presetCharacters = 0;
        long parameterCharacters = 0;

        foreach (var node in _settings.PluginNodes)
        {
            var loose = IsLoosePluginNode(node);
            if (loose)
            {
                looseTotal++;
            }

            if (node.MissingPlugin || (skipLoadSettingsOnce && node.LoadSettingsOnce))
            {
                continue;
            }

            if (HasPendingSavedPluginData(node))
            {
                captured++;
                characters += node.PluginStateBase64.Length;
                presetCharacters += node.PluginPresetBase64.Length;
                parameterCharacters += node.PluginParameterStateBase64.Length;
                if (loose)
                {
                    looseCaptured++;
                }

                continue;
            }

            var nodeChanged = false;
            if (SavedPluginData.TryGetPluginNodeState(node.Slot, out var state))
            {
                if (!string.Equals(node.PluginStateBase64, state, StringComparison.Ordinal))
                {
                    node.PluginStateBase64 = state;
                    nodeChanged = true;
                }
                captured++;
                characters += state.Length;
                if (loose)
                {
                    looseCaptured++;
                }
            }
            else
            {
                failed++;
            }

            if (SavedPluginData.TryGetPluginNodePreset(node.Slot, out var preset))
            {
                if (!string.Equals(node.PluginPresetBase64, preset, StringComparison.Ordinal))
                {
                    node.PluginPresetBase64 = preset;
                    nodeChanged = true;
                }
                presetCharacters += preset.Length;
            }

            if (SavedPluginData.TryGetPluginNodeParameterState(node.Slot, out var parameterState))
            {
                if (!string.Equals(node.PluginParameterStateBase64, parameterState, StringComparison.Ordinal))
                {
                    node.PluginParameterStateBase64 = parameterState;
                    nodeChanged = true;
                }
                parameterCharacters += parameterState.Length;
            }
            if (nodeChanged) changed++;
        }

        _lastPluginStateCapture = new PluginStateCaptureSummary(captured, failed, characters, presetCharacters, parameterCharacters, looseCaptured, looseTotal);
        return _lastPluginStateCapture;
    }

    private bool IsLoosePluginNode(PluginNodeSnapshot node)
    {
        return !_settings.CanvasConnections.Any(connection =>
            connection.FromSlot == node.Slot ||
            connection.ToSlot == node.Slot);
    }

    private void QueueSave()
    {
        if (_loading)
        {
            return;
        }

        _saveTimer.Stop();
        _saveTimer.Start();
        QueueCanvasHistory();
    }

    private void NormalizePluginGroups()
    {
        var validSlots = _settings.PluginNodes
            .Select(static node => node.Slot)
            .ToHashSet();
        var usedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var group in _settings.PluginGroups)
        {
            if (string.IsNullOrWhiteSpace(group.Id) || !usedIds.Add(group.Id))
            {
                group.Id = Guid.NewGuid().ToString("N");
                usedIds.Add(group.Id);
            }

            group.Name = string.IsNullOrWhiteSpace(group.Name) ? "VST Group" : group.Name.Trim();
            group.InputPins = Math.Clamp(group.InputPins, 0, 8);
            group.OutputPins = Math.Clamp(group.OutputPins, 0, 8);
            group.SidechainInputPins = group.SidechainPortsEnabled ? 2 : 0;
            group.SidechainOutputPins = 0;
            group.MemberSlots = group.MemberSlots
                .Where(validSlots.Contains)
                .Distinct()
                .ToList();

            if (group.Mode == CallbackMode.None && group.MemberSlots.Count > 0)
            {
                group.Mode = _settings.PluginNodes.First(node => node.Slot == group.MemberSlots[0]).Mode;
            }
        }

        _settings.CanvasConnections.RemoveAll(connection =>
            (IsGroupPinKind(connection.FromKind) &&
             !_settings.PluginGroups.Any(group => group.Id == connection.FromGroupId)) ||
            (IsGroupPinKind(connection.ToKind) &&
             !_settings.PluginGroups.Any(group => group.Id == connection.ToGroupId)));
        RemoveInvalidGroupPinConnections();
    }

    private static bool IsGroupPinKind(string kind) => kind is PinGroupInput or PinGroupOutput;

    private int RemoveInvalidGroupPinConnections(string? groupId = null)
    {
        return _settings.CanvasConnections.RemoveAll(connection =>
            (groupId is null ||
             string.Equals(connection.FromGroupId, groupId, StringComparison.OrdinalIgnoreCase) ||
             string.Equals(connection.ToGroupId, groupId, StringComparison.OrdinalIgnoreCase)) &&
            IsInvalidGroupPinConnection(connection));
    }

    private bool IsInvalidGroupPinConnection(CanvasConnectionSnapshot connection)
    {
        return connection.Kind switch
        {
            ConnectionGroupInputToNode => !IsValidGroupInputPin(connection.FromGroupId, connection.FromPin),
            ConnectionEndpointToGroupInput or ConnectionNodeToGroupInput => !IsValidGroupInputPin(connection.ToGroupId, connection.ToPin),
            ConnectionNodeToGroupOutput => !IsValidGroupOutputPin(connection.ToGroupId, connection.ToPin),
            ConnectionGroupOutputToEndpoint or ConnectionGroupOutputToNode => !IsValidGroupOutputPin(connection.FromGroupId, connection.FromPin),
            ConnectionGroupOutputToGroupInput =>
                !IsValidGroupOutputPin(connection.FromGroupId, connection.FromPin) ||
                !IsValidGroupInputPin(connection.ToGroupId, connection.ToPin),
            _ => false
        };
    }

    private bool IsValidGroupInputPin(string groupId, int pin) =>
        GroupById(groupId) is { } group && GroupInputPinIds(group).Contains(pin);

    private bool IsValidGroupOutputPin(string groupId, int pin) =>
        GroupById(groupId) is { } group && GroupOutputPinIds(group).Contains(pin);

    private void MigratePlainInputOutputCanvasRoutesToSharedChannelRoutes()
    {
        var migrated = 0;
        foreach (var connection in _settings.CanvasConnections.ToArray())
        {
            if (connection.Kind != ConnectionEndpointToEndpoint ||
                connection.FromMode != CallbackMode.Input ||
                connection.ToMode != CallbackMode.Output)
            {
                continue;
            }

            if (AddSharedDirectChannelRoute(connection.FromChannel, connection.ToChannel))
            {
                _settings.CanvasConnections.Remove(connection);
                migrated++;
            }
        }

        if (migrated > 0)
        {
            AppendLog($"Migrated {migrated} plain input-to-output cable(s) into shared channel routes.");
        }
    }

    private void AddPluginScanFolder(string folder)
    {
        var normalized = NormalizePluginFolderPath(folder);
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return;
        }

        if (!System.IO.Directory.Exists(normalized))
        {
            AppendLog($"Plugin scan folder does not exist: {normalized}");
            return;
        }

        if (PluginFolderListBoxItems().Any(existing => string.Equals(existing.Path, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            SelectPluginFolder(normalized);
            AppendLog($"Plugin scan folder already listed: {normalized}");
            return;
        }

        _settings.PluginScanFolders.Add(normalized);
        _settings.DisabledPluginScanFolders.RemoveAll(path => string.Equals(path, normalized, StringComparison.OrdinalIgnoreCase));
        NormalizePluginScanFolders();
        PopulatePluginFolderList();
        SelectPluginFolder(normalized);
        QueueSave();
        AppendLog($"Added plugin scan folder: {normalized}");
    }

    private void PopulatePluginFolderList()
    {
        PopulatePluginFolderList(_engine.DefaultPluginFolders(SanitizePluginFormatFilter(_settings.PluginFormatFilter)));
    }

    private void PopulatePluginFolderList(IReadOnlyList<string> defaultFolders)
    {
        var selectedPath = PluginFoldersListBox.SelectedItem is PluginFolderListItem selected
            ? selected.Path
            : string.Empty;

        PluginFoldersListBox.Items.Clear();
        var defaults = NormalizePluginFolderPaths(defaultFolders);
        foreach (var folder in defaults)
        {
            PluginFoldersListBox.Items.Add(new PluginFolderListItem(folder, true)
            {
                ScanEnabled = !_settings.DisabledPluginScanFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)
            });
        }

        foreach (var folder in _settings.PluginScanFolders
                     .Where(folder => defaults.All(defaultFolder =>
                         !string.Equals(defaultFolder, folder, StringComparison.OrdinalIgnoreCase))))
        {
            PluginFoldersListBox.Items.Add(new PluginFolderListItem(folder, false)
            {
                ScanEnabled = !_settings.DisabledPluginScanFolders.Contains(folder, StringComparer.OrdinalIgnoreCase)
            });
        }

        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            SelectPluginFolder(selectedPath);
        }

        RemovePluginFolderButton.IsEnabled = !PluginBrowserBusy && PluginFoldersListBox.SelectedItem is PluginFolderListItem { IsDefault: false };
        QueueStableVerticalScrollBarStyle(PluginFoldersListBox);
    }

    private IEnumerable<PluginFolderListItem> PluginFolderListBoxItems()
    {
        return PluginFoldersListBox.Items.OfType<PluginFolderListItem>();
    }

    private void SelectPluginFolder(string path)
    {
        PluginFoldersListBox.SelectedItem = PluginFolderListBoxItems()
            .FirstOrDefault(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
    }

    private void NormalizePluginScanFolders()
    {
        _settings.PluginScanFolders = NormalizePluginFolderPaths(_settings.PluginScanFolders);
        _settings.DisabledPluginScanFolders = NormalizePluginFolderPaths(_settings.DisabledPluginScanFolders);
    }

    private static List<string> NormalizePluginFolderPaths(IEnumerable<string> folders)
    {
        return folders
            .Where(static folder => !string.IsNullOrWhiteSpace(folder))
            .Select(NormalizePluginFolderPath)
            .Where(static folder => !string.IsNullOrWhiteSpace(folder))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static folder => folder, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string NormalizePluginFolderPath(string folder)
    {
        try
        {
            return System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder.Trim()));
        }
        catch
        {
            return folder.Trim();
        }
    }

    private void VbanControl_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        ApplyVbanControlSettingsFromUi(showErrors: true);
        QueueSave();
    }

    private void VbanControl_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        ApplyVbanControlSettingsFromUi(showErrors: true);
        QueueSave();
    }

    private void VbanControl_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter)
        {
            return;
        }

        Keyboard.ClearFocus();
        ApplyVbanControlSettingsFromUi(showErrors: true);
        QueueSave();
        e.Handled = true;
    }

    private async void MainWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox)
        {
            return;
        }

        if (e.Key == Key.Escape && FinishCanvasBox(cancel: true)) { e.Handled = true; return; }
        if (e.Key == Key.Delete && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            // Never fall through to node deletion, even with an incomplete selection or no cables.
            e.Handled = true;
            if (!RemoveBoxSelectedCables()) DisconnectQuickSelectedItems();
            return;
        }

        if (e.Key is Key.Delete or Key.Back && DeleteCanvasSelection()) { e.Handled = true; return; }

        if (e.Key == Key.Enter)
        {
            e.Handled = await CompleteQuickGroupChainAsync();
            if (e.Handled)
            {
                return;
            }
        }

        if (e.Key == Key.Escape && ClearQuickGroupChain(log: true))
        {
            e.Handled = true;
            return;
        }

        if (e.Key is not Key.Delete and not Key.Back)
        {
            return;
        }

        if (DeleteSelectedConnection())
        {
            e.Handled = true;
            return;
        }

        if (DeleteSelectedVstCanvasItem())
        {
            e.Handled = true;
        }
    }

    private void ApplyVbanControlSettingsFromUi(bool showErrors)
    {
        try
        {
            var enabled = VbanEnableCheckBox.IsChecked == true;
            var port = ParseVbanControlPort(VbanPortTextBox.Text);
            var streamName = string.IsNullOrWhiteSpace(VbanStreamTextBox.Text)
                ? DefaultVbanControlStreamName
                : VbanStreamTextBox.Text.Trim();
            var localOnly = VbanLocalOnlyCheckBox.IsChecked != false;

            VbanPortTextBox.Text = port.ToString(CultureInfo.InvariantCulture);
            VbanStreamTextBox.Text = streamName;
            RestartVbanTextListener(enabled, port, streamName, localOnly);
        }
        catch (Exception ex)
        {
            AppendLog($"VBAN control error: {ex.Message}");
            UpdateVbanControlStatus("VBAN control error");
            if (showErrors)
            {
                MessageBox.Show(this, ex.Message, "Elka VoiceMeeter FX Host", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
    }

    private void RestartVbanTextListener(bool enabled, int port, string streamName, bool localOnly)
    {
        if (_vbanTextListener is not null
            && _vbanTextListener.Port == port
            && string.Equals(_vbanTextListener.StreamName, streamName, StringComparison.OrdinalIgnoreCase)
            && _vbanTextListener.LocalOnly == localOnly
            && enabled)
        {
            UpdateVbanControlStatus($"VBAN listening {port} / {streamName}");
            return;
        }

        _vbanTextListener?.Dispose();
        _vbanTextListener = null;

        if (!enabled)
        {
            UpdateVbanControlStatus("VBAN off");
            return;
        }

        _vbanTextListener = new VbanTextListener(
            port,
            streamName,
            localOnly,
            message => Dispatcher.InvokeAsync(() => HandleVbanTextMessage(message)),
            diagnostic => Dispatcher.InvokeAsync(() =>
            {
                UpdateVbanControlStatus("VBAN packet ignored");
                AppendLog(diagnostic);
            }));
        UpdateVbanControlStatus($"VBAN listening {port} / {streamName}");
        AppendLog($"VBAN text control listening on port {port}, stream {streamName}, {(localOnly ? "local only" : "LAN allowed")}.");
    }

    private void UpdateVbanControlStatus(string text)
    {
        VbanStatusTextBlock.Text = text;
    }

    private int ParseVbanControlPortOrDefault()
    {
        try
        {
            return ParseVbanControlPort(VbanPortTextBox.Text);
        }
        catch
        {
            return DefaultVbanControlPort;
        }
    }

    private static int ParseVbanControlPort(string text)
    {
        if (!int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port)
            || port is < 1 or > 65535)
        {
            throw new InvalidOperationException("VBAN control port must be between 1 and 65535.");
        }

        return port;
    }

    private static int SanitizeVbanControlPort(int port)
    {
        return port is >= 1 and <= 65535
            ? port
            : DefaultVbanControlPort;
    }

    private void HandleVbanTextMessage(VbanTextMessage message)
    {
        try
        {
            var commands = VfxTextCommandParser.ParseScript(message.Text);
            if (commands.Count == 0)
            {
                return;
            }

            var selectedEndpointChanged = false;
            foreach (var command in commands)
            {
                selectedEndpointChanged |= ApplyVfxTextCommand(command);
            }

            RefreshEndpointButtonSelection();
            if (selectedEndpointChanged && _workspaceView == WorkspaceView.Channels)
            {
                BuildChannelStrips();
            }
            else if (_workspaceView == WorkspaceView.Vst)
            {
                RebuildRoutingCanvas();
            }
            else
            {
                BuildCrossRoutingPanel();
            }

            FlushQueuedChannelChanges();
            QueueSave();
            AppendLog($"VFX text {message.RemoteAddress} {message.StreamName}: applied {commands.Count} command(s).");
        }
        catch (Exception ex)
        {
            AppendLog($"VFX text command error from {message.RemoteAddress}: {ex.Message}");
        }
    }

    private bool ApplyVfxTextCommand(VfxTextCommand command)
    {
        if (!_advancedModeActive && command.TargetKind != VfxTextCommandTargetKind.Vst)
            throw new InvalidOperationException("Channel commands require Advanced mode. VST commands remain available.");

        if (command.TargetKind == VfxTextCommandTargetKind.Vst)
        {
            ApplyVfxTextCommandToPlugin(command);
            return false;
        }

        if (command.Property is VfxTextCommandProperty.Route or VfxTextCommandProperty.RouteEnable or VfxTextCommandProperty.RouteMuteNormal
            && command.TargetKind != VfxTextCommandTargetKind.Strip)
        {
            throw new InvalidOperationException($"{command.SourceText}: route commands only support Strip targets.");
        }

        var mode = command.TargetKind == VfxTextCommandTargetKind.Strip
            ? CallbackMode.Input
            : CallbackMode.Output;
        var endpoint = ResolveVfxEndpoint(command);
        var settings = GetOrCreateChannelSettings(mode, endpoint);
        var offsets = command.Channels.GetZeroBasedChannels(endpoint.ChannelCount).ToArray();
        if (offsets.Length == 0)
        {
            throw new InvalidOperationException($"{command.SourceText}: no matching channel in {endpoint.Name}.");
        }

        foreach (var offset in offsets)
        {
            ApplyVfxTextCommandToChannel(settings, offset, command);
        }

        QueueChannelApply(settings);
        return _selectedChannelSettings?.Key == settings.Key;
    }

    private void ApplyVfxTextCommandToPlugin(VfxTextCommand command)
    {

        if (!int.TryParse(command.Target, NumberStyles.Integer, CultureInfo.InvariantCulture, out var instanceId) ||
            instanceId < 0 ||
            instanceId >= MaxPluginInstanceIds)
        {
            throw new InvalidOperationException($"{command.SourceText}: VST ID must be between 0 and {MaxPluginInstanceIds - 1}.");
        }

        var node = _settings.PluginNodes.FirstOrDefault(candidate => candidate.InstanceId == instanceId);
        if (node is null)
        {
            throw new InvalidOperationException($"{command.SourceText}: VST ID {instanceId} is not active.");
        }

        if (node.MissingPlugin)
        {
            throw new InvalidOperationException($"{command.SourceText}: VST ID {instanceId} is a missing plugin placeholder.");
        }

        if (command.Property == VfxTextCommandProperty.Enable)
        {
            if (command.Operator != VfxTextCommandOperator.Set)
            {
                throw new InvalidOperationException($"{command.SourceText}: VST Enable only supports '='.");
            }

            var enabled = command.ValueText.Trim().Equals("Toggle", StringComparison.OrdinalIgnoreCase)
                ? !node.Enabled
                : VfxTextCommandParser.ParseBoolean(command.ValueText);
            if (node.Enabled != enabled)
            {
                SetNodeEnabled(node, enabled);
            }

            AppendLog($"VST ID {instanceId} ({node.Name}) turned {(enabled ? "on" : "off")} by VFX text command.");
            return;
        }

        if (command.Property == VfxTextCommandProperty.Bypass)
        {
            if (command.Operator != VfxTextCommandOperator.Set)
            {
                throw new InvalidOperationException($"{command.SourceText}: VST Bypass only supports '='.");
            }

            var bypassed = command.ValueText.Trim().Equals("Toggle", StringComparison.OrdinalIgnoreCase)
                ? !node.Bypassed
                : VfxTextCommandParser.ParseBoolean(command.ValueText);
            if (node.Bypassed != bypassed)
            {
                SetNodeBypass(node, bypassed);
            }

            AppendLog($"VST ID {instanceId} ({node.Name}) bypass {(bypassed ? "enabled" : "disabled")} by VFX text command.");
            return;
        }

        if (command.Property == VfxTextCommandProperty.Editor)
        {
            if (command.Operator != VfxTextCommandOperator.Set)
            {
                throw new InvalidOperationException($"{command.SourceText}: VST Editor only supports '='.");
            }

            if (command.ValueText.Trim().Equals("Open", StringComparison.OrdinalIgnoreCase))
            {
                OpenPluginEditorWithSavedData(node);
                return;
            }

            if (command.ValueText.Trim().Equals("Close", StringComparison.OrdinalIgnoreCase))
            {
                AppendLog(_engine.ClosePluginEditor(node.Slot));
                return;
            }

            throw new InvalidOperationException($"{command.SourceText}: VST Editor must be Open or Close.");
        }

        if (command.Property == VfxTextCommandProperty.Reload)
        {
            if (command.Operator != VfxTextCommandOperator.Set)
            {
                throw new InvalidOperationException($"{command.SourceText}: VST Reload only supports '='.");
            }

            if (VfxTextCommandParser.ParseBoolean(command.ValueText))
            {
                ReloadPluginNode(node);
            }
            return;
        }

        var controlName = command.Property == VfxTextCommandProperty.Parameter
            ? command.PluginParameterIndex is { } parameterIndex
                ? $"Parameter({parameterIndex})"
                : throw new InvalidOperationException($"{command.SourceText}: VST parameter index is missing.")
            : command.Property switch
            {
                VfxTextCommandProperty.InputGain => "InputGain",
                VfxTextCommandProperty.OutputGain => "OutputGain",
                VfxTextCommandProperty.MainGain => "MainGain",
                VfxTextCommandProperty.GainScale => "GainScale",
                VfxTextCommandProperty.DryGain => "DryGain",
                VfxTextCommandProperty.WetGain => "WetGain",
                VfxTextCommandProperty.Mix => "Mix",
                VfxTextCommandProperty.Width => "Width",
                VfxTextCommandProperty.InputPan => "InputPan",
                VfxTextCommandProperty.OutputPan => "OutputPan",
                VfxTextCommandProperty.DryPan => "DryPan",
                VfxTextCommandProperty.WetPan => "WetPan",
                VfxTextCommandProperty.Threshold => "Threshold",
                VfxTextCommandProperty.Ratio => "Ratio",
                VfxTextCommandProperty.Attack => "Attack",
                VfxTextCommandProperty.Release => "Release",
                VfxTextCommandProperty.Hold => "Hold",
                VfxTextCommandProperty.Knee => "Knee",
                VfxTextCommandProperty.Range => "Range",
                VfxTextCommandProperty.MakeupGain => "MakeupGain",
                VfxTextCommandProperty.Ceiling => "Ceiling",
                VfxTextCommandProperty.Lookahead => "Lookahead",
                VfxTextCommandProperty.Rate => "Rate",
                VfxTextCommandProperty.Depth => "Depth",
                VfxTextCommandProperty.Feedback => "Feedback",
                VfxTextCommandProperty.Drive => "Drive",
                VfxTextCommandProperty.Tone => "Tone",
                VfxTextCommandProperty.Mode => "Mode",
                VfxTextCommandProperty.Ab => "AB",
                VfxTextCommandProperty.Program => "Program",
                _ => throw new InvalidOperationException($"{command.SourceText}: unsupported VST property.")
            };

        var valueText = command.Operator switch
        {
            VfxTextCommandOperator.Add => $"+={command.ValueText}",
            VfxTextCommandOperator.Subtract => $"-={command.ValueText}",
            _ => command.ValueText
        };
        if (!SetPluginNodeNamedControl(node, controlName, valueText, out var status))
        {
            throw new InvalidOperationException($"{command.SourceText}: {status}");
        }

        AppendLog($"VST ID {instanceId} ({node.Name}): {status}");
    }

    private IoEndpoint ResolveVfxEndpoint(VfxTextCommand command)
    {
        return command.TargetKind == VfxTextCommandTargetKind.Strip
            ? ResolveVfxStripEndpoint(command.Target)
            : ResolveVfxBusEndpoint(command.Target);
    }

    private IoEndpoint ResolveVfxStripEndpoint(string targetText)
    {
        var endpoints = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Input, _kind);
        var target = targetText.Trim();
        if (int.TryParse(target, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stripIndex))
        {
            if (stripIndex >= 0 && stripIndex < endpoints.Count)
            {
                return endpoints[stripIndex];
            }

            throw new InvalidOperationException($"Strip({stripIndex}) is not available for {VoicemeeterKindInfo.DisplayName(_kind)}.");
        }

        var normalizedTarget = NormalizeEndpointText(target);
        var namedEndpoint = endpoints.FirstOrDefault(endpoint =>
            string.Equals(NormalizeEndpointText(endpoint.Name), normalizedTarget, StringComparison.OrdinalIgnoreCase));
        return namedEndpoint
            ?? throw new InvalidOperationException($"Unknown strip target: {targetText}");
    }

    private IoEndpoint ResolveVfxBusEndpoint(string targetText)
    {
        var endpoints = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind);
        var target = targetText.Trim();
        if (int.TryParse(target, NumberStyles.Integer, CultureInfo.InvariantCulture, out var busIndex))
        {
            if (busIndex >= 0 && busIndex < endpoints.Count)
            {
                return endpoints[busIndex];
            }

            throw new InvalidOperationException($"Bus({busIndex}) is not available for {VoicemeeterKindInfo.DisplayName(_kind)}.");
        }

        var label = target.ToUpperInvariant();
        var endpoint = endpoints.FirstOrDefault(item =>
            item.Name.StartsWith(label + " ", StringComparison.OrdinalIgnoreCase)
            || item.Name.StartsWith(label + " /", StringComparison.OrdinalIgnoreCase)
            || string.Equals(NormalizeEndpointText(item.Name), NormalizeEndpointText(label), StringComparison.OrdinalIgnoreCase));
        return endpoint
            ?? throw new InvalidOperationException($"Unknown bus target: {targetText}");
    }

    private void ApplyVfxTextCommandToChannel(EndpointChannelSettings settings, int offset, VfxTextCommand command)
    {
        switch (command.Property)
        {
            case VfxTextCommandProperty.Enable:
                if (command.Operator != VfxTextCommandOperator.Set)
                {
                    throw new InvalidOperationException("Enable only supports '='.");
                }

                settings.Enabled[offset] = VfxTextCommandParser.ParseBoolean(command.ValueText);
                break;

            case VfxTextCommandProperty.Delay:
                settings.DelayMilliseconds[offset] = ApplyNumericVfxCommand(
                    currentValue: settings.DelayMilliseconds[offset],
                    command,
                    valueName: "Delay",
                    sanitize: static value => Math.Round(Math.Clamp(value, 0.0, 10_000.0)));
                break;

            case VfxTextCommandProperty.Volume:
                settings.VolumePercent[offset] = ApplyNumericVfxCommand(
                    currentValue: settings.VolumePercent[offset],
                    command,
                    valueName: "Volume",
                    sanitize: static value => Math.Round(Math.Clamp(value, 0.0, 200.0)));
                break;

            case VfxTextCommandProperty.Route:
                ApplyVfxRouteDestinationCommand(settings, offset, command);
                break;

            case VfxTextCommandProperty.RouteEnable:
                if (command.Operator != VfxTextCommandOperator.Set)
                {
                    throw new InvalidOperationException("RouteEnable only supports '='.");
                }

                settings.RouteEnabled[offset] = VfxTextCommandParser.ParseBoolean(command.ValueText);
                if (settings.RouteEnabled[offset] && settings.RouteDestinations[offset].Count == 0)
                {
                    settings.RouteDestinations[offset].Add(DefaultRouteDestination(offset));
                }

                break;

            case VfxTextCommandProperty.RouteMuteNormal:
                if (command.Operator != VfxTextCommandOperator.Set)
                {
                    throw new InvalidOperationException("MuteNormal only supports '='.");
                }

                settings.RouteMuteNormal[offset] = VfxTextCommandParser.ParseBoolean(command.ValueText);
                break;
        }
    }

    private void ApplyVfxRouteDestinationCommand(EndpointChannelSettings settings, int offset, VfxTextCommand command)
    {
        var destinationText = VfxTextCommandParser.ParseRouteDestination(command.ValueText);
        var bus = ResolveVfxBusEndpoint(destinationText.BusTarget);
        var destinationOffset = destinationText.OneBasedChannel - 1;
        if (destinationOffset < 0 || destinationOffset >= bus.ChannelCount)
        {
            throw new InvalidOperationException($"{command.SourceText}: {bus.Name} has {bus.ChannelCount} channel(s).");
        }

        var destination = new RouteDestinationSnapshot
        {
            BusIndex = GetVfxBusIndex(bus),
            ChannelOffset = destinationOffset
        };
        var destinations = settings.RouteDestinations[offset];

        switch (command.Operator)
        {
            case VfxTextCommandOperator.Set:
                destinations.Clear();
                destinations.Add(destination);
                settings.RouteEnabled[offset] = true;
                break;

            case VfxTextCommandOperator.Add:
                if (!settings.RouteEnabled[offset]
                    && destinations.Count == 1
                    && IsDefaultRouteDestination(offset, destinations[0]))
                {
                    destinations.Clear();
                }

                if (!destinations.Any(item => item.BusIndex == destination.BusIndex && item.ChannelOffset == destination.ChannelOffset))
                {
                    destinations.Add(destination);
                }

                settings.RouteEnabled[offset] = true;
                break;

            case VfxTextCommandOperator.Subtract:
                destinations.RemoveAll(item => item.BusIndex == destination.BusIndex && item.ChannelOffset == destination.ChannelOffset);
                if (destinations.Count == 0)
                {
                    settings.RouteEnabled[offset] = false;
                }

                break;
        }
    }

    private int GetVfxBusIndex(IoEndpoint bus)
    {
        var endpoints = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind);
        for (var index = 0; index < endpoints.Count; index++)
        {
            if (string.Equals(endpoints[index].Name, bus.Name, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        throw new InvalidOperationException($"Unknown route bus: {bus.Name}");
    }

    private static double ApplyNumericVfxCommand(
        double currentValue,
        VfxTextCommand command,
        string valueName,
        Func<double, double> sanitize)
    {
        var value = VfxTextCommandParser.ParseNumber(command.ValueText, valueName);
        var result = command.Operator switch
        {
            VfxTextCommandOperator.Add => currentValue + value,
            VfxTextCommandOperator.Subtract => currentValue - value,
            _ => value
        };

        return sanitize(result);
    }

    private static RouteDestinationSnapshot DefaultRouteDestination(int sourceOffset)
    {
        return new RouteDestinationSnapshot
        {
            BusIndex = 0,
            ChannelOffset = Math.Min(sourceOffset, 7)
        };
    }

    private static bool IsDefaultRouteDestination(int sourceOffset, RouteDestinationSnapshot destination)
    {
        return destination.BusIndex == 0 && destination.ChannelOffset == Math.Min(sourceOffset, 7);
    }

    private static string NormalizeEndpointText(string text)
    {
        return text.Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("/", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Trim();
    }

    private void QueueChannelApply(EndpointChannelSettings settings)
    {
        if (_loading || !_advancedModeActive)
        {
            return;
        }

        _pendingChannelApplyKeys.Add(settings.Key);
        if (!_channelApplyTimer.IsEnabled)
        {
            _channelApplyTimer.Start();
        }
    }

    private void FlushQueuedChannelChanges()
    {
        if (_pendingChannelApplyKeys.Count == 0)
        {
            return;
        }

        ApplyQueuedChannelChanges();
    }

    private void ApplyQueuedChannelChanges()
    {
        _channelApplyTimer.Stop();
        if (_pendingChannelApplyKeys.Count == 0)
        {
            return;
        }

        var keys = _pendingChannelApplyKeys.ToArray();
        _pendingChannelApplyKeys.Clear();

        foreach (var key in keys)
        {
            if (_settingsByEndpoint.TryGetValue(key, out var settings))
            {
                if (IsInputPatchBypassEndpoint(settings.Mode, settings.Endpoint, out _))
                {
                    _engine.ClearChannelSettings(settings.Mode, settings.Endpoint);
                }
                else
                {
                    _engine.ApplyChannelSettings(settings);
                }
            }
        }

        _engine.ApplyRoutes(AllDirectRoutes().ToArray());
        RefreshEngineCallbackMode();
        UpdateRouteSummary();
    }

    private void SelectMode(CallbackMode mode)
    {
        if (!_advancedModeActive && mode == CallbackMode.Main)
            mode = CallbackMode.Input;
        if (IsInsertAsioPatchExclusiveActive() && mode != CallbackMode.Input)
        {
            AppendLog($"{(mode == CallbackMode.Output ? "Output" : "Main")} side is unavailable while ASIO Patch is running.");
            _vstCanvasMode = CallbackMode.Input;
            _vstInputCanvasRouteView = VstInputCanvasRouteView.InputReturn;
            SetSelectedSideMode(CallbackMode.Input);
            BuildEndpointButtons();
            if (_workspaceView == WorkspaceView.Vst)
            {
                RefreshVstRouteViewButtons();
                RebuildRoutingCanvas();
            }
            QueueSave();
            return;
        }

        _vstCanvasMode = mode;
        SetSelectedSideMode(mode);
        BuildEndpointButtons();
        if (_workspaceView == WorkspaceView.Vst)
        {
            RebuildRoutingCanvas();
        }
        QueueSave();
    }

    private void SetSelectedSideMode(CallbackMode mode)
    {
        _selectedMode = mode;
        SetButtonTone(InputModeButton, mode == CallbackMode.Input);
        SetButtonTone(OutputModeButton, mode == CallbackMode.Output);
        SetButtonTone(MainModeButton, mode == CallbackMode.Main);
        RefreshSideModeButtonAvailability();
        RefreshVstRouteViewButtons();
        RefreshEngineCallbackMode();
        UpdateLiveStatusText();
    }

    private void UpdateLiveStatusText()
    {
        if (_engine.IsAttached) _audioThreadPriorityDiagnostics.Poll();
        RefreshDspIdentities();
        TryRegisterVoicemeeterCustomButton();

        if (_pluginScanInProgress)
        {
            UpdatePluginScanProgress(writeHeartbeat: false);
            return;
        }

        if (_pluginNodeLoadInProgress)
        {
            var elapsed = DateTimeOffset.Now - _pluginNodeLoadStartedAt;
            UpdateHostActivity($"Loading VST: {_pluginNodeLoadName} | {elapsed.TotalSeconds:0}s | worker/main host is starting");
            return;
        }

        if (_startupEngineDelayActive)
        {
            var remaining = Math.Max(0, (int)Math.Ceiling((_startupEngineDelayEndsAt - DateTimeOffset.Now).TotalSeconds));
            UpdateHostStatusDisplay($"Startup delay: engine starts in {remaining}s");
            InsertAsioStatusTextBlock.Text = InsertAsioPatchControlEnabled ? _engine.InsertAsioStatus() : InsertAsioPatchDisabledMessage;
            return;
        }

        RefreshVoicemeeterParametersIfNeeded();
        SyncInsertAsioPatchStateIfNeeded();
        UpdateInsertAsioRedetectAvailability();
        UpdateHostStatusDisplay();
        InsertAsioStatusTextBlock.Text = InsertAsioPatchControlEnabled ? _engine.InsertAsioStatus() : InsertAsioPatchDisabledMessage;
        if (InsertAsioPatchControlEnabled)
        {
            MaybeRestartInsertAsioAfterFormatChange();
        }
        MonitorRealtimeCallback();
        var selectedPatchBypassed = _selectedChannelSettings is not null &&
                                    IsInputPatchBypassEndpoint(
                                        _selectedChannelSettings.Mode,
                                        _selectedChannelSettings.Endpoint,
                                        out _);

        if (_lastSelectedPatchBypassState != selectedPatchBypassed)
        {
            var wasInitialized = _lastSelectedPatchBypassState.HasValue;
            _lastSelectedPatchBypassState = selectedPatchBypassed;
            RefreshEndpointButtonSelection();
            if (wasInitialized)
            {
                BuildChannelStrips();
                RebuildRoutingCanvas();
            }
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        _voicemeeterCommandWindow = new WindowInteropHelper(this).Handle;
        _windowMessageSource = HwndSource.FromHwnd(_voicemeeterCommandWindow);
        _windowMessageSource?.AddHook(WindowMessageHook);
        _windowMessageSource?.AddHook(EditorHotkeyMessageHook);
        RefreshEditorHotkeys();
        TryRegisterVoicemeeterCustomButton(force: true);
    }

    private void TryRegisterVoicemeeterCustomButton(bool force = false)
    {
        if (_isShuttingDown ||
            _voicemeeterCustomButtonRemovalStarted ||
            _voicemeeterCustomButtonUnavailable ||
            _voicemeeterCommandWindow == IntPtr.Zero)
        {
            return;
        }

        var now = Environment.TickCount64;
        if (!_voicemeeterButtonRegistration.ShouldPoll(now, force))
        {
            return;
        }

        if (!_voicemeeterButtonRegistration.ShouldRegister(now, _engine.IsVoicemeeterRemoteReady()))
        {
            return;
        }

        var result = _engine.SetVoicemeeterCustomButton(
            VoicemeeterCustomButtonIndex,
            VoicemeeterCustomButtonPushType,
            0,
            "FX Host",
            _voicemeeterCommandWindow,
            VoicemeeterFxHostCommandId,
            out var status);

        _voicemeeterButtonRegistration.RecordResult(now, result == 0);
        if (result == 0)
        {
            _lastVoicemeeterCustomButtonFailure = string.Empty;
            AppendLog("VoiceMeeter custom button registered: FX Host.");
            return;
        }

        var failure = string.IsNullOrWhiteSpace(status)
            ? $"VoiceMeeter custom button registration failed with code {result}."
            : status.Trim();
        if (result == -1 &&
            (failure.Contains("does not expose", StringComparison.OrdinalIgnoreCase) ||
             failure.Contains("not available", StringComparison.OrdinalIgnoreCase)))
        {
            _voicemeeterCustomButtonUnavailable = true;
        }

        if (!string.Equals(failure, _lastVoicemeeterCustomButtonFailure, StringComparison.Ordinal))
        {
            _lastVoicemeeterCustomButtonFailure = failure;
            AppendLog(failure);
        }
    }

    private void RemoveVoicemeeterCustomButton()
    {
        if (_voicemeeterCustomButtonRemovalStarted)
        {
            return;
        }

        _voicemeeterCustomButtonRemovalStarted = true;
        _editorHotkeys?.Dispose();
        _editorHotkeys = null;
        _voicemeeterButtonRegistration.Stop();
        if (_voicemeeterCommandWindow != IntPtr.Zero && _engine.IsAttached)
        {
            var result = _engine.SetVoicemeeterCustomButton(
                VoicemeeterCustomButtonIndex,
                -1,
                -1,
                string.Empty,
                _voicemeeterCommandWindow,
                VoicemeeterFxHostCommandId,
                out var status);
            if (!string.IsNullOrWhiteSpace(status))
            {
                RuntimeLog.Write(status);
            }
            else
            {
                RuntimeLog.Write(
                    result == 0
                        ? "VoiceMeeter custom button removed during shutdown."
                        : $"VoiceMeeter custom button removal failed with code {result}.");
            }
        }

        _windowMessageSource?.RemoveHook(WindowMessageHook);
        _windowMessageSource?.RemoveHook(EditorHotkeyMessageHook);
        _windowMessageSource = null;
        _voicemeeterCommandWindow = IntPtr.Zero;
    }

    private void RefreshVoicemeeterParametersIfNeeded()
    {
        var now = DateTimeOffset.Now;
        if (now - _lastVoicemeeterParameterRefreshAt < VoicemeeterParameterRefreshInterval)
        {
            return;
        }

        _lastVoicemeeterParameterRefreshAt = now;
        var snapshot = _engine.CallbackSnapshot;
        if (snapshot.ConnectionState == 3 && snapshot.SampleRate > 0 && snapshot.BlockSize > 0)
        {
            return;
        }

        _engine.RefreshVoicemeeterParameters();
    }

    private void SyncInsertAsioPatchStateIfNeeded()
    {
        if (!InsertAsioPatchControlEnabled)
        {
            return;
        }

        var now = DateTimeOffset.Now;
        if (now - _lastInsertAsioPatchStateSyncAt < InsertAsioPatchStateSyncInterval)
        {
            return;
        }

        _lastInsertAsioPatchStateSyncAt = now;
        SyncInsertAsioEndpointKeysFromPatchInsertState(updateToggles: true, queueSave: true);
    }
    private void MonitorRealtimeCallback()
    {
        if (IsInsertAsioPatchExclusiveActive())
        {
            _realtimeCallbackMonitorInitialized = false;
            _pendingRealtimeFormatRecovery = false;
            _realtimeCallbackRecoveryAttempts = 0;
            return;
        }

        var snapshot = _engine.CallbackSnapshot;
        var now = DateTimeOffset.Now;
        if (!snapshot.Attached)
        {
            _realtimeCallbackMonitorInitialized = false;
            return;
        }

        if (snapshot.ConnectionState != 3)
        {
            _realtimeCallbackMonitorInitialized = false;
            if (HasRealtimeCallbackWork() &&
                now - _lastRealtimeCallbackRearmAt >= RealtimeCallbackRearmCooldown)
            {
                _lastRealtimeCallbackRearmAt = now;
                var rearmStatus = _engine.RearmRequestedMode();
                AppendLog($"Realtime callback re-armed after callback state drop: {rearmStatus}");
            }

            return;
        }

        if (snapshot.SampleRate <= 0 || snapshot.BlockSize <= 0)
        {
            _realtimeCallbackMonitorInitialized = false;
            return;
        }

        var bufferCount = snapshot.BufferInCount + snapshot.BufferOutCount + snapshot.BufferMainCount;
        var callbackActivityCount = bufferCount + snapshot.CommandCount;
        if (!_realtimeCallbackMonitorInitialized)
        {
            _realtimeCallbackMonitorInitialized = true;
            _lastRealtimeCallbackBufferCount = callbackActivityCount;
            _lastRealtimeCallbackSampleRate = snapshot.SampleRate;
            _lastRealtimeCallbackBlockSize = snapshot.BlockSize;
            _lastRealtimeCallbackActivityAt = now;
            _lastRealtimeFormatChangeAt = now;
            return;
        }

        if (snapshot.SampleRate != _lastRealtimeCallbackSampleRate ||
            snapshot.BlockSize != _lastRealtimeCallbackBlockSize)
        {
            _lastRealtimeCallbackSampleRate = snapshot.SampleRate;
            _lastRealtimeCallbackBlockSize = snapshot.BlockSize;
            _lastRealtimeCallbackBufferCount = callbackActivityCount;
            _lastRealtimeCallbackActivityAt = now;
            _lastRealtimeFormatChangeAt = now;
            _realtimeCallbackRecoveryAttempts = 0;
            _pendingRealtimeFormatRecovery = true;
            return;
        }

        if (_pendingRealtimeFormatRecovery &&
            now - _lastRealtimeFormatChangeAt >= RealtimeCallbackFormatSettleTime &&
            now - _lastRealtimeFormatRecoveryAt >= RealtimeCallbackRearmCooldown)
        {
            _pendingRealtimeFormatRecovery = false;
            _lastRealtimeFormatRecoveryAt = now;
            _lastRealtimeCallbackRearmAt = now;
            _lastRealtimeCallbackActivityAt = now;
            _lastRealtimeCallbackBufferCount = callbackActivityCount;
            _realtimeCallbackRecoveryAttempts = 0;

            var prepareResult = _engine.EnsureRealtimePrepared(out var prepareStatus);
            var rearmStatus = _engine.RearmRequestedMode();
            var preparePrefix = prepareResult < 0 ? "prepare failed" : "prepare";
            AppendLog($"Realtime callback recovered after format change ({snapshot.SampleRate} Hz / {snapshot.BlockSize} spl); {preparePrefix}: {prepareStatus}; callback re-arm: {rearmStatus}");
            _realtimeCallbackMonitorInitialized = false;
            return;
        }

        if (callbackActivityCount != _lastRealtimeCallbackBufferCount)
        {
            _lastRealtimeCallbackBufferCount = callbackActivityCount;
            _lastRealtimeCallbackActivityAt = now;
            _realtimeCallbackRecoveryAttempts = 0;
            return;
        }

        if (!HasRealtimeCallbackWork())
        {
            return;
        }

        var staleFor = now - _lastRealtimeCallbackActivityAt;
        var stableFor = now - _lastRealtimeFormatChangeAt;
        var cooldownFor = now - _lastRealtimeCallbackRearmAt;
        var recoveryCooldown = _realtimeCallbackRecoveryAttempts >= 3
            ? RealtimeCallbackRecoverySlowCooldown
            : RealtimeCallbackRearmCooldown;
        if (staleFor < RealtimeCallbackStaleThreshold ||
            stableFor < RealtimeCallbackFormatSettleTime ||
            cooldownFor < recoveryCooldown)
        {
            return;
        }

        _lastRealtimeCallbackActivityAt = now;
        _lastRealtimeCallbackBufferCount = callbackActivityCount;
        _realtimeCallbackRecoveryAttempts++;

        // Counter staleness is not enough evidence to restart a live audio callback.
        // Re-arming here caused audible glitches at high sample rates.
    }

    private bool HasRealtimeCallbackWork() => !IsInsertAsioPatchExclusiveActive() && (_engine.RequestedMode != CallbackMode.None || ComputeActiveCallbackMode() != CallbackMode.None);

    private void ForceDisconnectRealtimeCallbackForInsertAsio(string reason)
    {
        var status = _engine.ForceDisconnectRealtimeCallback();
        _realtimeCallbackMonitorInitialized = false;
        _pendingRealtimeFormatRecovery = false;
        _realtimeCallbackRecoveryAttempts = 0;
        AppendLog($"Realtime callback disconnected for ASIO Patch {reason}: {status}");
    }

    private void MaybeRestartInsertAsioAfterFormatChange()
    {
        if (!InsertAsioPatchControlEnabled)
        {
            return;
        }

        if (_insertAsioFormatRestartInProgress)
        {
            return;
        }

        if (!_engine.IsInsertAsioOpen && !_settings.InsertAsioAutoStart)
        {
            return;
        }

        _insertAsioFormatRestartInProgress = true;
        try
        {
            if (!_engine.IsInsertAsioOpen && _settings.InsertAsioAutoStart)
            {
                RestartInsertAsioLikeButtons("closed after format change");
                return;
            }

            var result = _engine.RestartInsertAsioIfFormatChanged(_kind, out var restartStatus);
            if (result == 0)
            {
                return;
            }

            InsertAsioStatusTextBlock.Text = restartStatus;
            if (result < 0)
            {
                AppendLog($"Insert ASIO format monitor restart failed: {restartStatus}");
                return;
            }

            AppendLog(restartStatus);
            if (_engine.IsInsertAsioRunning)
            {
                ApplyInsertAsioPatchSelection();
                RefreshEndpointButtonSelection();
                _settings.InsertAsioAutoStart = true;
                SetInsertAsioAutoStartCheckBox(true);
                QueueSave();
            }

            RefreshAfterInsertAsioStateChange();
        }
        finally
        {
            _insertAsioFormatRestartInProgress = false;
        }
    }

    private void RestartInsertAsioLikeButtons(string reason)
    {
        if (!InsertAsioPatchControlEnabled)
        {
            return;
        }

        ForceDisconnectRealtimeCallbackForInsertAsio($"auto-restart {reason}");
        var stopStatus = _engine.StopInsertAsio();
        InsertAsioStatusTextBlock.Text = stopStatus;
        AppendLog($"Insert ASIO auto-restart ({reason}) stop: {stopStatus}");

        var startStatus = _engine.StartInsertAsio(_kind);
        InsertAsioStatusTextBlock.Text = startStatus;
        AppendLog($"Insert ASIO auto-restart ({reason}) start: {startStatus}");

        if (_engine.IsInsertAsioRunning)
        {
            ApplyInsertAsioPatchSelection();
            RefreshEndpointButtonSelection();
            _settings.InsertAsioAutoStart = true;
            SetInsertAsioAutoStartCheckBox(true);
            QueueSave();
        }

        RefreshAfterInsertAsioStateChange();
    }

    private void ShowPluginScanWindow()
    {
        if (_pluginScanWindow is null)
        {
            _pluginScanWindow = new PluginScanProgressWindow
            {
                Owner = this
            };
            _pluginScanWindow.Closed += (_, _) => _pluginScanWindow = null;
        }

        if (!_pluginScanWindow.IsVisible)
        {
            _pluginScanWindow.Show();
        }

        _pluginScanWindow.Activate();
    }

    private void UpdatePluginScanProgress(bool writeHeartbeat)
    {
        if (!_pluginScanInProgress)
        {
            return;
        }

        var elapsed = DateTimeOffset.Now - _pluginScanStartedAt;
        var seconds = Math.Max(0, (int)Math.Floor(elapsed.TotalSeconds));
        var nativeProgress = _engine.PluginScanProgress();
        var compactProgress = PluginScanProgressWindow.CompactStatus(nativeProgress);
        _pluginScanWindow?.UpdateProgress(nativeProgress, elapsed);
        UpdateHostActivity(string.IsNullOrWhiteSpace(compactProgress)
            ? $"Scanning VST folders: {_pluginScanLabel} | {seconds}s | file inventory"
            : $"Scanning VST folders: {_pluginScanLabel} | {seconds}s | {compactProgress}");

        if (!writeHeartbeat || seconds < _pluginScanLastLogSecond + 5)
        {
            return;
        }

        _pluginScanLastLogSecond = seconds;
        AppendLog(string.IsNullOrWhiteSpace(compactProgress)
            ? $"Plugin scan still running ({seconds}s). File inventory is still walking the selected plugin folders."
            : $"Plugin scan still running ({seconds}s): {compactProgress}");
    }

    private static string CompactPluginLoadProgress(string rawProgress)
    {
        if (string.IsNullOrWhiteSpace(rawProgress))
        {
            return string.Empty;
        }

        var stage = string.Empty;
        var detail = string.Empty;
        foreach (var rawLine in rawProgress.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = rawLine.IndexOf('=');
            if (separator <= 0)
            {
                continue;
            }

            var key = rawLine[..separator].Trim();
            var value = rawLine[(separator + 1)..].Trim();
            if (key.Equals("stage", StringComparison.OrdinalIgnoreCase))
            {
                stage = value;
            }
            else if (key.Equals("detail", StringComparison.OrdinalIgnoreCase))
            {
                detail = value;
            }
        }

        if (string.IsNullOrWhiteSpace(stage))
        {
            return string.Empty;
        }

        if (string.IsNullOrWhiteSpace(detail))
        {
            return stage;
        }

        var compactDetail = detail;
        var separatorIndex = detail.IndexOf('|');
        if (separatorIndex >= 0 && separatorIndex + 1 < detail.Length)
        {
            compactDetail = detail[(separatorIndex + 1)..].Trim();
        }

        return $"{stage}: {compactDetail}";
    }

    private void CopyDiagnosticsButton_Click(object sender, RoutedEventArgs e)
    {
        FlushQueuedChannelChanges();
        ApplyEngineState();
        UpdateLiveStatusText();

        var text = BuildDiagnosticsText();
        Clipboard.SetText(text);
        AppendLog("Diagnostics copied to clipboard.");
    }

    private string BuildDiagnosticsText()
    {
        var routes = AllDirectRoutes().ToArray();
        var pluginPassthroughRoutes = AllVstCanvasPassthroughRoutes().ToArray();
        var buses = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind);
        var builder = new StringBuilder();

        builder.AppendLine("Elka VoiceMeeter FX Host diagnostics");
        builder.AppendLine($"Time: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine($"Voicemeeter kind: {_kind}");
        builder.AppendLine($"Selected side: {_selectedMode}");
        builder.AppendLine($"Workspace view: {_workspaceView}");
        builder.AppendLine($"Computed callback mode: {ComputeActiveCallbackMode()}");
        builder.AppendLine($"Engine requested mode: {_engine.RequestedMode}");
        builder.AppendLine($"Engine status: {_engine.StatusText}");
        builder.AppendLine($"Callback debug: {_engine.CallbackDebugText}");
        builder.AppendLine($"Probe: {_engine.ProbeText}");
        if (_engine.SelectedStripSignalStatus is { Length: > 0 } signalStatus)
        {
            builder.AppendLine($"Signal status: {signalStatus}");
        }

        if (routes.Any(static route => route.Mode == CallbackMode.Input) &&
            _engine.InputSourceVisibilityWarning is { Length: > 0 } inputWarning)
        {
            builder.AppendLine($"Warning: {inputWarning}");
        }

        if (routes.Any(static route => route.Mode == CallbackMode.Main) &&
            _engine.MainSourceVisibilityWarning is { Length: > 0 } warning)
        {
            builder.AppendLine($"Warning: {warning}");
        }

        builder.AppendLine($"Route summary: {RouteSummaryTextBlock.Text}");
        builder.AppendLine($"Channel route summary: {CrossRouteSummaryTextBlock.Text}");
        builder.AppendLine();

        if (_selectedChannelSettings is null)
        {
            builder.AppendLine("Selected endpoint: none");
        }
        else
        {
            var settings = _selectedChannelSettings;
            builder.AppendLine("Selected endpoint");
            builder.AppendLine($"  Name: {settings.Endpoint.DisplayName}");
            builder.AppendLine($"  Mode: {settings.Mode}");
            builder.AppendLine($"  Key: {settings.Key}");
            builder.AppendLine($"  Channel range zero-based: {settings.Endpoint.Range.Start}-{settings.Endpoint.Range.End}");
            builder.AppendLine($"  Channel count: {settings.Endpoint.ChannelCount}");
            if (IsInputPatchBypassEndpoint(settings.Mode, settings.Endpoint, out var patchExplanation))
            {
                builder.AppendLine($"  Input FX unavailable: {patchExplanation}");
            }

            builder.AppendLine($"  Main callback send: {settings.PostInsertSend}");
            builder.AppendLine($"  Pin mode: {settings.PinMode}");
            builder.AppendLine($"  Selected route bus index: {_selectedCrossRouteBusIndex}");
            builder.AppendLine($"  Expanded route bus index: {_expandedCrossRouteBusIndex}");
            builder.AppendLine("  Channels:");
            for (var offset = 0; offset < settings.Endpoint.ChannelCount; offset++)
            {
                var destinations = settings.RouteDestinations[offset]
                    .Select(destination =>
                    {
                        var busIndex = Math.Clamp(destination.BusIndex, 0, Math.Max(0, buses.Count - 1));
                        var busName = buses.Count > 0 ? buses[busIndex].Name : "no bus";
                        return $"{busName} ch {destination.ChannelOffset + 1} delay {destination.DelayMilliseconds:0.0} ms gain {destination.GainDecibels:0.0} dB";
                    });
                builder.AppendLine(
                    $"    {offset + 1}: enabled={settings.Enabled[offset]}, vol={settings.VolumePercent[offset]:0.0}%, delay={settings.DelayMilliseconds[offset]:0.0} ms, route={settings.RouteEnabled[offset]}, muteNormal={settings.RouteMuteNormal[offset]}, destinations=[{string.Join("; ", destinations)}]");
            }

            builder.AppendLine();
        }

        builder.AppendLine($"Direct routes: {routes.Length}");
        builder.AppendLine($"  Input+Output callback routes: {routes.Count(static route => route.Mode == CallbackMode.Input)}");
        builder.AppendLine($"  Main callback routes: {routes.Count(static route => route.Mode == CallbackMode.Main)}");
        builder.AppendLine($"  Output routes: {routes.Count(static route => route.Mode == CallbackMode.Output)}");
        foreach (var route in routes)
        {
            builder.AppendLine(
                $"  {route.Mode}: src {route.SourceChannel + 1} -> dst {route.DestinationChannel + 1}, delay {route.DelayMilliseconds} ms, gain {route.GainPercent}%, muteNormal={route.MuteNormal}, name={route.Name}");
        }

        builder.AppendLine();
        builder.AppendLine($"VST canvas passthrough routes: {pluginPassthroughRoutes.Length}");
        foreach (var route in pluginPassthroughRoutes)
        {
            var destinationLabel = route.DestinationChannel >= 0
                ? $"dst {route.DestinationChannel + 1}"
                : "sink";
            builder.AppendLine($"  {route.Mode}: src {route.SourceChannel + 1} -> {destinationLabel}, name={route.Name}");
        }

        return builder.ToString();
    }

    private bool HasSelectedMainCallbackRoutes()
    {
        return _selectedChannelSettings is { PostInsertSend: true } settings &&
               !IsInputPatchBypassEndpoint(settings.Mode, settings.Endpoint, out _) &&
               settings.RouteEnabled.Any(static enabled => enabled);
    }

    private bool HasSelectedInputOutputCallbackRoutes()
    {
        return _selectedChannelSettings is { PostInsertSend: false } settings &&
               !IsInputPatchBypassEndpoint(settings.Mode, settings.Endpoint, out _) &&
               settings.RouteEnabled.Any(static enabled => enabled);
    }

    private void SelectWorkspaceView(WorkspaceView view)
    {
        if (!_advancedModeActive && view == WorkspaceView.Channels)
            view = WorkspaceView.Vst;
        _workspaceView = view;
        ChannelsWorkspaceView.Visibility = view == WorkspaceView.Channels ? Visibility.Visible : Visibility.Collapsed;
        VstWorkspaceView.Visibility = view == WorkspaceView.Vst ? Visibility.Visible : Visibility.Collapsed;
        SetWorkspaceButtonTone(ChannelsWorkspaceButton, view == WorkspaceView.Channels);
        SetAccentButtonTone(VstWorkspaceButton, view == WorkspaceView.Vst, "VstAccentBrush", "NeutralBrush");
        if (view == WorkspaceView.Vst && CoerceVstRouteViewForInsertAsio())
        {
            BuildEndpointButtons();
        }
        RefreshVstRouteViewButtons();

        if (view == WorkspaceView.Channels)
        {
            BuildChannelStrips();
            return;
        }

        RebuildRoutingCanvas();
    }

    private void SelectVstInputCanvasRouteView(VstInputCanvasRouteView view)
    {
        if (!_advancedModeActive && view == VstInputCanvasRouteView.DirectOutput)
            return;
        if (view == VstInputCanvasRouteView.DirectOutput && IsInsertAsioPatchExclusiveActive())
        {
            AppendLog("In -> Out is unavailable while ASIO Patch is running.");
            CoerceVstRouteViewForInsertAsio();
            RefreshVstRouteViewButtons();
            RebuildRoutingCanvas();
            return;
        }

        var sideModeChanged = false;
        _vstCanvasMode = CallbackMode.Input;
        _vstInputCanvasRouteView = view;

        if (view == VstInputCanvasRouteView.InputReturn || _selectedMode == CallbackMode.Main)
        {
            sideModeChanged = _selectedMode != CallbackMode.Input;
            SetSelectedSideMode(CallbackMode.Input);
        }

        RefreshVstRouteViewButtons();
        if (sideModeChanged)
        {
            BuildEndpointButtons();
        }

        RebuildRoutingCanvas();
    }

    private void SelectVstOutputCanvasRouteView()
    {
        if (IsInsertAsioPatchExclusiveActive())
        {
            AppendLog("Out -> Out is unavailable while ASIO Patch is running.");
            CoerceVstRouteViewForInsertAsio();
            RefreshVstRouteViewButtons();
            RebuildRoutingCanvas();
            return;
        }

        var sideModeChanged = _selectedMode != CallbackMode.Output;
        _vstCanvasMode = CallbackMode.Output;
        SetSelectedSideMode(CallbackMode.Output);

        if (sideModeChanged)
        {
            BuildEndpointButtons();
        }

        RebuildRoutingCanvas();
    }

    private void RefreshVstRouteViewButtons()
    {
        var showRouteView = _workspaceView == WorkspaceView.Vst;
        var insertAsioRouteLock = IsInsertAsioPatchExclusiveActive();
        VstRouteViewPanel.Visibility = showRouteView ? Visibility.Visible : Visibility.Collapsed;
        SetWorkspaceButtonTone(
            VstInputReturnButton,
            _vstCanvasMode == CallbackMode.Input &&
            _vstInputCanvasRouteView == VstInputCanvasRouteView.InputReturn);
        SetWorkspaceButtonTone(
            VstInputDirectButton,
            _vstCanvasMode == CallbackMode.Input &&
            _vstInputCanvasRouteView == VstInputCanvasRouteView.DirectOutput);
        SetWorkspaceButtonTone(VstOutputReturnButton, _vstCanvasMode == CallbackMode.Output);

        VstInputReturnButton.IsEnabled = showRouteView;
        VstInputDirectButton.IsEnabled = _advancedModeActive && showRouteView && !insertAsioRouteLock;
        VstOutputReturnButton.IsEnabled = showRouteView && !insertAsioRouteLock;
        VstInputDirectButton.Opacity = VstInputDirectButton.IsEnabled ? 1.0 : 0.45;
        VstOutputReturnButton.Opacity = VstOutputReturnButton.IsEnabled ? 1.0 : 0.45;

        var lockedTip = "Unavailable while ASIO Patch is running. ASIO Patch owns the insert driver and disconnects the normal VoiceMeeter callback routes.";
        VstInputDirectButton.ToolTip = insertAsioRouteLock ? lockedTip : null;
        VstOutputReturnButton.ToolTip = insertAsioRouteLock ? lockedTip : null;
    }

    private bool CoerceVstRouteViewForInsertAsio()
    {
        if (!IsInsertAsioPatchExclusiveActive())
        {
            return false;
        }

        if (_vstCanvasMode != CallbackMode.Output &&
            (_vstCanvasMode != CallbackMode.Input || _vstInputCanvasRouteView != VstInputCanvasRouteView.DirectOutput))
        {
            return false;
        }

        var sideModeChanged = _selectedMode != CallbackMode.Input;
        _vstCanvasMode = CallbackMode.Input;
        _vstInputCanvasRouteView = VstInputCanvasRouteView.InputReturn;
        if (sideModeChanged)
        {
            SetSelectedSideMode(CallbackMode.Input);
        }

        return sideModeChanged;
    }

    private void RefreshSideModeButtonAvailability()
    {
        var insertAsioLocked = IsInsertAsioPatchExclusiveActive();
        var lockedTip = "Unavailable while ASIO Patch is running. ASIO Patch uses the input insert path only.";

        InputModeButton.IsEnabled = true;
        InputModeButton.Opacity = 1.0;
        OutputModeButton.IsEnabled = !insertAsioLocked;
        MainModeButton.IsEnabled = _advancedModeActive && !insertAsioLocked;
        OutputModeButton.Opacity = insertAsioLocked ? 0.45 : 1.0;
        MainModeButton.Opacity = insertAsioLocked ? 0.45 : 1.0;
        OutputModeButton.ToolTip = insertAsioLocked ? lockedTip : null;
        MainModeButton.ToolTip = insertAsioLocked ? lockedTip : null;
    }

    private void SetButtonTone(Button button, bool selected)
    {
        button.Background = selected
            ? (Brush)FindResource("DelayAccentBrush")
            : (Brush)FindResource("NeutralBrush");
        button.Foreground = selected
            ? new SolidColorBrush(Color.FromRgb(6, 19, 22))
            : (Brush)FindResource("TextBrush");
    }

    private void SetWorkspaceButtonTone(Button button, bool selected)
    {
        SetAccentButtonTone(button, selected, "RouteAccentBrush", "NeutralBrush");
    }

    private void SetAccentButtonTone(Button button, bool selected, string accentBrushKey, string inactiveBrushKey)
    {
        var accent = (Brush)FindResource(accentBrushKey);
        button.Background = selected
            ? accent
            : (Brush)FindResource(inactiveBrushKey);
        button.BorderBrush = accent;
        button.Foreground = selected
            ? new SolidColorBrush(Color.FromRgb(6, 19, 22))
            : (Brush)FindResource("TextBrush");
    }

    private void UpdatePluginFormatButtons()
    {
        var filter = SanitizePluginFormatFilter(_settings.PluginFormatFilter);
        _settings.PluginFormatFilter = filter;
        SetAccentButtonTone(PluginFormatAllButton, filter == PluginFormatFilter.All, "VstAccentBrush", "VstActiveBrush");
        SetAccentButtonTone(PluginFormatVst3Button, filter == PluginFormatFilter.Vst3, "VstAccentBrush", "VstActiveBrush");
        SetAccentButtonTone(PluginFormatVst2Button, filter == PluginFormatFilter.Vst2, "VstAccentBrush", "VstActiveBrush");
    }

    private void SetPluginScanControlsEnabled(bool enabled)
    {
        UpdateCanvasHistoryButtons();
        ScanButton.IsEnabled = enabled;
        AddNodeButton.IsEnabled = enabled;
        PluginSearchTextBox.IsEnabled = true;
        PluginSearchTextBox.IsReadOnly = !enabled;
        PluginSearchTextBox.Cursor = enabled ? Cursors.IBeam : Cursors.AppStarting;
        PluginFoldersListBox.IsEnabled = enabled;
        PluginFoldersListBox.Cursor = enabled ? Cursors.Arrow : Cursors.AppStarting;
        RemovePluginFolderButton.IsEnabled = enabled && PluginFoldersListBox.SelectedItem is PluginFolderListItem { IsDefault: false };
        PluginListBox.IsEnabled = true;
        PluginListBox.IsHitTestVisible = true;
        PluginListBox.Cursor = enabled ? Cursors.Arrow : Cursors.AppStarting;
        PluginFormatAllButton.IsEnabled = enabled;
        PluginFormatVst3Button.IsEnabled = enabled;
        PluginFormatVst2Button.IsEnabled = enabled;
    }

    private static PluginFormatFilter SanitizePluginFormatFilter(PluginFormatFilter filter)
    {
        return filter is PluginFormatFilter.All or PluginFormatFilter.Vst2 or PluginFormatFilter.Vst3
            ? filter
            : PluginFormatFilter.All;
    }

    private static string PluginFormatFilterLabel(PluginFormatFilter filter)
    {
        return SanitizePluginFormatFilter(filter) switch
        {
            PluginFormatFilter.Vst2 => "VST2 only",
            PluginFormatFilter.Vst3 => "VST3 only",
            _ => "VST2 + VST3"
        };
    }

    private void RefreshEngineCallbackMode()
    {
        if (_startupEngineDelayActive)
        {
            SyncOutputBoosts(CallbackMode.None);
            _engine.ForceDisconnectRealtimeCallback();
            return;
        }

        SyncInputCallbackSuppression();
        ApplyVstCanvasPassthroughRoutes();

        if (IsInsertAsioPatchExclusiveActive())
        {
            SyncOutputBoosts(CallbackMode.Input);
            _engine.ForceDisconnectRealtimeCallback();
            return;
        }

        var activeMode = ComputeActiveCallbackMode();
        SyncOutputBoosts(activeMode);
        _engine.SetRequestedMode(activeMode);
    }

    private bool IsInsertAsioPatchExclusiveActive() =>
        InsertAsioPatchControlEnabled && _engine.IsInsertAsioRunning;

    private CallbackMode ComputeActiveCallbackMode()
    {
        var active = CallbackMode.None;

        foreach (var settings in _settingsByEndpoint.Values)
        {
            if (_advancedModeActive && settings.HasActiveChannels && !IsInputPatchBypassEndpoint(settings.Mode, settings.Endpoint, out _))
            {
                active |= settings.Mode;
            }
        }

        foreach (var node in _settings.PluginNodes.Where(PluginNodeHasCallbackWork))
        {
            active |= node.Mode;
        }

        foreach (var connection in _settings.CanvasConnections.Where(static connection => connection.Kind == ConnectionEndpointToEndpoint))
        {
            active |= EndpointToEndpointRouteMode(connection.FromMode, connection.ToMode);
        }

        foreach (var connection in _settings.CanvasConnections.Where(IsExternalGroupConnection))
        {
            active |= connection.FromMode;
            active |= connection.ToMode;
        }

        var directRoutes = AllDirectRoutes().ToArray();
        if (directRoutes.Any(static route => route.Mode == CallbackMode.Input))
        {
            active |= CallbackMode.Input | CallbackMode.Output;
        }

        foreach (var mode in directRoutes.Select(static route => route.Mode).Distinct())
        {
            active |= mode;
        }

        return active & _engine.AllowedCallbackModes;
    }

    private bool PluginNodeHasCallbackWork(PluginNodeSnapshot node) =>
        !node.MissingPlugin &&
        _settings.CanvasConnections.Any(connection =>
            connection.FromSlot == node.Slot ||
            connection.ToSlot == node.Slot);

    private void BuildEndpointButtons()
    {
        EndpointButtonsPanel.Children.Clear();
        var endpointMode = EndpointModeForCurrentSide();
        var endpoints = VoicemeeterIoLayout.GetEndpoints(endpointMode, _kind);
        var selectedEndpointName = SelectedEndpointNameForMode(endpointMode) ?? _settings.SelectedEndpointName;
        var endpointToSelect = endpoints.FirstOrDefault(endpoint => endpoint.Name == selectedEndpointName)
            ?? (_selectedChannelSettings?.Mode == endpointMode
                ? endpoints.FirstOrDefault(endpoint => endpoint.Key(endpointMode) == _selectedChannelSettings.Key)
                : null)
            ?? endpoints.FirstOrDefault();

        foreach (var endpoint in endpoints)
        {
            var key = endpoint.Key(endpointMode);
            var selected = endpoint == endpointToSelect;
            var patchBypassed = IsInputPatchBypassEndpoint(endpointMode, endpoint, out var patchExplanation);
            var active = !patchBypassed &&
                         _settingsByEndpoint.TryGetValue(key, out var settings) &&
                         settings.HasActiveChannels;
            var hueStroke = EndpointHueStrokeBrush(key);
            var button = new Button
            {
                Content = patchBypassed ? $"{endpoint.DisplayName}  bus only" : endpoint.DisplayName,
                Tag = key,
                Margin = new Thickness(0, 0, 8, 8),
                MinWidth = 104,
                Background = active
                    ? (Brush)FindResource("VolumeAccentBrush")
                    : selected
                        ? (Brush)FindResource("DelayAccentBrush")
                        : (Brush)FindResource("NeutralBrush"),
                Foreground = selected || active
                    ? new SolidColorBrush(Color.FromRgb(6, 19, 22))
                    : (Brush)FindResource("TextBrush"),
                BorderBrush = hueStroke ?? (Brush)FindResource("StrokeBrush"),
                BorderThickness = hueStroke is null ? new Thickness(1) : new Thickness(2),
                ContextMenu = BuildEndpointContextMenu(endpointMode, endpoint),
                Opacity = patchBypassed ? 0.54 : 1.0,
                ToolTip = patchBypassed ? patchExplanation : null
            };
            button.Click += (_, _) => SelectEndpoint(endpointMode, endpoint);
            EndpointButtonsPanel.Children.Add(button);
        }

        if (endpointToSelect is not null &&
            (_selectedChannelSettings is null ||
             _selectedChannelSettings.Mode != endpointMode ||
             _selectedChannelSettings.Key != endpointToSelect.Key(endpointMode)))
        {
            SelectEndpoint(endpointMode, endpointToSelect);
        }
    }

    private CallbackMode EndpointModeForCurrentSide()
    {
        return _selectedMode == CallbackMode.Output ? CallbackMode.Output : CallbackMode.Input;
    }

    private string? SelectedEndpointNameForMode(CallbackMode mode)
    {
        return mode == CallbackMode.Output
            ? _settings.SelectedOutputEndpointName
            : _settings.SelectedInputEndpointName;
    }

    private void RememberSelectedEndpoint(CallbackMode mode, IoEndpoint endpoint)
    {
        if (mode == CallbackMode.Output)
        {
            _settings.SelectedOutputEndpointName = endpoint.Name;
        }
        else
        {
            _settings.SelectedInputEndpointName = endpoint.Name;
        }

        _settings.SelectedEndpointName = endpoint.Name;
    }

    private bool IsInputPatchBypassEndpoint(CallbackMode mode, IoEndpoint endpoint, out string explanation)
    {
        explanation = string.Empty;
        if (!InsertAsioPatchControlEnabled || mode != CallbackMode.Input || endpoint is null || _engine.IsInsertAsioRunning)
        {
            return false;
        }

        var liveState = PatchInsertStateForEndpoint(endpoint);
        if (liveState == true)
        {
            explanation = $"{endpoint.Name} has VoiceMeeter Patch.insert enabled while ASIO Patch is stopped. Uncheck this input in ASIO Patch or VoiceMeeter System Settings to return it to the normal callback path.";
            return true;
        }

        if (liveState is null)
        {
            explanation = $"{endpoint.Name} has a mixed VoiceMeeter Patch.insert state while ASIO Patch is stopped. Clear the insert toggles for this input to return every channel to the normal callback path.";
            return true;
        }

        return false;
    }

    private bool IsInputPatchBypassChannel(CallbackMode mode, int channel, out string explanation)
    {
        explanation = string.Empty;
        var endpoint = EndpointForChannel(mode, channel);
        return endpoint is not null && IsInputPatchBypassEndpoint(mode, endpoint, out explanation);
    }

    private void SelectEndpoint(CallbackMode endpointMode, IoEndpoint endpoint)
    {
        _selectedEndpoint = endpoint;
        RememberSelectedEndpoint(endpointMode, endpoint);
        _selectedChannelSettings = GetOrCreateChannelSettings(endpointMode, endpoint);
        _selectedCrossRouteBusIndex = -1;
        _expandedCrossRouteBusIndex = -1;
        _lastSelectedPatchBypassState = null;
        RefreshEndpointButtonSelection();
        BuildChannelStrips();
        RefreshEngineCallbackMode();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void SelectCanvasEndpoint(CallbackMode endpointMode, IoEndpoint endpoint)
    {
        var sideMode = endpointMode == CallbackMode.Output ? CallbackMode.Output : CallbackMode.Input;
        RememberSelectedEndpoint(endpointMode, endpoint);
        SetSelectedSideMode(sideMode);
        BuildEndpointButtons();
    }
private void RefreshEndpointButtonSelection()
    {
        RefreshSideModeButtonAvailability();
        var selectedKey = _selectedChannelSettings?.Key;
        foreach (var child in EndpointButtonsPanel.Children.OfType<Button>())
        {
            var key = child.Tag as string;
            var selected = key == selectedKey;
            var endpoint = EndpointForKey(key);
            var mode = EndpointModeForCurrentSide();
            var patchExplanation = string.Empty;
            var patchBypassed = endpoint is not null && IsInputPatchBypassEndpoint(mode, endpoint, out patchExplanation);
            var active = key is not null &&
                         _settingsByEndpoint.TryGetValue(key, out var settings) &&
                         !patchBypassed &&
                         settings.HasActiveChannels;
            var hueStroke = key is null ? null : EndpointHueStrokeBrush(key);
            child.Background = active
                ? (Brush)FindResource("VolumeAccentBrush")
                : selected
                    ? (Brush)FindResource("DelayAccentBrush")
                    : (Brush)FindResource("NeutralBrush");
            child.Foreground = selected || active
                ? new SolidColorBrush(Color.FromRgb(6, 19, 22))
                : (Brush)FindResource("TextBrush");
            child.BorderBrush = hueStroke ?? (Brush)FindResource("StrokeBrush");
            child.BorderThickness = hueStroke is null ? new Thickness(1) : new Thickness(2);
            child.Opacity = patchBypassed ? 0.54 : 1.0;
            child.ToolTip = patchBypassed ? patchExplanation : null;
            if (endpoint is not null)
            {
                child.Content = patchBypassed ? $"{endpoint.DisplayName}  bus only" : endpoint.DisplayName;
            }
        }
    }

    private ContextMenu BuildEndpointContextMenu(CallbackMode mode, IoEndpoint endpoint, bool outputSide = false,
        int? monitorStream = null)
    {
        var menu = new ContextMenu();
#if FXHOST_REWORKED
        if (monitorStream == null) menu.Items.Add(CreateNodeMenuItem("Open FX Chain", () => OpenChain(mode, endpoint)));
#endif
        menu.Items.Add(CreateNodeMenuItem("Signal Monitor", () => OpenSignalMonitor(mode, endpoint, outputSide, monitorStream)));
        var hotkeyTarget = EndpointHotkeyReference(mode, endpoint, outputSide);
        menu.Items.Add(CreateNodeMenuItem("Hotkey", () => ShowEditorHotkeys(this, selectedEndpoint: hotkeyTarget)));
        menu.Items.Add(CreateNodeMenuItem("Select Section", () => SelectCanvasEndpoint(mode, endpoint)));
        menu.Items.Add(new Separator());
        var patchBypassed = IsInputPatchBypassEndpoint(mode, endpoint, out var patchExplanation);
        if (patchBypassed)
        {
            menu.Items.Add(new MenuItem
            {
                Header = "Input FX unavailable: patch/bus path",
                IsEnabled = false,
                ToolTip = patchExplanation
            });
            menu.Items.Add(new Separator());
        }

        if (CanChangeEndpointPinMode(endpoint))
        {
            var currentMode = EndpointPinModeFor(mode, endpoint);
            var minimize = CreateNodeMenuItem("Minimize Pins", () => SetEndpointPinMode(mode, endpoint, EndpointPinMode.Stereo));
            minimize.IsCheckable = true;
            minimize.IsChecked = currentMode == EndpointPinMode.Stereo;
            minimize.IsEnabled = !patchBypassed;
            menu.Items.Add(minimize);

            var expand = CreateNodeMenuItem($"Expand Pins ({endpoint.ChannelCount})", () => SetEndpointPinMode(mode, endpoint, EndpointPinMode.Full));
            expand.IsCheckable = true;
            expand.IsChecked = currentMode == EndpointPinMode.Full;
            expand.IsEnabled = !patchBypassed;
            menu.Items.Add(expand);
            menu.Items.Add(new Separator());
        }

        var hueMenu = new MenuItem { Header = "Route Hue" };
        var currentHue = EndpointRouteHueKey(endpoint.Key(mode));
        var none = CreateNodeMenuItem("None", () => SetEndpointRouteHue(mode, endpoint, string.Empty));
        none.IsCheckable = true;
        none.IsChecked = string.IsNullOrEmpty(currentHue);
        hueMenu.Items.Add(none);
        foreach (var hue in RouteHueChoices)
        {
            var item = CreateNodeMenuItem(hue.Name, () => SetEndpointRouteHue(mode, endpoint, hue.Key));
            item.IsCheckable = true;
            item.IsChecked = currentHue == hue.Key;
            hueMenu.Items.Add(item);
        }

        hueMenu.Items.Add(new Separator());
        var customLabel = IsCustomRouteHueKey(currentHue)
            ? $"Custom ({CustomRouteHueDisplayHex(currentHue)})"
            : "Custom...";
        var custom = CreateNodeMenuItem(customLabel, () => ChooseCustomEndpointRouteHue(mode, endpoint));
        custom.IsCheckable = true;
        custom.IsChecked = IsCustomRouteHueKey(currentHue);
        hueMenu.Items.Add(custom);

        menu.Items.Add(hueMenu);
        return menu;
    }

    private ContextMenu BuildCanvasPinContextMenu(CanvasPinInfo pinInfo, ContextMenu? baseMenu = null)
    {
        var menu = baseMenu ?? new ContextMenu();
        var connections = _settings.CanvasConnections
            .Where(connection => ConnectionTouchesPin(connection, pinInfo))
            .ToList();

        if (connections.Count == 0)
        {
            return menu;
        }

        if (menu.Items.Count > 0)
        {
            menu.Items.Add(new Separator());
        }

        if (connections.Count == 1)
        {
            var connection = connections[0];
            menu.Items.Add(CreateNodeMenuItem("Disconnect Cable", () => DisconnectCanvasConnection(connection)));
            return menu;
        }

        var disconnectMenu = new MenuItem { Header = "Disconnect Cable" };
        foreach (var connection in connections)
        {
            disconnectMenu.Items.Add(CreateNodeMenuItem(CanvasConnectionLabel(connection), () => DisconnectCanvasConnection(connection)));
        }

        menu.Items.Add(disconnectMenu);
        return menu;
    }

    private bool ConnectionTouchesPin(CanvasConnectionSnapshot connection, CanvasPinInfo pinInfo)
    {
        return pinInfo.Kind switch
        {
            PinEndpointSource => connection.FromKind == PinEndpointSource &&
                                 connection.FromMode == pinInfo.Mode &&
                                 connection.FromChannel == pinInfo.Channel,
            PinEndpointDestination => connection.ToKind == PinEndpointDestination &&
                                      connection.ToMode == pinInfo.Mode &&
                                      connection.ToChannel == pinInfo.Channel,
            PinNodeInput => connection.ToKind == PinNodeInput &&
                            pinInfo.Node is not null &&
                            connection.ToSlot == pinInfo.Node.Slot &&
                            connection.ToPin == pinInfo.Pin,
            PinNodeOutput => connection.FromKind == PinNodeOutput &&
                             pinInfo.Node is not null &&
                             connection.FromSlot == pinInfo.Node.Slot &&
                             connection.FromPin == pinInfo.Pin,
            PinGroupInput => connection.ToKind == PinGroupInput &&
                             pinInfo.Group is not null &&
                             connection.ToGroupId == pinInfo.Group.Id &&
                             connection.ToPin == pinInfo.Pin,
            PinGroupOutput => connection.FromKind == PinGroupOutput &&
                              pinInfo.Group is not null &&
                              connection.FromGroupId == pinInfo.Group.Id &&
                              connection.FromPin == pinInfo.Pin,
            _ => false
        };
    }

    private string CanvasConnectionLabel(CanvasConnectionSnapshot connection)
    {
        return connection.Kind switch
        {
            ConnectionEndpointToEndpoint => $"CH {connection.FromChannel + 1} -> CH {connection.ToChannel + 1}",
            ConnectionEndpointToNode => $"CH {connection.FromChannel + 1} -> node input {connection.ToPin + 1}",
            ConnectionNodeToEndpoint => $"node output {connection.FromPin + 1} -> CH {connection.ToChannel + 1}",
            ConnectionNodeToNode => $"node output {connection.FromPin + 1} -> node input {connection.ToPin + 1}",
            ConnectionGroupInputToNode => $"group input {connection.FromPin + 1} -> node input {connection.ToPin + 1}",
            ConnectionNodeToGroupOutput => $"node output {connection.FromPin + 1} -> group output {connection.ToPin + 1}",
            ConnectionEndpointToGroupInput => $"CH {connection.FromChannel + 1} -> {GroupNameForLabel(connection.ToGroupId)} input {connection.ToPin + 1}",
            ConnectionGroupOutputToEndpoint => $"{GroupNameForLabel(connection.FromGroupId)} output {connection.FromPin + 1} -> CH {connection.ToChannel + 1}",
            ConnectionNodeToGroupInput => $"node output {connection.FromPin + 1} -> {GroupNameForLabel(connection.ToGroupId)} input {connection.ToPin + 1}",
            ConnectionGroupOutputToNode => $"{GroupNameForLabel(connection.FromGroupId)} output {connection.FromPin + 1} -> node input {connection.ToPin + 1}",
            ConnectionGroupOutputToGroupInput => $"{GroupNameForLabel(connection.FromGroupId)} output {connection.FromPin + 1} -> {GroupNameForLabel(connection.ToGroupId)} input {connection.ToPin + 1}",
            _ => "Cable"
        };
    }

    private string GroupNameForLabel(string groupId)
    {
        return GroupById(groupId)?.Name ?? "Group";
    }

    private EndpointPinMode EndpointPinModeFor(CallbackMode mode, IoEndpoint endpoint)
    {
        return _settingsByEndpoint.TryGetValue(endpoint.Key(mode), out var settings)
            ? settings.PinMode
            : EndpointPinMode.Stereo;
    }

    private string EndpointPinModeLabel(CallbackMode mode, IoEndpoint endpoint)
    {
        return CanChangeEndpointPinMode(endpoint) && EndpointPinModeFor(mode, endpoint) == EndpointPinMode.Full
            ? $"Expanded {endpoint.ChannelCount}"
            : "Minimized";
    }

    private string EndpointPinModeLabel(CallbackMode mode, IoEndpoint endpoint, int visiblePinCount)
    {
        return EndpointPinModeLabel(mode, endpoint);
    }

    private void SetEndpointPinMode(CallbackMode mode, IoEndpoint endpoint, EndpointPinMode pinMode, bool refreshCallback = true)
    {
        if (!CanChangeEndpointPinMode(endpoint))
        {
            pinMode = EndpointPinMode.Stereo;
        }

        if (IsInputPatchBypassEndpoint(mode, endpoint, out var explanation))
        {
            AppendLog(explanation);
            return;
        }

        var settings = GetOrCreateChannelSettings(mode, endpoint);
        settings.PinMode = pinMode;

        if (_selectedChannelSettings?.Key == settings.Key)
        {
            _selectedChannelSettings = settings;
        }

        AppendLog($"{endpoint.DisplayName}: VST canvas pins set to {EndpointPinModeLabel(mode, endpoint)}.");
        if (refreshCallback) RefreshEngineCallbackMode();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void ExpandCanvasEndpointPins(CallbackMode mode, IoEndpoint endpoint)
    {
        if (!CanChangeEndpointPinMode(endpoint))
        {
            SelectCanvasEndpoint(mode, endpoint);
            return;
        }

        SetEndpointPinMode(mode, endpoint, EndpointPinMode.Full);
    }

    private void ToggleCanvasEndpointPins(CallbackMode mode, IoEndpoint endpoint)
    {
        if (!CanChangeEndpointPinMode(endpoint))
        {
            SelectCanvasEndpoint(mode, endpoint);
            return;
        }

        var nextMode = EndpointPinModeFor(mode, endpoint) == EndpointPinMode.Full
            ? EndpointPinMode.Stereo
            : EndpointPinMode.Full;
        SetEndpointPinMode(mode, endpoint, nextMode);
    }

    private static bool CanChangeEndpointPinMode(IoEndpoint endpoint)
    {
        return endpoint.ChannelCount > 2;
    }

    private string? EndpointRouteHueKey(string endpointKey)
    {
        return _settings.EndpointRouteHues.TryGetValue(endpointKey, out var hueKey) &&
               IsValidRouteHueKey(hueKey)
            ? hueKey
            : null;
    }

    private string? EndpointRouteHueKey(CallbackMode mode, int channel)
    {
        var endpoint = EndpointForChannel(mode, channel);
        return endpoint is null ? null : EndpointRouteHueKey(endpoint.Key(mode));
    }

    private Brush? EndpointHueStrokeBrush(string endpointKey)
    {
        return HueStrokeBrush(EndpointRouteHueKey(endpointKey));
    }

    private Brush? EndpointHueFillBrush(string endpointKey)
    {
        return HueFillBrush(EndpointRouteHueKey(endpointKey));
    }

    private Brush? HueStrokeBrush(string? hueKey)
    {
        var hue = RouteHueChoices.FirstOrDefault(choice => choice.Key == hueKey);
        if (hue is not null)
        {
            return BrushFromHex(hue.StrokeHex);
        }

        return TryParseCustomRouteHue(hueKey, out var color)
            ? new SolidColorBrush(color)
            : null;
    }

    private Brush? HueFillBrush(string? hueKey)
    {
        var hue = RouteHueChoices.FirstOrDefault(choice => choice.Key == hueKey);
        if (hue is not null)
        {
            return BrushFromHex(hue.FillHex);
        }

        return TryParseCustomRouteHue(hueKey, out var color)
            ? new SolidColorBrush(MixColor(Color.FromRgb(17, 23, 27), color, 0.32))
            : null;
    }

    private Brush WireStrokeBrush(string? hueKey)
    {
        return HueStrokeBrush(hueKey) ?? ThemeBrushOr("RouteAccentBrush", "#55C27A");
    }

    private Brush NodeBackgroundBrush(PluginNodeSnapshot node)
    {
        if (node.MissingPlugin)
        {
            return MissingPluginBrush();
        }

        var normalBackground = HueFillBrush(SourceHueKeyForNode(node.Slot, []))
            ?? ThemeBrushOr("RouteActiveBrush", "#14392F");
        return PluginStateVisuals.Background(normalBackground, PluginStateVisuals.State(node.Enabled, node.Bypassed));
    }

    private Brush NodeOutlineBrush(PluginNodeSnapshot node)
    {
        var normal = HueStrokeBrush(SourceHueKeyForNode(node.Slot, [])) ?? (Brush)FindResource("RouteAccentBrush");
        return node.MissingPlugin ? normal : PluginStateVisuals.Outline(normal, PluginStateVisuals.State(node.Enabled, node.Bypassed));
    }

    private static Brush MissingPluginBrush() => PluginStateVisuals.MissingBackground;

    private static SolidColorBrush BrushFromHex(string hex)
    {
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)!);
    }

    private static bool IsValidRouteHueKey(string? hueKey)
    {
        return RouteHueChoices.Any(choice => choice.Key == hueKey) ||
               IsCustomRouteHueKey(hueKey);
    }

    private static bool IsCustomRouteHueKey(string? hueKey)
    {
        return TryParseCustomRouteHue(hueKey, out _);
    }

    private static bool TryParseCustomRouteHue(string? hueKey, out Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hueKey))
        {
            return false;
        }

        var hex = hueKey.StartsWith("custom:", StringComparison.OrdinalIgnoreCase)
            ? hueKey["custom:".Length..]
            : hueKey;
        if (hex.Length != 7 || hex[0] != '#')
        {
            return false;
        }

        try
        {
            color = (Color)ColorConverter.ConvertFromString(hex)!;
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string CustomRouteHueKey(Color color)
    {
        return $"custom:#{color.R:X2}{color.G:X2}{color.B:X2}";
    }

    private static string CustomRouteHueDisplayHex(string? hueKey)
    {
        return TryParseCustomRouteHue(hueKey, out var color)
            ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
            : "#55C27A";
    }

    private static Color MixColor(Color baseColor, Color accentColor, double accentAmount)
    {
        var baseAmount = 1.0 - accentAmount;
        return Color.FromRgb(
            (byte)Math.Clamp(Math.Round((baseColor.R * baseAmount) + (accentColor.R * accentAmount)), 0, 255),
            (byte)Math.Clamp(Math.Round((baseColor.G * baseAmount) + (accentColor.G * accentAmount)), 0, 255),
            (byte)Math.Clamp(Math.Round((baseColor.B * baseAmount) + (accentColor.B * accentAmount)), 0, 255));
    }

    private EndpointChannelSettings GetOrCreateChannelSettings(CallbackMode mode, IoEndpoint endpoint)
    {
        var key = endpoint.Key(mode);
        if (_settingsByEndpoint.TryGetValue(key, out var settings))
        {
            settings.RebindEndpoint(endpoint);
            return settings;
        }

        settings = new EndpointChannelSettings(mode, endpoint);
        _settingsByEndpoint[key] = settings;
        return settings;
    }

    private void BuildChannelStrips()
    {
        ChannelStripPanel.Children.Clear();
        if (!_advancedModeActive)
            return;
        if (_selectedChannelSettings is null)
        {
            ChannelStripTitleTextBlock.Text = "Channels";
            BuildCrossRoutingPanel();
            return;
        }

        if (IsInputPatchBypassEndpoint(_selectedChannelSettings.Mode, _selectedChannelSettings.Endpoint, out var explanation))
        {
            ChannelStripTitleTextBlock.Text = $"{_selectedChannelSettings.Endpoint.Name} input FX unavailable";
            ChannelStripPanel.Children.Add(CreatePatchBypassNotice(explanation));
            BuildCrossRoutingPanel();
            ApplyEngineState();
            return;
        }

        ChannelStripTitleTextBlock.Text = CurrentChannelStripTitle(_selectedChannelSettings);
        var selectedBusIndex = SelectedCrossRouteBusIndex(_selectedChannelSettings);
        var outputBuses = selectedBusIndex >= 0
            ? VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind)
            : Array.Empty<IoEndpoint>();
        var selectedBus = selectedBusIndex >= 0 && selectedBusIndex < outputBuses.Count
            ? outputBuses[selectedBusIndex]
            : null;

        if (selectedBus is not null)
        {
            for (var destinationOffset = 0; destinationOffset < selectedBus.ChannelCount; destinationOffset++)
            {
                ChannelStripPanel.Children.Add(CreateSendDestinationStrip(
                    _selectedChannelSettings,
                    selectedBus,
                    selectedBusIndex,
                    destinationOffset));
            }
        }
        else
        {
            for (var offset = 0; offset < _selectedChannelSettings.Endpoint.ChannelCount; offset++)
            {
                ChannelStripPanel.Children.Add(CreateChannelStrip(_selectedChannelSettings, offset));
            }
        }

        BuildCrossRoutingPanel();
        ApplyEngineState();
    }

    private UIElement CreatePatchBypassNotice(string explanation)
    {
        var border = new Border
        {
            Width = 560,
            MinHeight = 120,
            Margin = new Thickness(0, 0, 10, 0),
            Background = (Brush)FindResource("PanelBrush"),
            BorderBrush = (Brush)FindResource("SubtleBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(14)
        };

        var stack = new StackPanel();
        border.Child = stack;
        stack.Children.Add(new TextBlock
        {
            Text = "Bus-only source",
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("RouteAccentBrush")
        });
        stack.Children.Add(new TextBlock
        {
            Text = explanation,
            Style = (Style)FindResource("MutedText"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        });
        stack.Children.Add(new TextBlock
        {
            Text = "Use Output/Bus FX for this source, or turn off the VoiceMeeter patch path to use Input FX.",
            Foreground = (Brush)FindResource("VolumeAccentBrush"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 0)
        });
        return border;
    }

    private string CurrentChannelStripTitle(EndpointChannelSettings settings)
    {
        var busIndex = SelectedCrossRouteBusIndex(settings);
        if (busIndex < 0)
        {
            return $"{settings.Endpoint.Name} channels";
        }

        var buses = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind);
        return busIndex < buses.Count
            ? $"{settings.Endpoint.Name} channels -> {buses[busIndex].Name} sends"
            : $"{settings.Endpoint.Name} channels";
    }

    private UIElement CreateChannelStrip(EndpointChannelSettings settings, int offset)
    {
        var label = settings.Endpoint.ChannelCount == 2
            ? offset == 0 ? "L" : "R"
            : $"Ch {offset + 1}";
        var absoluteChannel = settings.Endpoint.Range.Start + offset + 1;
        var sendBusIndex = SelectedCrossRouteBusIndex(settings);
        IReadOnlyList<IoEndpoint> buses = sendBusIndex >= 0
            ? VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind)
            : Array.Empty<IoEndpoint>();
        var sendBus = sendBusIndex >= 0 && sendBusIndex < buses.Count ? buses[sendBusIndex] : null;
        var isSendStrip = sendBus is not null;
        var defaultDestinationOffset = sendBus is null ? offset : Math.Min(offset, sendBus.ChannelCount - 1);
        var routeDestination = isSendStrip
            ? FindCrossRouteDestination(settings, offset, sendBusIndex, defaultDestinationOffset)
            : null;
        var isStripEnabled = isSendStrip
            ? routeDestination is not null && settings.RouteEnabled[offset]
            : settings.Enabled[offset];

        var border = new Border
        {
            Width = 136,
            MinHeight = 252,
            Margin = new Thickness(0, 0, 10, 0),
            Background = isSendStrip && isStripEnabled
                ? (Brush)FindResource("RouteActiveBrush")
                : (Brush)FindResource("PanelBrush"),
            BorderBrush = isSendStrip
                ? (Brush)FindResource("RouteAccentBrush")
                : (Brush)FindResource("SubtleBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(8)
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        border.Child = root;

        root.Children.Add(new TextBlock
        {
            Text = isSendStrip
                ? $"{label} -> {sendBus!.Name} {CrossRoutePinLabel(defaultDestinationOffset)}"
                : $"{label} ({absoluteChannel})",
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(18, 0, 18, 8),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = isSendStrip
                ? $"{settings.Endpoint.Name} {label} send to {sendBus!.Name} {CrossRoutePinLabel(defaultDestinationOffset)}"
                : null
        });

        var enabled = new CheckBox
        {
            IsChecked = isStripEnabled,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
            ToolTip = isSendStrip
                ? $"Arm the {label} send from {settings.Endpoint.Name} to {sendBus!.Name}."
                : $"Select channel {absoluteChannel} for delay or volume processing"
        };
        enabled.Checked += (_, _) =>
        {
            if (_updatingChannelToggle)
            {
                return;
            }

            if (isSendStrip)
            {
                UpdateSendRouteEnabled(settings, offset, sendBusIndex, true);
            }
            else
            {
                UpdateEnabled(settings, offset, true);
            }
        };
        enabled.Unchecked += (_, _) =>
        {
            if (_updatingChannelToggle)
            {
                return;
            }

            if (isSendStrip)
            {
                UpdateSendRouteEnabled(settings, offset, sendBusIndex, false);
            }
            else
            {
                UpdateEnabled(settings, offset, false);
            }
        };
        root.Children.Add(enabled);

        var controlGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center
        };
        controlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        controlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        Grid.SetRow(controlGrid, 1);
        root.Children.Add(controlGrid);

        var delayStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        Grid.SetColumn(delayStack, 0);
        controlGrid.Children.Add(delayStack);

        delayStack.Children.Add(new TextBlock
        {
            Text = "Delay",
            FontSize = 11,
            Foreground = (Brush)FindResource("DelayAccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4)
        });

        var delaySliderHost = new Grid
        {
            Width = 44,
            Height = 128,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        delaySliderHost.Children.Add(new Border
        {
            Width = 34,
            Height = 128,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = (Brush)FindResource("FieldBrush"),
            BorderBrush = (Brush)FindResource("DelayAccentBrush"),
            BorderThickness = new Thickness(1)
        });
        var delaySlider = new Slider
        {
            Orientation = Orientation.Vertical,
            Minimum = 0,
            Maximum = 10_000,
            Value = isSendStrip ? routeDestination?.DelayMilliseconds ?? 0.0 : settings.DelayMilliseconds[offset],
            Width = 34,
            Height = 128,
            IsEnabled = !isSendStrip || routeDestination is not null,
            Foreground = (Brush)FindResource("DelayAccentBrush"),
            BorderBrush = (Brush)FindResource("VbanAccentBrush"),
            Background = Brushes.Transparent,
            Style = (Style)FindResource("ChannelVerticalSlider"),
            TickFrequency = 10,
            IsSnapToTickEnabled = false,
            SmallChange = 1,
            LargeChange = 10
        };
        var delayText = new TextBox
        {
            Text = isSendStrip
                ? $"{routeDestination?.DelayMilliseconds ?? 0.0:0}"
                : $"{settings.DelayMilliseconds[offset]:0}",
            Width = 54,
            MinHeight = 28,
            IsEnabled = !isSendStrip || routeDestination is not null,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
            BorderBrush = (Brush)FindResource("DelayAccentBrush")
        };
        delaySlider.ValueChanged += (_, _) =>
        {
            var rounded = Math.Round(delaySlider.Value);
            if (isSendStrip)
            {
                EnsureSendRouteEnabled(settings, offset, sendBusIndex, defaultDestinationOffset, enabled);
                var destination = FindCrossRouteDestination(settings, offset, sendBusIndex, defaultDestinationOffset);
                if (destination is null)
                {
                    return;
                }

                destination.DelayMilliseconds = rounded;
            }
            else
            {
                EnsureChannelProcessingEnabled(settings, offset, enabled);
                settings.DelayMilliseconds[offset] = rounded;
            }

            delayText.Text = $"{rounded:0}";
            QueueChannelApply(settings);
            QueueSave();
        };
        AttachChannelSliderInteraction(delaySlider, normalStep: 10, fineStep: 1, fastStep: 100);
        delayText.LostFocus += (_, _) =>
        {
            CommitChannelTextBoxValue(delayText, delaySlider, "0");
        };
        delayText.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitChannelTextBoxValue(delayText, delaySlider, "0", selectText: true);
                e.Handled = true;
            }
        };
        delaySliderHost.Children.Add(delaySlider);
        delayStack.Children.Add(delaySliderHost);
        delayStack.Children.Add(delayText);
        delayStack.Children.Add(new TextBlock
        {
            Text = "ms",
            FontSize = 11,
            Foreground = (Brush)FindResource("DelayAccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0)
        });

        var volumeStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        Grid.SetColumn(volumeStack, 1);
        controlGrid.Children.Add(volumeStack);

        volumeStack.Children.Add(new TextBlock
        {
            Text = isSendStrip ? "Send" : "Volume",
            FontSize = 11,
            Foreground = (Brush)FindResource("VolumeAccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4)
        });

        var volumeSliderHost = new Grid
        {
            Width = 44,
            Height = 128,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        volumeSliderHost.Children.Add(new Border
        {
            Width = 34,
            Height = 128,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = (Brush)FindResource("FieldBrush"),
            BorderBrush = (Brush)FindResource("VolumeAccentBrush"),
            BorderThickness = new Thickness(1)
        });
        var volumeSlider = new Slider
        {
            Orientation = Orientation.Vertical,
            Minimum = isSendStrip ? -60.0 : 0.0,
            Maximum = isSendStrip ? 12.0 : 200.0,
            Value = isSendStrip ? routeDestination?.GainDecibels ?? 0.0 : settings.VolumePercent[offset],
            Width = 34,
            Height = 128,
            IsEnabled = !isSendStrip || routeDestination is not null,
            Foreground = (Brush)FindResource("VolumeAccentBrush"),
            BorderBrush = (Brush)FindResource("VolumeAccentBrush"),
            Background = Brushes.Transparent,
            Style = (Style)FindResource("ChannelVerticalSlider"),
            TickFrequency = 10,
            IsSnapToTickEnabled = false,
            SmallChange = 1,
            LargeChange = 5
        };
        var volumeText = new TextBox
        {
            Text = isSendStrip
                ? $"{routeDestination?.GainDecibels ?? 0.0:0.0}"
                : $"{settings.VolumePercent[offset]:0}",
            Width = 54,
            MinHeight = 28,
            IsEnabled = !isSendStrip || routeDestination is not null,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
            BorderBrush = (Brush)FindResource("VolumeAccentBrush")
        };
        volumeSlider.ValueChanged += (_, _) =>
        {
            if (isSendStrip)
            {
                EnsureSendRouteEnabled(settings, offset, sendBusIndex, defaultDestinationOffset, enabled);
                var destination = FindCrossRouteDestination(settings, offset, sendBusIndex, defaultDestinationOffset);
                if (destination is null)
                {
                    return;
                }

                destination.GainDecibels = Math.Round(volumeSlider.Value, 1);
                volumeText.Text = $"{destination.GainDecibels:0.0}";
            }
            else
            {
                EnsureChannelProcessingEnabled(settings, offset, enabled);
                settings.VolumePercent[offset] = Math.Round(volumeSlider.Value);
                volumeText.Text = $"{settings.VolumePercent[offset]:0}";
            }

            QueueChannelApply(settings);
            QueueSave();
        };
        AttachChannelSliderInteraction(
            volumeSlider,
            normalStep: isSendStrip ? 0.5 : 1,
            fineStep: isSendStrip ? 0.1 : 1,
            fastStep: isSendStrip ? 3 : 5);
        volumeText.LostFocus += (_, _) =>
        {
            CommitChannelTextBoxValue(volumeText, volumeSlider, isSendStrip ? "0.0" : "0");
        };
        volumeText.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitChannelTextBoxValue(volumeText, volumeSlider, isSendStrip ? "0.0" : "0", selectText: true);
                e.Handled = true;
            }
        };
        volumeSliderHost.Children.Add(volumeSlider);
        volumeStack.Children.Add(volumeSliderHost);
        volumeStack.Children.Add(volumeText);
        volumeStack.Children.Add(new TextBlock
        {
            Text = isSendStrip ? "dB" : "Unity",
            FontSize = 11,
            Foreground = (Brush)FindResource("VolumeAccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0)
        });

        return border;
    }

    private UIElement CreateSendDestinationStrip(
        EndpointChannelSettings settings,
        IoEndpoint sendBus,
        int sendBusIndex,
        int destinationOffset)
    {
        var sourceOffset = SourceOffsetForDestination(settings, destinationOffset);
        var sourceLabel = ChannelOffsetLabel(settings.Endpoint.ChannelCount, sourceOffset);
        var destinationLabel = CrossRoutePinLabel(destinationOffset);
        var routeDestination = FindCrossRouteDestination(settings, sourceOffset, sendBusIndex, destinationOffset);
        var isStripEnabled = routeDestination is not null && settings.RouteEnabled[sourceOffset];

        var border = new Border
        {
            Width = 136,
            MinHeight = 252,
            Margin = new Thickness(0, 0, 10, 0),
            Background = isStripEnabled
                ? (Brush)FindResource("RouteActiveBrush")
                : (Brush)FindResource("PanelBrush"),
            BorderBrush = (Brush)FindResource("RouteAccentBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(0),
            Padding = new Thickness(8)
        };

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        border.Child = root;

        root.Children.Add(new TextBlock
        {
            Text = $"{sendBus.Name} {destinationLabel} <- {sourceLabel}",
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(18, 0, 18, 8),
            TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = $"{settings.Endpoint.Name} {sourceLabel} send to {sendBus.Name} {destinationLabel}"
        });

        var enabled = new CheckBox
        {
            IsChecked = isStripEnabled,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
            ToolTip = $"Arm {settings.Endpoint.Name} {sourceLabel} to {sendBus.Name} {destinationLabel}."
        };
        enabled.Checked += (_, _) =>
        {
            if (_updatingChannelToggle)
            {
                return;
            }

            UpdateSendDestinationEnabled(settings, sourceOffset, sendBusIndex, destinationOffset, true);
        };
        enabled.Unchecked += (_, _) =>
        {
            if (_updatingChannelToggle)
            {
                return;
            }

            UpdateSendDestinationEnabled(settings, sourceOffset, sendBusIndex, destinationOffset, false);
        };
        root.Children.Add(enabled);

        var controlGrid = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center
        };
        controlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        controlGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
        Grid.SetRow(controlGrid, 1);
        root.Children.Add(controlGrid);

        var delayStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        Grid.SetColumn(delayStack, 0);
        controlGrid.Children.Add(delayStack);

        delayStack.Children.Add(new TextBlock
        {
            Text = "Delay",
            FontSize = 11,
            Foreground = (Brush)FindResource("DelayAccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4)
        });

        var delaySliderHost = new Grid
        {
            Width = 44,
            Height = 128,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        delaySliderHost.Children.Add(new Border
        {
            Width = 34,
            Height = 128,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = (Brush)FindResource("FieldBrush"),
            BorderBrush = (Brush)FindResource("DelayAccentBrush"),
            BorderThickness = new Thickness(1)
        });

        var delaySlider = new Slider
        {
            Orientation = Orientation.Vertical,
            Minimum = 0,
            Maximum = 10_000,
            Value = routeDestination?.DelayMilliseconds ?? 0.0,
            Width = 34,
            Height = 128,
            IsEnabled = routeDestination is not null,
            Foreground = (Brush)FindResource("DelayAccentBrush"),
            BorderBrush = (Brush)FindResource("VbanAccentBrush"),
            Background = Brushes.Transparent,
            Style = (Style)FindResource("ChannelVerticalSlider"),
            TickFrequency = 10,
            IsSnapToTickEnabled = false,
            SmallChange = 1,
            LargeChange = 10
        };
        var delayText = new TextBox
        {
            Text = $"{routeDestination?.DelayMilliseconds ?? 0.0:0}",
            Width = 54,
            MinHeight = 28,
            IsEnabled = routeDestination is not null,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
            BorderBrush = (Brush)FindResource("DelayAccentBrush")
        };
        delaySlider.ValueChanged += (_, _) =>
        {
            var rounded = Math.Round(delaySlider.Value);
            EnsureSendRouteEnabled(settings, sourceOffset, sendBusIndex, destinationOffset, enabled);
            var destination = FindCrossRouteDestination(settings, sourceOffset, sendBusIndex, destinationOffset);
            if (destination is null)
            {
                return;
            }

            destination.DelayMilliseconds = rounded;
            delayText.Text = $"{rounded:0}";
            QueueChannelApply(settings);
            QueueSave();
        };
        AttachChannelSliderInteraction(delaySlider, normalStep: 10, fineStep: 1, fastStep: 100);
        delayText.LostFocus += (_, _) =>
        {
            CommitChannelTextBoxValue(delayText, delaySlider, "0");
        };
        delayText.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitChannelTextBoxValue(delayText, delaySlider, "0", selectText: true);
                e.Handled = true;
            }
        };
        delaySliderHost.Children.Add(delaySlider);
        delayStack.Children.Add(delaySliderHost);
        delayStack.Children.Add(delayText);
        delayStack.Children.Add(new TextBlock
        {
            Text = "ms",
            FontSize = 11,
            Foreground = (Brush)FindResource("DelayAccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0)
        });

        var volumeStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        Grid.SetColumn(volumeStack, 1);
        controlGrid.Children.Add(volumeStack);

        volumeStack.Children.Add(new TextBlock
        {
            Text = "Send",
            FontSize = 11,
            Foreground = (Brush)FindResource("VolumeAccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 4)
        });

        var volumeSliderHost = new Grid
        {
            Width = 44,
            Height = 128,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        volumeSliderHost.Children.Add(new Border
        {
            Width = 34,
            Height = 128,
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = (Brush)FindResource("FieldBrush"),
            BorderBrush = (Brush)FindResource("VolumeAccentBrush"),
            BorderThickness = new Thickness(1)
        });
        var volumeSlider = new Slider
        {
            Orientation = Orientation.Vertical,
            Minimum = -60.0,
            Maximum = 12.0,
            Value = routeDestination?.GainDecibels ?? 0.0,
            Width = 34,
            Height = 128,
            IsEnabled = routeDestination is not null,
            Foreground = (Brush)FindResource("VolumeAccentBrush"),
            BorderBrush = (Brush)FindResource("VolumeAccentBrush"),
            Background = Brushes.Transparent,
            Style = (Style)FindResource("ChannelVerticalSlider"),
            TickFrequency = 10,
            IsSnapToTickEnabled = false,
            SmallChange = 1,
            LargeChange = 5
        };
        var volumeText = new TextBox
        {
            Text = $"{routeDestination?.GainDecibels ?? 0.0:0.0}",
            Width = 54,
            MinHeight = 28,
            IsEnabled = routeDestination is not null,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 6, 0, 0),
            BorderBrush = (Brush)FindResource("VolumeAccentBrush")
        };
        volumeSlider.ValueChanged += (_, _) =>
        {
            EnsureSendRouteEnabled(settings, sourceOffset, sendBusIndex, destinationOffset, enabled);
            var destination = FindCrossRouteDestination(settings, sourceOffset, sendBusIndex, destinationOffset);
            if (destination is null)
            {
                return;
            }

            destination.GainDecibels = Math.Round(volumeSlider.Value, 1);
            volumeText.Text = $"{destination.GainDecibels:0.0}";
            QueueChannelApply(settings);
            QueueSave();
        };
        AttachChannelSliderInteraction(volumeSlider, normalStep: 0.5, fineStep: 0.1, fastStep: 3);
        volumeText.LostFocus += (_, _) =>
        {
            CommitChannelTextBoxValue(volumeText, volumeSlider, "0.0");
        };
        volumeText.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                CommitChannelTextBoxValue(volumeText, volumeSlider, "0.0", selectText: true);
                e.Handled = true;
            }
        };
        volumeSliderHost.Children.Add(volumeSlider);
        volumeStack.Children.Add(volumeSliderHost);
        volumeStack.Children.Add(volumeText);
        volumeStack.Children.Add(new TextBlock
        {
            Text = "dB",
            FontSize = 11,
            Foreground = (Brush)FindResource("VolumeAccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 2, 0, 0)
        });

        return border;
    }

    private static bool TryParseUiDouble(string text, out double value)
    {
        return double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
               || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private void CommitChannelTextBoxValue(TextBox textBox, Slider slider, string format, bool selectText = false)
    {
        if (!TryParseUiDouble(textBox.Text, out var value))
        {
            textBox.Text = slider.Value.ToString(format, CultureInfo.CurrentCulture);
            return;
        }

        slider.Value = Math.Clamp(value, slider.Minimum, slider.Maximum);
        textBox.Text = slider.Value.ToString(format, CultureInfo.CurrentCulture);
        FlushQueuedChannelChanges();

        if (selectText)
        {
            textBox.SelectAll();
        }
    }

    private int SelectedCrossRouteBusIndex(EndpointChannelSettings settings)
    {
        if (settings.Mode != CallbackMode.Input || _selectedCrossRouteBusIndex < 0)
        {
            return -1;
        }

        var buses = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind);
        return _selectedCrossRouteBusIndex < buses.Count ? _selectedCrossRouteBusIndex : -1;
    }

    private static RouteDestinationSnapshot? FindCrossRouteDestination(
        EndpointChannelSettings settings,
        int offset,
        int busIndex,
        int? preferredDestinationOffset = null)
    {
        if (offset < 0 || offset >= settings.RouteDestinations.Length)
        {
            return null;
        }

        var destinations = settings.RouteDestinations[offset];
        if (preferredDestinationOffset is int preferred)
        {
            var matchingChannel = destinations.FirstOrDefault(destination =>
                destination.BusIndex == busIndex &&
                destination.ChannelOffset == preferred);
            if (matchingChannel is not null)
            {
                return matchingChannel;
            }
        }

        return destinations.FirstOrDefault(destination => destination.BusIndex == busIndex);
    }

    private RouteDestinationSnapshot EnsureCrossRouteDestination(EndpointChannelSettings settings, int offset, int busIndex)
    {
        var existing = FindCrossRouteDestination(settings, offset, busIndex);
        if (existing is not null)
        {
            settings.RouteEnabled[offset] = true;
            return existing;
        }

        var buses = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind);
        if (buses.Count == 0)
        {
            throw new InvalidOperationException("No output buses are available for cross routing.");
        }

        var bus = buses[Math.Clamp(busIndex, 0, Math.Max(0, buses.Count - 1))];
        if (!settings.RouteEnabled[offset])
        {
            settings.RouteDestinations[offset].Clear();
        }

        var destination = new RouteDestinationSnapshot
        {
            BusIndex = busIndex,
            ChannelOffset = Math.Min(offset, bus.ChannelCount - 1)
        };
        settings.RouteDestinations[offset].Add(destination);
        settings.RouteEnabled[offset] = true;
        return destination;
    }

    private void UpdateSendRouteEnabled(EndpointChannelSettings settings, int offset, int busIndex, bool enabled)
    {
        if (enabled)
        {
            EnsureCrossRouteDestination(settings, offset, busIndex);
        }
        else
        {
            settings.RouteDestinations[offset].RemoveAll(destination => destination.BusIndex == busIndex);
            settings.RouteEnabled[offset] = settings.RouteDestinations[offset].Count > 0;
        }

        ApplyEngineState();
        RefreshEndpointButtonSelection();
        BuildChannelStrips();
        QueueSave();
    }

    private void UpdateSendDestinationEnabled(
        EndpointChannelSettings settings,
        int offset,
        int busIndex,
        int destinationOffset,
        bool enabled)
    {
        if (offset < 0 || offset >= settings.RouteEnabled.Length)
        {
            return;
        }

        if (enabled)
        {
            var destination = FindCrossRouteDestination(settings, offset, busIndex, destinationOffset);
            if (destination is null)
            {
                settings.RouteDestinations[offset].Add(new RouteDestinationSnapshot
                {
                    BusIndex = busIndex,
                    ChannelOffset = destinationOffset
                });
            }

            settings.RouteEnabled[offset] = true;
        }
        else
        {
            settings.RouteDestinations[offset].RemoveAll(destination =>
                destination.BusIndex == busIndex &&
                destination.ChannelOffset == destinationOffset);
            settings.RouteEnabled[offset] = settings.RouteDestinations[offset].Count > 0;
        }

        ApplyEngineState();
        RefreshEndpointButtonSelection();
        RebuildRoutingCanvas();
        BuildChannelStrips();
        QueueSave();
    }

    private void EnsureChannelProcessingEnabled(EndpointChannelSettings settings, int offset, CheckBox toggle)
    {
        if (offset < 0 || offset >= settings.Enabled.Length || settings.Enabled[offset])
        {
            return;
        }

        settings.Enabled[offset] = true;
        SetChannelToggleSilently(toggle, true);
        RefreshEndpointButtonSelection();
        RebuildRoutingCanvas();
    }

    private void EnsureSendRouteEnabled(
        EndpointChannelSettings settings,
        int offset,
        int busIndex,
        int destinationOffset,
        CheckBox toggle)
    {
        if (offset < 0 || offset >= settings.RouteEnabled.Length)
        {
            return;
        }

        var destination = FindCrossRouteDestination(settings, offset, busIndex, destinationOffset);
        var changed = !settings.RouteEnabled[offset];
        if (destination is null)
        {
            settings.RouteDestinations[offset].Add(new RouteDestinationSnapshot
            {
                BusIndex = busIndex,
                ChannelOffset = destinationOffset
            });
            changed = true;
        }

        if (!changed)
        {
            return;
        }

        settings.RouteEnabled[offset] = true;
        SetChannelToggleSilently(toggle, true);
        RefreshEndpointButtonSelection();
        RebuildRoutingCanvas();
        BuildCrossRoutingPanel();
    }

    private void SetChannelToggleSilently(CheckBox toggle, bool isChecked)
    {
        _updatingChannelToggle = true;
        try
        {
            toggle.IsChecked = isChecked;
        }
        finally
        {
            _updatingChannelToggle = false;
        }
    }

    private void AttachChannelSliderInteraction(Slider slider, double normalStep, double fineStep, double fastStep)
    {
        slider.PreviewMouseWheel += (_, e) =>
        {
            var step = Keyboard.Modifiers.HasFlag(ModifierKeys.Control)
                ? fastStep
                : Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)
                    ? fineStep
                    : normalStep;
            var direction = e.Delta > 0 ? 1.0 : -1.0;
            slider.Value = Math.Clamp(slider.Value + (direction * step), slider.Minimum, slider.Maximum);
            slider.Focus();
            e.Handled = true;
        };
        slider.PreviewMouseLeftButtonUp += (_, _) => FlushQueuedChannelChanges();
        slider.LostMouseCapture += (_, _) => FlushQueuedChannelChanges();
        slider.KeyUp += (_, _) => FlushQueuedChannelChanges();
    }

    private void BuildCrossRoutingPanel()
    {
        CrossRoutePanel.Children.Clear();
        CrossRoutingBorder.Visibility = Visibility.Collapsed;
        RebuildCrossRouteCanvas();
    }

    private void RebuildCrossRouteCanvas()
    {
        if (CrossRouteCanvas is null)
        {
            return;
        }

        ClearCrossRoutePreview();
        _crossRoutePinPositions.Clear();
        CrossRouteCanvas.Children.Clear();

        if (_workspaceView != WorkspaceView.Channels)
        {
            return;
        }

        if (_selectedChannelSettings is not { Mode: CallbackMode.Input } settings || _selectedMode == CallbackMode.Output)
        {
            RoutingCanvasTitleTextBlock.Text = _selectedMode == CallbackMode.Output
                ? "Output Channels"
                : "Channels";
            DrawCrossRouteEmptyState("Cross routing is available from the Input side.");
            return;
        }

        if (IsInputPatchBypassEndpoint(settings.Mode, settings.Endpoint, out var patchExplanation))
        {
            RoutingCanvasTitleTextBlock.Text = $"{settings.Endpoint.Name} bus-only source";
            DrawCrossRouteEmptyState(patchExplanation);
            return;
        }

        var buses = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind);
        if (_selectedCrossRouteBusIndex >= buses.Count)
        {
            _selectedCrossRouteBusIndex = -1;
        }

        RoutingCanvasTitleTextBlock.Text = _selectedCrossRouteBusIndex >= 0
            ? $"{settings.Endpoint.Name} Channels -> {buses[_selectedCrossRouteBusIndex].Name}"
            : $"{settings.Endpoint.Name} Channels";
        var y = 38.0;
        for (var index = 0; index < buses.Count; index++)
        {
            var expanded = _expandedCrossRouteBusIndex == index;
            DrawCrossRouteDestinationCard(buses[index], index, x: 730, y, expanded);
            y += CrossRouteDestinationCardHeight(buses[index], index, expanded) + 14;
        }

        var destinationStackHeight = Math.Max(560, y + 32);
        var sourceHeight = CrossRouteSourceCardHeight(settings.Endpoint.ChannelCount);
        var sourceY = Math.Max(38, (destinationStackHeight - sourceHeight) * 0.5);
        var canvasHeight = Math.Max(
            destinationStackHeight,
            Math.Max(y, sourceY + sourceHeight) + CrossRouteBottomPadding());
        DrawCrossRouteSourceCard(settings, x: 28, sourceY);
        DrawCrossRouteConnections(settings);
        CrossRouteCanvas.Width = 980;
        CrossRouteCanvas.Height = canvasHeight;
    }

    private double CrossRouteBottomPadding() =>
        _expandedCrossRouteBusIndex >= 0 ? 180.0 : 72.0;

    private void DrawCrossRouteEmptyState(string text)
    {
        var textBlock = new TextBlock
        {
            Text = text,
            Style = (Style)FindResource("MutedText"),
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
            Width = 760
        };
        CrossRouteCanvas.Children.Add(textBlock);
        CrossRouteCanvas.Width = 980;
        CrossRouteCanvas.Height = 560;
        Canvas.SetLeft(textBlock, 28);
        Canvas.SetTop(textBlock, 34);
    }

    private void DrawCrossRouteSourceCard(EndpointChannelSettings settings, double x, double y)
    {
        var pinCount = settings.Endpoint.ChannelCount;
        var height = CrossRouteSourceCardHeight(pinCount);
        var border = new Border
        {
            Width = 236,
            Height = height,
            Background = _selectedCrossRouteBusIndex < 0
                ? (Brush)FindResource("RouteActiveBrush")
                : (Brush)FindResource("PanelBrush"),
            BorderBrush = (Brush)FindResource("DelayAccentBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 36, 8),
            Cursor = Cursors.Hand,
            ToolTip = "Click to show the main channel delay and volume faders."
        };
        border.MouseLeftButtonUp += (_, e) =>
        {
            _selectedCrossRouteBusIndex = -1;
            BuildChannelStrips();
            e.Handled = true;
        };
        Canvas.SetLeft(border, x);
        Canvas.SetTop(border, y);
        CrossRouteCanvas.Children.Add(border);

        var stack = new StackPanel();
        border.Child = stack;
        stack.Children.Add(new TextBlock
        {
            Text = settings.Endpoint.Name,
            FontWeight = FontWeights.SemiBold
        });
        stack.Children.Add(new TextBlock
        {
            Text = $"{pinCount} source channel{(pinCount == 1 ? string.Empty : "s")}",
            Style = (Style)FindResource("MutedText"),
            FontSize = 11,
            Margin = new Thickness(0, 3, 0, 0)
        });
        var postInsertSend = new CheckBox
        {
            Content = "Main callback send",
            IsChecked = settings.PostInsertSend,
            Foreground = (Brush)FindResource("RouteAccentBrush"),
            Margin = new Thickness(0, 10, 0, 0),
            ToolTip = "Experimental console-style route. Leave this off to test the normal Input+Output callback route suggested for ASIO insert checks."
        };
        postInsertSend.Checked += (_, _) => SetEndpointPostInsertSend(settings, true);
        postInsertSend.Unchecked += (_, _) => SetEndpointPostInsertSend(settings, false);
        stack.Children.Add(postInsertSend);

        var muteStandard = new CheckBox
        {
            Content = "Mute standard routing",
            IsChecked = settings.RouteMuteNormal.All(static muted => muted),
            Foreground = (Brush)FindResource("VolumeAccentBrush"),
            Margin = new Thickness(0, 6, 0, 0),
            ToolTip = "When routed, replace the normal VoiceMeeter path for this block instead of layering on top."
        };
        muteStandard.Checked += (_, _) => SetEndpointMuteStandardRouting(settings, true);
        muteStandard.Unchecked += (_, _) => SetEndpointMuteStandardRouting(settings, false);
        stack.Children.Add(muteStandard);

        for (var offset = 0; offset < pinCount; offset++)
        {
            var point = new Point(x + 224, y + 82 + (offset * 18));
            var pinInfo = new CrossRoutePinInfo
            {
                IsSource = true,
                SourceOffset = offset,
                SourceChannel = settings.Endpoint.Range.Start + offset,
                Point = point,
                Label = $"{settings.Endpoint.Name} {CrossRoutePinLabel(offset)}"
            };
            _crossRoutePinPositions[CrossRouteSourceKey(offset)] = point;
            AddCrossRoutePin(pinInfo, (Brush)FindResource("DelayAccentBrush"));
            AddCrossRouteLabel(CrossRoutePinLabel(offset), point.X - 34, point.Y - 8, alignRight: true);
        }
    }

    private static double CrossRouteSourceCardHeight(int pinCount)
    {
        return Math.Max(122.0, 74.0 + (pinCount * 18.0));
    }

    private void DrawCrossRouteDestinationCard(IoEndpoint bus, int busIndex, double x, double y, bool expanded)
    {
        var selected = _selectedCrossRouteBusIndex == busIndex;
        var pinCount = VisibleCrossRouteDestinationPinCount(bus, busIndex, expanded);
        var height = CrossRouteDestinationCardHeight(pinCount);
        var border = new Border
        {
            Width = 220,
            Height = height,
            Background = expanded || selected ? (Brush)FindResource("RouteActiveBrush") : (Brush)FindResource("PanelBrush"),
            BorderBrush = expanded || selected ? (Brush)FindResource("RouteAccentBrush") : (Brush)FindResource("SubtleBorderBrush"),
            BorderThickness = selected ? new Thickness(2) : new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(34, 8, 12, 8),
            Cursor = Cursors.Hand,
            ToolTip = expanded
                ? "Click to show send faders for this output bus and collapse the pins"
                : "Click to show send faders for this output bus and expose all output channels"
        };
        border.MouseLeftButtonUp += (_, e) =>
        {
            _selectedCrossRouteBusIndex = busIndex;
            _expandedCrossRouteBusIndex = expanded ? -1 : busIndex;
            BuildChannelStrips();
            e.Handled = true;
        };
        Canvas.SetLeft(border, x);
        Canvas.SetTop(border, y);
        CrossRouteCanvas.Children.Add(border);

        var stack = new StackPanel();
        border.Child = stack;
        stack.Children.Add(new TextBlock
        {
            Text = bus.Name,
            FontWeight = FontWeights.SemiBold
        });
        stack.Children.Add(new TextBlock
        {
            Text = expanded
                ? "Full output"
                : pinCount > Math.Min(2, bus.ChannelCount) ? "Stereo + routed pins" : "Stereo",
            Style = (Style)FindResource("MutedText"),
            FontSize = 11,
            Margin = new Thickness(0, 3, 0, 0)
        });

        for (var offset = 0; offset < pinCount; offset++)
        {
            var point = new Point(x + 12, y + 42 + (offset * 18));
            var pinInfo = new CrossRoutePinInfo
            {
                IsSource = false,
                BusIndex = busIndex,
                DestinationOffset = offset,
                DestinationChannel = bus.Range.Start + offset,
                Point = point,
                Label = $"{bus.Name} {CrossRoutePinLabel(offset)}"
            };
            _crossRoutePinPositions[CrossRouteDestinationKey(busIndex, offset)] = point;
            AddCrossRoutePin(pinInfo, (Brush)FindResource("RouteAccentBrush"));
            AddCrossRouteLabel(CrossRoutePinLabel(offset), point.X + 14, point.Y - 8, alignRight: false);
        }
    }

    private int VisibleCrossRouteDestinationPinCount(IoEndpoint bus, int busIndex, bool expanded)
    {
        if (expanded)
        {
            return bus.ChannelCount;
        }

        var pinCount = Math.Min(2, bus.ChannelCount);
        if (_selectedChannelSettings is not { Mode: CallbackMode.Input } settings)
        {
            return pinCount;
        }

        var highestRoutedOffset = settings.RouteDestinations
            .SelectMany(static destinations => destinations)
            .Where(destination => destination.BusIndex == busIndex)
            .Select(destination => destination.ChannelOffset)
            .DefaultIfEmpty(pinCount - 1)
            .Max();
        var highestVstOffset = VstGraphRoutesForEndpoint(settings.Endpoint)
            .Where(route => route.BusIndex == busIndex)
            .Select(route => route.DestinationOffset)
            .DefaultIfEmpty(pinCount - 1)
            .Max();

        return Math.Clamp(Math.Max(highestRoutedOffset, highestVstOffset) + 1, pinCount, bus.ChannelCount);
    }

    private double CrossRouteDestinationCardHeight(IoEndpoint bus, int busIndex, bool expanded) =>
        CrossRouteDestinationCardHeight(VisibleCrossRouteDestinationPinCount(bus, busIndex, expanded));

    private static double CrossRouteDestinationCardHeight(int pinCount) =>
        Math.Max(74.0, 50.0 + (pinCount * 18.0));

    private void AddCrossRoutePin(CrossRoutePinInfo pinInfo, Brush stroke)
    {
        var pin = new Ellipse
        {
            Width = 12,
            Height = 12,
            Fill = (Brush)FindResource("FieldBrush"),
            Stroke = stroke,
            StrokeThickness = 2,
            Cursor = Cursors.Hand,
            Tag = pinInfo,
            ToolTip = pinInfo.Label
        };
        pin.MouseLeftButtonDown += CrossRoutePin_MouseLeftButtonDown;
        pin.MouseLeftButtonUp += CrossRoutePin_MouseLeftButtonUp;
        Canvas.SetLeft(pin, pinInfo.Point.X - 6);
        Canvas.SetTop(pin, pinInfo.Point.Y - 6);
        CrossRouteCanvas.Children.Add(pin);
    }

    private void AddCrossRouteLabel(string text, double x, double y, bool alignRight)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("MutedTextBrush"),
            Width = alignRight ? 26 : double.NaN,
            TextAlignment = alignRight ? TextAlignment.Right : TextAlignment.Left,
            IsHitTestVisible = false
        };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        CrossRouteCanvas.Children.Add(label);
    }

    private void DrawCrossRouteConnections(EndpointChannelSettings settings)
    {
        var buses = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind);
        for (var offset = 0; offset < settings.Endpoint.ChannelCount; offset++)
        {
            if (!settings.RouteEnabled[offset] ||
                !_crossRoutePinPositions.TryGetValue(CrossRouteSourceKey(offset), out var start))
            {
                continue;
            }

            foreach (var destination in settings.RouteDestinations[offset])
            {
                if (destination.BusIndex < 0 || destination.BusIndex >= buses.Count)
                {
                    continue;
                }

                if (!_crossRoutePinPositions.TryGetValue(CrossRouteDestinationKey(destination.BusIndex, destination.ChannelOffset), out var end))
                {
                    continue;
                }

                var label = $"{settings.Endpoint.Name} {CrossRoutePinLabel(offset)} -> " +
                            $"{buses[destination.BusIndex].Name} {CrossRoutePinLabel(destination.ChannelOffset)}";
                var info = new CrossRouteConnectionInfo(offset, destination.BusIndex, destination.ChannelOffset, label);
                var key = CrossRouteConnectionKey(info);
                var sourceChannel = settings.Endpoint.Range.Start + offset;
                var destinationChannel = buses[destination.BusIndex].Range.Start + destination.ChannelOffset;
                var hasVstGraph = HasVstGraphRoute(sourceChannel, destinationChannel);
                var path = CreateWirePath(start, end, preview: false, selected: key == _selectedCrossRouteConnectionKey);
                path.Tag = info;
                path.ToolTip = hasVstGraph
                    ? "Click to select. Press Delete to disconnect. A VST route also exists for this source and destination."
                    : "Click to select. Press Delete to disconnect.";
                path.MouseLeftButtonDown += CrossRouteConnection_MouseLeftButtonDown;
                CrossRouteCanvas.Children.Insert(0, path);
                if (hasVstGraph)
                {
                    AddWireBadge(CrossRouteCanvas, start, end, "VST", (Brush)FindResource("VolumeAccentBrush"));
                }
            }
        }

        DrawCrossRouteVstGraphRoutes(settings, buses);
    }

    private void DrawCrossRouteVstGraphRoutes(EndpointChannelSettings settings, IReadOnlyList<IoEndpoint> buses)
    {
        foreach (var route in VstGraphRoutesForEndpoint(settings.Endpoint))
        {
            if (route.BusIndex < 0 || route.BusIndex >= buses.Count)
            {
                continue;
            }

            var hasChannelRoute = route.SourceOffset >= 0 &&
                                  route.SourceOffset < settings.RouteDestinations.Length &&
                                  settings.RouteEnabled[route.SourceOffset] &&
                                  settings.RouteDestinations[route.SourceOffset].Any(destination =>
                                      destination.BusIndex == route.BusIndex &&
                                      destination.ChannelOffset == route.DestinationOffset);
            if (hasChannelRoute)
            {
                continue;
            }

            if (!_crossRoutePinPositions.TryGetValue(CrossRouteSourceKey(route.SourceOffset), out var start) ||
                !_crossRoutePinPositions.TryGetValue(CrossRouteDestinationKey(route.BusIndex, route.DestinationOffset), out var end))
            {
                continue;
            }

            var path = CreateWirePath(start, end, preview: false, stroke: (Brush)FindResource("VolumeAccentBrush"));
            path.StrokeDashArray = new DoubleCollection { 5, 5 };
            path.Opacity = 0.62;
            path.IsHitTestVisible = false;
            CrossRouteCanvas.Children.Insert(0, path);
            AddWireBadge(CrossRouteCanvas, start, end, "VST", (Brush)FindResource("VolumeAccentBrush"));
        }
    }

    private void CrossRouteConnection_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CrossRouteConnectionInfo info })
        {
            return;
        }

        _selectedCrossRouteConnectionKey = CrossRouteConnectionKey(info);
        _selectedCanvasConnectionKey = null;
        _selectedDirectChannelRouteKey = null;
        _selectedPluginNodeSlot = null;
        _selectedPluginGroupId = null;
        CrossRouteCanvas.Focus();
        RebuildCrossRouteCanvas();
        e.Handled = true;
    }

    private void CrossRoutePin_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CrossRoutePinInfo pinInfo } || !pinInfo.IsSource)
        {
            return;
        }

        _crossRouteDragStart = pinInfo;
        UpdateCrossRoutePreview(pinInfo.Point);
        e.Handled = true;
    }

    private void CrossRoutePin_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_crossRouteDragStart is null ||
            sender is not FrameworkElement { Tag: CrossRoutePinInfo pinInfo } ||
            pinInfo.IsSource)
        {
            return;
        }

        ToggleCrossRouteConnection(_crossRouteDragStart, pinInfo);
        e.Handled = true;
    }

    private void ToggleCrossRouteConnection(CrossRoutePinInfo source, CrossRoutePinInfo destination)
    {
        if (_selectedChannelSettings is not { Mode: CallbackMode.Input } settings ||
            source.SourceOffset < 0 ||
            source.SourceOffset >= settings.Endpoint.ChannelCount ||
            destination.BusIndex < 0 ||
            destination.DestinationOffset < 0)
        {
            ClearCrossRoutePreview();
            return;
        }

        var destinations = settings.RouteDestinations[source.SourceOffset];
        var existing = destinations.FirstOrDefault(candidate =>
            candidate.BusIndex == destination.BusIndex &&
            candidate.ChannelOffset == destination.DestinationOffset);

        if (existing is not null)
        {
            destinations.Remove(existing);
            settings.RouteEnabled[source.SourceOffset] = destinations.Count > 0;
            AppendLog($"Disconnected {source.Label} -> {destination.Label}.");
        }
        else
        {
            if (!settings.RouteEnabled[source.SourceOffset])
            {
                destinations.Clear();
            }

            destinations.Add(new RouteDestinationSnapshot
            {
                BusIndex = destination.BusIndex,
                ChannelOffset = destination.DestinationOffset
            });
            settings.RouteEnabled[source.SourceOffset] = true;
            _selectedCrossRouteBusIndex = destination.BusIndex;
            _expandedCrossRouteBusIndex = destination.BusIndex;
            AppendLog($"Connected {source.Label} -> {destination.Label}.");
        }

        ClearCrossRoutePreview();
        ApplyEngineState();
        RefreshEndpointButtonSelection();
        BuildChannelStrips();
        QueueSave();
    }

    private void ToggleSharedDirectChannelRoute(int sourceChannel, int destinationChannel, string label)
    {
        if (!TryResolveDirectChannelRoute(sourceChannel, destinationChannel, out var settings, out var sourceOffset, out var busIndex, out var destinationOffset))
        {
            AppendLog("Direct input-to-output route could not be mapped to a channel route.");
            return;
        }

        var destinations = settings.RouteDestinations[sourceOffset];
        var existing = destinations.FirstOrDefault(candidate =>
            candidate.BusIndex == busIndex &&
            candidate.ChannelOffset == destinationOffset);

        if (existing is not null)
        {
            destinations.Remove(existing);
            settings.RouteEnabled[sourceOffset] = destinations.Count > 0;
            _selectedDirectChannelRouteKey = null;
            AppendLog($"Disconnected shared direct route {label}.");
        }
        else
        {
            AddSharedDirectChannelRoute(settings, sourceOffset, busIndex, destinationOffset);
            _selectedDirectChannelRouteKey = DirectChannelRouteKey(sourceChannel, destinationChannel);
            AppendLog($"Connected shared direct route {label}.");
        }

        ApplyEngineState();
        RefreshEndpointButtonSelection();
        BuildChannelStrips();
        RefreshEngineCallbackMode();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private bool AddSharedDirectChannelRoute(int sourceChannel, int destinationChannel)
    {
        return TryResolveDirectChannelRoute(sourceChannel, destinationChannel, out var settings, out var sourceOffset, out var busIndex, out var destinationOffset) &&
               AddSharedDirectChannelRoute(settings, sourceOffset, busIndex, destinationOffset);
    }

    private static bool AddSharedDirectChannelRoute(EndpointChannelSettings settings, int sourceOffset, int busIndex, int destinationOffset)
    {
        if (sourceOffset < 0 || sourceOffset >= settings.RouteDestinations.Length)
        {
            return false;
        }

        var destinations = settings.RouteDestinations[sourceOffset];
        if (destinations.Any(destination => destination.BusIndex == busIndex && destination.ChannelOffset == destinationOffset))
        {
            settings.RouteEnabled[sourceOffset] = true;
            return false;
        }

        if (!settings.RouteEnabled[sourceOffset])
        {
            destinations.Clear();
        }

        destinations.Add(new RouteDestinationSnapshot
        {
            BusIndex = busIndex,
            ChannelOffset = destinationOffset
        });
        settings.RouteEnabled[sourceOffset] = true;
        return true;
    }

    private bool RemoveSharedDirectChannelRoute(DirectChannelRouteInfo route)
    {
        if (!RemoveSharedDirectChannelRouteCore(route))
        {
            return false;
        }

        AppendLog($"Disconnected shared direct route {route.Label}.");
        ApplyEngineState();
        RefreshEndpointButtonSelection();
        BuildChannelStrips();
        RebuildRoutingCanvas();
        QueueSave();
        return true;
    }

    private bool RemoveSharedDirectChannelRouteCore(DirectChannelRouteInfo route)
    {
        if (!TryResolveDirectChannelRoute(route.SourceChannel, route.DestinationChannel, out var settings, out var sourceOffset, out var busIndex, out var destinationOffset))
        {
            _selectedDirectChannelRouteKey = null;
            return false;
        }

        var destinations = settings.RouteDestinations[sourceOffset];
        var existing = destinations.FirstOrDefault(candidate =>
            candidate.BusIndex == busIndex &&
            candidate.ChannelOffset == destinationOffset);
        if (existing is null)
        {
            _selectedDirectChannelRouteKey = null;
            return false;
        }

        destinations.Remove(existing);
        settings.RouteEnabled[sourceOffset] = destinations.Count > 0;
        _selectedDirectChannelRouteKey = null;
        return true;
    }

    private bool TryResolveDirectChannelRoute(
        int sourceChannel,
        int destinationChannel,
        out EndpointChannelSettings settings,
        out int sourceOffset,
        out int busIndex,
        out int destinationOffset)
    {
        settings = null!;
        sourceOffset = -1;
        busIndex = -1;
        destinationOffset = -1;

        var sourceEndpoint = EndpointForChannel(CallbackMode.Input, sourceChannel);
        var destinationEndpoint = EndpointForChannel(CallbackMode.Output, destinationChannel);
        if (sourceEndpoint is null || destinationEndpoint is null)
        {
            return false;
        }

        var buses = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind);
        for (var index = 0; index < buses.Count; index++)
        {
            if (buses[index].Range.Start == destinationEndpoint.Range.Start &&
                buses[index].Range.End == destinationEndpoint.Range.End)
            {
                busIndex = index;
                break;
            }
        }

        if (busIndex < 0)
        {
            return false;
        }

        sourceOffset = sourceChannel - sourceEndpoint.Range.Start;
        destinationOffset = destinationChannel - destinationEndpoint.Range.Start;
        if (sourceOffset < 0 ||
            sourceOffset >= sourceEndpoint.ChannelCount ||
            destinationOffset < 0 ||
            destinationOffset >= destinationEndpoint.ChannelCount)
        {
            return false;
        }

        settings = GetOrCreateChannelSettings(CallbackMode.Input, sourceEndpoint);
        return true;
    }

    private void SetEndpointMuteStandardRouting(EndpointChannelSettings settings, bool enabled)
    {
        for (var offset = 0; offset < settings.RouteMuteNormal.Length; offset++)
        {
            settings.RouteMuteNormal[offset] = enabled;
        }

        ApplyEngineState();
        RefreshEndpointButtonSelection();
        RebuildCrossRouteCanvas();
        QueueSave();
    }

    private void SetEndpointPostInsertSend(EndpointChannelSettings settings, bool enabled)
    {
        settings.PostInsertSend = enabled;

        ApplyEngineState();
        RefreshEndpointButtonSelection();
        BuildChannelStrips();
        RebuildCrossRouteCanvas();
        QueueSave();
        var routeCount = settings.RouteEnabled.Count(static route => route);
        AppendLog(enabled
            ? $"{settings.Endpoint.Name}: Main callback send enabled for existing/drawn routes only. Draw a send if no destination is connected."
            : $"{settings.Endpoint.Name}: Input+Output callback send enabled.");
        if (enabled && routeCount == 0)
        {
            AppendLog($"{settings.Endpoint.Name}: no main callback destinations are armed yet.");
        }

        AppendLog(CrossRouteSummaryTextBlock.Text);
    }

    private void UpdateCrossRoutePreview(Point current)
    {
        if (_crossRouteDragStart is null)
        {
            return;
        }

        if (_crossRoutePreview is null)
        {
            _crossRoutePreview = CreateWirePath(_crossRouteDragStart.Point, current, preview: true);
            CrossRouteCanvas.Children.Add(_crossRoutePreview);
        }
        else
        {
            _crossRoutePreview.Data = CreateWireGeometry(_crossRouteDragStart.Point, current);
        }
    }

    private void ClearCrossRoutePreview()
    {
        if (_crossRoutePreview is not null)
        {
            CrossRouteCanvas.Children.Remove(_crossRoutePreview);
        }

        _crossRoutePreview = null;
        _crossRouteDragStart = null;
    }

    private static string CrossRouteSourceKey(int sourceOffset) =>
        $"cross-source:{sourceOffset}";

    private static string CrossRouteDestinationKey(int busIndex, int destinationOffset) =>
        $"cross-destination:{busIndex}:{destinationOffset}";

    private static string CrossRoutePinLabel(int offset)
    {
        return offset switch
        {
            0 => "L",
            1 => "R",
            _ => $"{offset + 1}"
        };
    }

    private static string ChannelOffsetLabel(int channelCount, int offset)
    {
        return channelCount == 2
            ? offset == 0 ? "L" : "R"
            : $"Ch {offset + 1}";
    }

    private static int SourceOffsetForDestination(EndpointChannelSettings settings, int destinationOffset)
    {
        var sourceCount = Math.Max(1, settings.Endpoint.ChannelCount);
        return sourceCount == 2
            ? Math.Clamp(destinationOffset % 2, 0, sourceCount - 1)
            : Math.Clamp(destinationOffset, 0, sourceCount - 1);
    }

    private UIElement CreateCrossRouteRow(EndpointChannelSettings settings, int offset)
    {
        var label = settings.Endpoint.ChannelCount == 2
            ? offset == 0 ? "L" : "R"
            : $"Ch {offset + 1}";

        var border = new Border
        {
            Background = settings.RouteEnabled[offset]
                ? (Brush)FindResource("RouteActiveBrush")
                : (Brush)FindResource("FieldBrush"),
            BorderBrush = settings.RouteEnabled[offset]
                ? (Brush)FindResource("RouteAccentBrush")
                : (Brush)FindResource("SubtleBorderBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 0, 0, 8)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        border.Child = grid;

        grid.Children.Add(new TextBlock
        {
            Text = $"{label} ({settings.Endpoint.Range.Start + offset + 1})",
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center
        });

        var routeCheck = new CheckBox
        {
            Content = "Route",
            IsChecked = settings.RouteEnabled[offset],
            Foreground = (Brush)FindResource("RouteAccentBrush"),
            VerticalAlignment = VerticalAlignment.Center
        };
        routeCheck.Checked += (_, _) => UpdateRouteEnabled(settings, offset, true);
        routeCheck.Unchecked += (_, _) => UpdateRouteEnabled(settings, offset, false);
        Grid.SetColumn(routeCheck, 1);
        grid.Children.Add(routeCheck);

        var routeButton = new Button
        {
            Content = "Edit",
            Style = (Style)FindResource("RouteButton"),
            Margin = new Thickness(0, 0, 8, 0)
        };
        routeButton.Click += (_, _) => OpenRouteEditor(settings, offset, label);
        Grid.SetColumn(routeButton, 2);
        grid.Children.Add(routeButton);

        var rightPanel = new StackPanel();
        Grid.SetColumn(rightPanel, 3);
        grid.Children.Add(rightPanel);

        var muteCheck = new CheckBox
        {
            Content = "Mute normal",
            IsChecked = settings.RouteMuteNormal[offset],
            Foreground = (Brush)FindResource("VolumeAccentBrush"),
            Margin = new Thickness(0, 0, 0, 2)
        };
        muteCheck.Checked += (_, _) => UpdateMuteNormal(settings, offset, true);
        muteCheck.Unchecked += (_, _) => UpdateMuteNormal(settings, offset, false);
        rightPanel.Children.Add(muteCheck);

        rightPanel.Children.Add(new TextBlock
        {
            Text = RouteDestinationSummary(settings, offset),
            Style = (Style)FindResource("MutedText"),
            FontSize = 12
        });

        return border;
    }

    private string RouteDestinationSummary(EndpointChannelSettings settings, int offset)
    {
        if (!settings.RouteEnabled[offset])
        {
            return "Inactive";
        }

        var buses = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind);
        if (buses.Count == 0)
        {
            return "No output buses";
        }

        return string.Join(", ", settings.RouteDestinations[offset].Select(destination =>
        {
            var busIndex = Math.Clamp(destination.BusIndex, 0, buses.Count - 1);
            var bus = buses[busIndex];
            var channel = Math.Clamp(destination.ChannelOffset, 0, bus.ChannelCount - 1) + 1;
            return $"{bus.Name} Ch {channel}";
        }));
    }

    private void UpdateEnabled(EndpointChannelSettings settings, int offset, bool enabled)
    {
        settings.Enabled[offset] = enabled;
        ApplyEngineState();
        RefreshEndpointButtonSelection();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void SetEndpointRouteHue(CallbackMode mode, IoEndpoint endpoint, string hueKey)
    {
        var endpointKey = endpoint.Key(mode);
        if (string.IsNullOrWhiteSpace(hueKey))
        {
            _settings.EndpointRouteHues.Remove(endpointKey);
            AppendLog($"{endpoint.DisplayName}: route hue cleared.");
        }
        else
        {
            _settings.EndpointRouteHues[endpointKey] = hueKey;
            var hueName = RouteHueDisplayName(hueKey);
            AppendLog($"{endpoint.DisplayName}: route hue set to {hueName}.");
        }

        RefreshEndpointButtonSelection();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void ChooseCustomEndpointRouteHue(CallbackMode mode, IoEndpoint endpoint)
    {
        var currentHue = EndpointRouteHueKey(endpoint.Key(mode));
        var initialColor = TryParseCustomRouteHue(currentHue, out var customColor)
            ? customColor
            : (HueStrokeBrush(currentHue) as SolidColorBrush)?.Color ?? Color.FromRgb(0x55, 0xC2, 0x7A);

        var selectedColor = PromptForRouteHueColor(endpoint.DisplayName, initialColor);
        if (selectedColor is null)
        {
            return;
        }

        SetEndpointRouteHue(mode, endpoint, CustomRouteHueKey(selectedColor.Value));
    }

    private Color? PromptForRouteHueColor(string endpointName, Color initialColor)
    {
        var dialog = new RouteHuePickerWindow(endpointName, initialColor, _settings.CustomRouteColors)
        {
            Owner = this
        };
        var applied = dialog.ShowDialog() == true;
        // Saving a swatch is independent of applying a hue to this endpoint.
        if (!_settings.CustomRouteColors.SequenceEqual(dialog.SavedColors))
        {
            _settings.CustomRouteColors = dialog.SavedColors.ToList();
            QueueSave();
        }
        return applied ? dialog.SelectedColor : null;
    }

    private static string RouteHueDisplayName(string hueKey)
    {
        return RouteHueChoices.FirstOrDefault(choice => choice.Key == hueKey)?.Name ??
               (IsCustomRouteHueKey(hueKey) ? $"Custom {CustomRouteHueDisplayHex(hueKey)}" : hueKey);
    }

    private void UpdateRouteEnabled(EndpointChannelSettings settings, int offset, bool enabled)
    {
        settings.RouteEnabled[offset] = enabled;
        ApplyEngineState();
        RefreshEndpointButtonSelection();
        RebuildRoutingCanvas();
        BuildCrossRoutingPanel();
        QueueSave();
    }

    private void UpdateMuteNormal(EndpointChannelSettings settings, int offset, bool enabled)
    {
        settings.RouteMuteNormal[offset] = enabled;
        ApplyEngineState();
        RefreshEndpointButtonSelection();
        RebuildRoutingCanvas();
        BuildCrossRoutingPanel();
        QueueSave();
    }

    private void OpenRouteEditor(EndpointChannelSettings settings, int offset, string label)
    {
        var buses = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind)
            .Select((bus, index) => new RouteBusChoice
            {
                Index = index,
                Name = bus.DisplayName,
                ChannelCount = bus.ChannelCount
            })
            .ToList();

        var editor = new RouteEditorWindow(
            $"{settings.Endpoint.Name} {label}",
            buses,
            settings.RouteDestinations[offset],
            () =>
            {
                ApplyEngineState();
                RebuildRoutingCanvas();
                BuildCrossRoutingPanel();
                QueueSave();
            })
        {
            Owner = this
        };
        editor.Show();
    }

    private void PopulatePluginList()
    {
        PopulatePluginList(_engine.PluginChoices());
    }

    private void PopulatePluginList(IReadOnlyList<PluginChoice> plugins, bool logSummary = false)
    {
#if FXHOST_REWORKED
        _chainPlugins = plugins;
#endif
        var search = PluginSearchTextBox.Text.Trim();
        var formatFilter = SanitizePluginFormatFilter(_settings.PluginFormatFilter);
        PluginListBox.Items.Clear();

        foreach (var plugin in plugins.Where(plugin =>
                     PluginMatchesFormat(plugin, formatFilter)
                     && (search.Length == 0 || plugin.Name.Contains(search, StringComparison.OrdinalIgnoreCase))))
        {
            PluginListBox.Items.Add(plugin);
        }

        var visibleCount = PluginListBox.Items.Count;
        PluginListEmptyState.Visibility = visibleCount == 0 ? Visibility.Visible : Visibility.Collapsed;
        PluginListEmptyText.Text = plugins.Count == 0 ? "No VSTs found" : $"No matching VSTs ({plugins.Count:N0} found)";
        ShowAllPluginResultsButton.Visibility = visibleCount == 0 && plugins.Count > 0
            ? Visibility.Visible : Visibility.Collapsed;
        if (logSummary)
        {
            AppendLog($"VST list: {visibleCount} of {plugins.Count} scanned VST(s) shown; format={formatFilter}, search=\"{search}\".");
        }

        RefreshQuickGroupPluginListSelection();
        if (PluginListBox.SelectedItems.Count == 0 && PluginListBox.Items.Count > 0)
        {
            PluginListBox.SelectedIndex = 0;
        }

        QueueStableVerticalScrollBarStyle(PluginListBox);
    }

    private void ShowAllPluginResultsButton_Click(object sender, RoutedEventArgs e)
    {
        if (PluginBrowserBusy)
        {
            return;
        }

        _settings.PluginFormatFilter = PluginFormatFilter.All;
        PluginSearchTextBox.Clear();
        UpdatePluginFormatButtons();
        PopulatePluginFolderList();
        PopulatePluginList();
        QueueSave();
    }

    private void RefreshQuickGroupPluginListSelection()
    {
        PluginListBox.SelectedItems.Clear();
        if (_quickGroupPluginChoices.Count == 0)
        {
            return;
        }
        PluginChoice? lastVisible = null;
        foreach (var choice in _quickGroupPluginChoices)
        {
            var visibleChoice = PluginListBox.Items
                .OfType<PluginChoice>()
                .FirstOrDefault(item => SamePluginChoice(item, choice));
            if (visibleChoice is null)
            {
                continue;
            }

            PluginListBox.SelectedItems.Add(visibleChoice);
            lastVisible = visibleChoice;
        }

        if (lastVisible is not null)
        {
            PluginListBox.ScrollIntoView(lastVisible);
        }
    }

    private static bool SamePluginChoice(PluginChoice left, PluginChoice right)
    {
        return left.Index == right.Index &&
               left.Name.Equals(right.Name, StringComparison.Ordinal) &&
               left.Format.Equals(right.Format, StringComparison.OrdinalIgnoreCase) &&
               left.Identifier.Equals(right.Identifier, StringComparison.OrdinalIgnoreCase);
    }
    private static bool PluginMatchesFormat(PluginChoice plugin, PluginFormatFilter filter)
    {
        return SanitizePluginFormatFilter(filter) switch
        {
            PluginFormatFilter.Vst2 => plugin.Format.Equals("VST2", StringComparison.OrdinalIgnoreCase),
            PluginFormatFilter.Vst3 => plugin.Format.Equals("VST3", StringComparison.OrdinalIgnoreCase),
            _ => true
        };
    }

    private PluginChoice? SelectedPluginChoice()
    {
        return PluginListBox.SelectedItem as PluginChoice;
    }

    private bool PluginBrowserBusy => _pluginScanInProgress || _pluginNodeLoadInProgress;

    private string BusyPluginBrowserMessage()
    {
        if (_pluginScanInProgress)
        {
            return "Plugin scan is running. You can scroll the list, but adding and dragging VSTs is paused until the scan finishes.";
        }

        return _pluginNodeLoadInProgress
            ? $"{_pluginNodeLoadName}: still loading. Wait for this VST before adding or dragging another one."
            : "Plugin browser is busy.";
    }

    private void PluginListBox_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pluginListDragChoice = null;
        var clickedChoice = PluginChoiceFromElement(e.OriginalSource as DependencyObject);
        if (clickedChoice is null)
        {
            // Scrollbar/thumb and empty-space gestures must never drag the selected VST.
            return;
        }

        if (PluginBrowserBusy)
        {
            _pluginListDragChoice = null;
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control) && clickedChoice is not null)
        {
            AddQuickGroupPluginChoice(clickedChoice);
            _pluginListDragChoice = null;
            e.Handled = true;
            return;
        }

        _pluginListDragStartPoint = e.GetPosition(null);
        _pluginListDragChoice = clickedChoice;
    }

    private void PluginListBox_PreviewMouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!PluginBrowserBusy)
        {
            return;
        }

        _pluginListDragChoice = null;
        AppendLog(BusyPluginBrowserMessage());
        e.Handled = true;
    }

    private void PluginListBox_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed ||
            Mouse.Captured is System.Windows.Controls.Primitives.Thumb or System.Windows.Controls.Primitives.ScrollBar)
        {
            _pluginListDragChoice = null;
            return;
        }

        if (PluginBrowserBusy)
        {
            _pluginListDragChoice = null;
            e.Handled = e.LeftButton == MouseButtonState.Pressed;
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed || _pluginListDragChoice is null)
        {
            return;
        }

        var current = e.GetPosition(null);
        if (Math.Abs(current.X - _pluginListDragStartPoint.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - _pluginListDragStartPoint.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        var data = new DataObject();
        data.SetData(typeof(PluginChoice), _pluginListDragChoice);
        data.SetData(PluginChoiceDragFormat, _pluginListDragChoice);
        DragDrop.DoDragDrop(PluginListBox, data, DragDropEffects.Copy);
        _pluginListDragChoice = null;
    }

    private void RoutingCanvas_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = PluginBrowserBusy || (PluginChoiceFromDrag(e.Data) is null && DroppedPluginPaths(e.Data).Length == 0)
            ? DragDropEffects.None
            : DragDropEffects.Copy;
        e.Handled = true;
    }

    private async void RoutingCanvas_Drop(object sender, DragEventArgs e)
    {
        if (PluginBrowserBusy)
        {
            AppendLog(BusyPluginBrowserMessage());
            e.Handled = true;
            return;
        }

        var choice = PluginChoiceFromDrag(e.Data);
        if (choice is null)
        {
            e.Handled = true;
            await DropPluginFilesAsync(DroppedPluginPaths(e.Data), e.GetPosition(RoutingCanvas));
            return;
        }

        e.Handled = true;
        await AddPluginNodeAsync(choice, e.GetPosition(RoutingCanvas));
    }

    private void Group_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = PluginBrowserBusy || (PluginChoiceFromDrag(e.Data) is null && DroppedPluginPaths(e.Data).Length == 0)
            ? DragDropEffects.None
            : DragDropEffects.Copy;
        e.Handled = true;
    }

    private async void Group_Drop(object sender, DragEventArgs e)
    {
        if (!_settings.CanvasAutomaticGrouping)
        {
            RoutingCanvas_Drop(sender, e);
            return;
        }
        if (sender is not Border { Tag: PluginGroupSnapshot group })
        {
            return;
        }

        if (PluginBrowserBusy)
        {
            AppendLog(BusyPluginBrowserMessage());
            e.Handled = true;
            return;
        }

        var choice = PluginChoiceFromDrag(e.Data);
        if (choice is null)
        {
            e.Handled = true;
            await DropPluginFilesAsync(DroppedPluginPaths(e.Data), e.GetPosition(RoutingCanvas), group);
            return;
        }

        e.Handled = true;
        await AddPluginNodeAsync(choice, e.GetPosition(RoutingCanvas), group);
    }

    private static PluginChoice? PluginChoiceFromDrag(IDataObject data)
    {
        if (data.GetDataPresent(typeof(PluginChoice)) &&
            data.GetData(typeof(PluginChoice)) is PluginChoice typedChoice)
        {
            return typedChoice;
        }

        return data.GetDataPresent(PluginChoiceDragFormat)
            ? data.GetData(PluginChoiceDragFormat) as PluginChoice
            : null;
    }

    private static PluginChoice? PluginChoiceFromElement(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is System.Windows.Controls.Primitives.ScrollBar or System.Windows.Controls.Primitives.Thumb)
                return null;

            if (source is ListBoxItem { DataContext: PluginChoice choice })
            {
                return choice;
            }

            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }

        return null;
    }

    private async Task<PluginNodeSnapshot?> AddPluginNodeAsync(
        PluginChoice? choice,
        Point? canvasPoint = null,
        PluginGroupSnapshot? targetGroup = null,
        CallbackMode? chainMode = null)
    {
        if (choice is null)
        {
            AppendLog("Select a scanned plugin first.");
            return null;
        }

        if (_pluginNodeLoadInProgress)
        {
            AppendLog($"{_pluginNodeLoadName}: still loading. Wait for this VST before adding another one.");
            return null;
        }

        if (_pluginScanInProgress)
        {
            AppendLog(BusyPluginBrowserMessage());
            return null;
        }

        var instanceId = NextAvailablePluginInstanceId();
        if (instanceId < 0)
        {
            AppendLog($"The VST ID limit of {MaxPluginInstanceIds} active nodes has been reached.");
            return null;
        }

        var point = canvasPoint ?? _lastCanvasClick;
        var mode = targetGroup?.Mode ?? chainMode ?? CurrentVstCanvasNodeMode();
        var x = Math.Max(300, (int)point.X);
        var y = Math.Max(80, (int)point.Y);

        _pluginNodeLoadInProgress = true;
        _pluginNodeLoadName = choice.Name;
        _pluginNodeLoadStartedAt = DateTimeOffset.Now;
        SetPluginScanControlsEnabled(false);
        UpdateLiveStatusText();
        AppendLog($"{choice.Name}: loading VST node...");

        PluginNodeSnapshot? node = null;
        try
        {
            var loadSandboxed = PluginProbeGuard.RequiresSandboxedHosting(choice);
            if (PluginProbeGuard.ShouldProbe(choice))
            {
                AppendLog($"{choice.Name}: running isolated plugin probe before loading in the main host...");
                var probe = await PluginProbeGuard.ProbeAsync(choice, TimeSpan.FromSeconds(25));
                AppendLog($"{choice.Name}: {probe.Message}");
                if (!probe.Succeeded)
                {
                    AppendLog(probe.TimedOut
                        ? $"{choice.Name}: blocked from main-host loading because the isolated probe timed out. This plugin needs sandboxed hosting before it can be used safely here."
                        : $"{choice.Name}: blocked from main-host loading because the isolated probe failed.");
                    return null;
                }

                if (loadSandboxed)
                {
                    AppendLog($"{choice.Name}: isolated probe passed; loading as a sandboxed worker node.");
                }
            }
            else if (loadSandboxed)
            {
                AppendLog($"{choice.Name}: loading directly as a sandboxed worker node.");
            }

            var loadTask = Task.Run(() => _engine.AddPluginNode(
                choice,
                mode,
                mainInputPins: 2,
                sidechainInputPins: 0,
                outputPins: 2,
                x,
                y,
                sandboxed: loadSandboxed));

            while (await Task.WhenAny(loadTask, Task.Delay(TimeSpan.FromSeconds(5))) != loadTask)
            {
                var elapsed = DateTimeOffset.Now - _pluginNodeLoadStartedAt;
                AppendLog($"{choice.Name}: still loading ({elapsed.TotalSeconds:0}s). The plugin may be waiting on licensing, a vendor service, a network check, or the sandbox worker.");
            }

            node = await loadTask;
        }
        catch (Exception ex)
        {
            AppendLog($"{choice.Name}: VST node load failed. {ex.Message}");
            return null;
        }
        finally
        {
            _pluginNodeLoadInProgress = false;
            _pluginNodeLoadName = string.Empty;
            SetPluginScanControlsEnabled(true);
            UpdatePluginFormatButtons();
            UpdateLiveStatusText();
        }

        if (node is null)
        {
            var elapsed = DateTimeOffset.Now - _pluginNodeLoadStartedAt;
            AppendLog($"{choice.Name}: VST node load failed after {elapsed.TotalSeconds:0.0}s. {_engine.LastStatus}");
            return null;
        }

        node.InstanceId = instanceId;
        node.Name = UniquePluginNodeName(choice.Name);
        _settings.PluginNodes.RemoveAll(existing => existing.Slot == node.Slot);
        _settings.PluginNodes.Add(node);
        _selectedPluginNodeSlot = node.Slot;
        AppendLog($"Loaded VST node: {node.Name} in {(DateTimeOffset.Now - _pluginNodeLoadStartedAt).TotalSeconds:0.0}s");
        if (targetGroup is not null)
        {
            AddNodeToGroup(node, targetGroup);
            QueueSave();
            return node;
        }

        RefreshEngineCallbackMode();
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
        return node;
    }

    private void QueueSavedPluginNodeRestore()
    {
        if (_savedPluginNodesRestored || _settings.PluginNodes.Count == 0)
        {
            return;
        }

        _pluginRestoreTimer.Stop();
        _pluginRestoreTimer.Start();
    }

    private void RestoreSavedPluginNodesWhenReady()
    {
        _pluginRestoreTimer.Stop();
        if (_savedPluginNodesRestored || _settings.PluginNodes.Count == 0)
        {
            return;
        }

        var pluginChoices = _engine.PluginChoices();
        if (pluginChoices.Count == 0)
        {
            AppendLog("Saved VST graph is waiting for the plugin list. Run Scan if the list is empty.");
            return;
        }

        if (!_engine.HasAudioClock)
        {
            if (_savedPluginRestoreAttempts++ < MaxSavedPluginRestoreAttempts)
            {
                _pluginRestoreTimer.Start();
                return;
            }

            AppendLog("Saved VST graph was not restored yet because VoiceMeeter has not reported an audio clock.");
            return;
        }

        RestoreSavedPluginNodes(pluginChoices);
    }

    private void RestoreSavedPluginNodes(IReadOnlyList<PluginChoice> pluginChoices)
    {
        using var historyScope = SuspendCanvasHistory();
        var savedNodes = _settings.PluginNodes
            .Select(ClonePluginNodeSnapshot)
            .ToList();
        var savedConnections = _settings.CanvasConnections
            .Select(CloneConnection)
            .ToList();
        var oldSelectedSlot = _selectedPluginNodeSlot;
        var slotMap = new Dictionary<int, PluginNodeSnapshot>();
        var restoredNodes = new List<PluginNodeSnapshot>();
        var nextMissingSlot = -100000;

        foreach (var savedNode in savedNodes)
        {
            var choice = SavedPluginChoice(savedNode, pluginChoices);
            if (choice is null)
            {
                var missing = ClonePluginNodeSnapshot(savedNode);
                missing.Slot = nextMissingSlot--;
                missing.MissingPlugin = true;
                missing.RestoreError = "Plugin not found in the scanned list.";
                slotMap[savedNode.Slot] = missing;
                restoredNodes.Add(missing);
                AppendLog($"{savedNode.Name}: saved VST could not be matched in the scanned plugin list; shown as a missing red placeholder.");
                continue;
            }

            var restored = _engine.AddPluginNode(
                choice,
                savedNode.Mode == CallbackMode.None ? CallbackMode.Input : savedNode.Mode,
                Math.Clamp(savedNode.MainInputPins, 1, 32),
                Math.Clamp(savedNode.SidechainInputPins, 0, 24),
                Math.Clamp(savedNode.OutputPins, 1, 32),
                savedNode.X,
                savedNode.Y,
                savedNode.PluginStateBase64,
                savedNode.PluginPresetBase64,
                sandboxed: savedNode.Sandboxed || PluginProbeGuard.RequiresSandboxedHosting(choice),
                sandboxMode: savedNode.SandboxMode,
                mainInputLayoutId: savedNode.MainInputLayoutId,
                outputLayoutId: savedNode.OutputLayoutId);
            if (restored is null)
            {
                var failed = PreserveFailedPluginRestore(savedNode, nextMissingSlot--, _engine.LastStatus);
                slotMap[savedNode.Slot] = failed;
                restoredNodes.Add(failed);
                AppendLog($"{savedNode.Name}: saved VST restore failed. {failed.RestoreError} Saved data and cables have been kept; use Reload to retry.");
                continue;
            }

            ApplySavedNodeVisualState(restored, savedNode);
            MarkPluginSavedDataPending(restored);
            CompleteCreatedPluginStateRestore(restored, savedNode);
            if (!restored.Enabled)
            {
                _engine.SetPluginNodePowered(restored.Slot, false);
            }

            if (restored.Bypassed)
            {
                _engine.SetPluginNodeBypassed(restored.Slot, true);
            }

            slotMap[savedNode.Slot] = restored;
            restoredNodes.Add(restored);
        }

        _savedPluginNodesRestored = true;
        if (restoredNodes.Count == 0)
        {
            AppendLog("Saved VST graph was not restored because no saved VST nodes could be loaded.");
            return;
        }

        _settings.PluginNodes = restoredNodes;
        RemapPluginGroups(slotMap);
        _settings.CanvasConnections = [];
        var connectionKeys = new HashSet<string>(StringComparer.Ordinal);
        var restoredConnections = 0;
        foreach (var connection in savedConnections)
        {
            if (TryRestoreSavedCanvasConnection(connection, slotMap, connectionKeys))
            {
                restoredConnections++;
            }
        }

        ApplyAllGroupExternalRoutes(active: true);

        if (oldSelectedSlot.HasValue && slotMap.TryGetValue(oldSelectedSlot.Value, out var selectedNode))
        {
            _selectedPluginNodeSlot = selectedNode.Slot;
        }
        else if (_selectedPluginNodeSlot.HasValue &&
                 _settings.PluginNodes.All(node => node.Slot != _selectedPluginNodeSlot.Value))
        {
            _selectedPluginNodeSlot = null;
        }

        AppendLog($"Restored {restoredNodes.Count(node => !node.MissingPlugin)} VST node(s), kept {restoredNodes.Count(node => node.MissingPlugin)} unavailable node(s), and preserved {restoredConnections} cable(s).");
        RefreshEngineCallbackMode();
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueDelayedPluginStateReapply(restoredNodes);
        QueueFailedPluginRestoreRetry(restoredNodes);
        QueueSave();
    }

    private void VerifyRestoredPluginState(PluginNodeSnapshot restored, PluginNodeSnapshot savedNode)
    {
        if (restored.LoadSettingsOnce)
        {
            EndPluginSavedDataPending(restored);
            return;
        }

        if (!HasSavedPluginData(savedNode))
        {
            return;
        }

        var startupRestore = _pendingPluginRestores.GetValueOrDefault(restored.Slot);
        if (!ReferenceEquals(startupRestore?.Node, restored)) startupRestore = null;
        if (SavedPluginDataStillApplied(restored, savedNode))
        {
            return;
        }

        // Native state reads can pump UI messages, including changing this option.
        if (restored.LoadSettingsOnce)
        {
            EndPluginSavedDataPending(restored);
            return;
        }
        if (startupRestore is not null && !ReferenceEquals(GetPendingPluginRestore(restored), startupRestore)) return;

        if (ApplySavedPluginNodeData(restored, savedNode) && SavedPluginParametersStillApplied(restored, savedNode))
        {
            AppendLog($"{savedNode.Name}: saved VST data restored on retry ({savedNode.PluginStateBase64.Length:n0} state chars, {savedNode.PluginPresetBase64.Length:n0} preset chars, {savedNode.PluginParameterStateBase64.Length:n0} parameter chars).");
            return;
        }

        var stateRead = SavedPluginData.TryGetPluginNodeState(restored.Slot, out var appliedState);
        var presetRead = SavedPluginData.TryGetPluginNodePreset(restored.Slot, out var appliedPreset);
        if ((!string.IsNullOrWhiteSpace(savedNode.PluginStateBase64) && stateRead &&
             !string.Equals(appliedState, savedNode.PluginStateBase64, StringComparison.Ordinal)) ||
            (!string.IsNullOrWhiteSpace(savedNode.PluginPresetBase64) && presetRead &&
             !string.Equals(appliedPreset, savedNode.PluginPresetBase64, StringComparison.Ordinal)))
        {
            MarkUnstablePluginState(restored);
            if (SavedPluginDataStillApplied(restored, savedNode))
            {
                AppendLog($"{savedNode.Name}: state reads back different bytes; parameter values checked instead.");
                return;
            }
        }
        AppendLog($"{savedNode.Name}: saved VST data did not verify after restore ({savedNode.PluginStateBase64.Length:n0}/{appliedState.Length:n0} state chars, {savedNode.PluginPresetBase64.Length:n0}/{appliedPreset.Length:n0} preset chars, {savedNode.PluginParameterStateBase64.Length:n0} parameter chars).");
    }

    private static bool HasSavedPluginData(PluginNodeSnapshot node)
    {
        return !string.IsNullOrWhiteSpace(node.PluginStateBase64) ||
               !string.IsNullOrWhiteSpace(node.PluginPresetBase64) ||
               !string.IsNullOrWhiteSpace(node.PluginParameterStateBase64);
    }

    private bool ApplySavedPluginNodeData(PluginNodeSnapshot node, PluginNodeSnapshot savedNode)
    {
        if (!HasSavedPluginData(savedNode))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(savedNode.PluginPresetBase64))
        {
            SavedPluginData.SetPluginNodePreset(node.Slot, savedNode.PluginPresetBase64);
            node.PluginPresetBase64 = savedNode.PluginPresetBase64;
        }

        if (!string.IsNullOrWhiteSpace(savedNode.PluginStateBase64))
        {
            SavedPluginData.SetPluginNodeState(node.Slot, savedNode.PluginStateBase64);
            node.PluginStateBase64 = savedNode.PluginStateBase64;
        }

        if (!string.IsNullOrWhiteSpace(savedNode.PluginParameterStateBase64))
        {
            SavedPluginData.SetPluginNodeParameterState(node.Slot, savedNode.PluginParameterStateBase64);
            node.PluginParameterStateBase64 = savedNode.PluginParameterStateBase64;
        }

        var stateVerified = string.IsNullOrWhiteSpace(savedNode.PluginStateBase64) ||
                            (SavedPluginData.TryGetPluginNodeState(node.Slot, out var appliedState) &&
                             string.Equals(appliedState, savedNode.PluginStateBase64, StringComparison.Ordinal));
        var presetVerified = string.IsNullOrWhiteSpace(savedNode.PluginPresetBase64) ||
                             (SavedPluginData.TryGetPluginNodePreset(node.Slot, out var appliedPreset) &&
                              string.Equals(appliedPreset, savedNode.PluginPresetBase64, StringComparison.Ordinal));
        return stateVerified && presetVerified;
    }

    private async void QueueDelayedPluginStateReapply(IReadOnlyList<PluginNodeSnapshot> restoredNodes)
    {
        var pending = restoredNodes
            .Select(GetPendingPluginRestore)
            .OfType<PendingPluginSavedData>()
            .ToArray();
        if (pending.Length == 0)
        {
            return;
        }

        try { await ReapplyDelayedPluginSavedData(pending); }
        catch (Exception ex) { AppendLog($"Saved VST restore retry stopped: {ex.Message}"); }
    }

    private async Task ReapplyDelayedPluginSavedData(IReadOnlyCollection<PendingPluginSavedData> pending)
    {
        await Task.Delay(300);
        ReapplySavedPluginDataBySlot(pending);
        await Task.Delay(900);
        ReapplySavedPluginDataBySlot(pending, finalAttempt: true);
    }

    private void ReapplySavedPluginDataBySlot(IReadOnlyCollection<PendingPluginSavedData> pending, bool finalAttempt = false)
    {
        foreach (var restore in pending)
        {
            var node = _settings.PluginNodes.FirstOrDefault(candidate => candidate.Slot == restore.Slot);
            if (!ReferenceEquals(node, restore.Node))
            {
                EndPluginSavedDataPending(restore);
                continue;
            }
            if (!ReferenceEquals(GetPendingPluginRestore(node!), restore)) continue;
            try
            {
                if (!SavedPluginDataStillApplied(node!) && ReferenceEquals(GetPendingPluginRestore(node!), restore))
                {
                    ApplySavedPluginNodeData(node!, node!);
                    AppendLog($"{node!.Name}: saved VST data re-applied (the plugin changed it after loading).");
                }
            }
            finally { if (finalAttempt) EndPluginSavedDataPending(restore); }
        }
    }

    private static PluginChoice? SavedPluginChoice(PluginNodeSnapshot savedNode, IReadOnlyList<PluginChoice> choices)
    {
        var savedBaseName = PluginDisplayBaseName(savedNode.Name);
        var savedFormat = CanonicalPluginFormat(savedNode.PluginFormat);
        var savedIdentifier = CanonicalPluginIdentifier(savedNode.PluginIdentifier);

        bool FormatMatches(PluginChoice choice)
        {
            return string.IsNullOrWhiteSpace(savedFormat) ||
                   CanonicalPluginFormat(choice.Format).Equals(savedFormat, StringComparison.Ordinal);
        }

        if (!string.IsNullOrWhiteSpace(savedIdentifier))
        {
            var exact = choices.FirstOrDefault(choice =>
                CanonicalPluginIdentifier(choice.Identifier).Equals(savedIdentifier, StringComparison.Ordinal) &&
                FormatMatches(choice));
            if (exact is not null || PluginIdentity.HasContainerId(savedNode.PluginIdentifier)) return exact;

            // Older saves identified a WaveShell by path only. Migrate only an unambiguous name match.
            var shellMatches = choices.Where(choice =>
                PluginIdentity.HasContainerId(choice.Identifier) &&
                CanonicalPluginIdentifier(PluginIdentity.FilePart(choice.Identifier)) == savedIdentifier &&
                PluginDisplayBaseName(choice.Name).Equals(savedBaseName, StringComparison.OrdinalIgnoreCase) &&
                FormatMatches(choice)).ToArray();
            return shellMatches.Length == 1 ? shellMatches[0] : null;
        }

        var byIndexAndName = choices.FirstOrDefault(choice =>
            choice.Index == savedNode.PluginIndex &&
            PluginDisplayBaseName(choice.Name).Equals(savedBaseName, StringComparison.OrdinalIgnoreCase) &&
            FormatMatches(choice));
        if (byIndexAndName is not null)
        {
            return byIndexAndName;
        }

        var byName = choices.FirstOrDefault(choice =>
            PluginDisplayBaseName(choice.Name).Equals(savedBaseName, StringComparison.OrdinalIgnoreCase) &&
            FormatMatches(choice));
        if (byName is not null)
        {
            return byName;
        }

        return null;
    }

    private static string CanonicalPluginFormat(string? format)
    {
        var value = (format ?? string.Empty).Trim();
        if (value.Equals("VST", StringComparison.OrdinalIgnoreCase))
        {
            value = "VST2";
        }

        return value.ToUpperInvariant();
    }

    private static string CanonicalPluginIdentifier(string? identifier)
    {
        return PluginIdentity.Canonical(identifier);
    }

    private static void ApplySavedNodeVisualState(PluginNodeSnapshot restored, PluginNodeSnapshot saved)
    {
        restored.WorkspaceId = saved.WorkspaceId;
        restored.InstanceId = saved.InstanceId;
        restored.Name = string.IsNullOrWhiteSpace(saved.Name) ? restored.Name : saved.Name;
        restored.CustomName = saved.CustomName;
        restored.X = saved.X;
        restored.Y = saved.Y;
        restored.Mode = saved.Mode == CallbackMode.None ? CallbackMode.Input : saved.Mode;
        restored.Enabled = saved.Enabled;
        restored.Bypassed = saved.Bypassed;
        restored.BypassPowerLinked = saved.BypassPowerLinked;
        restored.PinsCollapsed = saved.PinsCollapsed;
        restored.LoadSettingsOnce = saved.LoadSettingsOnce;
        restored.SandboxMode = saved.SandboxMode;
        restored.Sandboxed = restored.Sandboxed ||
                             saved.Sandboxed ||
                             PluginProbeGuard.RequiresSandboxedHosting(new PluginChoice(restored.PluginIndex, restored.Name, restored.PluginFormat, restored.PluginIdentifier));
        restored.PluginStateBase64 = saved.PluginStateBase64;
        restored.PluginPresetBase64 = saved.PluginPresetBase64;
        restored.PluginParameterStateBase64 = saved.PluginParameterStateBase64;
        restored.MissingPlugin = false;
        restored.RestoreError = string.Empty;

        var sidechainPins = Math.Clamp(saved.SidechainInputPins, 0, Math.Max(0, restored.InputPins - 1));
        var mainPins = Math.Clamp(saved.MainInputPins, 1, Math.Max(1, restored.InputPins - sidechainPins));
        restored.SidechainInputPins = sidechainPins;
        restored.MainInputPins = mainPins;
        restored.OutputPins = Math.Max(1, restored.OutputPins);
        restored.MainInputLayoutId = saved.MainInputLayoutId;
        restored.MainInputLayoutName = string.IsNullOrWhiteSpace(saved.MainInputLayoutName)
            ? PluginLayoutChoice.LayoutNameForId(restored.MainInputLayoutId, restored.MainInputPins)
            : saved.MainInputLayoutName;
        restored.OutputLayoutId = saved.OutputLayoutId;
        restored.OutputLayoutName = string.IsNullOrWhiteSpace(saved.OutputLayoutName)
            ? PluginLayoutChoice.LayoutNameForId(restored.OutputLayoutId, restored.OutputPins)
            : saved.OutputLayoutName;
        if (saved.SupportedInputLayouts.Count > 0)
        {
            restored.SupportedInputLayouts = saved.SupportedInputLayouts.ToList();
        }

        if (saved.SupportedOutputLayouts.Count > 0)
        {
            restored.SupportedOutputLayouts = saved.SupportedOutputLayouts.ToList();
        }
    }

    private void RemapPluginGroups(IReadOnlyDictionary<int, PluginNodeSnapshot> slotMap)
    {
        foreach (var group in _settings.PluginGroups)
        {
            group.MemberSlots = group.MemberSlots
                .Select(slot => slotMap.TryGetValue(slot, out var restoredNode) ? restoredNode.Slot : -1)
                .Where(static slot => slot != -1)
                .Distinct()
                .ToList();

            if (group.MemberSlots.Count > 0)
            {
                group.Mode = _settings.PluginNodes.First(node => node.Slot == group.MemberSlots[0]).Mode;
            }
        }

        NormalizePluginGroups();
    }

    private bool TryRestoreSavedCanvasConnection(
        CanvasConnectionSnapshot savedConnection,
        IReadOnlyDictionary<int, PluginNodeSnapshot> slotMap,
        ISet<string> connectionKeys)
    {
        var connection = CloneConnection(savedConnection);
        switch (connection.Kind)
        {
            case ConnectionEndpointToEndpoint:
                return AddRestoredCanvasConnection(connection, connectionKeys);

            case ConnectionEndpointToNode:
                if (!slotMap.TryGetValue(connection.ToSlot, out var endpointTarget) ||
                    connection.FromChannel < 0 ||
                    !IsValidNodeInputVisualPin(endpointTarget, connection.ToPin))
                {
                    return false;
                }

                connection.ToSlot = endpointTarget.Slot;
                connection.ToMode = endpointTarget.Mode;
                connection.To = NodeInputKey(endpointTarget.Slot, connection.ToPin);
                if (endpointTarget.MissingPlugin)
                {
                    return AddRestoredCanvasConnection(connection, connectionKeys);
                }

                var endpointNativePin = NativeInputPinForVisualPin(endpointTarget, connection.ToPin);
                return endpointNativePin >= 0 &&
                       _engine.TogglePluginInputRoute(endpointTarget.Slot, connection.FromChannel, endpointNativePin) &&
                       AddRestoredCanvasConnection(connection, connectionKeys);

            case ConnectionNodeToEndpoint:
                if (!slotMap.TryGetValue(connection.FromSlot, out var endpointSource) ||
                    !IsValidNodeOutputPin(endpointSource, connection.FromPin) ||
                    connection.ToChannel < 0)
                {
                    return false;
                }

                connection.FromSlot = endpointSource.Slot;
                connection.FromMode = endpointSource.Mode;
                connection.From = NodeOutputKey(endpointSource.Slot, connection.FromPin);
                if (endpointSource.MissingPlugin)
                {
                    return AddRestoredCanvasConnection(connection, connectionKeys);
                }

                return _engine.TogglePluginOutputRoute(endpointSource.Slot, connection.FromPin, connection.ToChannel) &&
                       AddRestoredCanvasConnection(connection, connectionKeys);

            case ConnectionNodeToNode:
                if (!slotMap.TryGetValue(connection.FromSlot, out var moduleSource) ||
                    !slotMap.TryGetValue(connection.ToSlot, out var moduleTarget) ||
                    !IsValidNodeOutputPin(moduleSource, connection.FromPin) ||
                    !IsValidNodeInputVisualPin(moduleTarget, connection.ToPin))
                {
                    return false;
                }

                connection.FromSlot = moduleSource.Slot;
                connection.FromMode = moduleSource.Mode;
                connection.From = NodeOutputKey(moduleSource.Slot, connection.FromPin);
                connection.ToSlot = moduleTarget.Slot;
                connection.ToMode = moduleTarget.Mode;
                connection.To = NodeInputKey(moduleTarget.Slot, connection.ToPin);
                if (moduleSource.MissingPlugin || moduleTarget.MissingPlugin)
                {
                    return AddRestoredCanvasConnection(connection, connectionKeys);
                }

                var moduleNativePin = NativeInputPinForVisualPin(moduleTarget, connection.ToPin);
                return moduleNativePin >= 0 &&
                       _engine.TogglePluginModuleRoute(moduleSource.Slot, connection.FromPin, moduleTarget.Slot, moduleNativePin) &&
                       AddRestoredCanvasConnection(connection, connectionKeys);

            case ConnectionGroupInputToNode:
                if (!slotMap.TryGetValue(connection.ToSlot, out var groupInputTarget) ||
                    !_settings.PluginGroups.Any(group => group.Id == connection.FromGroupId) ||
                    !IsValidNodeInputVisualPin(groupInputTarget, connection.ToPin))
                {
                    return false;
                }

                connection.ToSlot = groupInputTarget.Slot;
                connection.ToMode = groupInputTarget.Mode;
                connection.To = NodeInputKey(groupInputTarget.Slot, connection.ToPin);
                return AddRestoredCanvasConnection(connection, connectionKeys);

            case ConnectionNodeToGroupOutput:
                if (!slotMap.TryGetValue(connection.FromSlot, out var groupOutputSource) ||
                    !_settings.PluginGroups.Any(group => group.Id == connection.ToGroupId) ||
                    !IsValidNodeOutputPin(groupOutputSource, connection.FromPin))
                {
                    return false;
                }

                connection.FromSlot = groupOutputSource.Slot;
                connection.FromMode = groupOutputSource.Mode;
                connection.From = NodeOutputKey(groupOutputSource.Slot, connection.FromPin);
                return AddRestoredCanvasConnection(connection, connectionKeys);

            case ConnectionEndpointToGroupInput:
                if (!_settings.PluginGroups.Any(group => group.Id == connection.ToGroupId) || connection.FromChannel < 0)
                {
                    return false;
                }

                connection.From = EndpointSourceKey(connection.FromMode, connection.FromChannel);
                connection.To = GroupInputKey(connection.ToGroupId, connection.ToPin);
                return AddRestoredCanvasConnection(connection, connectionKeys);

            case ConnectionGroupOutputToEndpoint:
                if (!_settings.PluginGroups.Any(group => group.Id == connection.FromGroupId) || connection.ToChannel < 0)
                {
                    return false;
                }

                connection.From = GroupOutputKey(connection.FromGroupId, connection.FromPin);
                connection.To = EndpointDestinationKey(connection.ToMode, connection.ToChannel);
                return AddRestoredCanvasConnection(connection, connectionKeys);

            case ConnectionNodeToGroupInput:
                if (!slotMap.TryGetValue(connection.FromSlot, out var groupInputSource) ||
                    !_settings.PluginGroups.Any(group => group.Id == connection.ToGroupId) ||
                    !IsValidNodeOutputPin(groupInputSource, connection.FromPin))
                {
                    return false;
                }

                connection.FromSlot = groupInputSource.Slot;
                connection.FromMode = groupInputSource.Mode;
                connection.From = NodeOutputKey(groupInputSource.Slot, connection.FromPin);
                connection.To = GroupInputKey(connection.ToGroupId, connection.ToPin);
                return AddRestoredCanvasConnection(connection, connectionKeys);

            case ConnectionGroupOutputToNode:
                if (!_settings.PluginGroups.Any(group => group.Id == connection.FromGroupId) ||
                    !slotMap.TryGetValue(connection.ToSlot, out var groupOutputTarget) ||
                    !IsValidNodeInputVisualPin(groupOutputTarget, connection.ToPin))
                {
                    return false;
                }

                connection.From = GroupOutputKey(connection.FromGroupId, connection.FromPin);
                connection.ToSlot = groupOutputTarget.Slot;
                connection.ToMode = groupOutputTarget.Mode;
                connection.To = NodeInputKey(groupOutputTarget.Slot, connection.ToPin);
                return AddRestoredCanvasConnection(connection, connectionKeys);

            case ConnectionGroupOutputToGroupInput:
                if (!_settings.PluginGroups.Any(group => group.Id == connection.FromGroupId) ||
                    !_settings.PluginGroups.Any(group => group.Id == connection.ToGroupId))
                {
                    return false;
                }

                connection.From = GroupOutputKey(connection.FromGroupId, connection.FromPin);
                connection.To = GroupInputKey(connection.ToGroupId, connection.ToPin);
                return AddRestoredCanvasConnection(connection, connectionKeys);

            default:
                return false;
        }
    }

    private bool AddRestoredCanvasConnection(CanvasConnectionSnapshot connection, ISet<string> connectionKeys)
    {
        if (!connectionKeys.Add(CanvasConnectionKey(connection)))
        {
            return false;
        }

        _settings.CanvasConnections.Add(connection);
        return true;
    }

    private static bool IsValidNodeInputVisualPin(PluginNodeSnapshot node, int pin)
    {
        return pin >= 0 && pin < NodeInputVisualPinCount(node);
    }

    private static bool IsValidNodeOutputPin(PluginNodeSnapshot node, int pin)
    {
        return pin >= 0 && pin < node.OutputPins;
    }

    private static PluginGroupSnapshot ClonePluginGroupSnapshot(PluginGroupSnapshot group)
    {
        return new PluginGroupSnapshot
        {
            Id = group.Id,
            Name = group.Name,
            Mode = group.Mode,
            X = group.X,
            Y = group.Y,
            InputPins = group.InputPins,
            OutputPins = group.OutputPins,
            SidechainPortsEnabled = group.SidechainPortsEnabled,
            SidechainInputPins = group.SidechainInputPins,
            SidechainOutputPins = group.SidechainOutputPins,
            PinsCollapsed = group.PinsCollapsed,
            BypassPowerLinked = group.BypassPowerLinked,
            MemberSlots = group.MemberSlots.ToList()
        };
    }

    private static PluginNodeSnapshot ClonePluginNodeSnapshot(PluginNodeSnapshot node)
    {
        return new PluginNodeSnapshot
        {
            WorkspaceId = node.WorkspaceId,
            Name = node.Name,
            CustomName = node.CustomName,
            PluginIndex = node.PluginIndex,
            PluginFormat = node.PluginFormat,
            PluginIdentifier = node.PluginIdentifier,
            PluginStateBase64 = node.PluginStateBase64,
            PluginPresetBase64 = node.PluginPresetBase64,
            PluginParameterStateBase64 = node.PluginParameterStateBase64,
            InstanceId = node.InstanceId,
            Slot = node.Slot,
            X = node.X,
            Y = node.Y,
            MainInputPins = node.MainInputPins,
            SidechainInputPins = node.SidechainInputPins,
            InputPins = node.InputPins,
            OutputPins = node.OutputPins,
            Enabled = node.Enabled,
            Bypassed = node.Bypassed,
            BypassPowerLinked = node.BypassPowerLinked,
            PinsCollapsed = node.PinsCollapsed,
            LoadSettingsOnce = node.LoadSettingsOnce,
            Sandboxed = node.Sandboxed,
            SandboxMode = node.SandboxMode,
            MissingPlugin = node.MissingPlugin,
            RestoreError = node.RestoreError,
            MainInputLayoutId = node.MainInputLayoutId,
            MainInputLayoutName = node.MainInputLayoutName,
            OutputLayoutId = node.OutputLayoutId,
            OutputLayoutName = node.OutputLayoutName,
            SupportedInputLayouts = node.SupportedInputLayouts.ToList(),
            SupportedOutputLayouts = node.SupportedOutputLayouts.ToList(),
            Mode = node.Mode
        };
    }

    private void SelectPluginNode(int slot, bool rebuildCanvas)
    {
        _selectedPluginNodeSlot = slot;
        _selectedPluginGroupId = null;
        BringCanvasCardToFront($"node:{slot}");
        RefreshVstCanvasSelection();
        ClearSelectedConnectionKeys();
        FocusRoutingCanvasForShortcuts();
        RebuildVstNodeList();

        if (rebuildCanvas && _workspaceView == WorkspaceView.Vst)
        {
            RebuildRoutingCanvas();
        }
    }

    private void SelectPluginGroup(string id, bool rebuildCanvas)
    {
        _selectedPluginGroupId = id;
        _selectedPluginNodeSlot = null;
        BringCanvasCardToFront($"group:{id}");
        RefreshVstCanvasSelection();
        ClearSelectedConnectionKeys();
        FocusRoutingCanvasForShortcuts();
        RebuildVstNodeList();

        if (rebuildCanvas && _workspaceView == WorkspaceView.Vst)
        {
            RebuildRoutingCanvas();
        }
    }

    private void ClearSelectedConnectionKeys()
    {
        _selectedCanvasConnectionKey = null;
        _selectedCrossRouteConnectionKey = null;
        _selectedDirectChannelRouteKey = null;
    }

    private void FocusRoutingCanvasForShortcuts()
    {
        if (_workspaceView == WorkspaceView.Vst || _workspaceView == WorkspaceView.Channels)
        {
            RoutingCanvas.Focus();
        }
    }

    private void RebuildVstNodeList()
    {
        RefreshDspIdentities();
        VstNodesPanel.Children.Clear();
        foreach (var node in _settings.PluginNodes.Where(NodeBelongsToCurrentCanvas))
        {
            var selected = _selectedPluginNodeSlot == node.Slot || _quickGroupNodeSlots.Contains(node.Slot);
            var border = new Border
            {
                Background = NodeBackgroundBrush(node),
                BorderBrush = PluginCardOutline(node, selected),
                BorderThickness = new Thickness(selected || IsPluginFailed(node) ? 2 : 1),
                CornerRadius = new CornerRadius(5),
                Padding = new Thickness(8),
                Margin = new Thickness(0, 0, 0, 6),
                Tag = node
            };
            border.MouseLeftButtonDown += (_, _) => SelectPluginNode(node.Slot, rebuildCanvas: true);
            border.ContextMenu = BuildNodeContextMenu(node);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            border.Child = grid;

            grid.Children.Add(new TextBlock
            {
                Text = PluginListLabel(node),
                ToolTip = node.DisplayName == node.Name ? node.Name : $"{node.DisplayName}\n{node.Name}",
                Foreground = IsPluginFailed(node) ? FailureBrush : (Brush)FindResource("TextBrush"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            });

            var powerControls = new PluginNodePowerControls(node, bypassed => SetNodeBypass(node, bypassed),
                enabled => SetNodeEnabled(node, enabled), linked => SetNodePowerLinked(node, linked));
            Grid.SetColumn(powerControls, 1);
            Grid.SetColumnSpan(powerControls, 2);
            grid.Children.Add(powerControls);

            var open = new Button
            {
                Content = "Open",
                MinHeight = 26,
                Padding = new Thickness(10, 2, 10, 2),
                Margin = new Thickness(8, 0, 0, 0),
                Style = (Style)FindResource("RouteButton")
            };
            open.Click += (_, _) => OpenPluginEditorWithSavedData(node);
            Grid.SetColumn(open, 3);
            grid.Children.Add(open);

            var remove = new Button
            {
                Content = "Remove",
                MinHeight = 26,
                Padding = new Thickness(10, 2, 10, 2),
                Margin = new Thickness(8, 0, 0, 0)
            };
            remove.Click += (_, _) => RemovePluginNode(node);
            Grid.SetColumn(remove, 4);
            grid.Children.Add(remove);

            VstNodesPanel.Children.Add(border);
        }
    }

    private void SetNodeEnabled(PluginNodeSnapshot node, bool enabled)
    {
        if (node.MissingPlugin)
        {
            return;
        }

        PluginNodePowerState.SetEnabled(node, enabled, _engine.SetPluginNodePowered, _engine.SetPluginNodeBypassed);
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void SetNodeBypass(PluginNodeSnapshot node, bool bypassed)
    {
        if (node.MissingPlugin)
        {
            return;
        }

        PluginNodePowerState.SetBypass(node, bypassed, _engine.SetPluginNodePowered, _engine.SetPluginNodeBypassed);
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void SetNodePowerLinked(PluginNodeSnapshot node, bool linked)
    {
        node.BypassPowerLinked = linked;
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void ShowExposedPluginParameters(PluginNodeSnapshot node)
    {
        if (node.MissingPlugin)
        {
            AppendLog($"{node.Name}: plugin is missing and has no exposed parameter list.");
            return;
        }

        if (!_engine.TryGetPluginNodeParameterInfo(node.Slot, out var parameterInfo))
        {
            AppendLog($"{node.Name}: exposed parameter query failed. {_engine.StatusText}");
            return;
        }

        var text = new TextBox
        {
            Text = FormatUsableVbanTextCommands(node, parameterInfo),
            IsReadOnly = true,
            AcceptsReturn = true,
            AcceptsTab = true,
            FontFamily = new FontFamily("Consolas"),
            FontSize = 12,
            TextWrapping = TextWrapping.NoWrap,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(12)
        };

        var dialog = new Window
        {
            Owner = this,
            Title = $"{node.Name} - ID {node.InstanceId} - VST Parameter Commands",
            Width = 900,
            Height = 620,
            MinWidth = 620,
            MinHeight = 360,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = ThemeBrushOr("WindowBackgroundBrush", "#111417"),
            Content = text
        };
        dialog.Show();
    }

    private static string FormatUsableVbanTextCommands(PluginNodeSnapshot node, string parameterInfo)
    {
        var id = node.InstanceId;
        var output = new StringBuilder();
        output.AppendLine($"{node.Name}");
        output.AppendLine($"VST ID: {id}");
        output.AppendLine();
        output.AppendLine("Usable VBAN-TEXT commands");
        output.AppendLine();
        output.AppendLine("Always available:");
        output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Enable=1;);");
        output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Enable=0;);");
        output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Enable=Toggle;);");
        output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Bypass=1;);");
        output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Bypass=0;);");
        output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Bypass=Toggle;);");
        output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Editor=Open;);");
        output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Editor=Close;);");
        output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Reload=1;);");
        output.AppendLine();
        output.AppendLine("Parameter values:");
        output.AppendLine("= sets an exact displayed value. += adds to the current value; -= subtracts from it.");
        output.AppendLine("For a ratio, =4.5 sets 4.5:1, +=0.05 adds 0.05, and -=1 subtracts 1.");
        output.AppendLine("Unit values work the same way, for example Parameter(<attack index>)=10 ms or +=0.5 ms.");
        output.AppendLine("Stepped controls also accept Next, Previous, and Default; two-position controls accept Toggle.");
        output.AppendLine($"Example: SendText(\"vban1\", VFX.VST({id}).Parameter(0)=4.5;);");

        var entries = parameterInfo
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Skip(1)
            .Select(static line => line.Split('\t'))
            .Where(static columns => columns.Length >= 4)
            .Select(static columns => new
            {
                Control = columns[0].Trim(),
                ParameterIndex = columns[1].Trim(),
                ParameterName = columns[2].Trim(),
                CurrentValue = columns[3].Trim(),
                Unit = columns.Length >= 5 ? columns[4].Trim() : string.Empty,
                CurrentChoice = columns.Length >= 6 ? columns[5].Trim() : string.Empty,
                Choices = columns.Length >= 7 ? columns[6].Trim() : string.Empty
            })
            .ToList();
        var programs = entries
            .Where(static entry => entry.Control.Equals("Program", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var controls = entries
            .Where(static entry =>
                !entry.Control.Equals("Parameter", StringComparison.OrdinalIgnoreCase) &&
                !entry.Control.Equals("Program", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var parameters = entries
            .Where(static entry => entry.Control.Equals("Parameter", StringComparison.OrdinalIgnoreCase))
            .ToList();

        static string NormalizeParameterName(string value) =>
            new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

        static int MatchParameterName(string parameterName, IReadOnlyList<string> aliases)
        {
            var normalizedName = NormalizeParameterName(parameterName);
            var score = 0;
            foreach (var alias in aliases)
            {
                if (normalizedName.Equals(alias, StringComparison.Ordinal))
                {
                    score = Math.Max(score, 100);
                }
                else if (alias.Length >= 5 &&
                         (normalizedName.StartsWith(alias, StringComparison.Ordinal) ||
                          normalizedName.EndsWith(alias, StringComparison.Ordinal)))
                {
                    score = Math.Max(score, 80);
                }
                else if (alias.Length >= 5 && normalizedName.Contains(alias, StringComparison.Ordinal))
                {
                    score = Math.Max(score, 60);
                }
            }

            return score;
        }

        var friendlyControlAliases = new (string Control, string[] Aliases)[]
        {
            ("InputGain", ["inputgain", "ingain", "inputlevel", "inlevel", "gaininput", "inputtrim", "triminput"]),
            ("OutputGain", ["outputgain", "outgain", "outputlevel", "outlevel", "gainoutput", "outputtrim", "trimoutput", "masteroutput"]),
            ("MainGain", ["maingain", "plugingain", "globalgain", "gain"]),
            ("GainScale", ["gainscale", "outputgainscale", "overallgainscale"]),
            ("DryGain", ["drygain", "drylevel"]),
            ("WetGain", ["wetgain", "wetlevel"]),
            ("Mix", ["mix", "drywet", "wetdry", "wetmix"]),
            ("Width", ["width", "stereowidth", "outputwidth", "masterwidth"]),
            ("InputPan", ["inputpan", "inpan", "inputpanning", "inputbalance", "balanceinput"]),
            ("OutputPan", ["outputpan", "outpan", "outputpanning", "outputbalance", "balanceoutput", "masterpan"]),
            ("DryPan", ["drypan"]),
            ("WetPan", ["wetpan"]),
            ("Threshold", ["threshold", "thresh"]),
            ("Ratio", ["ratio", "compressionratio"]),
            ("Attack", ["attack", "attacktime"]),
            ("Release", ["release", "releasetime"]),
            ("Hold", ["hold", "holdtime"]),
            ("Knee", ["knee", "kneewidth"]),
            ("Range", ["range", "reductionrange", "gainreductionrange"]),
            ("MakeupGain", ["makeupgain", "makeup", "makeuplevel", "compensationgain", "outputcompensation"]),
            ("Ceiling", ["ceiling", "outputceiling", "truepeakceiling"]),
            ("Lookahead", ["lookahead", "lookaheadtime"]),
            ("Rate", ["rate", "speed", "modulationrate"]),
            ("Depth", ["depth", "modulationdepth"]),
            ("Feedback", ["feedback", "feedbackgain"]),
            ("Drive", ["drive", "inputdrive"]),
            ("Tone", ["tone"]),
            ("Mode", ["mode", "processingmode", "operationmode"]),
            ("AB", ["ab", "compare", "abstate", "comparestate"])
        };

        // Parameter lists can be populated or renamed after a VST is activated.
        // Reconstruct missing friendly rows from the raw catalog shown by Info.
        foreach (var friendly in friendlyControlAliases)
        {
            if (controls.Any(control => control.Control.Equals(friendly.Control, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var match = parameters
                .Select(parameter => new
                {
                    Parameter = parameter,
                    Score = MatchParameterName(parameter.ParameterName, friendly.Aliases)
                })
                .Where(candidate => candidate.Score > 0)
                .OrderByDescending(candidate => candidate.Score)
                .ThenBy(candidate => int.TryParse(candidate.Parameter.ParameterIndex, out var index) ? index : int.MaxValue)
                .FirstOrDefault();
            if (match is null)
            {
                continue;
            }

            controls.Add(new
            {
                Control = friendly.Control,
                match.Parameter.ParameterIndex,
                match.Parameter.ParameterName,
                match.Parameter.CurrentValue,
                match.Parameter.Unit,
                match.Parameter.CurrentChoice,
                match.Parameter.Choices
            });
        }

        controls = controls
            .OrderBy(control => Array.FindIndex(
                friendlyControlAliases,
                friendly => friendly.Control.Equals(control.Control, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        static string ValuePlaceholder(string control) =>
            control.Equals("AB", StringComparison.OrdinalIgnoreCase)
                ? "<A|B|Toggle>"
                : control.Equals("GainScale", StringComparison.OrdinalIgnoreCase)
                    ? "<0-200%>"
                    : "<value>";

        if (programs.Count > 0)
        {
            output.AppendLine();
            output.AppendLine("Programs exposed by this VST:");
            foreach (var program in programs)
            {
                output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Program=<number|Next|Previous>;);");
                output.AppendLine($"  Current: {program.CurrentChoice} = {program.CurrentValue}");
                if (!string.IsNullOrWhiteSpace(program.Choices))
                {
                    output.AppendLine($"  Values: {program.Choices}");
                }
            }
        }

        output.AppendLine();
        output.AppendLine("Detected controls for this VST:");
        if (controls.Count == 0)
        {
            output.AppendLine("No supported friendly VST control was detected.");
        }
        else
        {
            foreach (var control in controls)
            {
                var valuePlaceholder = ValuePlaceholder(control.Control);
                var currentValue = control.CurrentValue;
                if (!string.IsNullOrWhiteSpace(control.Unit) &&
                    !currentValue.EndsWith(control.Unit, StringComparison.OrdinalIgnoreCase))
                {
                    currentValue += $" {control.Unit}";
                }

                output.AppendLine();
                output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).{control.Control}={valuePlaceholder};);");
                output.AppendLine($"  Parameter #{control.ParameterIndex}: {control.ParameterName}");
                output.AppendLine(string.IsNullOrWhiteSpace(control.CurrentChoice)
                    ? $"  Current: {currentValue}"
                    : $"  Current: {control.CurrentChoice} = {currentValue}");
                if (!string.IsNullOrWhiteSpace(control.Choices))
                {
                    output.AppendLine($"  Values: {control.Choices}");
                }
                output.AppendLine($"  Exact index: SendText(\"vban1\", VFX.VST({id}).Parameter({control.ParameterIndex})={valuePlaceholder};);");
            }
        }

        output.AppendLine();
        output.AppendLine("All exposed host parameters:");
        output.AppendLine("Parameter indexes belong to this exact plugin version and may change after a plugin update.");
        if (parameters.Count == 0)
        {
            output.AppendLine("This VST did not report any host-automatable parameters.");
        }
        else
        {
            foreach (var parameter in parameters)
            {
                var currentValue = parameter.CurrentValue;
                if (!string.IsNullOrWhiteSpace(parameter.Unit) &&
                    !currentValue.EndsWith(parameter.Unit, StringComparison.OrdinalIgnoreCase))
                {
                    currentValue += $" {parameter.Unit}";
                }

                output.AppendLine();
                output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Parameter({parameter.ParameterIndex})=<value>;);");
                output.AppendLine($"  {parameter.ParameterName}");
                output.AppendLine(string.IsNullOrWhiteSpace(parameter.CurrentChoice)
                    ? $"  Current: {currentValue}"
                    : $"  Current: {parameter.CurrentChoice} = {currentValue}");
                if (!string.IsNullOrWhiteSpace(parameter.Choices))
                {
                    output.AppendLine($"  Values: {parameter.Choices}");
                }
            }
        }

        output.AppendLine();
        output.AppendLine("Multiple commands can be sent together:");
        if (controls.Count >= 2)
        {
            output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).{controls[0].Control}={ValuePlaceholder(controls[0].Control)}; VFX.VST({id}).{controls[1].Control}={ValuePlaceholder(controls[1].Control)};);");
        }
        else
        {
            output.AppendLine($"SendText(\"vban1\", VFX.VST({id}).Enable=1; VFX.VST({id}).Bypass=0;);");
        }

        return output.ToString();
    }
    private void OpenPluginEditorWithSavedData(PluginNodeSnapshot node) =>
        OpenPluginEditorCore(node, () => _engine.OpenPluginEditor(node.Slot, $"{node.Name} - ID {node.InstanceId}"));

    private void OpenPluginEditorCore(PluginNodeSnapshot node, Func<string> open)
    {
        if (node.MissingPlugin)
        {
            AppendLog($"{node.Name}: plugin is missing and cannot open an editor.");
            return;
        }

        var pendingRestore = GetPendingPluginRestore(node);
        if (pendingRestore is not null)
        {
            if (SavedPluginDataStillApplied(node))
            {
                EndPluginSavedDataPending(pendingRestore);
                pendingRestore = null;
            }
            else if (ReferenceEquals(GetPendingPluginRestore(node), pendingRestore))
            {
                ApplySavedPluginNodeData(node, node);
                AppendLog($"{node.Name}: saved VST data re-applied before opening the editor.");
            }
            else pendingRestore = null;
        }

        BeginPluginEditHistory(node);
        AppendLog(open());

        if (pendingRestore is null)
        {
            return;
        }

        FinishOpeningPluginEditor(node, pendingRestore);
    }

    private async void FinishOpeningPluginEditor(PluginNodeSnapshot node, PendingPluginSavedData pendingRestore)
    {
        await Task.Delay(200);
        var currentNode = _settings.PluginNodes.FirstOrDefault(candidate => candidate.Slot == pendingRestore.Slot);
        if (!ReferenceEquals(currentNode, node) || !ReferenceEquals(GetPendingPluginRestore(node), pendingRestore))
        {
            if (ReferenceEquals(currentNode, node)) BeginPluginEditHistory(node);
            return;
        }

        try
        {
            if (!SavedPluginDataStillApplied(node) && ReferenceEquals(GetPendingPluginRestore(node), pendingRestore))
            {
                ApplySavedPluginNodeData(node, node);
                AppendLog($"{node.Name}: saved VST data was re-applied after opening the editor.");
            }
        }
        finally { EndPluginSavedDataPending(pendingRestore); BeginPluginEditHistory(node); }
    }

    private void SetNodePinsCollapsed(PluginNodeSnapshot node, bool collapsed)
    {
        node.PinsCollapsed = collapsed;
        AppendLog($"{node.Name}: pins {(collapsed ? "minimized" : "expanded")}.");
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void RemovePluginNode(PluginNodeSnapshot node)
    {
        CaptureNodeForUndo(node);
        RemovePluginNodeCore(node);
        FinishCanvasRemoval();
    }

    private void RemovePluginNodeCore(PluginNodeSnapshot node)
    {
        RemoveEditorHotkeys(binding => binding.VstId == node.InstanceId && string.IsNullOrEmpty(binding.GroupId));
        if (!node.MissingPlugin)
        {
            _engine.RemovePluginNode(node.Slot);
        }

        EndPluginSavedDataPending(node);
        _settings.PluginNodes.Remove(node);
        ForgetUnstablePluginState(node.Slot);
        ForgetPluginFailure(node.Slot);
        _settings.CanvasConnections.RemoveAll(connection => connection.FromSlot == node.Slot || connection.ToSlot == node.Slot);
        foreach (var group in _settings.PluginGroups.ToArray())
        {
            group.MemberSlots.Remove(node.Slot);
        }

        if (_selectedPluginNodeSlot == node.Slot)
        {
            _selectedPluginNodeSlot = null;
        }
    }

    private void RebuildRoutingCanvas()
    {
        FinishCanvasBox(cancel: true);
        if (IsVstCanvasDragging)
        {
            _canvasRebuildAfterDrag = true;
            return;
        }
        _canvasRebuildAfterDrag = false;
#if FXHOST_REWORKED
        QueueChainRefresh();
#endif
        SyncEndpointPeakWatches();
        RefreshSignalMonitors();
        RefreshEditorHotkeys();
        RefreshFloatingPluginPanel();
        foreach (var editor in OwnedWindows.OfType<PluginGroupPropertiesWindow>())
            editor.RefreshRouteHues();
        StopEndpointMeterRendering();
        if (_workspaceView == WorkspaceView.Channels)
        {
            _endpointPeakDisplayActive = false;
            StopEndpointMeters();
            RebuildCrossRouteCanvas();
            UpdateRouteSummary();
            RebuildVstNodeList();
            return;
        }

        _pinPositions.Clear();
        _wirePreview = null;
        _nodeVisualElements.Clear();
        _groupVisualElements.Clear();
        _endpointVisualElements.Clear();
        _endpointMeterViewsForRebuild.Clear();
        foreach (var item in _endpointMeters) _endpointMeterViewsForRebuild[item.Address] = item.View;
        _endpointMeters.Clear();
        _canvasConnectionPaths.Clear();
        _endpointWirePaths.Clear();
        _dragElementOrigins.Clear();
        RoutingCanvas.Children.Clear();
        InitializeVstCanvasLayoutWidth();
        UpdateVstCanvasSize();
        DrawCanvasCards();
        DrawPluginGroups();
        DrawPluginNodes();
        ApplyCanvasCardStacking();
        DrawDefaultPassthroughConnections();
        DrawMirroredChannelRoutes();
        DrawCanvasConnections();
        _endpointMeterViewsForRebuild.Clear();
        QueueEndpointMeterUpdate();
        UpdateRouteSummary();
        RebuildVstNodeList();
    }

    private void DrawCanvasCards()
    {
        RoutingCanvasTitleTextBlock.Text = _vstCanvasMode switch
        {
            CallbackMode.Output => "Output VST Canvas",
            CallbackMode.Main => "Main Routing Canvas",
            _ => IsInputDirectOutputVstView()
                ? "Input -> Output VST Canvas"
                : "Input -> Input VST Canvas"
        };

        var leftMode = CanvasEndpointMode(outputSide: false);
        var rightMode = CanvasEndpointMode(outputSide: true);
        var leftEndpoints = VoicemeeterIoLayout.GetEndpoints(leftMode, _kind);
        var rightEndpoints = VoicemeeterIoLayout.GetEndpoints(rightMode, _kind);
        var rightX = VstRightEndpointX;
        var y = VstEndpointStackTop;
        foreach (var endpoint in leftEndpoints)
        {
            var pinCount = CanvasPinCount(leftMode, endpoint, outputSide: false);
            DrawEndpointCard(endpoint, leftMode, x: VstCanvasWallMargin, y, outputSide: false, pinCount);
            y += VstEndpointCardSpacing(pinCount);
        }

        y = VstEndpointStackTop;
        foreach (var endpoint in rightEndpoints)
        {
            var pinCount = CanvasPinCount(rightMode, endpoint, outputSide: true);
            DrawEndpointCard(endpoint, rightMode, rightX, y, outputSide: true, pinCount);
            y += VstEndpointCardSpacing(pinCount);
        }
    }

    private void UpdateVstCanvasSize()
    {
        _vstCanvasViewport.UpdateExtent(VstCanvasScrollViewer, RoutingCanvas, VstCanvasCardBounds(),
            IsVstCanvasDragging);
    }

    private bool IsVstCanvasDragging =>
        _draggingNode is not null || _draggingGroup is not null || _draggingEndpointKey is not null;

    private void FinishVstCanvasDrag()
    {
        UpdateVstCanvasSize();
        if (_canvasRebuildAfterDrag)
            RebuildRoutingCanvas();
        else
            RefreshVstCanvasSelection();
        QueueSave();
    }

    private void RefreshVstCanvasSelection()
    {
        foreach (var (slot, elements) in _nodeVisualElements)
        {
            var border = elements.OfType<Border>().FirstOrDefault();
            if (border is null) continue;
            var selected = _selectedPluginNodeSlot == slot || _quickGroupNodeSlots.Contains(slot);
            var node = _settings.PluginNodes.FirstOrDefault(candidate => candidate.Slot == slot);
            border.BorderBrush = node is null ? (Brush)FindResource("RouteAccentBrush") : PluginCardOutline(node, selected);
            border.BorderThickness = new Thickness(selected || (node is not null && IsPluginFailed(node)) ? 2 : 1);
            AlignCanvasCardText(border);
        }
        foreach (var group in _settings.PluginGroups.Where(GroupBelongsToCurrentCanvas))
        {
            if (!_groupVisualElements.TryGetValue(group.Id, out var elements)) continue;
            var border = elements.OfType<Border>().FirstOrDefault();
            if (border is null) continue;
            var selected = _selectedPluginGroupId == group.Id || _quickGroupIds.Contains(group.Id);
            border.BorderBrush = GroupCardOutline(group, selected);
            border.BorderThickness = new Thickness(selected || GroupMembers(group).Any(IsPluginFailed) ? 2 : 1);
            AlignCanvasCardText(border);
        }
    }

    private bool InitializeVstCanvasLayoutWidth() => _vstCanvasViewport.InitializeLayoutWidth(
        VstWorkspaceView.ActualWidth - VstWorkspaceView.BorderThickness.Left - VstWorkspaceView.BorderThickness.Right);

    private double VstRightEndpointX =>
        Math.Max(560.0, _vstCanvasViewport.LayoutWidth - VstEndpointCardWidth - VstCanvasWallMargin);

    private IEnumerable<Rect> VstCanvasCardBounds()
    {
        foreach (var outputSide in new[] { false, true })
        {
            var mode = CanvasEndpointMode(outputSide);
            var y = VstEndpointStackTop;
            foreach (var endpoint in VoicemeeterIoLayout.GetEndpoints(mode, _kind))
            {
                var pinCount = CanvasPinCount(mode, endpoint, outputSide);
                yield return new Rect(outputSide ? VstRightEndpointX : VstCanvasWallMargin,
                    y + EndpointCanvasYOffset(endpoint.Key(mode)), VstEndpointCardWidth,
                    VstEndpointCardHeight(mode, endpoint, pinCount));
                y += VstEndpointCardSpacing(pinCount);
            }
        }

        foreach (var node in _settings.PluginNodes.Where(NodeBelongsToCurrentCanvas).Where(node => GroupForNode(node.Slot) is null))
            yield return new Rect(node.X, node.Y, VstNodeWidth, VstNodeHeight(node));
        foreach (var group in _settings.PluginGroups.Where(GroupBelongsToCurrentCanvas))
            yield return new Rect(group.X, group.Y, VstGroupWidth, VstGroupHeight(group));
    }

    private double VstEndpointCardHeight(CallbackMode mode, IoEndpoint endpoint, int pinCount)
    {
        return IsInputPatchBypassEndpoint(mode, endpoint, out _)
            ? 88.0
            : VstEndpointCardHeightForPinCount(pinCount);
    }

    private static double VstEndpointCardHeightForPinCount(int pinCount) =>
        pinCount <= 2 ? 74.0 : 68.0 + ((pinCount - 1) * VstCardPinRowSpacing);

    private static double VstCardPinY(double y, int row) =>
        y + VstCardPinTopOffset + (row * VstCardPinRowSpacing);

    private static double VstPluginCardPinY(double y, int row) =>
        VstCardPinY(y, row) - VstPluginCardVerticalTrim;

    private static double VstPluginCardHeightForPinCount(int pinCount) =>
        VstEndpointCardHeightForPinCount(pinCount) - (2 * VstPluginCardVerticalTrim);

    private static void AlignCanvasCardText(Border card)
    {
        // Selection changes the outline, not the text's position inside the compact card.
        card.Padding = new Thickness(8 - card.BorderThickness.Left,
            8 - VstPluginCardVerticalTrim - card.BorderThickness.Top,
            8 - card.BorderThickness.Right,
            8 - VstPluginCardVerticalTrim - card.BorderThickness.Bottom);
    }

    private static double VstCardInputPinX(double x) =>
        x;

    private static double VstCardOutputPinX(double x, double width) =>
        x + width;

    private static double VstEndpointCardSpacing(int pinCount) =>
        VstEndpointCardHeightForPinCount(pinCount) + 18.0;

    private CallbackMode CanvasEndpointMode(bool outputSide)
    {
        if (_vstCanvasMode == CallbackMode.Output)
        {
            return CallbackMode.Output;
        }

        if (_vstCanvasMode == CallbackMode.Main)
        {
            return outputSide ? CallbackMode.Output : CallbackMode.Input;
        }

        if (outputSide && IsInputDirectOutputVstView())
        {
            return CallbackMode.Output;
        }

        return CallbackMode.Input;
    }

    private bool IsInputDirectOutputVstView()
    {
        return _workspaceView == WorkspaceView.Vst &&
               _vstCanvasMode == CallbackMode.Input &&
               _vstInputCanvasRouteView == VstInputCanvasRouteView.DirectOutput;
    }

    private CallbackMode CurrentVstCanvasNodeMode()
    {
        return IsInputDirectOutputVstView()
            ? CallbackMode.Main
            : _vstCanvasMode;
    }

    private int CanvasPinCount(CallbackMode mode, IoEndpoint endpoint, bool outputSide)
    {
        var key = endpoint.Key(mode);
        var configuredPinCount = _settingsByEndpoint.TryGetValue(key, out var settings)
            ? settings.CanvasPinCount
            : Math.Min(2, endpoint.ChannelCount);

        return Math.Clamp(
            configuredPinCount,
            Math.Min(2, endpoint.ChannelCount),
            endpoint.ChannelCount);
    }

    private int RequiredCanvasPinCountForRoutes(CallbackMode mode, IoEndpoint endpoint, bool outputSide)
    {
        var required = Math.Min(2, endpoint.ChannelCount);
        void IncludeChannel(int channel)
        {
            if (channel >= endpoint.Range.Start && channel <= endpoint.Range.End)
            {
                required = Math.Max(required, channel - endpoint.Range.Start + 1);
            }
        }

        foreach (var connection in _settings.CanvasConnections)
        {
            if (!CanvasConnectionBelongsToCurrentView(connection))
            {
                continue;
            }

            if (!outputSide &&
                connection.FromKind == PinEndpointSource &&
                connection.FromMode == mode)
            {
                IncludeChannel(connection.FromChannel);
            }

            if (outputSide &&
                connection.ToKind == PinEndpointDestination &&
                connection.ToMode == mode)
            {
                IncludeChannel(connection.ToChannel);
            }
        }

        if (IsInputDirectOutputVstView())
        {
            foreach (var route in AllDirectRoutes())
            {
                if (!outputSide && mode == CallbackMode.Input)
                {
                    IncludeChannel(route.SourceChannel);
                }

                if (outputSide && mode == CallbackMode.Output)
                {
                    IncludeChannel(route.DestinationChannel);
                }
            }
        }

        return required;
    }

    private bool CanvasConnectionBelongsToCurrentView(CanvasConnectionSnapshot connection)
    {
        return connection.Kind switch
        {
            ConnectionEndpointToEndpoint =>
                EndpointIsVisibleOnCurrentCanvas(connection.FromMode, outputSide: false) &&
                EndpointIsVisibleOnCurrentCanvas(connection.ToMode, outputSide: true),
            ConnectionEndpointToNode =>
                EndpointIsVisibleOnCurrentCanvas(connection.FromMode, outputSide: false) &&
                _settings.PluginNodes.Any(node => node.Slot == connection.ToSlot && NodeBelongsToCurrentCanvas(node)),
            ConnectionNodeToEndpoint =>
                EndpointIsVisibleOnCurrentCanvas(connection.ToMode, outputSide: true) &&
                _settings.PluginNodes.Any(node => node.Slot == connection.FromSlot && NodeBelongsToCurrentCanvas(node)),
            ConnectionNodeToNode =>
                _settings.PluginNodes.Any(node => node.Slot == connection.FromSlot && NodeBelongsToCurrentCanvas(node)) &&
                _settings.PluginNodes.Any(node => node.Slot == connection.ToSlot && NodeBelongsToCurrentCanvas(node)),
            ConnectionEndpointToGroupInput =>
                EndpointIsVisibleOnCurrentCanvas(connection.FromMode, outputSide: false) &&
                _settings.PluginGroups.Any(group => group.Id == connection.ToGroupId && GroupBelongsToCurrentCanvas(group)),
            ConnectionGroupOutputToEndpoint =>
                _settings.PluginGroups.Any(group => group.Id == connection.FromGroupId && GroupBelongsToCurrentCanvas(group)) &&
                EndpointIsVisibleOnCurrentCanvas(connection.ToMode, outputSide: true),
            ConnectionNodeToGroupInput =>
                _settings.PluginNodes.Any(node => node.Slot == connection.FromSlot && NodeBelongsToCurrentCanvas(node)) &&
                _settings.PluginGroups.Any(group => group.Id == connection.ToGroupId && GroupBelongsToCurrentCanvas(group)),
            ConnectionGroupOutputToNode =>
                _settings.PluginGroups.Any(group => group.Id == connection.FromGroupId && GroupBelongsToCurrentCanvas(group)) &&
                _settings.PluginNodes.Any(node => node.Slot == connection.ToSlot && NodeBelongsToCurrentCanvas(node)),
            ConnectionGroupOutputToGroupInput =>
                _settings.PluginGroups.Any(group => group.Id == connection.FromGroupId && GroupBelongsToCurrentCanvas(group)) &&
                _settings.PluginGroups.Any(group => group.Id == connection.ToGroupId && GroupBelongsToCurrentCanvas(group)),
            _ => false
        };
    }

    private bool EndpointIsVisibleOnCurrentCanvas(CallbackMode mode, bool outputSide) =>
        CanvasEndpointMode(outputSide) == mode;
    private void DrawEndpointCard(IoEndpoint endpoint, CallbackMode mode, double x, double y, bool outputSide, int pinCount)
    {
        var patchBypassed = IsInputPatchBypassEndpoint(mode, endpoint, out var patchExplanation);
        var height = VstEndpointCardHeight(mode, endpoint, pinCount);
        var endpointMenu = BuildEndpointContextMenu(mode, endpoint, outputSide);
        var endpointKey = endpoint.Key(mode);
        var displayHue = EndpointDisplayHue(mode, endpoint, outputSide);
        var hueStroke = HueStrokeBrush(displayHue);
        var hueFill = HueFillBrush(displayHue);
        var quickGroupEndpointSelected = IsQuickEndpointSelected(mode, endpoint, outputSide);
        y += EndpointCanvasYOffset(endpointKey);
        if (!_endpointVisualElements.TryGetValue(endpointKey, out var endpointElements))
        {
            endpointElements = [];
            _endpointVisualElements[endpointKey] = endpointElements;
        }
        var border = new Border
        {
            Width = VstEndpointCardWidth,
            Height = height,
            Background = patchBypassed
                ? (Brush)FindResource("NeutralBrush")
                : hueFill ?? (Brush)FindResource("PanelBrush"),
            BorderBrush = quickGroupEndpointSelected
                ? (Brush)FindResource("VolumeAccentBrush")
                : patchBypassed
                    ? (Brush)FindResource("SubtleBorderBrush")
                    : hueStroke ?? (Brush)FindResource("SubtleBorderBrush"),
            BorderThickness = quickGroupEndpointSelected
                ? new Thickness(2)
                : hueStroke is null ? new Thickness(1) : new Thickness(2),
            CornerRadius = new CornerRadius(6),
            ContextMenu = endpointMenu,
            Tag = new EndpointDragInfo(mode, endpoint, outputSide),
            Opacity = patchBypassed ? 0.50 : 1.0,
            ToolTip = patchBypassed ? patchExplanation : null
        };
        Canvas.SetLeft(border, x);
        Canvas.SetTop(border, y);
        border.MouseLeftButtonDown += EndpointCard_MouseLeftButtonDown;
        border.MouseMove += EndpointCard_MouseMove;
        border.MouseLeftButtonUp += EndpointCard_MouseLeftButtonUp;
        border.LostMouseCapture += EndpointCard_LostMouseCapture;
        bool monitorShortcut = false;
        border.PreviewMouseRightButtonDown += (_, e) =>
        {
            monitorShortcut = TryOpenEndpointMonitor(mode, endpoint, outputSide, Keyboard.Modifiers);
            if (monitorShortcut) e.Handled = true;
        };
        border.PreviewMouseRightButtonUp += (_, e) =>
        {
            if (monitorShortcut) { e.Handled = true; monitorShortcut = false; }
        };
        RoutingCanvas.Children.Add(border);
        endpointElements.Add(border);

        var textLeft = outputSide ? 0 : 8;
        var textRight = outputSide ? 0 : 8;
        if (!patchBypassed)
        {
            if (outputSide) textLeft += 16;
            else textRight += 14;
        }
        var textPaddingRight = outputSide ? 12 : 0;
        var textAlignment = outputSide ? TextAlignment.Right : TextAlignment.Left;
        var textWidth = Math.Max(42.0, VstEndpointCardWidth - textLeft - textRight);
        var endpointStack = new StackPanel();
        var endpointTitle = EndpointCardTitle(endpoint, pinCount);
        endpointTitle.Margin = new Thickness(textLeft, 6, textRight, 0);
        endpointTitle.Width = textWidth;
        endpointTitle.Padding = new Thickness(0, 0, textPaddingRight, 0);
        endpointTitle.TextAlignment = textAlignment;
        endpointStack.Children.Add(endpointTitle);
        if (outputSide && !patchBypassed && EndpointOutputBoostStream(mode) >= 0)
        {
            endpointTitle.Margin = new Thickness(textLeft, 2, textRight, 0);
            DrawOutputBoostBadge(endpoint, mode, x, y, hueStroke, endpointElements);
        }
        if (patchBypassed) endpointStack.Children.Add(new TextBlock
        {
            Text = "Bus only",
            Style = (Style)FindResource("MutedText"),
            FontSize = 11,
            Margin = new Thickness(textLeft, 2, textRight, 0),
            Width = textWidth,
            Padding = new Thickness(0, 0, textPaddingRight, 0),
            TextAlignment = textAlignment,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        border.Child = endpointStack;
        if (patchBypassed)
        {
            endpointStack.Children.Add(new TextBlock
            {
                Text = "Use Output FX",
                Foreground = (Brush)FindResource("RouteAccentBrush"),
                FontSize = 11,
                Margin = new Thickness(textLeft, 8, textRight, 0),
                Width = textWidth,
                Padding = new Thickness(0, 0, textPaddingRight, 0),
                TextAlignment = textAlignment,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            return;
        }

        for (var offset = 0; offset < pinCount; offset++)
        {
            var pinY = VstCardPinY(y, offset);
            var pinX = outputSide ? x + VstCardPinInset : x + VstEndpointCardWidth - VstCardPinInset;
            var channel = endpoint.Range.Start + offset;
            var pinInfo = new CanvasPinInfo
            {
                Kind = outputSide ? PinEndpointDestination : PinEndpointSource,
                Mode = mode,
                Channel = channel,
                Pin = offset,
                Point = new Point(pinX, pinY),
                Label = $"{endpoint.Name} {EndpointPinLabel(pinCount, offset)}"
            };
            _pinPositions[PinPositionKey(pinInfo)] = pinInfo.Point;

            var pin = new Ellipse
            {
                Width = 10,
                Height = 10,
                Fill = (Brush)FindResource("FieldBrush"),
                Stroke = hueStroke ?? (outputSide ? (Brush)FindResource("RouteAccentBrush") : (Brush)FindResource("DelayAccentBrush")),
                StrokeThickness = 1.5,
                Cursor = Cursors.Hand,
                Tag = pinInfo,
                ContextMenu = BuildCanvasPinContextMenu(pinInfo, BuildEndpointContextMenu(mode, endpoint, outputSide))
            };
            AttachPinHandlers(pin);
            Canvas.SetLeft(pin, pinX - 5);
            Canvas.SetTop(pin, pinY - 5);
            RoutingCanvas.Children.Add(pin);
            endpointElements.Add(pin);

            var label = new TextBlock
            {
                Text = EndpointPinLabel(pinCount, offset),
                FontSize = 11,
                Width = EndpointPinLabelWidth,
                TextAlignment = TextAlignment.Center,
                Foreground = hueStroke ?? (Brush)FindResource("MutedTextBrush"),
                ContextMenu = BuildCanvasPinContextMenu(pinInfo, BuildEndpointContextMenu(mode, endpoint, outputSide))
            };
            Canvas.SetLeft(label, outputSide ? pinX + EndpointPinLabelOffset : pinX - EndpointPinLabelOffset - EndpointPinLabelWidth);
            Canvas.SetTop(label, pinY - 8);
            RoutingCanvas.Children.Add(label);
            endpointElements.Add(label);
        }

        RegisterHiddenEndpointPinAnchors(endpoint, mode, x, y, outputSide, pinCount);
        DrawEndpointMeters(endpoint, mode, outputSide, pinCount, x, y, border, endpointElements);
        DrawHiddenEndpointPinSummary(endpoint, mode, x, y, outputSide, pinCount, height, endpointElements);
    }

    private void RegisterHiddenEndpointPinAnchors(IoEndpoint endpoint, CallbackMode mode, double x, double y, bool outputSide, int visiblePinCount)
    {
        if (visiblePinCount >= endpoint.ChannelCount || visiblePinCount <= 0)
        {
            return;
        }

        foreach (var offset in HiddenConnectedEndpointOffsets(mode, endpoint, outputSide, visiblePinCount))
        {
            var channel = endpoint.Range.Start + offset;
            var anchorOffset = Math.Min(offset % CollapsedVisiblePinCount, visiblePinCount - 1);
            var point = new Point(
                outputSide ? x + VstCardPinInset : x + VstEndpointCardWidth - VstCardPinInset,
                VstCardPinY(y, anchorOffset));
            var pinInfo = new CanvasPinInfo
            {
                Kind = outputSide ? PinEndpointDestination : PinEndpointSource,
                Mode = mode,
                Channel = channel,
                Pin = offset,
                Point = point,
                Label = $"{endpoint.Name} {EndpointPinLabel(endpoint.ChannelCount, offset)}"
            };
            _pinPositions[PinPositionKey(pinInfo)] = pinInfo.Point;
        }
    }

    private void DrawHiddenEndpointPinSummary(
        IoEndpoint endpoint,
        CallbackMode mode,
        double x,
        double y,
        bool outputSide,
        int visiblePinCount,
        double height,
        List<FrameworkElement> endpointElements)
    {
        var hidden = HiddenConnectedEndpointOffsets(mode, endpoint, outputSide, visiblePinCount);
        if (hidden.Count == 0)
        {
            return;
        }

        var text = string.Join(", ", hidden.Select(offset => (offset + 1).ToString(CultureInfo.InvariantCulture)));
        var summary = new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("DangerBrush"),
            IsHitTestVisible = false,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = VstEndpointCardWidth - 22
        };

        Canvas.SetLeft(summary, outputSide ? x + 28 : x + 10);
        Canvas.SetTop(summary, y + height - 20);
        RoutingCanvas.Children.Add(summary);
        endpointElements.Add(summary);
    }

    private List<int> HiddenConnectedEndpointOffsets(CallbackMode mode, IoEndpoint endpoint, bool outputSide, int visiblePinCount)
    {
        var hidden = new SortedSet<int>();
        void IncludeChannel(int channel)
        {
            if (channel < endpoint.Range.Start || channel > endpoint.Range.End)
            {
                return;
            }

            var offset = channel - endpoint.Range.Start;
            if (offset >= visiblePinCount)
            {
                hidden.Add(offset);
            }
        }

        foreach (var connection in _settings.CanvasConnections)
        {
            if (!CanvasConnectionBelongsToCurrentView(connection))
            {
                continue;
            }

            if (!outputSide &&
                connection.FromKind == PinEndpointSource &&
                connection.FromMode == mode)
            {
                IncludeChannel(connection.FromChannel);
            }

            if (outputSide &&
                connection.ToKind == PinEndpointDestination &&
                connection.ToMode == mode)
            {
                IncludeChannel(connection.ToChannel);
            }
        }

        if (IsInputDirectOutputVstView())
        {
            foreach (var route in AllDirectRoutes())
            {
                if (!outputSide && mode == CallbackMode.Input)
                {
                    IncludeChannel(route.SourceChannel);
                }

                if (outputSide && mode == CallbackMode.Output)
                {
                    IncludeChannel(route.DestinationChannel);
                }
            }
        }

        return hidden.ToList();
    }

    private sealed record EndpointDragInfo(CallbackMode Mode, IoEndpoint Endpoint, bool OutputSide);

    private double EndpointCanvasYOffset(string key)
    {
        return _settings.EndpointCanvasYOffsets.TryGetValue(key, out var offset)
            ? offset
            : 0.0;
    }

    private void DrawPluginGroups()
    {
        foreach (var group in _settings.PluginGroups.Where(GroupBelongsToCurrentCanvas))
        {
            DrawPluginGroup(group);
        }
    }

    private void DrawPluginGroup(PluginGroupSnapshot group)
    {
        var members = GroupMembers(group).ToList();
        var selected = _selectedPluginGroupId == group.Id || _quickGroupIds.Contains(group.Id);
        var inputPins = VisibleGroupInputPinIds(group).ToList();
        var outputPins = VisibleGroupOutputPinIds(group).ToList();
        var pinRows = Math.Max(inputPins.Count, outputPins.Count);
        var height = VstGroupHeight(pinRows);
        var groupHue = GroupDisplayHue(group);
        var border = new Border
        {
            Width = VstGroupWidth,
            Height = height,
            Background = GroupBackgroundBrush(members, HueFillBrush(groupHue)),
            BorderBrush = GroupCardOutline(group, selected),
            BorderThickness = new Thickness(selected || members.Any(IsPluginFailed) ? 2 : 1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 8, 10, 8),
            Tag = group,
            ContextMenu = BuildGroupContextMenu(group),
            AllowDrop = true
        };
        border.MouseLeftButtonDown += Group_MouseLeftButtonDown;
        border.MouseMove += Group_MouseMove;
        border.MouseLeftButtonUp += Group_MouseLeftButtonUp;
        border.LostMouseCapture += VstNode_LostMouseCapture;
        border.DragOver += Group_DragOver;
        border.Drop += Group_Drop;
        Canvas.SetLeft(border, group.X);
        Canvas.SetTop(border, group.Y);
        RoutingCanvas.Children.Add(border);

        var elements = new List<FrameworkElement> { border };
        _groupVisualElements[group.Id] = elements;
        AlignCanvasCardText(border);

        var stack = new StackPanel();
        border.Child = stack;
        stack.Children.Add(new TextBlock
        {
            Text = group.Name,
            Height = VstCardPinTopOffset - VstPluginCardVerticalTrim - 5 - VstPinTextTopOffset,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        stack.Children.Add(new TextBlock
        {
            Text = GroupStatusText(members),
            Style = (Style)FindResource("MutedText"),
            Foreground = members.Any(IsPluginFailed) ? FailureBrush : (Brush)FindResource("MutedTextBrush"),
            FontSize = 10,
            LineHeight = VstCardPinRowSpacing,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            Margin = new Thickness(VstPinLabelWidth + 2, 0, VstPinLabelWidth + 2, 0),
            TextWrapping = TextWrapping.Wrap,
            ToolTip = GroupStatusText(members),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        for (var row = 0; row < inputPins.Count; row++)
        {
            DrawGroupPin(group, inputPins[row], row, input: true);
        }

        for (var row = 0; row < outputPins.Count; row++)
        {
            DrawGroupPin(group, outputPins[row], row, input: false);
        }

        RegisterHiddenGroupPinAnchors(group, inputPins, outputPins);
        DrawHiddenGroupPinSummary(group, inputPins, outputPins, height);
    }

    private void DrawGroupPin(PluginGroupSnapshot group, int groupPin, int row, bool input)
    {
        var x = input ? VstCardInputPinX(group.X) : VstCardOutputPinX(group.X, VstGroupWidth);
        var y = VstPluginCardPinY(group.Y, row);
        var pinLabel = GroupPinLabel(group, groupPin, input);
        var pinInfo = ResolveGroupCanvasPin(group, groupPin, input, new Point(x, y), pinLabel);
        _pinPositions[PinPositionKey(pinInfo)] = pinInfo.Point;

        var groupMenu = BuildGroupContextMenu(group);
        var pin = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = (Brush)FindResource("PanelBrush"),
            Stroke = input
                ? (Brush)FindResource("DelayAccentBrush")
                : pinInfo.Node is not null
                    ? HueStrokeBrush(SourceHueKeyForNode(pinInfo.Node.Slot, [])) ?? (Brush)FindResource("RouteAccentBrush")
                    : (Brush)FindResource("RouteAccentBrush"),
            StrokeThickness = 1.5,
            Cursor = Cursors.Hand,
            Tag = pinInfo,
            ContextMenu = BuildCanvasPinContextMenu(pinInfo, groupMenu),
            ToolTip = pinInfo.Node is null
                ? "Open the group and map this group port to an internal VST pin."
                : pinInfo.Label
        };
        AttachPinHandlers(pin);
        Canvas.SetLeft(pin, x - 5);
        Canvas.SetTop(pin, y - 5);
        RoutingCanvas.Children.Add(pin);
        _groupVisualElements[group.Id].Add(pin);

        var label = new TextBlock
        {
            Text = pinLabel,
            FontSize = 10,
            Width = VstPinLabelWidth,
            Height = VstCardPinRowSpacing,
            LineHeight = VstCardPinRowSpacing,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextAlignment = input ? TextAlignment.Left : TextAlignment.Right,
            FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("MutedTextBrush"),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(label, input ? x + VstPinLabelOffset : x - VstPinLabelOffset - VstPinLabelWidth);
        Canvas.SetTop(label, y - VstPinTextTopOffset);
        RoutingCanvas.Children.Add(label);
        _groupVisualElements[group.Id].Add(label);
    }

    private void RegisterHiddenGroupPinAnchors(PluginGroupSnapshot group, IReadOnlyList<int> visibleInputPins, IReadOnlyList<int> visibleOutputPins)
    {
        RegisterHiddenGroupSidePinAnchors(group, visibleInputPins, input: true);
        RegisterHiddenGroupSidePinAnchors(group, visibleOutputPins, input: false);
    }

    private void RegisterHiddenGroupSidePinAnchors(PluginGroupSnapshot group, IReadOnlyList<int> visiblePins, bool input)
    {
        var allPins = input ? GroupInputPinIds(group).ToList() : GroupOutputPinIds(group).ToList();
        if (visiblePins.Count == 0 || visiblePins.Count >= allPins.Count)
        {
            return;
        }

        foreach (var pin in allPins.Where(pin => !visiblePins.Contains(pin)))
        {
            var anchorPin = AnchorPinForHiddenPin(visiblePins, pin);
            var row = PinIndexOf(visiblePins, anchorPin);
            if (row < 0)
            {
                continue;
            }

            var point = new Point(
                input ? VstCardInputPinX(group.X) : VstCardOutputPinX(group.X, VstGroupWidth),
                VstPluginCardPinY(group.Y, row));
            var pinInfo = ResolveGroupCanvasPin(group, pin, input, point, GroupPinLabel(group, pin, input));
            _pinPositions[PinPositionKey(pinInfo)] = pinInfo.Point;
        }
    }

    private void DrawHiddenGroupPinSummary(PluginGroupSnapshot group, IReadOnlyList<int> visibleInputPins, IReadOnlyList<int> visibleOutputPins, double height)
    {
        var hiddenInputPins = HiddenMappedGroupPins(group, visibleInputPins, input: true);
        var hiddenOutputPins = HiddenMappedGroupPins(group, visibleOutputPins, input: false);
        if (hiddenInputPins.Count == 0 && hiddenOutputPins.Count == 0)
        {
            return;
        }

        var text = string.Join("  ", new[]
        {
            hiddenInputPins.Count > 0 ? $"I: {FormatGroupPins(hiddenInputPins)}" : string.Empty,
            hiddenOutputPins.Count > 0 ? $"O: {FormatGroupPins(hiddenOutputPins)}" : string.Empty
        }.Where(static part => part.Length > 0));
        var summary = new TextBlock
        {
            Text = text,
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("DangerBrush"),
            MaxWidth = VstGroupWidth - 16,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false
        };

        Canvas.SetLeft(summary, group.X + 8);
        Canvas.SetTop(summary, group.Y + height - 17 + VstPluginCardVerticalTrim);
        RoutingCanvas.Children.Add(summary);
        _groupVisualElements[group.Id].Add(summary);
    }

    private List<int> HiddenMappedGroupPins(PluginGroupSnapshot group, IReadOnlyList<int> visiblePins, bool input)
    {
        var pins = input ? GroupInputPinIds(group) : GroupOutputPinIds(group);
        return pins
            .Where(pin => !visiblePins.Contains(pin))
            .Where(pin => input ? FindGroupInputMapping(group, pin) is not null : FindGroupOutputMapping(group, pin) is not null)
            .ToList();
    }

    private static string FormatGroupPins(IEnumerable<int> pins)
    {
        return string.Join(", ", pins.Select(pin =>
            pin >= GroupSidechainPinBase ? $"S{pin - GroupSidechainPinBase + 1}" : (pin + 1).ToString(CultureInfo.InvariantCulture)));
    }

    private static int AnchorPinForHiddenPin(IReadOnlyList<int> visiblePins, int hiddenPin)
    {
        if (visiblePins.Count == 0)
        {
            return hiddenPin;
        }

        return visiblePins[Math.Abs(hiddenPin) % visiblePins.Count];
    }

    private static int PinIndexOf(IReadOnlyList<int> pins, int pin)
    {
        for (var index = 0; index < pins.Count; index++)
        {
            if (pins[index] == pin)
            {
                return index;
            }
        }

        return -1;
    }

    private ContextMenu BuildGroupContextMenu(PluginGroupSnapshot group)
    {
        var menu = new ContextMenu();
        menu.Items.Add(CreateNodeMenuItem("Open Group", () => ShowGroupProperties(group)));
        menu.Items.Add(CreateNodeMenuItem("Properties", () => ShowGroupProperties(group)));
        menu.Items.Add(CreateNodeMenuItem("Port Setup", () => ShowGroupProperties(group)));
        menu.Items.Add(CreateNodeMenuItem("Copy Group", () => CopyPluginGroup(group)));

        var members = GroupMembers(group).ToList();
        var reload = CreateNodeMenuItem("Reload", () => ReloadPluginGroup(group));
        reload.IsEnabled = members.Any(node => !node.MissingPlugin && node.PluginIndex >= 0);
        menu.Items.Add(reload);
        var activeMembers = members.Where(node => !node.MissingPlugin).ToList();
        var powerControls = new PluginNodePowerControls(
            () => (GroupIsEnabled(activeMembers), GroupIsBypassed(activeMembers), group.BypassPowerLinked),
            bypassed => SetGroupBypass(group, bypassed), enabled => SetGroupEnabled(group, enabled),
            linked => { group.BypassPowerLinked = linked; QueueSave(); }, group: true)
            { IsEnabled = activeMembers.Count > 0 };
        menu.Items.Add(powerControls.AsMenuItem());
        menu.Items.Add(CreateNodeMenuItem("Hotkey", () => ShowEditorHotkeys(this, selectedGroup: group)));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateNodeMenuItem(group.PinsCollapsed ? "Expand Pins" : "Minimize Pins", () => SetGroupPinsCollapsed(group, !group.PinsCollapsed)));
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateNodeMenuItem("Auto-Wire Chain", () => AutoWirePluginGroup(group)));
        menu.Items.Add(new Separator());
        var remove = CreateNodeMenuItem("Remove Group", () => RemovePluginGroup(group));
        remove.Foreground = (Brush)FindResource("DangerBrush");
        menu.Items.Add(remove);
        return menu;
    }

    private Brush GroupBackgroundBrush(IReadOnlyCollection<PluginNodeSnapshot> members, Brush? routeBackground = null)
    {
        var background = routeBackground ?? ThemeBrushOr("PanelBrush", "#1A2025");
        return PluginStateVisuals.Background(background, PluginStateVisuals.GroupState(members.Select(node => (node.Enabled, node.Bypassed))));
    }

    private static bool GroupIsBypassed(IReadOnlyCollection<PluginNodeSnapshot> members)
    {
        return members.Count > 0 && members.All(static node => node.Bypassed);
    }

    private static bool GroupIsEnabled(IReadOnlyCollection<PluginNodeSnapshot> members)
    {
        return members.Count > 0 && members.All(static node => node.Enabled);
    }

    private string GroupStatusText(IReadOnlyCollection<PluginNodeSnapshot> members)
    {
        var failures = members.Count(IsPluginFailed);
        if (failures > 0) return $"{failures} FAILED";
        var label = members.Count == 1 ? "1 VST" : $"{members.Count} VSTs";
        var state = PluginStateVisuals.GroupState(members.Select(node => (node.Enabled, node.Bypassed)));
        return state == PluginVisualState.On ? label : $"{label}\n{PluginStateVisuals.Label(state)}";
    }

    private void SetGroupEnabled(PluginGroupSnapshot group, bool enabled)
    {
        var members = GroupMembers(group).ToList();
        if (members.Count == 0)
        {
            AppendLog($"{group.Name}: no VSTs to change.");
            return;
        }

        PluginGroupPowerState.SetEnabled(group, members, enabled, _engine.SetPluginNodePowered, _engine.SetPluginNodeBypassed);

        AppendLog($"{group.Name}: turned {members.Count} VST node(s) {(enabled ? "on" : "off")}.");
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void SetGroupBypass(PluginGroupSnapshot group, bool bypassed)
    {
        var members = GroupMembers(group).ToList();
        if (members.Count == 0)
        {
            AppendLog($"{group.Name}: no VSTs to bypass.");
            return;
        }

        PluginGroupPowerState.SetBypass(group, members, bypassed, _engine.SetPluginNodePowered, _engine.SetPluginNodeBypassed);

        AppendLog($"{group.Name}: {(bypassed ? "bypassed" : "disabled bypass for")} {members.Count} VST node(s).");
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void SetGroupPinsCollapsed(PluginGroupSnapshot group, bool collapsed)
    {
        group.PinsCollapsed = collapsed;
        AppendLog($"{group.Name}: pins {(collapsed ? "minimized" : "expanded")}.");
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void CreatePluginGroupAtLastCanvasClick()
    {
        var groupName = PromptForPluginGroupName(UniquePluginGroupName("VST Group"));
        if (string.IsNullOrWhiteSpace(groupName))
        {
            return;
        }

        var group = new PluginGroupSnapshot
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = UniquePluginGroupName(groupName.Trim()),
            Mode = CurrentVstCanvasNodeMode(),
            X = Math.Max(300, (int)_lastCanvasClick.X),
            Y = Math.Max(80, (int)_lastCanvasClick.Y),
            InputPins = 2,
            OutputPins = 2
        };

        _settings.PluginGroups.Add(group);
        _selectedPluginGroupId = group.Id;
        _selectedPluginNodeSlot = null;
        AppendLog($"Created VST group: {group.Name}.");
        RebuildRoutingCanvas();
        QueueSave();
    }

    private string? PromptForPluginGroupName(string suggestedName)
    {
        var windowBrush = ThemeBrushOr("WindowBrush", "#071114");
        var textBrush = ThemeBrushOr("TextBrush", "#E7EEF0");
        var mutedTextBrush = ThemeBrushOr("MutedTextBrush", "#8AA0A6");
        var fieldBrush = ThemeBrushOr("FieldBrush", "#0E1B1F");
        var routeAccentBrush = ThemeBrushOr("RouteAccentBrush", "#55C27A");
        var dialog = new Window
        {
            Title = "New VST Group",
            Owner = this,
            Width = 360,
            Height = 200,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = windowBrush,
            Foreground = textBrush
        };

        var root = new Grid { Margin = new Thickness(14) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var label = new TextBlock
        {
            Text = "Group name",
            Foreground = mutedTextBrush,
            Margin = new Thickness(0, 0, 0, 6)
        };
        root.Children.Add(label);

        var textBox = new TextBox
        {
            Text = suggestedName,
            MinHeight = 30,
            Padding = new Thickness(8, 4, 8, 4),
            Background = fieldBrush,
            Foreground = textBrush,
            BorderBrush = routeAccentBrush
        };
        Grid.SetRow(textBox, 1);
        root.Children.Add(textBox);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0)
        };
        var cancel = new Button
        {
            Content = "Cancel",
            MinWidth = 84,
            Margin = new Thickness(0, 0, 8, 0)
        };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        var ok = new Button
        {
            Content = "Create",
            MinWidth = 84,
            IsDefault = true
        };
        ok.Click += (_, _) => dialog.DialogResult = true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        Grid.SetRow(buttons, 2);
        root.Children.Add(buttons);

        dialog.Content = root;
        dialog.Loaded += (_, _) =>
        {
            textBox.Focus();
            textBox.SelectAll();
        };

        return dialog.ShowDialog() == true ? textBox.Text.Trim() : null;
    }

    private Brush ThemeBrushOr(string resourceKey, string fallbackHex)
    {
        return TryFindResource(resourceKey) as Brush ?? SolidBrushFrom(fallbackHex);
    }

    private static SolidColorBrush SolidBrushFrom(string hex)
    {
        return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
    }

    private string UniquePluginGroupName(string baseName)
    {
        var names = _settings.PluginGroups
            .Select(static group => group.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(baseName))
        {
            return baseName;
        }

        for (var index = 2; index < 1000; index++)
        {
            var candidate = $"{baseName} {index}";
            if (!names.Contains(candidate))
            {
                return candidate;
            }
        }

        return $"{baseName} {Guid.NewGuid():N}";
    }

    private string UniquePluginNodeName(string name, int? excludingSlot = null)
    {
        var parts = SplitPluginDisplayName(name);
        var baseName = FormatPluginDisplayName(parts);

        var names = _settings.PluginNodes
            .Where(node => excludingSlot is null || node.Slot != excludingSlot.Value)
            .Select(static node => NormalizePluginDisplayName(node.Name))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!names.Contains(baseName))
        {
            return baseName;
        }

        for (var index = 2; index < 1000; index++)
        {
            var candidate = FormatPluginDisplayName(parts, index);
            if (!names.Contains(candidate))
            {
                return candidate;
            }
        }

        return FormatPluginDisplayName(parts, null, Guid.NewGuid().ToString("N"));
    }

    private static string PluginDisplayBaseName(string name)
    {
        return FormatPluginDisplayName(SplitPluginDisplayName(name));
    }

    private static string NormalizePluginDisplayName(string name)
    {
        var duplicateIndex = PluginDisplayDuplicateIndex(name);
        return FormatPluginDisplayName(SplitPluginDisplayName(name), duplicateIndex > 1 ? duplicateIndex : null);
    }

    private static PluginDisplayNameParts SplitPluginDisplayName(string name)
    {
        var trimmed = string.IsNullOrWhiteSpace(name) ? "VST" : name.Trim();
        if (TryStripTrailingDuplicateMarker(trimmed, out var oldStyleBaseName, out _))
        {
            trimmed = oldStyleBaseName;
        }

        var suffixStart = trimmed.IndexOf(" - ", StringComparison.Ordinal);
        if (suffixStart <= 0 && trimmed.EndsWith(']'))
        {
            suffixStart = trimmed.LastIndexOf(" [", StringComparison.Ordinal);
        }

        var product = suffixStart > 0 ? trimmed[..suffixStart].Trim() : trimmed;
        var suffix = suffixStart > 0 ? trimmed[suffixStart..].TrimEnd() : string.Empty;

        if (TryStripTrailingDuplicateMarker(product, out var productBaseName, out _))
        {
            product = productBaseName;
        }

        if (string.IsNullOrWhiteSpace(product))
        {
            product = "VST";
        }

        return new PluginDisplayNameParts(product, suffix);
    }

    private static int PluginDisplayDuplicateIndex(string name)
    {
        var trimmed = string.IsNullOrWhiteSpace(name) ? "VST" : name.Trim();
        if (TryStripTrailingDuplicateMarker(trimmed, out _, out var oldStyleIndex))
        {
            return oldStyleIndex;
        }

        var suffixStart = trimmed.IndexOf(" - ", StringComparison.Ordinal);
        if (suffixStart <= 0 && trimmed.EndsWith(']'))
        {
            suffixStart = trimmed.LastIndexOf(" [", StringComparison.Ordinal);
        }

        var product = suffixStart > 0 ? trimmed[..suffixStart].Trim() : trimmed;
        return TryStripTrailingDuplicateMarker(product, out _, out var productIndex) ? productIndex : 1;
    }

    private static string FormatPluginDisplayName(PluginDisplayNameParts parts, int? duplicateIndex = null, string? fallbackId = null)
    {
        var product = string.IsNullOrWhiteSpace(parts.Product) ? "VST" : parts.Product.Trim();
        var duplicate = duplicateIndex is > 1
            ? $" ({duplicateIndex.Value})"
            : !string.IsNullOrWhiteSpace(fallbackId) ? $" ({fallbackId})" : string.Empty;
        var suffix = string.IsNullOrWhiteSpace(parts.Suffix) ? string.Empty : $" {parts.Suffix.Trim()}";
        return $"{product}{duplicate}{suffix}".Trim();
    }

    private static bool TryStripTrailingDuplicateMarker(string text, out string baseName, out int duplicateIndex)
    {
        baseName = text.Trim();
        duplicateIndex = 1;

        var trimmed = baseName;
        var close = trimmed.LastIndexOf(')');
        var open = trimmed.LastIndexOf(" (", StringComparison.Ordinal);
        if (close == trimmed.Length - 1 &&
            open > 0 &&
            int.TryParse(trimmed[(open + 2)..close], out var parsedIndex) &&
            parsedIndex > 1)
        {
            baseName = trimmed[..open].Trim();
            duplicateIndex = parsedIndex;
            return true;
        }

        return false;
    }

    private PluginGroupSnapshot? GroupForNode(int slot)
    {
        return _settings.PluginGroups.FirstOrDefault(group => group.MemberSlots.Contains(slot));
    }

    private IEnumerable<PluginNodeSnapshot> GroupMembers(PluginGroupSnapshot group)
    {
        foreach (var slot in group.MemberSlots)
        {
            var node = _settings.PluginNodes.FirstOrDefault(candidate => candidate.Slot == slot);
            if (node is not null)
            {
                yield return node;
            }
        }
    }

    private bool GroupBelongsToCurrentCanvas(PluginGroupSnapshot group)
    {
        return group.Mode == CurrentVstCanvasNodeMode();
    }

    private CanvasPinInfo ResolveGroupCanvasPin(PluginGroupSnapshot group, int groupPin, bool input, Point point, string pinLabel)
    {
        return new CanvasPinInfo
        {
            Kind = input ? PinGroupInput : PinGroupOutput,
            Mode = group.Mode,
            Group = group,
            Pin = groupPin,
            Point = point,
            Label = $"{group.Name} {(input ? "in" : "out")} {pinLabel}"
        };
    }

    private CanvasConnectionSnapshot? FindGroupInputMapping(PluginGroupSnapshot group, int groupPin)
    {
        return _settings.CanvasConnections.FirstOrDefault(connection =>
            connection.Kind == ConnectionGroupInputToNode &&
            connection.FromGroupId == group.Id &&
            connection.FromPin == groupPin);
    }

    private CanvasConnectionSnapshot? FindGroupOutputMapping(PluginGroupSnapshot group, int groupPin)
    {
        return _settings.CanvasConnections.FirstOrDefault(connection =>
            connection.Kind == ConnectionNodeToGroupOutput &&
            connection.ToGroupId == group.Id &&
            connection.ToPin == groupPin);
    }

    private static int GroupInputPinCount(PluginGroupSnapshot group)
    {
        return VisibleGroupInputPinIds(group).Count();
    }

    private static int GroupOutputPinCount(PluginGroupSnapshot group)
    {
        return VisibleGroupOutputPinIds(group).Count();
    }

    private double VstGroupHeight(PluginGroupSnapshot group)
    {
        return VstGroupHeight(Math.Max(
            GroupInputPinCount(group),
            GroupOutputPinCount(group)));
    }

    private static double VstGroupHeight(int pinRows)
    {
        return VstPluginCardHeightForPinCount(Math.Max(1, pinRows));
    }

    private static IEnumerable<int> GroupInputPinIds(PluginGroupSnapshot group)
    {
        for (var pin = 0; pin < Math.Clamp(group.InputPins, 0, 8); pin++)
        {
            yield return pin;
        }

        if (!group.SidechainPortsEnabled)
        {
            yield break;
        }

        for (var pin = 0; pin < (group.SidechainPortsEnabled ? 2 : 0); pin++)
        {
            yield return GroupSidechainPinBase + pin;
        }
    }

    private static IEnumerable<int> GroupOutputPinIds(PluginGroupSnapshot group)
    {
        for (var pin = 0; pin < Math.Clamp(group.OutputPins, 0, 8); pin++)
        {
            yield return pin;
        }
    }

    private static IEnumerable<int> VisibleGroupInputPinIds(PluginGroupSnapshot group)
    {
        var allPins = GroupInputPinIds(group).ToList();
        if (!group.PinsCollapsed)
        {
            return allPins;
        }

        var visible = new List<int>();
        visible.AddRange(Enumerable.Range(0, Math.Min(CollapsedVisiblePinCount, Math.Clamp(group.InputPins, 0, 8))));
        if (group.SidechainPortsEnabled)
        {
            visible.AddRange(Enumerable.Range(0, Math.Min(CollapsedVisiblePinCount, 2))
                .Select(pin => GroupSidechainPinBase + pin));
        }

        return visible.Where(allPins.Contains).Distinct().ToList();
    }

    private static IEnumerable<int> VisibleGroupOutputPinIds(PluginGroupSnapshot group)
    {
        var allPins = GroupOutputPinIds(group).ToList();
        if (!group.PinsCollapsed)
        {
            return allPins;
        }

        var visible = new List<int>();
        visible.AddRange(Enumerable.Range(0, Math.Min(CollapsedVisiblePinCount, Math.Clamp(group.OutputPins, 0, 8))));

        return visible.Where(allPins.Contains).Distinct().ToList();
    }

    private static string GroupPinLabel(PluginGroupSnapshot group, int pin, bool input)
    {
        if (pin >= GroupSidechainPinBase)
        {
            var sidechainPin = pin - GroupSidechainPinBase;
            return sidechainPin switch
            {
                0 => "SL",
                1 => "SR",
                _ => $"S{sidechainPin + 1}"
            };
        }

        return NodeStereoOrNumberLabel(pin, input ? group.InputPins : group.OutputPins);
    }

    private void DrawPluginNodes()
    {
        foreach (var node in _settings.PluginNodes.Where(NodeBelongsToCurrentCanvas).Where(node => GroupForNode(node.Slot) is null))
        {
            _nodeVisualElements[node.Slot] = [];
            var selected = _selectedPluginNodeSlot == node.Slot || _quickGroupNodeSlots.Contains(node.Slot);
            var nodeHeight = VstNodeHeight(node);
            var inputPins = VisibleNodeInputPinIds(node).ToList();
            var outputPins = VisibleNodeOutputPinIds(node).ToList();
            var border = new Border
            {
                Width = VstNodeWidth,
                Height = nodeHeight,
                Background = NodeBackgroundBrush(node),
                BorderBrush = PluginCardOutline(node, selected),
                BorderThickness = new Thickness(selected || IsPluginFailed(node) ? 2 : 1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 8, 10, 8),
                Tag = node,
                ContextMenu = BuildNodeContextMenu(node)
            };
            border.MouseLeftButtonDown += Node_MouseLeftButtonDown;
            border.MouseMove += Node_MouseMove;
            border.MouseLeftButtonUp += Node_MouseLeftButtonUp;
            border.LostMouseCapture += VstNode_LostMouseCapture;
            Canvas.SetLeft(border, node.X);
            Canvas.SetTop(border, node.Y);
            RoutingCanvas.Children.Add(border);
            _nodeVisualElements[node.Slot].Add(border);
            AlignCanvasCardText(border);

            var stack = new StackPanel();
            border.Child = stack;
            stack.Children.Add(new TextBlock
            {
                Text = node.DisplayName,
                Height = VstCardPinTopOffset - VstPluginCardVerticalTrim - 5 - VstPinTextTopOffset,
                ToolTip = node.DisplayName == node.Name ? node.Name : $"{node.DisplayName}\n{node.Name}",
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            stack.Children.Add(new TextBlock
            {
                Text = NodePinSummaryForCanvas(node),
                Style = (Style)FindResource("MutedText"),
                Foreground = IsPluginFailed(node) ? FailureBrush : (Brush)FindResource("MutedTextBrush"),
                TextWrapping = IsPluginFailed(node) ? TextWrapping.Wrap : TextWrapping.NoWrap,
                FontSize = 10,
                LineHeight = VstCardPinRowSpacing,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Margin = new Thickness(VstPinLabelWidth + 2, 0, VstPinLabelWidth + 2, 0),
                ToolTip = NodePinSummary(node),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                TextAlignment = TextAlignment.Center,
                TextTrimming = IsPluginFailed(node) ? TextTrimming.None : TextTrimming.CharacterEllipsis
            });

            for (var row = 0; row < inputPins.Count; row++)
            {
                DrawNodePin(node, inputPins[row], VstCardInputPinX(node.X), VstPluginCardPinY(node.Y, row), input: true);
            }

            for (var row = 0; row < outputPins.Count; row++)
            {
                DrawNodePin(node, outputPins[row], VstCardOutputPinX(node.X, VstNodeWidth), VstPluginCardPinY(node.Y, row), input: false);
            }

            RegisterHiddenNodePinAnchors(node, inputPins, outputPins);
            DrawHiddenNodePinSummary(node, inputPins, outputPins, nodeHeight);
        }
    }

    private ContextMenu BuildNodeContextMenu(PluginNodeSnapshot node)
    {
        var menu = new ContextMenu();
        menu.Items.Add(new MenuItem { Header = $"ID {node.InstanceId}", IsEnabled = false });
        menu.Items.Add(PluginSavedDataControls.CreateMenuItem(node, SetNodeLoadSettingsOnce));
        menu.Items.Add(CreateNodeMenuItem("Reload saved settings now", () => ReloadSavedPluginSettingsNow(node)));
        if (node.MissingPlugin)
        {
            menu.Items.Add(new MenuItem { Header = "VST unavailable", IsEnabled = false, ToolTip = node.RestoreError });
            menu.Items.Add(CreateNodeMenuItem("Reload", () => RetryUnavailablePluginNode(node)));
            var missingRemove = CreateNodeMenuItem("Remove", () => RemovePluginNode(node));
            missingRemove.Foreground = (Brush)FindResource("DangerBrush");
            menu.Items.Add(missingRemove);
            return menu;
        }

        menu.Items.Add(CreateNodeMenuItem("Open Editor", () => OpenPluginEditorWithSavedData(node)));
        menu.Items.Add(CreateNodeMenuItem("Info", () => ShowExposedPluginParameters(node)));
        menu.Items.Add(CreateNodeMenuItem("Reload", () => ReloadPluginNode(node)));
        menu.Items.Add(SandboxModeControls.CreateMenu(node, ReloadPluginNode));
        menu.Items.Add(new PluginNodePowerControls(node, bypassed => SetNodeBypass(node, bypassed),
            enabled => SetNodeEnabled(node, enabled), linked => SetNodePowerLinked(node, linked)).AsMenuItem());
        menu.Items.Add(new Separator());
        menu.Items.Add(CreateNodeMenuItem("Properties", () => ShowNodeProperties(node)));
        menu.Items.Add(CreateNodeMenuItem(node.PinsCollapsed ? "Expand Pins" : "Minimize Pins", () => SetNodePinsCollapsed(node, !node.PinsCollapsed)));
        menu.Items.Add(BuildAddToGroupMenuItem(node));
        if (GroupForNode(node.Slot) is { } group)
        {
            menu.Items.Add(CreateNodeMenuItem($"Remove From {group.Name}", () => RemoveNodeFromGroup(node)));
        }

        menu.Items.Add(new Separator());

        var remove = CreateNodeMenuItem("Remove", () => RemovePluginNode(node));
        remove.Foreground = (Brush)FindResource("DangerBrush");
        menu.Items.Add(remove);
        return menu;
    }

    private MenuItem CreateNodeMenuItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private MenuItem BuildAddToGroupMenuItem(PluginNodeSnapshot node)
    {
        var item = new MenuItem { Header = "Add To Group" };
        var groups = _settings.PluginGroups
            .Where(group => group.Mode == node.Mode && !group.MemberSlots.Contains(node.Slot))
            .OrderBy(static group => group.Name)
            .ToList();

        foreach (var group in groups)
        {
            item.Items.Add(CreateNodeMenuItem(group.Name, () => AddNodeToGroup(node, group)));
        }

        if (groups.Count > 0)
        {
            item.Items.Add(new Separator());
        }

        item.Items.Add(CreateNodeMenuItem("New Group From This VST", () =>
        {
            var group = new PluginGroupSnapshot
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = UniquePluginGroupName($"{node.Name} Group"),
                Mode = node.Mode,
                X = Math.Max(300, node.X - 8),
                Y = Math.Max(80, node.Y - 8),
                InputPins = Math.Min(2, Math.Max(1, node.MainInputPins)),
                OutputPins = Math.Min(2, Math.Max(1, node.OutputPins))
            };
            AddNodeToGroup(node, group);
        }));

        return item;
    }

    private void AddNodeToGroup(PluginNodeSnapshot node, PluginGroupSnapshot group)
    {
        if (!GroupNodesPreservingConnections(group, [node],
                appendChain: _settings.CanvasAutomaticRouting && !NodesHaveExistingRouting([node])))
        {
            RebuildRoutingCanvas();
            return;
        }

        _selectedPluginGroupId = group.Id;
        _selectedPluginNodeSlot = null;
        AppendLog($"Added {node.Name} to {group.Name}.");
        RefreshEngineCallbackMode();
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void RemoveNodeFromGroup(PluginNodeSnapshot node)
    {
        var group = GroupForNode(node.Slot);
        if (group is null)
        {
            return;
        }

        var previousGroupRoutes = EffectiveGroupExternalRoutes(group).ToList();
        PlaceUngroupedMembersNearGroup(group, [node]);
        DisconnectGroupMemberInternalConnections(group, node);
        group.MemberSlots.Remove(node.Slot);
        EnsureGroupPortMappings(group);
        ReconcileGroupExternalRoutes(group, previousGroupRoutes);
        AppendLog($"Removed {node.Name} from {group.Name}.");
        RefreshEngineCallbackMode();
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void ShowNodeProperties(PluginNodeSnapshot node)
    {
        if (node.PluginIndex < 0)
        {
            MessageBox.Show(
                this,
                "This saved node was created before plugin indexes were stored. Remove it and add the plugin again to edit its bus layout.",
                "Node Properties",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var editor = new PluginNodePropertiesWindow(node, owner => ShowEditorHotkeys(owner, node), SetNodeLoadSettingsOnce)
        {
            Owner = this
        };
        AuxiliaryWindowPlacement.SetKey(editor, $"NodeProperties:{_kind}:{node.InstanceId}:{node.PluginIdentifier}");

        if (editor.ShowDialog() == true) ApplyNodeProperties(node, editor);
    }

    private void ApplyNodeProperties(PluginNodeSnapshot node, PluginNodePropertiesWindow editor)
    {
        var nameChanged = node.CustomName != editor.CustomName;
        node.CustomName = editor.CustomName;
        if (editor.HasLayoutChanges || editor.HasSandboxModeChanges)
        {
            ReconfigurePluginNode(
                node,
                editor.MainInputPins,
                editor.SidechainInputPins,
                editor.OutputPins,
                editor.MainInputLayoutId,
                editor.OutputLayoutId, sandboxMode: editor.SandboxMode);
        }
        if (nameChanged)
        {
            foreach (var groupEditor in OwnedWindows.OfType<PluginGroupPropertiesWindow>())
                groupEditor.RefreshNodeName(node);
            RebuildVstNodeList();
            RebuildRoutingCanvas();
            QueueSave();
        }
    }


    private void ShowGroupProperties(PluginGroupSnapshot group)
    {
        if (OwnedWindows.OfType<PluginGroupPropertiesWindow>().FirstOrDefault(window => window.GroupId == group.Id) is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        var previousGroupRoutes = EffectiveGroupExternalRoutes(group).ToList();
        var editor = new PluginGroupPropertiesWindow(
            group,
            GroupMembers(group).ToList(),
            _settings.CanvasConnections,
            (sourceSlot, sourcePin, destinationSlot, nativeDestinationPin) =>
                _engine.TogglePluginModuleRoute(sourceSlot, sourcePin, destinationSlot, nativeDestinationPin),
            RemovePluginNode,
            OpenPluginEditorWithSavedData,
            ShowNodeProperties,
            ShowExposedPluginParameters,
            SetNodeEnabled,
            SetNodeBypass,
            ReloadPluginNode,
            SetNodePinsCollapsed,
            SetNodePowerLinked,
            SetNodeLoadSettingsOnce,
            ReloadSavedPluginSettingsNow,
            node =>
            {
                var hue = node is null ? GroupDisplayHue(group) : FindNodeRouteHue(node.Slot, []);
                return (HueStrokeBrush(hue), HueFillBrush(hue));
            },
            boxSelectionEnabled: () => _settings.CanvasBoxSelectionEnabled)
        {
            Owner = this
        };

        AuxiliaryWindowPlacement.SetKey(editor, $"GroupEditor:{_kind}:{group.Id}");
        void OnNodeReconfigured(PluginNodeSnapshot node, int oldSlot, int oldMainInputs, int oldSidechainInputs)
        {
            editor.OnNodeReconfigured(node, oldSlot, oldMainInputs, oldSidechainInputs);
            previousGroupRoutes = EffectiveGroupExternalRoutes(group).ToList();
        }

        PluginNodeReconfigured += OnNodeReconfigured;
        editor.RoutingRefreshed += (_, _) => previousGroupRoutes = EffectiveGroupExternalRoutes(group).ToList();
        editor.Closed += (_, _) => PluginNodeReconfigured -= OnNodeReconfigured;
        editor.Applied += (_, _) =>
        {
            group.Name = string.IsNullOrWhiteSpace(editor.GroupName) ? "VST Group" : editor.GroupName.Trim();
            group.InputPins = Math.Clamp(editor.InputPins, 0, 8);
            group.OutputPins = Math.Clamp(editor.OutputPins, 0, 8);
            group.SidechainPortsEnabled = editor.SidechainPortsEnabled;
            group.SidechainInputPins = group.SidechainPortsEnabled ? 2 : 0;
            group.SidechainOutputPins = 0;
            group.MemberSlots = editor.MemberSlots
                .Where(slot => _settings.PluginNodes.Any(node => node.Slot == slot))
                .Distinct()
                .ToList();
            RemoveInvalidGroupPinConnections(group.Id);
            ReconcileGroupExternalRoutes(group, previousGroupRoutes);
            previousGroupRoutes = EffectiveGroupExternalRoutes(group).ToList();

            RefreshEngineCallbackMode();
            RebuildVstNodeList();
            RebuildRoutingCanvas();
            QueueSave();
        };

        editor.Show();
    }

    private void AutoWirePluginGroup(PluginGroupSnapshot group)
    {
        var previous = EffectivePluginRoutes().ToHashSet();
        var previousConnections = _settings.CanvasConnections.ToList();
        PluginGroupRouting.AutoWireChain(group, GroupMembers(group).ToList(), _settings.CanvasConnections);
        ReconcilePluginRoutes(previous);
        RefreshOpenGroupEditors(previousConnections);
        AppendLog($"{group.Name}: auto-wired adjacent VSTs by matching pins.");
        RefreshEngineCallbackMode();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void RemovePluginGroup(PluginGroupSnapshot group)
    {
        RemoveEditorHotkeys(binding => binding.GroupId == group.Id);
        var members = GroupMembers(group).ToList();
        PlaceUngroupedMembersNearGroup(group, members);
        RemoveGroupExternalConnections(group);
        RemoveGroupPortMappings(group);
        _settings.PluginGroups.Remove(group);
        if (_selectedPluginGroupId == group.Id)
        {
            _selectedPluginGroupId = null;
        }

        AppendLog($"Removed VST group: {group.Name}.");
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void DeletePluginGroupWithMembers(PluginGroupSnapshot group)
    {
        var members = GroupMembers(group).ToList();
        foreach (var member in members) CaptureNodeForUndo(member);
        DeletePluginGroupWithMembersCore(group);
        FinishCanvasRemoval();
    }

    private void DeletePluginGroupWithMembersCore(PluginGroupSnapshot group)
    {
        var members = GroupMembers(group).ToList();
        RemoveEditorHotkeys(binding => binding.GroupId == group.Id ||
            (string.IsNullOrEmpty(binding.GroupId) && members.Any(node => node.InstanceId == binding.VstId)));
        var memberSlots = members.Select(static node => node.Slot).ToHashSet();
        RemoveGroupExternalConnections(group);

        foreach (var member in members)
        {
            if (!member.MissingPlugin) _engine.RemovePluginNode(member.Slot);
            EndPluginSavedDataPending(member);
            ForgetUnstablePluginState(member.Slot);
            ForgetPluginFailure(member.Slot);
        }

        _settings.CanvasConnections.RemoveAll(connection =>
            memberSlots.Contains(connection.FromSlot) ||
            memberSlots.Contains(connection.ToSlot) ||
            (IsGroupPinKind(connection.FromKind) && connection.FromGroupId == group.Id) ||
            (IsGroupPinKind(connection.ToKind) && connection.ToGroupId == group.Id));
        _settings.PluginNodes.RemoveAll(node => memberSlots.Contains(node.Slot));
        foreach (var existingGroup in _settings.PluginGroups)
        {
            existingGroup.MemberSlots.RemoveAll(memberSlots.Contains);
        }

        _settings.PluginGroups.Remove(group);
        if (_selectedPluginGroupId == group.Id)
        {
            _selectedPluginGroupId = null;
        }

        if (_selectedPluginNodeSlot is { } selectedSlot && memberSlots.Contains(selectedSlot))
        {
            _selectedPluginNodeSlot = null;
        }

        AppendLog($"Deleted VST group and {members.Count} VST node(s): {group.Name}.");
    }

    private void PlaceUngroupedMembersNearGroup(PluginGroupSnapshot group, IReadOnlyList<PluginNodeSnapshot> members)
    {
        if (members.Count == 0)
        {
            return;
        }

        var minX = (int)(VstCanvasWallMargin + VstEndpointCardWidth + 48);
        var maxX = (int)Math.Max(minX, RoutingCanvas.Width - VstEndpointCardWidth - VstNodeWidth - (VstCanvasWallMargin * 2));
        var baseX = Math.Clamp(group.X + 24, minX, maxX);
        var baseY = Math.Max(56, group.Y);

        for (var index = 0; index < members.Count; index++)
        {
            var node = members[index];
            node.X = Math.Clamp(baseX + ((index % 3) * (int)(VstNodeWidth + 34)), minX, maxX);
            node.Y = Math.Max(56, baseY + ((index / 3) * 128));
        }
    }

    private void DisconnectGroupMemberInternalConnections(PluginGroupSnapshot group, PluginNodeSnapshot node)
    {
        var groupSlots = group.MemberSlots.ToHashSet();
        var connections = _settings.CanvasConnections
            .Where(connection =>
                (connection.Kind == ConnectionGroupInputToNode &&
                 connection.FromGroupId == group.Id &&
                 connection.ToSlot == node.Slot) ||
                (connection.Kind == ConnectionNodeToGroupOutput &&
                 connection.ToGroupId == group.Id &&
                 connection.FromSlot == node.Slot) ||
                (connection.Kind == ConnectionNodeToNode &&
                 ((connection.FromSlot == node.Slot && groupSlots.Contains(connection.ToSlot)) ||
                  (connection.ToSlot == node.Slot && groupSlots.Contains(connection.FromSlot)))))
            .ToList();

        foreach (var connection in connections)
        {
            DisconnectCanvasConnectionCore(connection);
        }
    }

    private void RemoveGroupExternalConnections(PluginGroupSnapshot group)
    {
        foreach (var connection in _settings.CanvasConnections
                     .Where(connection => IsExternalGroupConnection(connection) &&
                                          (connection.FromGroupId == group.Id || connection.ToGroupId == group.Id))
                     .ToList())
        {
            SetGroupEdgeConnectionActive(connection, active: false);
            _settings.CanvasConnections.Remove(connection);
        }
    }
    private void RemoveGroupPortMappings(PluginGroupSnapshot group)
    {
        _settings.CanvasConnections.RemoveAll(connection =>
            (connection.Kind == ConnectionGroupInputToNode &&
             connection.FromGroupId == group.Id) ||
            (connection.Kind == ConnectionNodeToGroupOutput &&
             connection.ToGroupId == group.Id));
    }

    private void CopyPluginGroup(PluginGroupSnapshot group)
    {
        CapturePluginNodeStates();
        var members = GroupMembers(group).ToList();
        var slotMap = new Dictionary<int, PluginNodeSnapshot>();
        var copiedGroup = new PluginGroupSnapshot
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = UniquePluginGroupName($"{group.Name} copy"),
            Mode = group.Mode,
            X = group.X + 28,
            Y = group.Y + 28,
            InputPins = group.InputPins,
            OutputPins = group.OutputPins,
            SidechainPortsEnabled = group.SidechainPortsEnabled,
            SidechainInputPins = group.SidechainInputPins,
            SidechainOutputPins = group.SidechainOutputPins,
            PinsCollapsed = group.PinsCollapsed,
            BypassPowerLinked = group.BypassPowerLinked
        };

        foreach (var member in members)
        {
            if (member.PluginIndex < 0)
            {
                AppendLog($"{member.Name}: cannot copy older saved VST node without a plugin index.");
                continue;
            }

            var instanceId = NextAvailablePluginInstanceId();
            if (instanceId < 0)
            {
                AppendLog($"The VST ID limit of {MaxPluginInstanceIds} active nodes has been reached.");
                break;
            }

            var copy = _engine.AddPluginNode(
                new PluginChoice(member.PluginIndex, member.Name, member.PluginFormat, member.PluginIdentifier),
                member.Mode,
                member.MainInputPins,
                member.SidechainInputPins,
                member.OutputPins,
                member.X + 28,
                member.Y + 28,
                member.PluginStateBase64,
                member.PluginPresetBase64,
                sandboxed: member.Sandboxed,
                sandboxMode: member.SandboxMode,
                mainInputLayoutId: member.MainInputLayoutId,
                outputLayoutId: member.OutputLayoutId);
            if (copy is null)
            {
                AppendLog(_engine.StatusText);
                continue;
            }

            copy.InstanceId = instanceId;
            copy.Name = UniquePluginNodeName(member.Name);
            copy.CustomName = member.CustomName;
            copy.PluginFormat = member.PluginFormat;
            copy.PluginIdentifier = member.PluginIdentifier;
            copy.PluginStateBase64 = member.PluginStateBase64;
            copy.PluginPresetBase64 = member.PluginPresetBase64;
            copy.PluginParameterStateBase64 = member.PluginParameterStateBase64;
            copy.Sandboxed = member.Sandboxed;
            copy.SandboxMode = member.SandboxMode;
            copy.LoadSettingsOnce = member.LoadSettingsOnce;
            CompleteCreatedPluginStateRestore(copy, member, allowVerificationRetry: HasPendingSavedPluginData(member));
            copy.Enabled = member.Enabled;
            copy.Bypassed = member.Bypassed;
            copy.BypassPowerLinked = member.BypassPowerLinked;
            copy.PinsCollapsed = member.PinsCollapsed;
            if (!copy.Enabled)
            {
                _engine.SetPluginNodePowered(copy.Slot, false);
            }

            if (copy.Bypassed)
            {
                _engine.SetPluginNodeBypassed(copy.Slot, true);
            }

            _settings.PluginNodes.Add(copy);
            copiedGroup.MemberSlots.Add(copy.Slot);
            slotMap[member.Slot] = copy;
        }

        foreach (var connection in _settings.CanvasConnections.ToArray())
        {
            if (connection.Kind == ConnectionGroupInputToNode &&
                connection.FromGroupId == group.Id &&
                slotMap.TryGetValue(connection.ToSlot, out var mappedDestination))
            {
                _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
                {
                    Kind = ConnectionGroupInputToNode,
                    FromKind = PinGroupInput,
                    FromGroupId = copiedGroup.Id,
                    FromMode = copiedGroup.Mode,
                    FromPin = connection.FromPin,
                    ToKind = PinNodeInput,
                    ToMode = mappedDestination.Mode,
                    ToSlot = mappedDestination.Slot,
                    ToPin = connection.ToPin,
                    From = GroupInputKey(copiedGroup.Id, connection.FromPin),
                    To = NodeInputKey(mappedDestination.Slot, connection.ToPin)
                });
                continue;
            }

            if (connection.Kind == ConnectionNodeToGroupOutput &&
                connection.ToGroupId == group.Id &&
                slotMap.TryGetValue(connection.FromSlot, out var mappedSource))
            {
                _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
                {
                    Kind = ConnectionNodeToGroupOutput,
                    FromKind = PinNodeOutput,
                    FromMode = mappedSource.Mode,
                    FromSlot = mappedSource.Slot,
                    FromPin = connection.FromPin,
                    ToKind = PinGroupOutput,
                    ToGroupId = copiedGroup.Id,
                    ToMode = copiedGroup.Mode,
                    ToPin = connection.ToPin,
                    From = NodeOutputKey(mappedSource.Slot, connection.FromPin),
                    To = GroupOutputKey(copiedGroup.Id, connection.ToPin)
                });
                continue;
            }

            if (connection.Kind != ConnectionNodeToNode ||
                !slotMap.TryGetValue(connection.FromSlot, out var newSource) ||
                !slotMap.TryGetValue(connection.ToSlot, out var newDestination))
            {
                continue;
            }

            var nativeDestinationPin = NativeInputPinForVisualPin(newDestination, connection.ToPin);
            if (nativeDestinationPin < 0 ||
                !_engine.TogglePluginModuleRoute(newSource.Slot, connection.FromPin, newDestination.Slot, nativeDestinationPin))
            {
                continue;
            }

            _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
            {
                Kind = ConnectionNodeToNode,
                FromKind = PinNodeOutput,
                FromMode = newSource.Mode,
                FromSlot = newSource.Slot,
                FromPin = connection.FromPin,
                ToKind = PinNodeInput,
                ToMode = newDestination.Mode,
                ToSlot = newDestination.Slot,
                ToPin = connection.ToPin,
                From = NodeOutputKey(newSource.Slot, connection.FromPin),
                To = NodeInputKey(newDestination.Slot, connection.ToPin)
            });
        }

        if (copiedGroup.MemberSlots.Count == 0)
        {
            AppendLog("Group copy did not create any VSTs.");
            return;
        }

        _settings.PluginGroups.Add(copiedGroup);
        _selectedPluginGroupId = copiedGroup.Id;
        _selectedPluginNodeSlot = null;
        PluginGroupRouting.EnsureMemberPositions(GroupMembers(copiedGroup).ToList());
        AppendLog($"Copied VST group: {copiedGroup.Name}.");
        RefreshEngineCallbackMode();
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void EnsureGroupInternalConnections(PluginGroupSnapshot group)
    {
        var members = GroupMembers(group).ToList();
        for (var index = 0; index < members.Count - 1; index++)
        {
            var source = members[index];
            var destination = members[index + 1];
            var pinCount = Math.Min(source.OutputPins, destination.MainInputPins);

            for (var pin = 0; pin < pinCount; pin++)
            {
                var destinationVisualPin = destination.SidechainInputPins + pin;
                if (FindNodeToNodeConnection(source.Slot, pin, destination.Slot, destinationVisualPin) is not null)
                {
                    continue;
                }

                var nativeDestinationPin = NativeInputPinForVisualPin(destination, destinationVisualPin);
                if (nativeDestinationPin < 0 ||
                    !_engine.TogglePluginModuleRoute(source.Slot, pin, destination.Slot, nativeDestinationPin))
                {
                    continue;
                }

                _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
                {
                    Kind = ConnectionNodeToNode,
                    FromKind = PinNodeOutput,
                    FromMode = source.Mode,
                    FromSlot = source.Slot,
                    FromPin = pin,
                    ToKind = PinNodeInput,
                    ToMode = destination.Mode,
                    ToSlot = destination.Slot,
                    ToPin = destinationVisualPin,
                    From = NodeOutputKey(source.Slot, pin),
                    To = NodeInputKey(destination.Slot, destinationVisualPin)
                });
            }
        }
    }

    private void EnsureGroupPortMappings(PluginGroupSnapshot group)
    {
        var members = GroupMembers(group).ToList();
        if (members.Count == 0)
        {
            return;
        }

        var memberSlots = members.Select(static node => node.Slot).ToHashSet();
        var validInputPins = GroupInputPinIds(group).ToHashSet();
        var validOutputPins = GroupOutputPinIds(group).ToHashSet();
        _settings.CanvasConnections.RemoveAll(connection =>
            connection.Kind == ConnectionGroupInputToNode &&
            connection.FromGroupId == group.Id &&
            (!validInputPins.Contains(connection.FromPin) ||
             !memberSlots.Contains(connection.ToSlot) ||
             _settings.PluginNodes.FirstOrDefault(node => node.Slot == connection.ToSlot) is not { } targetNode ||
             !IsValidNodeInputVisualPin(targetNode, connection.ToPin)) ||
            connection.Kind == ConnectionNodeToGroupOutput &&
            connection.ToGroupId == group.Id &&
            (!validOutputPins.Contains(connection.ToPin) ||
             !memberSlots.Contains(connection.FromSlot) ||
             _settings.PluginNodes.FirstOrDefault(node => node.Slot == connection.FromSlot) is not { } sourceNode ||
             !IsValidNodeOutputPin(sourceNode, connection.FromPin)));

        var first = members.First();
        var last = members.Last();
        foreach (var pin in Enumerable.Range(0, Math.Min(group.InputPins, first.MainInputPins)))
        {
            if (FindGroupInputMapping(group, pin) is not null)
            {
                continue;
            }

            var visualPin = first.SidechainInputPins + pin;
            if (!IsValidNodeInputVisualPin(first, visualPin))
            {
                continue;
            }

            _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
            {
                Kind = ConnectionGroupInputToNode,
                FromKind = PinGroupInput,
                FromGroupId = group.Id,
                FromMode = group.Mode,
                FromPin = pin,
                ToKind = PinNodeInput,
                ToMode = first.Mode,
                ToSlot = first.Slot,
                ToPin = visualPin,
                From = GroupInputKey(group.Id, pin),
                To = NodeInputKey(first.Slot, visualPin)
            });
        }

        foreach (var pin in Enumerable.Range(0, Math.Min(group.OutputPins, last.OutputPins)))
        {
            if (FindGroupOutputMapping(group, pin) is not null)
            {
                continue;
            }

            _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
            {
                Kind = ConnectionNodeToGroupOutput,
                FromKind = PinNodeOutput,
                FromMode = last.Mode,
                FromSlot = last.Slot,
                FromPin = pin,
                ToKind = PinGroupOutput,
                ToGroupId = group.Id,
                ToMode = group.Mode,
                ToPin = pin,
                From = NodeOutputKey(last.Slot, pin),
                To = GroupOutputKey(group.Id, pin)
            });
        }
    }

    private string NodePinSummary(PluginNodeSnapshot node)
    {
        return node.SidechainInputPins > 0
            ? $"{node.MainInputPins} in + {node.SidechainInputPins} sc / {node.OutputPins} out"
            : $"{node.InputPins} in / {node.OutputPins} out";
    }

    private string NodePinSummaryForCanvas(PluginNodeSnapshot node)
    {
        if (IsPluginFailed(node)) return "FAILED - Reload";
        return node.SidechainInputPins > 0
            ? $"{node.MainInputPins} in\n{node.OutputPins} out\n{node.SidechainInputPins} sc"
            : $"{node.InputPins} in\n{node.OutputPins} out";
    }

    private event Action<PluginNodeSnapshot, int, int, int>? PluginNodeReconfigured;

    private void ReloadPluginGroup(PluginGroupSnapshot group)
    {
        var members = GroupMembers(group).ToList();
        AppendLog($"{group.Name}: reloading {members.Count} VST node(s).");
        foreach (var node in members)
        {
            if (node.MissingPlugin || node.PluginIndex < 0)
            {
                AppendLog($"{node.Name}: reload skipped because the plugin is unavailable.");
                continue;
            }

            ReloadPluginNode(node);
        }
    }

    private void ReloadPluginNode(PluginNodeSnapshot node)
    {
        var flags = _engine.FailedHelperPeers(node.Slot);
        var peers = _settings.PluginNodes.Where(peer => peer != node && peer.Slot >= 0 &&
            peer.Slot < flags.Length && flags[peer.Slot] != 0).ToArray();
        ReconfigurePluginNode(
            node,
            node.MainInputPins,
            node.SidechainInputPins,
            node.OutputPins,
            node.MainInputLayoutId,
            node.OutputLayoutId,
            isReload: true);
        foreach (var peer in peers)
            ReconfigurePluginNode(peer, peer.MainInputPins, peer.SidechainInputPins, peer.OutputPins,
                peer.MainInputLayoutId, peer.OutputLayoutId, isReload: true);
    }

    private void ReconfigurePluginNode(
        PluginNodeSnapshot node,
        int mainInputPins,
        int sidechainInputPins,
        int outputPins,
        int mainInputLayoutId,
        int outputLayoutId,
        bool isReload = false, int? sandboxMode = null)
    {
        if (node.PluginIndex < 0)
        {
            AppendLog($"{node.Name}: remove and re-add this older node before changing its pin layout.");
            return;
        }

        var wasEnabled = node.Enabled;
        var wasBypassed = node.Bypassed;
        var pendingRestore = GetPendingPluginRestore(node);
        EndPluginSavedDataPending(node);
        var savedState = _engine.GetPluginNodeState(node.Slot);
        if (!string.IsNullOrWhiteSpace(savedState))
        {
            node.PluginStateBase64 = savedState;
        }

        var savedPreset = _engine.GetPluginNodePreset(node.Slot);
        if (!string.IsNullOrWhiteSpace(savedPreset))
        {
            node.PluginPresetBase64 = savedPreset;
        }

        var savedParameterState = _engine.GetPluginNodeParameterState(node.Slot);
        if (!string.IsNullOrWhiteSpace(savedParameterState))
        {
            node.PluginParameterStateBase64 = savedParameterState;
        }

        var oldSlot = node.Slot;
        var oldMainInputPins = node.MainInputPins;
        var oldSidechainInputPins = node.SidechainInputPins;
        var oldOutputPins = node.OutputPins;
        var supportedInputLayouts = node.SupportedInputLayouts.ToList();
        var supportedOutputLayouts = node.SupportedOutputLayouts.ToList();
        var oldConnections = _settings.CanvasConnections
            .Where(connection => connection.FromSlot == oldSlot || connection.ToSlot == oldSlot)
            .Select(CloneConnection)
            .ToList();
        var safeMainInputs = Math.Clamp(mainInputPins, 1, 32);
        var safeSidechainInputs = Math.Clamp(sidechainInputPins, 0, 32 - safeMainInputs);
        var safeOutputs = Math.Clamp(outputPins, 1, 32);
        var useSandboxedHost = node.Sandboxed || safeMainInputs > 2 || safeOutputs > 2 || mainInputLayoutId > 1 || outputLayoutId > 1;
        if (useSandboxedHost && !node.Sandboxed)
        {
            AppendLog($"{node.Name}: surround layout selected; using sandbox worker for safer 7.1 hosting.");
        }

        var replacement = _engine.AddPluginNode(
            new PluginChoice(node.PluginIndex, node.Name, node.PluginFormat, node.PluginIdentifier),
            node.Mode,
            safeMainInputs,
            safeSidechainInputs,
            safeOutputs,
            node.X,
            node.Y,
            node.PluginStateBase64,
            node.PluginPresetBase64,
            sandboxed: useSandboxedHost,
            sandboxMode: sandboxMode ?? node.SandboxMode,
            mainInputLayoutId: mainInputLayoutId,
            outputLayoutId: outputLayoutId);

        if (replacement is null)
        {
            AppendLog(_engine.StatusText);
            return;
        }

        _engine.RemovePluginNode(node.Slot);
        ForgetUnstablePluginState(node.Slot);
        ForgetPluginFailure(node.Slot);
        node.Slot = replacement.Slot;
        node.PluginFormat = replacement.PluginFormat;
        node.PluginIdentifier = replacement.PluginIdentifier;
        node.InputPins = replacement.InputPins;
        node.OutputPins = replacement.OutputPins;
        node.MainInputPins = Math.Clamp(replacement.MainInputPins, 1, node.InputPins);
        node.SidechainInputPins = Math.Min(safeSidechainInputs, Math.Max(0, node.InputPins - node.MainInputPins));
        node.MainInputLayoutId = replacement.MainInputLayoutId;
        node.MainInputLayoutName = replacement.MainInputLayoutName;
        node.OutputLayoutId = replacement.OutputLayoutId;
        node.OutputLayoutName = replacement.OutputLayoutName;
        node.SupportedInputLayouts = MergePluginLayoutChoices(
            supportedInputLayouts,
            replacement.SupportedInputLayouts,
            new PluginLayoutChoice(node.MainInputLayoutId, node.MainInputLayoutName, node.MainInputPins));
        node.SupportedOutputLayouts = MergePluginLayoutChoices(
            supportedOutputLayouts,
            replacement.SupportedOutputLayouts,
            new PluginLayoutChoice(node.OutputLayoutId, node.OutputLayoutName, node.OutputPins));
        node.Enabled = wasEnabled;
        node.Bypassed = wasBypassed;
        node.Sandboxed = replacement.Sandboxed;
        node.SandboxMode = replacement.SandboxMode;
        CompleteRebuiltPluginStateRestore(node, pendingRestore);
        _selectedPluginNodeSlot = node.Slot;
        foreach (var group in _settings.PluginGroups)
        {
            for (var index = 0; index < group.MemberSlots.Count; index++)
            {
                if (group.MemberSlots[index] == oldSlot)
                {
                    group.MemberSlots[index] = node.Slot;
                }
            }
        }

        if (!wasEnabled)
        {
            _engine.SetPluginNodePowered(node.Slot, false);
        }

        if (wasBypassed)
        {
            _engine.SetPluginNodeBypassed(node.Slot, true);
        }

        _settings.CanvasConnections.RemoveAll(connection => connection.FromSlot == oldSlot || connection.ToSlot == oldSlot);
        var restored = RestoreConnectionsForReconfiguredNode(
            node,
            oldSlot,
            oldMainInputPins,
            oldSidechainInputPins,
            oldOutputPins,
            oldConnections);
        ApplyAllGroupExternalRoutes(active: true);
        PluginNodeReconfigured?.Invoke(node, oldSlot, oldMainInputPins, oldSidechainInputPins);
        AppendLog(isReload
            ? $"{node.Name}: reloaded. Restored {restored} cable(s)."
            : $"{node.Name}: pin layout set to {NodePinSummary(node)}. Restored {restored} cable(s).");
        RefreshEngineCallbackMode();
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private static List<PluginLayoutChoice> MergePluginLayoutChoices(
        IEnumerable<PluginLayoutChoice>? previous,
        IEnumerable<PluginLayoutChoice>? refreshed,
        PluginLayoutChoice selected)
    {
        return (previous ?? [])
            .Concat(refreshed ?? [])
            .Append(selected)
            .Where(choice => choice.Channels > 0)
            .GroupBy(choice => choice.Id)
            .Select(group => group.First())
            .OrderBy(choice => choice.Channels)
            .ThenBy(choice => choice.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private int RestoreConnectionsForReconfiguredNode(
        PluginNodeSnapshot node,
        int oldSlot,
        int oldMainInputPins,
        int oldSidechainInputPins,
        int oldOutputPins,
        List<CanvasConnectionSnapshot> oldConnections)
    {
        var restored = 0;
        foreach (var connection in oldConnections)
        {
            var migrated = CloneConnection(connection);

            if (migrated.Kind == ConnectionEndpointToNode && migrated.ToSlot == oldSlot)
            {
                var newVisualPin = RemapInputVisualPin(
                    migrated.ToPin,
                    oldMainInputPins,
                    oldSidechainInputPins,
                    node.MainInputPins,
                    node.SidechainInputPins);
                if (newVisualPin < 0)
                {
                    continue;
                }

                migrated.ToSlot = node.Slot;
                migrated.ToPin = newVisualPin;
                migrated.ToMode = node.Mode;
                migrated.To = NodeInputKey(node.Slot, newVisualPin);
                var nativePin = NativeInputPinForVisualPin(node, newVisualPin);
                if (nativePin < 0 || !_engine.TogglePluginInputRoute(node.Slot, migrated.FromChannel, nativePin))
                {
                    continue;
                }
            }
            else if (migrated.Kind == ConnectionNodeToEndpoint && migrated.FromSlot == oldSlot)
            {
                if (migrated.FromPin < 0 || migrated.FromPin >= node.OutputPins || migrated.FromPin >= oldOutputPins)
                {
                    continue;
                }

                migrated.FromSlot = node.Slot;
                migrated.FromMode = node.Mode;
                migrated.From = NodeOutputKey(node.Slot, migrated.FromPin);
                if (!_engine.TogglePluginOutputRoute(node.Slot, migrated.FromPin, migrated.ToChannel))
                {
                    continue;
                }
            }
            else if (migrated.Kind == ConnectionNodeToNode && migrated.FromSlot == oldSlot)
            {
                if (migrated.FromPin < 0 || migrated.FromPin >= node.OutputPins || migrated.FromPin >= oldOutputPins)
                {
                    continue;
                }

                var destinationNode = _settings.PluginNodes.FirstOrDefault(candidate => candidate.Slot == migrated.ToSlot);
                if (destinationNode is null)
                {
                    continue;
                }

                var nativeDestinationPin = NativeInputPinForVisualPin(destinationNode, migrated.ToPin);
                if (nativeDestinationPin < 0 ||
                    !_engine.TogglePluginModuleRoute(node.Slot, migrated.FromPin, migrated.ToSlot, nativeDestinationPin))
                {
                    continue;
                }

                migrated.FromSlot = node.Slot;
                migrated.FromMode = node.Mode;
                migrated.From = NodeOutputKey(node.Slot, migrated.FromPin);
            }
            else if (migrated.Kind == ConnectionNodeToNode && migrated.ToSlot == oldSlot)
            {
                var sourceNode = _settings.PluginNodes.FirstOrDefault(candidate => candidate.Slot == migrated.FromSlot);
                if (sourceNode is null)
                {
                    continue;
                }

                var newVisualPin = RemapInputVisualPin(
                    migrated.ToPin,
                    oldMainInputPins,
                    oldSidechainInputPins,
                    node.MainInputPins,
                    node.SidechainInputPins);
                if (newVisualPin < 0)
                {
                    continue;
                }

                var nativeDestinationPin = NativeInputPinForVisualPin(node, newVisualPin);
                if (nativeDestinationPin < 0 ||
                    !_engine.TogglePluginModuleRoute(migrated.FromSlot, migrated.FromPin, node.Slot, nativeDestinationPin))
                {
                    continue;
                }

                migrated.ToSlot = node.Slot;
                migrated.ToPin = newVisualPin;
                migrated.ToMode = node.Mode;
                migrated.To = NodeInputKey(node.Slot, newVisualPin);
            }
            else if (migrated.Kind == ConnectionGroupInputToNode && migrated.ToSlot == oldSlot)
            {
                var newVisualPin = RemapInputVisualPin(
                    migrated.ToPin,
                    oldMainInputPins,
                    oldSidechainInputPins,
                    node.MainInputPins,
                    node.SidechainInputPins);
                if (newVisualPin < 0)
                {
                    continue;
                }

                migrated.ToSlot = node.Slot;
                migrated.ToPin = newVisualPin;
                migrated.ToMode = node.Mode;
                migrated.To = NodeInputKey(node.Slot, newVisualPin);
            }
            else if (migrated.Kind == ConnectionNodeToGroupOutput && migrated.FromSlot == oldSlot)
            {
                if (migrated.FromPin < 0 || migrated.FromPin >= node.OutputPins || migrated.FromPin >= oldOutputPins)
                {
                    continue;
                }

                migrated.FromSlot = node.Slot;
                migrated.FromMode = node.Mode;
                migrated.From = NodeOutputKey(node.Slot, migrated.FromPin);
            }
            else if (migrated.Kind == ConnectionNodeToGroupInput && migrated.FromSlot == oldSlot)
            {
                if (migrated.FromPin < 0 || migrated.FromPin >= node.OutputPins || migrated.FromPin >= oldOutputPins)
                {
                    continue;
                }

                migrated.FromSlot = node.Slot;
                migrated.FromMode = node.Mode;
                migrated.From = NodeOutputKey(node.Slot, migrated.FromPin);
            }
            else if (migrated.Kind == ConnectionGroupOutputToNode && migrated.ToSlot == oldSlot)
            {
                var newVisualPin = RemapInputVisualPin(
                    migrated.ToPin,
                    oldMainInputPins,
                    oldSidechainInputPins,
                    node.MainInputPins,
                    node.SidechainInputPins);
                if (newVisualPin < 0)
                {
                    continue;
                }

                migrated.ToSlot = node.Slot;
                migrated.ToPin = newVisualPin;
                migrated.ToMode = node.Mode;
                migrated.To = NodeInputKey(node.Slot, newVisualPin);
            }
            else
            {
                continue;
            }

            _settings.CanvasConnections.Add(migrated);
            restored++;
        }

        return restored;
    }

    private static CanvasConnectionSnapshot CloneConnection(CanvasConnectionSnapshot connection)
    {
        return new CanvasConnectionSnapshot
        {
            From = connection.From,
            To = connection.To,
            Kind = connection.Kind,
            FromKind = connection.FromKind,
            FromMode = connection.FromMode,
            FromGroupId = connection.FromGroupId,
            FromChannel = connection.FromChannel,
            FromSlot = connection.FromSlot,
            FromPin = connection.FromPin,
            ToKind = connection.ToKind,
            ToMode = connection.ToMode,
            ToGroupId = connection.ToGroupId,
            ToChannel = connection.ToChannel,
            ToSlot = connection.ToSlot,
            ToPin = connection.ToPin
        };
    }

    private static int RemapInputVisualPin(
        int oldVisualPin,
        int oldMainInputPins,
        int oldSidechainInputPins,
        int newMainInputPins,
        int newSidechainInputPins)
    {
        return PluginNodePins.RemapInput(oldVisualPin, oldMainInputPins, oldSidechainInputPins,
            newMainInputPins, newSidechainInputPins);
    }

    private bool NodeBelongsToCurrentCanvas(PluginNodeSnapshot node)
    {
        return node.Mode == CurrentVstCanvasNodeMode();
    }

    private static int NodeInputVisualPinCount(PluginNodeSnapshot node)
    {
        return Math.Max(1, node.MainInputPins + node.SidechainInputPins);
    }

    private static IEnumerable<int> VisibleNodeInputPinIds(PluginNodeSnapshot node)
    {
        return PluginNodePins.VisibleInputs(node);
    }

    private static IEnumerable<int> VisibleNodeOutputPinIds(PluginNodeSnapshot node)
    {
        return PluginNodePins.VisibleOutputs(node);
    }

    private void DrawNodePin(PluginNodeSnapshot node, int pinIndex, double x, double y, bool input)
    {
        var labelText = input
            ? NodeInputPinLabel(node, pinIndex)
            : NodeOutputPinLabel(node, pinIndex);
        var pinInfo = new CanvasPinInfo
        {
            Kind = input ? PinNodeInput : PinNodeOutput,
            Mode = node.Mode,
            Node = node,
            Pin = pinIndex,
            Point = new Point(x, y),
            Label = $"{node.DisplayName} {(input ? "in" : "out")} {labelText}"
        };
        _pinPositions[PinPositionKey(pinInfo)] = pinInfo.Point;
        var nodeHueStroke = HueStrokeBrush(SourceHueKeyForNode(node.Slot, []));

        var pin = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = NodeBackgroundBrush(node),
            Stroke = input
                ? IsSidechainVisualInputPin(node, pinIndex)
                    ? (Brush)FindResource("DelayAccentBrush")
                    : nodeHueStroke ?? (Brush)FindResource("DelayAccentBrush")
                : nodeHueStroke ?? (Brush)FindResource("RouteAccentBrush"),
            StrokeThickness = 1.5,
            Cursor = Cursors.Hand,
            Tag = pinInfo,
            ContextMenu = BuildCanvasPinContextMenu(pinInfo, BuildNodeContextMenu(node))
        };
        AttachPinHandlers(pin);
        Canvas.SetLeft(pin, x - 5);
        Canvas.SetTop(pin, y - 5);
        RoutingCanvas.Children.Add(pin);
        if (pinInfo.Node is not null && _nodeVisualElements.TryGetValue(pinInfo.Node.Slot, out var elements))
        {
            elements.Add(pin);
        }

        var label = new TextBlock
        {
            Text = labelText,
            FontSize = 10,
            Width = VstPinLabelWidth,
            Height = VstCardPinRowSpacing,
            LineHeight = VstCardPinRowSpacing,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextAlignment = input ? TextAlignment.Left : TextAlignment.Right,
            FontWeight = FontWeights.SemiBold,
            Foreground = input && IsSidechainVisualInputPin(node, pinIndex)
                ? (Brush)FindResource("DelayAccentBrush")
                : (Brush)FindResource("MutedTextBrush"),
            IsHitTestVisible = false
        };
        Canvas.SetLeft(label, input ? x + VstPinLabelOffset : x - VstPinLabelOffset - VstPinLabelWidth);
        Canvas.SetTop(label, y - VstPinTextTopOffset);
        RoutingCanvas.Children.Add(label);
        if (pinInfo.Node is not null && _nodeVisualElements.TryGetValue(pinInfo.Node.Slot, out elements))
        {
            elements.Add(label);
        }
    }

    private void RegisterHiddenNodePinAnchors(PluginNodeSnapshot node, IReadOnlyList<int> visibleInputPins, IReadOnlyList<int> visibleOutputPins)
    {
        RegisterHiddenNodeSidePinAnchors(node, visibleInputPins, input: true);
        RegisterHiddenNodeSidePinAnchors(node, visibleOutputPins, input: false);
    }

    private void RegisterHiddenNodeSidePinAnchors(PluginNodeSnapshot node, IReadOnlyList<int> visiblePins, bool input)
    {
        var allPins = input
            ? Enumerable.Range(0, NodeInputVisualPinCount(node)).ToList()
            : Enumerable.Range(0, node.OutputPins).ToList();
        if (visiblePins.Count == 0 || visiblePins.Count >= allPins.Count)
        {
            return;
        }

        foreach (var pin in allPins.Where(pin => !visiblePins.Contains(pin)))
        {
            var anchorPin = AnchorPinForHiddenPin(visiblePins, pin);
            var row = PinIndexOf(visiblePins, anchorPin);
            if (row < 0)
            {
                continue;
            }

            var pinInfo = new CanvasPinInfo
            {
                Kind = input ? PinNodeInput : PinNodeOutput,
                Mode = node.Mode,
                Node = node,
                Pin = pin,
                Point = new Point(
                    input ? VstCardInputPinX(node.X) : VstCardOutputPinX(node.X, VstNodeWidth),
                    VstPluginCardPinY(node.Y, row)),
                Label = $"{node.DisplayName} {(input ? "in" : "out")} {(input ? NodeInputPinLabel(node, pin) : NodeOutputPinLabel(node, pin))}"
            };
            _pinPositions[PinPositionKey(pinInfo)] = pinInfo.Point;
        }
    }

    private void DrawHiddenNodePinSummary(PluginNodeSnapshot node, IReadOnlyList<int> visibleInputPins, IReadOnlyList<int> visibleOutputPins, double nodeHeight)
    {
        var hiddenInputPins = HiddenConnectedNodePins(node, visibleInputPins, input: true);
        var hiddenOutputPins = HiddenConnectedNodePins(node, visibleOutputPins, input: false);
        if (hiddenInputPins.Count == 0 && hiddenOutputPins.Count == 0)
        {
            return;
        }

        var text = string.Join("  ", new[]
        {
            hiddenInputPins.Count > 0 ? $"I: {FormatNodePins(node, hiddenInputPins, input: true)}" : string.Empty,
            hiddenOutputPins.Count > 0 ? $"O: {FormatNodePins(node, hiddenOutputPins, input: false)}" : string.Empty
        }.Where(static part => part.Length > 0));
        var summary = new TextBlock
        {
            Text = text,
            FontSize = 9,
            FontWeight = FontWeights.Bold,
            Foreground = (Brush)FindResource("DangerBrush"),
            MaxWidth = VstNodeWidth - 16,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false
        };

        Canvas.SetLeft(summary, node.X + 8);
        Canvas.SetTop(summary, node.Y + nodeHeight - 17 + VstPluginCardVerticalTrim);
        RoutingCanvas.Children.Add(summary);
        if (_nodeVisualElements.TryGetValue(node.Slot, out var elements))
        {
            elements.Add(summary);
        }
    }

    private List<int> HiddenConnectedNodePins(PluginNodeSnapshot node, IReadOnlyList<int> visiblePins, bool input)
    {
        var allPins = input
            ? Enumerable.Range(0, NodeInputVisualPinCount(node))
            : Enumerable.Range(0, node.OutputPins);
        return allPins
            .Where(pin => !visiblePins.Contains(pin))
            .Where(pin => _settings.CanvasConnections.Any(connection =>
                input
                    ? connection.ToKind == PinNodeInput && connection.ToSlot == node.Slot && connection.ToPin == pin
                    : connection.FromKind == PinNodeOutput && connection.FromSlot == node.Slot && connection.FromPin == pin))
            .ToList();
    }

    private static string FormatNodePins(PluginNodeSnapshot node, IEnumerable<int> pins, bool input)
    {
        return string.Join(", ", pins.Select(pin => input ? NodeInputPinLabel(node, pin) : NodeOutputPinLabel(node, pin)));
    }

    private static bool IsSidechainVisualInputPin(PluginNodeSnapshot node, int visualPin)
    {
        return node.SidechainInputPins > 0 && visualPin >= 0 && visualPin < node.SidechainInputPins;
    }

    private static string NodeInputPinLabel(PluginNodeSnapshot node, int visualPin)
    {
        if (IsSidechainVisualInputPin(node, visualPin))
        {
            return visualPin switch
            {
                0 => "SL",
                1 => "SR",
                _ => $"S{visualPin + 1}"
            };
        }

        var mainPin = Math.Max(0, visualPin - node.SidechainInputPins);
        return NodeStereoOrNumberLabel(mainPin, node.MainInputPins, node.MainInputLayoutId);
    }

    private static string NodeOutputPinLabel(PluginNodeSnapshot node, int pin)
    {
        return NodeStereoOrNumberLabel(pin, node.OutputPins, node.OutputLayoutId);
    }

    private static string NodeStereoOrNumberLabel(int pin, int count, int layoutId = -1)
    {
        if (layoutId == 4 && count == 8)
        {
            return pin switch
            {
                0 => "L",
                1 => "R",
                2 => "C",
                3 => "Sl",
                4 => "Sr",
                5 => "Lsr",
                6 => "Rsr",
                7 => "LFE",
                _ => $"{pin + 1}"
            };
        }

        if (layoutId == 7 && count == 8)
        {
            return pin switch
            {
                0 => "L",
                1 => "R",
                2 => "C",
                3 => "Ls",
                4 => "Rs",
                5 => "Lc",
                6 => "Rc",
                7 => "LFE",
                _ => $"{pin + 1}"
            };
        }

        if (layoutId == 5 && count == 12)
        {
            return pin switch
            {
                0 => "L",
                1 => "R",
                2 => "C",
                3 => "Sl",
                4 => "Sr",
                5 => "Lsr",
                6 => "Rsr",
                7 => "LFE",
                8 => "TFL",
                9 => "TFR",
                10 => "TRL",
                11 => "TRR",
                _ => $"{pin + 1}"
            };
        }

        if (layoutId >= 1000)
        {
            return $"{pin + 1}";
        }

        return count switch
        {
            2 => pin == 0 ? "L" : "R",
            4 => pin switch
            {
                0 => "L",
                1 => "R",
                2 => "Ls",
                3 => "Rs",
                _ => $"{pin + 1}"
            },
            6 => pin switch
            {
                0 => "L",
                1 => "R",
                2 => "C",
                3 => "LFE",
                4 => "Ls",
                5 => "Rs",
                _ => $"{pin + 1}"
            },
            8 => pin switch
            {
                0 => "L",
                1 => "R",
                2 => "C",
                3 => "LFE",
                4 => "SL",
                5 => "SR",
                6 => "RL",
                7 => "RR",
                _ => $"{pin + 1}"
            },
            _ => $"{pin + 1}"
        };
    }

    private static int NativeInputPinForVisualPin(PluginNodeSnapshot node, int visualPin)
    {
        if (visualPin < 0)
        {
            return -1;
        }

        if (IsSidechainVisualInputPin(node, visualPin))
        {
            var nativePin = node.MainInputPins + visualPin;
            return nativePin < node.InputPins ? nativePin : -1;
        }

        var mainPin = visualPin - node.SidechainInputPins;
        return mainPin >= 0 && mainPin < node.MainInputPins ? mainPin : -1;
    }

    private void AttachPinHandlers(Ellipse pin)
    {
        pin.MouseLeftButtonDown += CanvasPin_MouseLeftButtonDown;
        pin.MouseLeftButtonUp += CanvasPin_MouseLeftButtonUp;
    }

    private void CanvasPin_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CanvasPinInfo pinInfo })
        {
            return;
        }

        _lastCanvasClick = pinInfo.Point;
        if (!CanStartWire(pinInfo))
        {
            return;
        }

        if (IsInputPatchBypassChannel(pinInfo.Mode, pinInfo.Channel, out var explanation))
        {
            AppendLog(explanation);
            e.Handled = true;
            return;
        }

        _wireDragStart = pinInfo;
        UpdateWirePreview(pinInfo.Point);
        e.Handled = true;
    }

    private void CanvasPin_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_wireDragStart is null || sender is not FrameworkElement { Tag: CanvasPinInfo pinInfo })
        {
            return;
        }

        CompleteWireDrag(pinInfo);
        e.Handled = true;
    }

    private static bool CanStartWire(CanvasPinInfo pin)
    {
        return pin.Kind is PinEndpointSource or PinNodeOutput or PinGroupOutput;
    }

    private static bool CanCompleteWire(CanvasPinInfo from, CanvasPinInfo to)
    {
        if (to.Kind == PinGroupInput)
        {
            return from.Kind is PinEndpointSource or PinNodeOutput or PinGroupOutput &&
                   (from.Group is null || to.Group is null || from.Group.Id != to.Group.Id);
        }

        if (from.Kind == PinGroupOutput)
        {
            return to.Kind is PinEndpointDestination or PinNodeInput;
        }

        if (from.Kind == PinEndpointSource && to.Kind == PinNodeInput)
        {
            return true;
        }

        if (from.Kind == PinEndpointSource && to.Kind == PinEndpointDestination)
        {
            return from.Mode == to.Mode ||
                   (from.Mode == CallbackMode.Input && to.Mode == CallbackMode.Output);
        }

        if (from.Kind == PinNodeOutput && to.Kind == PinEndpointDestination)
        {
            return true;
        }

        return from.Kind == PinNodeOutput &&
               to.Kind == PinNodeInput &&
               from.Node is not null &&
               to.Node is not null &&
               from.Node.Slot != to.Node.Slot;
    }

    private void CompleteWireDrag(CanvasPinInfo target)
    {
        var source = _wireDragStart;
        ClearWirePreview();
        ConnectCanvasPins(source, target);
    }

    private void ConnectCanvasPins(CanvasPinInfo? source, CanvasPinInfo target)
    {
        if (source is null || PinPositionKey(source) == PinPositionKey(target))
        {
            return;
        }

        if (IsInputPatchBypassChannel(source.Mode, source.Channel, out var sourceExplanation))
        {
            AppendLog(sourceExplanation);
            return;
        }

        if (IsInputPatchBypassChannel(target.Mode, target.Channel, out var targetExplanation))
        {
            AppendLog(targetExplanation);
            return;
        }

        if (!CanCompleteWire(source, target))
        {
            AppendLog("Drag from a channel output or VST output, then drop on a VST input or destination channel.");
            return;
        }

        if (source.Kind == PinEndpointSource && target.Kind == PinEndpointDestination)
        {
            ToggleEndpointToEndpointConnection(source, target);
            return;
        }

        if (source.Kind == PinEndpointSource && target.Kind == PinNodeInput)
        {
            ToggleEndpointToNodeConnection(source, target);
            return;
        }

        if (((source.Kind is PinEndpointSource or PinNodeOutput or PinGroupOutput) && target.Kind == PinGroupInput) ||
            (source.Kind == PinGroupOutput && target.Kind is PinEndpointDestination or PinNodeInput))
        {
            ToggleGroupEdgeConnection(source, target);
            return;
        }

        if (source.Kind == PinNodeOutput && target.Kind == PinEndpointDestination)
        {
            var existing = source.Node is null
                ? null
                : FindNodeToEndpointConnection(source.Node.Slot, source.Pin, target.Mode, target.Channel);
            if (existing is null && !CanConnectNodeOutputToEndpoint(source, target))
            {
                AppendLog("Return VST output to a writable destination in the same VoiceMeeter callback section.");
                return;
            }

            ToggleNodeToEndpointConnection(source, target);
            return;
        }

        ToggleNodeToNodeConnection(source, target);
    }

    private void ToggleGroupEdgeConnection(CanvasPinInfo source, CanvasPinInfo target)
    {
        var connection = CreateGroupEdgeConnection(source, target);
        if (connection is null)
        {
            AppendLog("Group cables must connect a channel or VST output to a group input, or a group output to a channel or VST input.");
            return;
        }

        var existing = FindGroupEdgeConnection(connection);
        if (existing is null)
        {
            _settings.CanvasConnections.Add(connection);
            SetGroupEdgeConnectionActive(connection, active: true);
            AppendLog($"Connected {CanvasConnectionLabel(connection)}.");
        }
        else
        {
            SetGroupEdgeConnectionActive(existing, active: false);
            _settings.CanvasConnections.Remove(existing);
            AppendLog($"Disconnected {CanvasConnectionLabel(existing)}.");
        }

        RefreshEngineCallbackMode();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private CanvasConnectionSnapshot? CreateGroupEdgeConnection(CanvasPinInfo source, CanvasPinInfo target)
    {
        if (source.Kind == PinEndpointSource && target.Kind == PinGroupInput && target.Group is not null)
        {
            return new CanvasConnectionSnapshot
            {
                Kind = ConnectionEndpointToGroupInput,
                FromKind = PinEndpointSource,
                FromMode = source.Mode,
                FromChannel = source.Channel,
                FromPin = source.Pin,
                ToKind = PinGroupInput,
                ToGroupId = target.Group.Id,
                ToMode = target.Group.Mode,
                ToPin = target.Pin,
                From = EndpointSourceKey(source.Mode, source.Channel),
                To = GroupInputKey(target.Group.Id, target.Pin)
            };
        }

        if (source.Kind == PinNodeOutput && source.Node is not null && target.Kind == PinGroupInput && target.Group is not null)
        {
            return new CanvasConnectionSnapshot
            {
                Kind = ConnectionNodeToGroupInput,
                FromKind = PinNodeOutput,
                FromMode = source.Node.Mode,
                FromSlot = source.Node.Slot,
                FromPin = source.Pin,
                ToKind = PinGroupInput,
                ToGroupId = target.Group.Id,
                ToMode = target.Group.Mode,
                ToPin = target.Pin,
                From = NodeOutputKey(source.Node.Slot, source.Pin),
                To = GroupInputKey(target.Group.Id, target.Pin)
            };
        }

        if (source.Kind == PinGroupOutput && source.Group is not null && target.Kind == PinEndpointDestination)
        {
            return new CanvasConnectionSnapshot
            {
                Kind = ConnectionGroupOutputToEndpoint,
                FromKind = PinGroupOutput,
                FromGroupId = source.Group.Id,
                FromMode = source.Group.Mode,
                FromPin = source.Pin,
                ToKind = PinEndpointDestination,
                ToMode = target.Mode,
                ToChannel = target.Channel,
                ToPin = target.Pin,
                From = GroupOutputKey(source.Group.Id, source.Pin),
                To = EndpointDestinationKey(target.Mode, target.Channel)
            };
        }

        if (source.Kind == PinGroupOutput && source.Group is not null && target.Kind == PinNodeInput && target.Node is not null)
        {
            return new CanvasConnectionSnapshot
            {
                Kind = ConnectionGroupOutputToNode,
                FromKind = PinGroupOutput,
                FromGroupId = source.Group.Id,
                FromMode = source.Group.Mode,
                FromPin = source.Pin,
                ToKind = PinNodeInput,
                ToMode = target.Node.Mode,
                ToSlot = target.Node.Slot,
                ToPin = target.Pin,
                From = GroupOutputKey(source.Group.Id, source.Pin),
                To = NodeInputKey(target.Node.Slot, target.Pin)
            };
        }

        if (source.Kind == PinGroupOutput && source.Group is not null && target.Kind == PinGroupInput && target.Group is not null && source.Group.Id != target.Group.Id)
        {
            return new CanvasConnectionSnapshot
            {
                Kind = ConnectionGroupOutputToGroupInput,
                FromKind = PinGroupOutput,
                FromGroupId = source.Group.Id,
                FromMode = source.Group.Mode,
                FromPin = source.Pin,
                ToKind = PinGroupInput,
                ToGroupId = target.Group.Id,
                ToMode = target.Group.Mode,
                ToPin = target.Pin,
                From = GroupOutputKey(source.Group.Id, source.Pin),
                To = GroupInputKey(target.Group.Id, target.Pin)
            };
        }

        return null;
    }

    private CanvasConnectionSnapshot? FindGroupEdgeConnection(CanvasConnectionSnapshot connection)
    {
        var key = CanvasConnectionKey(connection);
        return _settings.CanvasConnections.FirstOrDefault(candidate => CanvasConnectionKey(candidate) == key);
    }

    private void SetGroupEdgeConnectionActive(CanvasConnectionSnapshot connection, bool active)
    {
        foreach (var route in EffectiveGroupRoutesForConnection(connection))
        {
            SetEffectiveGroupRouteActive(route, active);
        }
    }

    private void ReconcileGroupExternalRoutes(PluginGroupSnapshot group, IReadOnlyCollection<EffectiveGroupRoute> previousRoutes)
    {
        var previous = previousRoutes.ToHashSet();
        var current = EffectiveGroupExternalRoutes(group).ToHashSet();

        foreach (var route in previous.Except(current))
        {
            SetEffectiveGroupRouteActive(route, active: false);
        }

        foreach (var route in current.Except(previous))
        {
            SetEffectiveGroupRouteActive(route, active: true);
        }
    }

    private void ApplyAllGroupExternalRoutes(bool active)
    {
        foreach (var route in _settings.CanvasConnections
                     .Where(IsExternalGroupConnection)
                     .SelectMany(EffectiveGroupRoutesForConnection)
                     .Distinct())
        {
            SetEffectiveGroupRouteActive(route, active);
        }
    }

    private IEnumerable<EffectiveGroupRoute> EffectiveGroupExternalRoutes(PluginGroupSnapshot group)
    {
        return _settings.CanvasConnections
            .Where(connection => IsExternalGroupConnection(connection) &&
                                 (connection.FromGroupId == group.Id || connection.ToGroupId == group.Id))
            .SelectMany(EffectiveGroupRoutesForConnection);
    }

    private static bool IsExternalGroupConnection(CanvasConnectionSnapshot connection)
    {
        return connection.Kind is ConnectionEndpointToGroupInput
            or ConnectionGroupOutputToEndpoint
            or ConnectionNodeToGroupInput
            or ConnectionGroupOutputToNode
            or ConnectionGroupOutputToGroupInput;
    }

    private IEnumerable<EffectiveGroupRoute> EffectiveGroupRoutesForConnection(CanvasConnectionSnapshot connection)
    {
        switch (connection.Kind)
        {
            case ConnectionEndpointToGroupInput:
                if (GroupById(connection.ToGroupId) is { } inputGroup &&
                    FindGroupInputMapping(inputGroup, connection.ToPin) is { } inputMapping &&
                    _settings.PluginNodes.Any(node => node.Slot == inputMapping.ToSlot) &&
                    connection.FromChannel >= 0)
                {
                    yield return new EffectiveGroupRoute("input", connection.FromChannel, -1, -1, -1, inputMapping.ToSlot, inputMapping.ToPin);
                }
                break;

            case ConnectionGroupOutputToEndpoint:
                if (GroupById(connection.FromGroupId) is { } outputGroup &&
                    FindGroupOutputMapping(outputGroup, connection.FromPin) is { } outputMapping &&
                    _settings.PluginNodes.Any(node => node.Slot == outputMapping.FromSlot) &&
                    connection.ToChannel >= 0)
                {
                    yield return new EffectiveGroupRoute("output", -1, connection.ToChannel, outputMapping.FromSlot, outputMapping.FromPin, -1, -1);
                }
                break;

            case ConnectionNodeToGroupInput:
                if (GroupById(connection.ToGroupId) is { } nodeInputGroup &&
                    FindGroupInputMapping(nodeInputGroup, connection.ToPin) is { } nodeInputMapping &&
                    _settings.PluginNodes.Any(node => node.Slot == connection.FromSlot) &&
                    _settings.PluginNodes.Any(node => node.Slot == nodeInputMapping.ToSlot))
                {
                    yield return new EffectiveGroupRoute("module", -1, -1, connection.FromSlot, connection.FromPin, nodeInputMapping.ToSlot, nodeInputMapping.ToPin);
                }
                break;

            case ConnectionGroupOutputToNode:
                if (GroupById(connection.FromGroupId) is { } nodeOutputGroup &&
                    FindGroupOutputMapping(nodeOutputGroup, connection.FromPin) is { } nodeOutputMapping &&
                    _settings.PluginNodes.Any(node => node.Slot == nodeOutputMapping.FromSlot) &&
                    _settings.PluginNodes.Any(node => node.Slot == connection.ToSlot))
                {
                    yield return new EffectiveGroupRoute("module", -1, -1, nodeOutputMapping.FromSlot, nodeOutputMapping.FromPin, connection.ToSlot, connection.ToPin);
                }
                break;

            case ConnectionGroupOutputToGroupInput:
                if (GroupById(connection.FromGroupId) is { } sourceGroup &&
                    GroupById(connection.ToGroupId) is { } targetGroup &&
                    FindGroupOutputMapping(sourceGroup, connection.FromPin) is { } sourceMapping &&
                    FindGroupInputMapping(targetGroup, connection.ToPin) is { } targetMapping &&
                    _settings.PluginNodes.Any(node => node.Slot == sourceMapping.FromSlot) &&
                    _settings.PluginNodes.Any(node => node.Slot == targetMapping.ToSlot))
                {
                    yield return new EffectiveGroupRoute("module", -1, -1, sourceMapping.FromSlot, sourceMapping.FromPin, targetMapping.ToSlot, targetMapping.ToPin);
                }
                break;
        }
    }

    private PluginGroupSnapshot? GroupById(string id)
    {
        return string.IsNullOrWhiteSpace(id)
            ? null
            : _settings.PluginGroups.FirstOrDefault(group => group.Id == id);
    }

    private void SetEffectiveGroupRouteActive(EffectiveGroupRoute route, bool active)
    {
        switch (route.Kind)
        {
            case "input":
                SetPluginInputRouteActive(route.DestinationSlot, route.SourceChannel, route.DestinationPin, active);
                break;
            case "output":
                SetPluginOutputRouteActive(route.SourceSlot, route.SourcePin, route.DestinationChannel, active);
                break;
            case "module":
                SetPluginModuleRouteActive(route.SourceSlot, route.SourcePin, route.DestinationSlot, route.DestinationPin, active);
                break;
        }
    }

    private void SetPluginInputRouteActive(int slot, int sourceChannel, int visualPin, bool active)
    {
        if (_settings.PluginNodes.FirstOrDefault(node => node.Slot == slot) is not { } node)
        {
            return;
        }

        var nativePin = NativeInputPinForVisualPin(node, visualPin);
        if (nativePin < 0)
        {
            return;
        }

        var result = _engine.TogglePluginInputRoute(slot, sourceChannel, nativePin);
        if (result != active)
        {
            _engine.TogglePluginInputRoute(slot, sourceChannel, nativePin);
        }
    }

    private void SetPluginOutputRouteActive(int slot, int outputPin, int destinationChannel, bool active)
    {
        if (_settings.PluginNodes.All(node => node.Slot != slot) || outputPin < 0 || destinationChannel < 0)
        {
            return;
        }

        var result = _engine.TogglePluginOutputRoute(slot, outputPin, destinationChannel);
        if (result != active)
        {
            _engine.TogglePluginOutputRoute(slot, outputPin, destinationChannel);
        }
    }

    private void SetPluginModuleRouteActive(int sourceSlot, int sourcePin, int destinationSlot, int destinationVisualPin, bool active)
    {
        if (_settings.PluginNodes.All(node => node.Slot != sourceSlot) ||
            _settings.PluginNodes.FirstOrDefault(node => node.Slot == destinationSlot) is not { } destinationNode)
        {
            return;
        }

        var nativePin = NativeInputPinForVisualPin(destinationNode, destinationVisualPin);
        if (nativePin < 0)
        {
            return;
        }

        var result = _engine.TogglePluginModuleRoute(sourceSlot, sourcePin, destinationSlot, nativePin);
        if (result != active)
        {
            _engine.TogglePluginModuleRoute(sourceSlot, sourcePin, destinationSlot, nativePin);
        }
    }
    private void ToggleEndpointToEndpointConnection(CanvasPinInfo source, CanvasPinInfo target)
    {
        var routeMode = EndpointToEndpointRouteMode(source.Mode, target.Mode);
        if (routeMode == CallbackMode.None || (!_advancedModeActive && routeMode == CallbackMode.Main))
        {
            AppendLog("Direct VST canvas passthrough must stay inside one section, or use Main input-to-output routing.");
            return;
        }

        var existing = FindEndpointToEndpointConnection(source.Mode, target.Mode, source.Channel, target.Channel);
        if (existing is null)
        {
            _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
            {
                Kind = ConnectionEndpointToEndpoint,
                FromKind = PinEndpointSource,
                FromMode = source.Mode,
                FromChannel = source.Channel,
                FromPin = source.Pin,
                ToKind = PinEndpointDestination,
                ToMode = target.Mode,
                ToChannel = target.Channel,
                ToPin = target.Pin,
                From = EndpointSourceKey(source.Mode, source.Channel),
                To = EndpointDestinationKey(target.Mode, target.Channel)
            });
            AppendLog(routeMode == CallbackMode.Main
                ? $"Connected main callback route {source.Label} -> {target.Label}."
                : $"Connected passthrough {source.Label} -> {target.Label}.");
        }
        else
        {
            _settings.CanvasConnections.Remove(existing);
            AppendLog($"Disconnected passthrough {source.Label} -> {target.Label}.");
        }

        RefreshEngineCallbackMode();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private void ToggleEndpointToNodeConnection(CanvasPinInfo source, CanvasPinInfo target)
    {
        if (target.Node is null)
        {
            return;
        }

        var existing = FindEndpointToNodeConnection(source.Mode, source.Channel, target.Node.Slot, target.Pin);
        var nativePin = NativeInputPinForVisualPin(target.Node, target.Pin);
        if (nativePin < 0)
        {
            AppendLog("Input pin is outside the current VST layout.");
            return;
        }

        var active = _engine.TogglePluginInputRoute(target.Node.Slot, source.Channel, nativePin);
        if (active)
        {
            if (existing is null)
            {
                _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
                {
                    Kind = ConnectionEndpointToNode,
                    FromKind = PinEndpointSource,
                    FromMode = source.Mode,
                    FromChannel = source.Channel,
                    FromPin = source.Pin,
                    ToKind = PinNodeInput,
                    ToMode = target.Node.Mode,
                    ToSlot = target.Node.Slot,
                    ToPin = target.Pin,
                    From = EndpointSourceKey(source.Mode, source.Channel),
                    To = NodeInputKey(target.Node.Slot, target.Pin)
                });
                AppendLog($"Connected {source.Label} -> {target.Node.Name} input {target.Pin + 1}.");
            }
        }
        else if (existing is not null)
        {
            _settings.CanvasConnections.Remove(existing);
            AppendLog($"Disconnected {source.Label} -> {target.Node.Name} input {target.Pin + 1}.");
        }
        else
        {
            AppendLog("Input route could not be created.");
        }

        RefreshEngineCallbackMode();

        RebuildRoutingCanvas();
        QueueSave();
    }

    private void ToggleNodeToEndpointConnection(CanvasPinInfo source, CanvasPinInfo target)
    {
        if (source.Node is null)
        {
            return;
        }

        var existing = FindNodeToEndpointConnection(source.Node.Slot, source.Pin, target.Mode, target.Channel);
        var active = _engine.TogglePluginOutputRoute(source.Node.Slot, source.Pin, target.Channel);
        if (active)
        {
            if (existing is null)
            {
                _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
                {
                    Kind = ConnectionNodeToEndpoint,
                    FromKind = PinNodeOutput,
                    FromMode = source.Node.Mode,
                    FromSlot = source.Node.Slot,
                    FromPin = source.Pin,
                    ToKind = PinEndpointDestination,
                    ToMode = target.Mode,
                    ToChannel = target.Channel,
                    ToPin = target.Pin,
                    From = NodeOutputKey(source.Node.Slot, source.Pin),
                    To = EndpointDestinationKey(target.Mode, target.Channel)
                });
                AppendLog($"Connected {source.Node.Name} output {source.Pin + 1} -> {target.Label}.");
            }
        }
        else if (existing is not null)
        {
            _settings.CanvasConnections.Remove(existing);
            AppendLog($"Disconnected {source.Node.Name} output {source.Pin + 1} -> {target.Label}.");
        }
        else
        {
            AppendLog("Output route could not be created.");
        }

        RefreshEngineCallbackMode();

        RebuildRoutingCanvas();
        QueueSave();
    }

    private void ToggleNodeToNodeConnection(CanvasPinInfo source, CanvasPinInfo target)
    {
        if (source.Node is null || target.Node is null)
        {
            return;
        }

        var existing = FindNodeToNodeConnection(source.Node.Slot, source.Pin, target.Node.Slot, target.Pin);
        var nativeDestinationPin = NativeInputPinForVisualPin(target.Node, target.Pin);
        if (nativeDestinationPin < 0)
        {
            AppendLog("Input pin is outside the current VST layout.");
            return;
        }

        var active = _engine.TogglePluginModuleRoute(source.Node.Slot, source.Pin, target.Node.Slot, nativeDestinationPin);
        if (active)
        {
            if (existing is null)
            {
                _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
                {
                    Kind = ConnectionNodeToNode,
                    FromKind = PinNodeOutput,
                    FromMode = source.Node.Mode,
                    FromSlot = source.Node.Slot,
                    FromPin = source.Pin,
                    ToKind = PinNodeInput,
                    ToMode = target.Node.Mode,
                    ToSlot = target.Node.Slot,
                    ToPin = target.Pin,
                    From = NodeOutputKey(source.Node.Slot, source.Pin),
                    To = NodeInputKey(target.Node.Slot, target.Pin)
                });
                AppendLog($"Connected {source.Node.Name} output {source.Pin + 1} -> {target.Node.Name} input {target.Pin + 1}.");
            }
        }
        else if (existing is not null)
        {
            _settings.CanvasConnections.Remove(existing);
            AppendLog($"Disconnected {source.Node.Name} output {source.Pin + 1} -> {target.Node.Name} input {target.Pin + 1}.");
        }
        else
        {
            AppendLog("Module routes must run from an earlier VST node into a later VST node.");
        }

        RefreshEngineCallbackMode();

        RebuildRoutingCanvas();
        QueueSave();
    }

    private CanvasConnectionSnapshot? FindEndpointToNodeConnection(CallbackMode mode, int channel, int slot, int pin)
    {
        return _settings.CanvasConnections.FirstOrDefault(connection =>
            connection.Kind == ConnectionEndpointToNode &&
            connection.FromMode == mode &&
            connection.FromChannel == channel &&
            connection.ToSlot == slot &&
            connection.ToPin == pin);
    }

    private CanvasConnectionSnapshot? FindNodeToEndpointConnection(int slot, int pin, CallbackMode mode, int channel)
    {
        return _settings.CanvasConnections.FirstOrDefault(connection =>
            connection.Kind == ConnectionNodeToEndpoint &&
            connection.FromSlot == slot &&
            connection.FromPin == pin &&
            connection.ToMode == mode &&
            connection.ToChannel == channel);
    }

    private CanvasConnectionSnapshot? FindNodeToNodeConnection(int sourceSlot, int sourcePin, int destinationSlot, int destinationPin)
    {
        return _settings.CanvasConnections.FirstOrDefault(connection =>
            connection.Kind == ConnectionNodeToNode &&
            connection.FromSlot == sourceSlot &&
            connection.FromPin == sourcePin &&
            connection.ToSlot == destinationSlot &&
            connection.ToPin == destinationPin);
    }

    private CanvasConnectionSnapshot? FindEndpointToEndpointConnection(
        CallbackMode sourceMode,
        CallbackMode destinationMode,
        int sourceChannel,
        int destinationChannel)
    {
        return _settings.CanvasConnections.FirstOrDefault(connection =>
            connection.Kind == ConnectionEndpointToEndpoint &&
            connection.FromMode == sourceMode &&
            connection.FromChannel == sourceChannel &&
            connection.ToMode == destinationMode &&
            connection.ToChannel == destinationChannel);
    }

    private static CallbackMode EndpointToEndpointRouteMode(CallbackMode sourceMode, CallbackMode destinationMode)
    {
        if (sourceMode == destinationMode)
        {
            return sourceMode;
        }

        return sourceMode == CallbackMode.Input && destinationMode == CallbackMode.Output
            ? CallbackMode.Main
            : CallbackMode.None;
    }

    private bool CanConnectNodeOutputToEndpoint(CanvasPinInfo source, CanvasPinInfo target)
    {
        if (source.Node is null)
        {
            return false;
        }

        if (source.Node.Mode == CallbackMode.Main || _selectedMode == CallbackMode.Main)
        {
            return true;
        }

        if (target.Mode != source.Node.Mode)
        {
            return false;
        }

        var destinationEndpoint = EndpointForChannel(target.Mode, target.Channel);
        return destinationEndpoint is not null;
    }

    private string? SourceHueKeyForNode(int slot, HashSet<string> visitedSlots)
    {
        return FindNodeRouteHue(slot, visitedSlots);
    }

    private HashSet<string> SourceEndpointKeysForNode(int slot, HashSet<int> visitedSlots)
    {
        if (!visitedSlots.Add(slot))
        {
            return [];
        }

        var keys = new HashSet<string>();
        var targetNode = _settings.PluginNodes.FirstOrDefault(node => node.Slot == slot);
        foreach (var connection in _settings.CanvasConnections)
        {
            if (connection.Kind == ConnectionEndpointToNode && connection.ToSlot == slot)
            {
                if (IsInputPatchBypassChannel(connection.FromMode, connection.FromChannel, out _))
                {
                    continue;
                }

                if (targetNode is not null && IsSidechainVisualInputPin(targetNode, connection.ToPin))
                {
                    continue;
                }

                var endpoint = EndpointForChannel(connection.FromMode, connection.FromChannel);
                if (endpoint is not null)
                {
                    keys.Add(endpoint.Key(connection.FromMode));
                }
            }
            else if (connection.Kind == ConnectionNodeToNode && connection.ToSlot == slot)
            {
                if (targetNode is not null && IsSidechainVisualInputPin(targetNode, connection.ToPin))
                {
                    continue;
                }

                keys.UnionWith(SourceEndpointKeysForNode(connection.FromSlot, visitedSlots));
            }
            else if (connection.Kind == ConnectionGroupOutputToNode && connection.ToSlot == slot)
            {
                if (targetNode is not null && IsSidechainVisualInputPin(targetNode, connection.ToPin))
                {
                    continue;
                }

                keys.UnionWith(SourceEndpointKeysForGroupOutput(connection.FromGroupId, connection.FromPin, visitedSlots));
            }
        }

        return keys;
    }

    private HashSet<string> SourceEndpointKeysForGroupOutput(string groupId, int groupPin, HashSet<int> visitedSlots)
    {
        if (GroupById(groupId) is not { } group || FindGroupOutputMapping(group, groupPin) is not { } mapping)
        {
            return [];
        }

        return SourceEndpointKeysForNode(mapping.FromSlot, visitedSlots);
    }
    private HashSet<(CallbackMode Mode, int Channel)> SourceChannelsForNode(int slot, HashSet<int> visitedSlots)
    {
        if (!visitedSlots.Add(slot))
        {
            return [];
        }

        var channels = new HashSet<(CallbackMode Mode, int Channel)>();
        var targetNode = _settings.PluginNodes.FirstOrDefault(node => node.Slot == slot);
        foreach (var connection in _settings.CanvasConnections)
        {
            if (connection.Kind == ConnectionEndpointToNode && connection.ToSlot == slot)
            {
                if (targetNode is not null && IsSidechainVisualInputPin(targetNode, connection.ToPin))
                {
                    continue;
                }

                if (connection.FromChannel >= 0)
                {
                    channels.Add((connection.FromMode, connection.FromChannel));
                }
            }
            else if (connection.Kind == ConnectionNodeToNode && connection.ToSlot == slot)
            {
                if (targetNode is not null && IsSidechainVisualInputPin(targetNode, connection.ToPin))
                {
                    continue;
                }

                channels.UnionWith(SourceChannelsForNode(connection.FromSlot, visitedSlots));
            }
            else if (connection.Kind == ConnectionGroupOutputToNode && connection.ToSlot == slot)
            {
                if (targetNode is not null && IsSidechainVisualInputPin(targetNode, connection.ToPin))
                {
                    continue;
                }

                channels.UnionWith(SourceChannelsForGroupOutput(connection.FromGroupId, connection.FromPin, visitedSlots));
            }
        }

        return channels;
    }

    private HashSet<(CallbackMode Mode, int Channel)> SourceChannelsForGroupOutput(string groupId, int groupPin, HashSet<int> visitedSlots)
    {
        if (GroupById(groupId) is not { } group || FindGroupOutputMapping(group, groupPin) is not { } mapping)
        {
            return [];
        }

        return SourceChannelsForNode(mapping.FromSlot, visitedSlots);
    }
    private IEnumerable<VstGraphChannelRoute> AllVstGraphChannelRoutes()
    {
        var seen = new HashSet<string>();
        foreach (var connection in _settings.CanvasConnections)
        {
            IEnumerable<(CallbackMode Mode, int Channel)> sources;
            var destinationChannel = connection.ToChannel;
            if (connection.Kind == ConnectionNodeToEndpoint &&
                connection.ToMode == CallbackMode.Output &&
                connection.ToChannel >= 0)
            {
                sources = SourceChannelsForNode(connection.FromSlot, []);
            }
            else if (connection.Kind == ConnectionGroupOutputToEndpoint &&
                     connection.ToMode == CallbackMode.Output &&
                     connection.ToChannel >= 0)
            {
                sources = SourceChannelsForGroupOutput(connection.FromGroupId, connection.FromPin, []);
            }
            else
            {
                continue;
            }

            foreach (var source in sources)
            {
                if (source.Mode != CallbackMode.Input || source.Channel < 0)
                {
                    continue;
                }

                var key = $"{source.Channel}|{destinationChannel}";
                if (seen.Add(key))
                {
                    yield return new VstGraphChannelRoute(source.Channel, destinationChannel);
                }
            }
        }
    }

    private static double VstNodeHeight(PluginNodeSnapshot node)
    {
        var pinRows = Math.Max(VisibleNodeInputPinIds(node).Count(), VisibleNodeOutputPinIds(node).Count());
        return VstPluginCardHeightForPinCount(Math.Max(1, pinRows));
    }

    private bool HasVstGraphRoute(int sourceChannel, int destinationChannel)
    {
        return AllVstGraphChannelRoutes().Any(route =>
            route.SourceChannel == sourceChannel &&
            route.DestinationChannel == destinationChannel);
    }

    private IEnumerable<(int SourceOffset, int BusIndex, int DestinationOffset)> VstGraphRoutesForEndpoint(IoEndpoint endpoint)
    {
        var buses = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind);
        foreach (var route in AllVstGraphChannelRoutes())
        {
            if (route.SourceChannel < endpoint.Range.Start || route.SourceChannel > endpoint.Range.End)
            {
                continue;
            }

            for (var busIndex = 0; busIndex < buses.Count; busIndex++)
            {
                var bus = buses[busIndex];
                if (route.DestinationChannel < bus.Range.Start || route.DestinationChannel > bus.Range.End)
                {
                    continue;
                }

                yield return (
                    route.SourceChannel - endpoint.Range.Start,
                    busIndex,
                    route.DestinationChannel - bus.Range.Start);
                break;
            }
        }
    }

    private IoEndpoint? EndpointForChannel(CallbackMode mode, int channel)
    {
        return VoicemeeterIoLayout
            .GetEndpoints(mode, _kind)
            .FirstOrDefault(endpoint => channel >= endpoint.Range.Start && channel <= endpoint.Range.End);
    }

    private IoEndpoint? EndpointForKey(string? key)
    {
        if (string.IsNullOrEmpty(key))
        {
            return null;
        }

        foreach (var mode in new[] { CallbackMode.Input, CallbackMode.Output })
        {
            var endpoint = VoicemeeterIoLayout
                .GetEndpoints(mode, _kind)
                .FirstOrDefault(candidate => candidate.Key(mode) == key);
            if (endpoint is not null)
            {
                return endpoint;
            }
        }

        return null;
    }

    private void DrawDefaultPassthroughConnections()
    {
        var leftMode = CanvasEndpointMode(outputSide: false);
        var rightMode = CanvasEndpointMode(outputSide: true);
        if (leftMode != rightMode)
        {
            return;
        }

        var maxChannel = _kind switch
        {
            VoicemeeterKind.Standard => leftMode == CallbackMode.Output ? 24 : 12,
            VoicemeeterKind.Banana => leftMode == CallbackMode.Output ? 40 : 22,
            _ => leftMode == CallbackMode.Output ? 64 : 34
        };

        for (var channel = 0; channel < maxChannel; channel++)
        {
            if (ChannelHasExplicitGraphConnection(leftMode, channel))
            {
                continue;
            }

            if (!_pinPositions.TryGetValue(EndpointSourceKey(leftMode, channel), out var start) ||
                !_pinPositions.TryGetValue(EndpointDestinationKey(rightMode, channel), out var end))
            {
                continue;
            }

            var path = CreateNormalledWirePath(start, end, HueStrokeBrush(EndpointRouteHueKey(leftMode, channel)));
            _endpointWirePaths[path] = (EndpointSourceKey(leftMode, channel), EndpointDestinationKey(rightMode, channel), null);
            RoutingCanvas.Children.Insert(0, path);
        }
    }

    private bool ChannelHasExplicitGraphConnection(CallbackMode mode, int channel)
    {
        return _settings.CanvasConnections.Any(connection =>
        {
            if (connection.Kind == ConnectionEndpointToNode &&
                connection.FromMode == mode &&
                IsSameStereoPair(connection.FromChannel, channel))
            {
                var node = _settings.PluginNodes.FirstOrDefault(candidate => candidate.Slot == connection.ToSlot);
                return node is null || !IsSidechainVisualInputPin(node, connection.ToPin);
            }

            if (connection.Kind == ConnectionEndpointToGroupInput &&
                connection.FromMode == mode &&
                IsSameStereoPair(connection.FromChannel, channel))
            {
                return true;
            }

            if (connection.Kind == ConnectionEndpointToEndpoint &&
                connection.FromMode == mode &&
                connection.ToMode == mode)
            {
                return IsSameStereoPair(connection.FromChannel, channel) ||
                       IsSameStereoPair(connection.ToChannel, channel);
            }

            return (connection.Kind == ConnectionNodeToEndpoint || connection.Kind == ConnectionGroupOutputToEndpoint) &&
                   connection.ToMode == mode &&
                   IsSameStereoPair(connection.ToChannel, channel);
        });
    }

    private static bool IsSameStereoPair(int firstChannel, int secondChannel)
    {
        return firstChannel >= 0 &&
               secondChannel >= 0 &&
               (firstChannel / 2) == (secondChannel / 2);
    }

    private void DrawCanvasConnections()
    {
        foreach (var connection in _settings.CanvasConnections)
        {
            if (!TryGetConnectionPoints(connection, out var start, out var end))
            {
                continue;
            }

            var key = CanvasConnectionKey(connection);
            var path = CreateWirePath(
                start,
                end,
                preview: false,
                WireStrokeBrush(ConnectionHueKey(connection)),
                selected: key == _selectedCanvasConnectionKey || _boxCableKeys.Contains(key));
            path.Tag = connection;
            path.ToolTip = "Click to select. Press Delete to disconnect.";
            path.MouseLeftButtonDown += CanvasConnection_MouseLeftButtonDown;
            _canvasConnectionPaths[key] = path;
            RoutingCanvas.Children.Insert(0, path);
        }
    }

    private void DrawMirroredChannelRoutes()
    {
        if (!IsInputDirectOutputVstView())
        {
            return;
        }

        foreach (var route in AllDirectRoutes())
        {
            if (!_pinPositions.TryGetValue(EndpointSourceKey(CallbackMode.Input, route.SourceChannel), out var start) ||
                !_pinPositions.TryGetValue(EndpointDestinationKey(CallbackMode.Output, route.DestinationChannel), out var end))
            {
                continue;
            }

            var info = new DirectChannelRouteInfo(route.SourceChannel, route.DestinationChannel, route.Name);
            var key = DirectChannelRouteKey(info.SourceChannel, info.DestinationChannel);
            var path = CreateWirePath(
                start,
                end,
                preview: false,
                WireStrokeBrush(EndpointRouteHueKey(CallbackMode.Input, route.SourceChannel)),
                selected: key == _selectedDirectChannelRouteKey || _boxDirectCableKeys.Contains(key));
            path.Tag = info;
            path.ToolTip = "Shared direct channel route. Click to select. Press Delete to disconnect.";
            path.MouseLeftButtonDown += DirectChannelRoute_MouseLeftButtonDown;
            RoutingCanvas.Children.Insert(0, path);
            var badge = AddWireBadge(RoutingCanvas, start, end, "CH", (Brush)FindResource("VolumeAccentBrush"));
            _endpointWirePaths[path] = (EndpointSourceKey(CallbackMode.Input, route.SourceChannel),
                EndpointDestinationKey(CallbackMode.Output, route.DestinationChannel), badge);
        }
    }

    private void DirectChannelRoute_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: DirectChannelRouteInfo route })
        {
            return;
        }

        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ClearCanvasSelectionState();
        var routeKey = DirectChannelRouteKey(route.SourceChannel, route.DestinationChannel);
        if (!_boxDirectCableKeys.Add(routeKey)) _boxDirectCableKeys.Remove(routeKey);
        _selectedDirectChannelRouteKey = null;
        _selectedCanvasConnectionKey = null;
        _selectedCrossRouteConnectionKey = null;
        _selectedPluginNodeSlot = null;
        _selectedPluginGroupId = null;
        FocusRoutingCanvasForShortcuts();
        RefreshCanvasMultiSelection();
        RebuildVstNodeList();
        e.Handled = true;
    }

    private void CanvasConnection_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: CanvasConnectionSnapshot connection })
        {
            return;
        }

        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ClearCanvasSelectionState();
        var cableKey = CanvasConnectionKey(connection);
        if (!_boxCableKeys.Add(cableKey)) _boxCableKeys.Remove(cableKey);
        _selectedCanvasConnectionKey = null;
        _selectedCrossRouteConnectionKey = null;
        _selectedDirectChannelRouteKey = null;
        _selectedPluginNodeSlot = null;
        _selectedPluginGroupId = null;
        FocusRoutingCanvasForShortcuts();
        RefreshCanvasMultiSelection();
        RebuildVstNodeList();
        e.Handled = true;
    }

    private string? ConnectionHueKey(CanvasConnectionSnapshot connection)
    {
        return connection.Kind switch
        {
            ConnectionEndpointToEndpoint => EndpointRouteHueKey(connection.FromMode, connection.FromChannel),
            ConnectionEndpointToNode => EndpointRouteHueKey(connection.FromMode, connection.FromChannel),
            ConnectionEndpointToGroupInput => EndpointRouteHueKey(connection.FromMode, connection.FromChannel),
            ConnectionNodeToEndpoint or ConnectionNodeToNode or ConnectionNodeToGroupInput => SourceHueKeyForNode(connection.FromSlot, []),
            ConnectionGroupOutputToEndpoint or ConnectionGroupOutputToNode or ConnectionGroupOutputToGroupInput => GroupOutputHueKey(connection.FromGroupId, connection.FromPin),
            _ => null
        };
    }

    private string? GroupOutputHueKey(string groupId, int groupPin)
    {
        if (GroupById(groupId) is not { } group || FindGroupOutputMapping(group, groupPin) is not { } mapping)
        {
            return null;
        }

        return SourceHueKeyForNode(mapping.FromSlot, []);
    }

    private string? PinHueKey(CanvasPinInfo pin)
    {
        return pin.Kind switch
        {
            PinEndpointSource => EndpointRouteHueKey(pin.Mode, pin.Channel),
            PinNodeOutput when pin.Node is not null => SourceHueKeyForNode(pin.Node.Slot, []),
            PinGroupOutput when pin.Group is not null => GroupOutputHueKey(pin.Group.Id, pin.Pin),
            _ => null
        };
    }

    private bool TryGetConnectionPoints(CanvasConnectionSnapshot connection, out Point start, out Point end)
    {
        start = default;
        end = default;

        var fromKey = connection.Kind switch
        {
            ConnectionEndpointToEndpoint => EndpointSourceKey(connection.FromMode, connection.FromChannel),
            ConnectionEndpointToNode => EndpointSourceKey(connection.FromMode, connection.FromChannel),
            ConnectionNodeToEndpoint or ConnectionNodeToNode => NodeOutputKey(connection.FromSlot, connection.FromPin),
            ConnectionEndpointToGroupInput => EndpointSourceKey(connection.FromMode, connection.FromChannel),
            ConnectionNodeToGroupInput => NodeOutputKey(connection.FromSlot, connection.FromPin),
            ConnectionGroupOutputToEndpoint or ConnectionGroupOutputToNode or ConnectionGroupOutputToGroupInput => GroupOutputKey(connection.FromGroupId, connection.FromPin),
            _ => connection.From
        };
        var toKey = connection.Kind switch
        {
            ConnectionEndpointToEndpoint => EndpointDestinationKey(connection.ToMode, connection.ToChannel),
            ConnectionEndpointToNode or ConnectionNodeToNode => NodeInputKey(connection.ToSlot, connection.ToPin),
            ConnectionNodeToEndpoint => EndpointDestinationKey(connection.ToMode, connection.ToChannel),
            ConnectionEndpointToGroupInput or ConnectionNodeToGroupInput or ConnectionGroupOutputToGroupInput => GroupInputKey(connection.ToGroupId, connection.ToPin),
            ConnectionGroupOutputToEndpoint => EndpointDestinationKey(connection.ToMode, connection.ToChannel),
            ConnectionGroupOutputToNode => NodeInputKey(connection.ToSlot, connection.ToPin),
            _ => connection.To
        };

        return _pinPositions.TryGetValue(fromKey, out start) &&
               _pinPositions.TryGetValue(toKey, out end);
    }

    private void UpdateWirePreview(Point current)
    {
        if (_wireDragStart is null)
        {
            return;
        }

        if (_wirePreview is null)
        {
            _wirePreview = CreateWirePath(_wireDragStart.Point, current, preview: true, WireStrokeBrush(PinHueKey(_wireDragStart)));
            RoutingCanvas.Children.Add(_wirePreview);
        }
        else
        {
            _wirePreview.Data = CreateWireGeometry(_wireDragStart.Point, current);
        }
    }

    private void ClearWirePreview()
    {
        if (_wirePreview is not null)
        {
            RoutingCanvas.Children.Remove(_wirePreview);
        }

        _wirePreview = null;
        _wireDragStart = null;
    }

    private Path CreateWirePath(Point start, Point end, bool preview, Brush? stroke = null, bool selected = false)
    {
        return new Path
        {
            Data = CreateWireGeometry(start, end),
            Stroke = selected ? (Brush)FindResource("VolumeAccentBrush") : stroke ?? (Brush)FindResource("RouteAccentBrush"),
            StrokeThickness = preview ? 3.0 : selected ? 4.4 : 2.4,
            Opacity = preview ? 0.92 : selected ? 0.98 : 0.72,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = !preview,
            StrokeDashArray = preview ? new DoubleCollection { 6, 4 } : null
        };
    }

    private Border AddWireBadge(Canvas canvas, Point start, Point end, string text, Brush background)
    {
        var badge = new Border
        {
            Background = background,
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1, 5, 1),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 9,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(6, 19, 22))
            }
        };

        Canvas.SetLeft(badge, ((start.X + end.X) * 0.5) - 13.0);
        Canvas.SetTop(badge, ((start.Y + end.Y) * 0.5) - 9.0);
        canvas.Children.Add(badge);
        return badge;
    }

    private Path CreateNormalledWirePath(Point start, Point end, Brush? stroke = null)
    {
        return new Path
        {
            Data = CreateWireGeometry(start, end),
            Stroke = stroke ?? (Brush)FindResource("SubtleBorderBrush"),
            StrokeThickness = 1.4,
            Opacity = stroke is null ? 0.42 : 0.50,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            IsHitTestVisible = false,
            StrokeDashArray = new DoubleCollection { 2, 7 }
        };
    }

    private static PathGeometry CreateWireGeometry(Point start, Point end)
    {
        var direction = end.X >= start.X ? 1.0 : -1.0;
        var curve = Math.Max(52.0, Math.Abs(end.X - start.X) * 0.45);
        var figure = new PathFigure
        {
            StartPoint = start,
            IsClosed = false,
            IsFilled = false
        };
        figure.Segments.Add(new BezierSegment(
            new Point(start.X + (curve * direction), start.Y),
            new Point(end.X - (curve * direction), end.Y),
            end,
            isStroked: true));

        return new PathGeometry([figure]);
    }

    private string PinPositionKey(CanvasPinInfo pin)
    {
        return pin.Kind switch
        {
            PinEndpointSource => EndpointSourceKey(pin.Mode, pin.Channel),
            PinEndpointDestination => EndpointDestinationKey(pin.Mode, pin.Channel),
            PinNodeInput => NodeInputKey(pin.Node?.Slot ?? -1, pin.Pin),
            PinNodeOutput => NodeOutputKey(pin.Node?.Slot ?? -1, pin.Pin),
            PinGroupInput => GroupInputKey(pin.Group?.Id ?? string.Empty, pin.Pin),
            PinGroupOutput => GroupOutputKey(pin.Group?.Id ?? string.Empty, pin.Pin),
            _ => string.Empty
        };
    }

    private static string EndpointSourceKey(CallbackMode mode, int channel) =>
        $"{PinEndpointSource}:{(int)mode}:{channel}";

    private static string EndpointDestinationKey(CallbackMode mode, int channel) =>
        $"{PinEndpointDestination}:{(int)mode}:{channel}";

    private static string NodeInputKey(int slot, int pin) =>
        $"{PinNodeInput}:{slot}:{pin}";

    private static string NodeOutputKey(int slot, int pin) =>
        $"{PinNodeOutput}:{slot}:{pin}";

    private static string GroupInputKey(string groupId, int pin) =>
        $"{PinGroupInput}:{groupId}:{pin}";

    private static string GroupOutputKey(string groupId, int pin) =>
        $"{PinGroupOutput}:{groupId}:{pin}";

    private static string EndpointPinLabel(int pinCount, int offset)
    {
        return pinCount == 2
            ? offset == 0 ? "L" : "R"
            : $"{offset + 1}";
    }

    private bool DeleteSelectedConnection()
    {
        if (_selectedDirectChannelRouteKey is { Length: > 0 } directRouteKey &&
            TryParseDirectChannelRouteKey(directRouteKey, out var route))
        {
            return RemoveSharedDirectChannelRoute(route);
        }

        _selectedDirectChannelRouteKey = null;

        if (_selectedCanvasConnectionKey is { Length: > 0 } canvasKey)
        {
            var connection = _settings.CanvasConnections.FirstOrDefault(candidate => CanvasConnectionKey(candidate) == canvasKey);
            if (connection is not null)
            {
                DisconnectCanvasConnection(connection);
                return true;
            }

            _selectedCanvasConnectionKey = null;
        }

        if (_selectedCrossRouteConnectionKey is { Length: > 0 } crossRouteKey &&
            TryParseCrossRouteConnectionKey(crossRouteKey, out var info))
        {
            return DisconnectCrossRouteConnection(info);
        }

        _selectedCrossRouteConnectionKey = null;
        return false;
    }

    private bool DeleteSelectedVstCanvasItem()
    {
        if (_workspaceView != WorkspaceView.Vst)
        {
            return false;
        }

        if (_selectedPluginNodeSlot is { } nodeSlot &&
            _settings.PluginNodes.FirstOrDefault(node => node.Slot == nodeSlot) is { } node)
        {
            RemovePluginNode(node);
            return true;
        }

        if (_selectedPluginGroupId is { Length: > 0 } groupId &&
            _settings.PluginGroups.FirstOrDefault(group => group.Id == groupId) is { } group)
        {
            DeletePluginGroupWithMembers(group);
            return true;
        }

        return false;
    }

    private void DisconnectQuickSelectedItems()
    {
        if (_workspaceView != WorkspaceView.Vst)
        {
            return;
        }

        if (PluginBrowserBusy)
        {
            AppendLog(BusyPluginBrowserMessage());
            return;
        }

        var selection = new QuickDisconnectSelection();
        foreach (var source in _quickConnectSourceEndpoints)
            selection.AddEndpoint(source.Mode, source.Endpoint.Range, outputSide: false);
        foreach (var destination in _quickConnectDestinationEndpoints)
            selection.AddEndpoint(destination.Mode, destination.Endpoint.Range, outputSide: true);
        foreach (var node in _settings.PluginNodes.Where(node => _quickGroupNodeSlots.Contains(node.Slot) &&
                     NodeBelongsToCurrentCanvas(node) && GroupForNode(node.Slot) is null))
            selection.AddNode(node.Slot);
        foreach (var group in _settings.PluginGroups.Where(group => _quickGroupIds.Contains(group.Id) && GroupBelongsToCurrentCanvas(group)))
            selection.AddGroup(group.Id);

        var cables = _settings.CanvasConnections
            .Where(CanvasConnectionBelongsToCurrentView)
            .Where(selection.Matches)
            .ToList();
        var sharedRoutes = IsInputDirectOutputVstView()
            ? AllDirectRoutes().Where(route => selection.MatchesEndpoints(CallbackMode.Input, route.SourceChannel,
                CallbackMode.Output, route.DestinationChannel)).ToList()
            : [];
        if (cables.Count == 0 && sharedRoutes.Count == 0)
        {
            AppendLog("No cables between the Ctrl-selected items on this canvas.");
            return;
        }

        foreach (var cable in cables)
            DisconnectCanvasConnectionCore(cable);

        var sharedCount = 0;
        foreach (var route in sharedRoutes)
            if (RemoveSharedDirectChannelRouteCore(new DirectChannelRouteInfo(route.SourceChannel, route.DestinationChannel, route.Name)))
                sharedCount++;

        if (sharedCount > 0)
        {
            ApplyEngineState();
            RefreshEndpointButtonSelection();
            BuildChannelStrips();
        }

        RefreshEngineCallbackMode();
        ClearQuickGroupChain(log: false);
        QueueSave();
        AppendLog($"Quick-disconnected {cables.Count + sharedCount} cable(s). VSTs and endpoints kept.");
    }

    private void DisconnectCanvasConnection(CanvasConnectionSnapshot connection)
    {
        DisconnectCanvasConnectionCore(connection);
        AppendLog($"Disconnected {CanvasConnectionLabel(connection)}.");
        RefreshEngineCallbackMode();
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private bool DisconnectCanvasConnectionCore(CanvasConnectionSnapshot connection)
    {
        switch (connection.Kind)
        {
        case ConnectionEndpointToNode:
            if (_settings.PluginNodes.FirstOrDefault(node => node.Slot == connection.ToSlot) is { MissingPlugin: false } inputNode)
            {
                var nativePin = NativeInputPinForVisualPin(inputNode, connection.ToPin);
                if (nativePin >= 0)
                {
                    _engine.TogglePluginInputRoute(connection.ToSlot, connection.FromChannel, nativePin);
                }
            }
            break;
        case ConnectionNodeToEndpoint:
            if (_settings.PluginNodes.FirstOrDefault(node => node.Slot == connection.FromSlot) is not { MissingPlugin: true })
            {
                _engine.TogglePluginOutputRoute(connection.FromSlot, connection.FromPin, connection.ToChannel);
            }
            break;
        case ConnectionNodeToNode:
            if (_settings.PluginNodes.FirstOrDefault(node => node.Slot == connection.ToSlot) is { MissingPlugin: false } destinationNode &&
                _settings.PluginNodes.FirstOrDefault(node => node.Slot == connection.FromSlot) is not { MissingPlugin: true })
            {
                var nativePin = NativeInputPinForVisualPin(destinationNode, connection.ToPin);
                if (nativePin >= 0)
                {
                    _engine.TogglePluginModuleRoute(connection.FromSlot, connection.FromPin, connection.ToSlot, nativePin);
                }
            }
            break;
        case ConnectionEndpointToGroupInput:
        case ConnectionGroupOutputToEndpoint:
        case ConnectionNodeToGroupInput:
        case ConnectionGroupOutputToNode:
        case ConnectionGroupOutputToGroupInput:
            SetGroupEdgeConnectionActive(connection, active: false);
            break;
        }

        var removed = _settings.CanvasConnections.Remove(connection);
        _selectedCanvasConnectionKey = null;
        return removed;
    }

    private bool DisconnectCrossRouteConnection(CrossRouteConnectionInfo info)
    {
        if (_selectedChannelSettings is not { Mode: CallbackMode.Input } settings ||
            info.SourceOffset < 0 ||
            info.SourceOffset >= settings.Endpoint.ChannelCount)
        {
            _selectedCrossRouteConnectionKey = null;
            return false;
        }

        var destinations = settings.RouteDestinations[info.SourceOffset];
        var existing = destinations.FirstOrDefault(destination =>
            destination.BusIndex == info.BusIndex &&
            destination.ChannelOffset == info.DestinationOffset);
        if (existing is null)
        {
            _selectedCrossRouteConnectionKey = null;
            return false;
        }

        destinations.Remove(existing);
        settings.RouteEnabled[info.SourceOffset] = destinations.Count > 0;
        _selectedCrossRouteConnectionKey = null;
        AppendLog($"Disconnected {info.Label}.");
        ApplyEngineState();
        RefreshEndpointButtonSelection();
        BuildChannelStrips();
        QueueSave();
        return true;
    }

    private static string CanvasConnectionKey(CanvasConnectionSnapshot connection) =>
        $"{connection.Kind}|{(int)connection.FromMode}|{connection.FromGroupId}|{connection.FromChannel}|{connection.FromSlot}|{connection.FromPin}|" +
        $"{(int)connection.ToMode}|{connection.ToGroupId}|{connection.ToChannel}|{connection.ToSlot}|{connection.ToPin}";

    private static string CrossRouteConnectionKey(CrossRouteConnectionInfo info) =>
        $"{info.SourceOffset}|{info.BusIndex}|{info.DestinationOffset}|{info.Label}";

    private static string DirectChannelRouteKey(int sourceChannel, int destinationChannel) =>
        $"{sourceChannel}|{destinationChannel}";

    private static bool TryParseDirectChannelRouteKey(string key, out DirectChannelRouteInfo route)
    {
        route = new DirectChannelRouteInfo(-1, -1, string.Empty);
        var parts = key.Split('|', 2);
        if (parts.Length != 2 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sourceChannel) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var destinationChannel))
        {
            return false;
        }

        route = new DirectChannelRouteInfo(sourceChannel, destinationChannel, $"{sourceChannel + 1} -> {destinationChannel + 1}");
        return true;
    }

    private static bool TryParseCrossRouteConnectionKey(string key, out CrossRouteConnectionInfo info)
    {
        info = new CrossRouteConnectionInfo(-1, -1, -1, string.Empty);
        var parts = key.Split('|', 4);
        if (parts.Length != 4 ||
            !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var sourceOffset) ||
            !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var busIndex) ||
            !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var destinationOffset))
        {
            return false;
        }

        info = new CrossRouteConnectionInfo(sourceOffset, busIndex, destinationOffset, parts[3]);
        return true;
    }


    private IEnumerable<DirectRouteSummary> AllDirectRoutes()
    {
        if (!_advancedModeActive)
            return [];
        return _settingsByEndpoint.Values
            .Where(settings => !IsInputPatchBypassEndpoint(settings.Mode, settings.Endpoint, out _))
            .SelectMany(settings => settings.ToDirectRoutes(_kind));
    }

    private IEnumerable<PluginPassthroughRouteSummary> AllVstCanvasPassthroughRoutes()
    {
        foreach (var connection in _settings.CanvasConnections)
        {
            switch (connection.Kind)
            {
                case ConnectionEndpointToEndpoint:
                {
                    var mode = EndpointToEndpointRouteMode(connection.FromMode, connection.ToMode);
                    if (mode == CallbackMode.None)
                    {
                        continue;
                    }

                    if (connection.FromChannel < 0 || connection.ToChannel < 0)
                    {
                        continue;
                    }

                    if (IsInputPatchBypassChannel(connection.FromMode, connection.FromChannel, out _) ||
                        IsInputPatchBypassChannel(connection.ToMode, connection.ToChannel, out _))
                    {
                        continue;
                    }

                    yield return new PluginPassthroughRouteSummary(
                        mode,
                        connection.FromChannel,
                        connection.ToChannel,
                        $"{connection.FromChannel + 1} -> {connection.ToChannel + 1}");
                    break;
                }

                case ConnectionEndpointToGroupInput:
                {
                    var mode = connection.ToMode != CallbackMode.None ? connection.ToMode : connection.FromMode;
                    if (mode == CallbackMode.None || connection.FromChannel < 0)
                    {
                        continue;
                    }

                    if (!IsValidGroupInputPin(connection.ToGroupId, connection.ToPin))
                    {
                        continue;
                    }

                    if (IsInputPatchBypassChannel(connection.FromMode, connection.FromChannel, out _))
                    {
                        continue;
                    }

                    yield return new PluginPassthroughRouteSummary(
                        mode,
                        connection.FromChannel,
                        -1,
                        $"{CanvasConnectionLabel(connection)} claim");
                    break;
                }

                case ConnectionGroupOutputToEndpoint:
                {
                    var mode = connection.FromMode != CallbackMode.None ? connection.FromMode : connection.ToMode;
                    if (mode == CallbackMode.None || connection.ToChannel < 0)
                    {
                        continue;
                    }

                    if (!IsValidGroupOutputPin(connection.FromGroupId, connection.FromPin))
                    {
                        continue;
                    }

                    if (IsInputPatchBypassChannel(connection.ToMode, connection.ToChannel, out _))
                    {
                        continue;
                    }

                    yield return new PluginPassthroughRouteSummary(
                        mode,
                        connection.ToChannel,
                        -1,
                        $"{CanvasConnectionLabel(connection)} claim");
                    break;
                }
            }
        }
    }

    private void ApplyVstCanvasPassthroughRoutes()
    {
        _engine.ApplyPluginPassthroughRoutes(AllVstCanvasPassthroughRoutes().ToArray());
    }


    private PluginNodeSnapshot? _draggingNode;
    private PluginGroupSnapshot? _draggingGroup;
    private Point _dragOffset;
    private bool _nodeDragMoved;

    private void Group_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: PluginGroupSnapshot group } border)
        {
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            AddQuickGroupExistingGroup(group);
            e.Handled = true;
            return;
        }

        if (e.ClickCount > 1)
        {
            ShowGroupProperties(group);
            e.Handled = true;
            return;
        }

        ClearCanvasSelectionState();
        SelectPluginGroup(group.Id, rebuildCanvas: false);
        RefreshCanvasMultiSelection();
        _draggingGroup = group;
        var point = e.GetPosition(RoutingCanvas);
        _dragOffset = new Point(point.X - group.X, point.Y - group.Y);
        CaptureDragOrigins(_groupVisualElements.TryGetValue(group.Id, out var elements) ? elements : [border]);
        border.CaptureMouse();
        e.Handled = true;
    }

    private void UpdateNodePinPositionCache(PluginNodeSnapshot node, double x, double y)
    {
        var visibleInputPins = VisibleNodeInputPinIds(node).ToList();
        var visibleOutputPins = VisibleNodeOutputPinIds(node).ToList();
        for (var row = 0; row < visibleInputPins.Count; row++)
        {
            _pinPositions[NodeInputKey(node.Slot, visibleInputPins[row])] = new Point(VstCardInputPinX(x), VstPluginCardPinY(y, row));
        }

        for (var row = 0; row < visibleOutputPins.Count; row++)
        {
            _pinPositions[NodeOutputKey(node.Slot, visibleOutputPins[row])] = new Point(VstCardOutputPinX(x, VstNodeWidth), VstPluginCardPinY(y, row));
        }

        UpdateHiddenNodePinPositionCache(node, visibleInputPins, input: true, x, y);
        UpdateHiddenNodePinPositionCache(node, visibleOutputPins, input: false, x, y);
    }

    private void UpdateHiddenNodePinPositionCache(PluginNodeSnapshot node, IReadOnlyList<int> visiblePins, bool input, double x, double y)
    {
        var allPins = input
            ? Enumerable.Range(0, NodeInputVisualPinCount(node)).ToList()
            : Enumerable.Range(0, node.OutputPins).ToList();
        if (visiblePins.Count == 0 || visiblePins.Count >= allPins.Count)
        {
            return;
        }

        foreach (var pin in allPins.Where(pin => !visiblePins.Contains(pin)))
        {
            var anchorPin = AnchorPinForHiddenPin(visiblePins, pin);
            var row = PinIndexOf(visiblePins, anchorPin);
            if (row < 0)
            {
                continue;
            }

            var key = input ? NodeInputKey(node.Slot, pin) : NodeOutputKey(node.Slot, pin);
            _pinPositions[key] = new Point(
                input ? VstCardInputPinX(x) : VstCardOutputPinX(x, VstNodeWidth),
                VstPluginCardPinY(y, row));
        }
    }

    private void UpdateGroupPinPositionCache(PluginGroupSnapshot group, double x, double y)
    {
        var visibleInputPins = VisibleGroupInputPinIds(group).ToList();
        var visibleOutputPins = VisibleGroupOutputPinIds(group).ToList();
        for (var row = 0; row < visibleInputPins.Count; row++)
        {
            _pinPositions[GroupInputKey(group.Id, visibleInputPins[row])] = new Point(VstCardInputPinX(x), VstPluginCardPinY(y, row));
        }

        for (var row = 0; row < visibleOutputPins.Count; row++)
        {
            _pinPositions[GroupOutputKey(group.Id, visibleOutputPins[row])] = new Point(VstCardOutputPinX(x, VstGroupWidth), VstPluginCardPinY(y, row));
        }

        UpdateHiddenGroupPinPositionCache(group, visibleInputPins, input: true, x, y);
        UpdateHiddenGroupPinPositionCache(group, visibleOutputPins, input: false, x, y);
    }

    private void UpdateHiddenGroupPinPositionCache(PluginGroupSnapshot group, IReadOnlyList<int> visiblePins, bool input, double x, double y)
    {
        var allPins = input ? GroupInputPinIds(group).ToList() : GroupOutputPinIds(group).ToList();
        if (visiblePins.Count == 0 || visiblePins.Count >= allPins.Count)
        {
            return;
        }

        foreach (var pin in allPins.Where(pin => !visiblePins.Contains(pin)))
        {
            var anchorPin = AnchorPinForHiddenPin(visiblePins, pin);
            var row = PinIndexOf(visiblePins, anchorPin);
            if (row < 0)
            {
                continue;
            }

            var key = input ? GroupInputKey(group.Id, pin) : GroupOutputKey(group.Id, pin);
            _pinPositions[key] = new Point(
                input ? VstCardInputPinX(x) : VstCardOutputPinX(x, VstGroupWidth),
                VstPluginCardPinY(y, row));
        }
    }

    private void RefreshCanvasConnectionPaths(Func<CanvasConnectionSnapshot, bool> predicate)
    {
        foreach (var connection in _settings.CanvasConnections.Where(predicate))
        {
            var key = CanvasConnectionKey(connection);
            if (!_canvasConnectionPaths.TryGetValue(key, out var path) ||
                !TryGetConnectionPoints(connection, out var start, out var end))
            {
                continue;
            }

            path.Data = CreateWireGeometry(start, end);
        }
    }

    private static bool ConnectionTouchesNode(CanvasConnectionSnapshot connection, int slot)
    {
        return connection.FromSlot == slot || connection.ToSlot == slot;
    }

    private static bool ConnectionTouchesGroup(CanvasConnectionSnapshot connection, string groupId)
    {
        return string.Equals(connection.FromGroupId, groupId, StringComparison.Ordinal) ||
               string.Equals(connection.ToGroupId, groupId, StringComparison.Ordinal);
    }
    private void Group_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingGroup is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var point = e.GetPosition(RoutingCanvas);
        var minX = (int)(VstCanvasWallMargin + VstEndpointCardWidth + 34);
        _draggingGroup.X = Math.Max(minX, (int)(point.X - _dragOffset.X));
        _draggingGroup.Y = Math.Max(30, (int)(point.Y - _dragOffset.Y));
        if (!TryGetDragOriginMinimum(out var origin))
        {
            e.Handled = true;
            return;
        }

        MoveDragElements(
            _draggingGroup.X - origin.X - DragPreviewXCorrection,
            _draggingGroup.Y - origin.Y);
        UpdateGroupPinPositionCache(_draggingGroup, _draggingGroup.X - DragPreviewXCorrection, _draggingGroup.Y);
        RefreshCanvasConnectionPaths(connection => ConnectionTouchesGroup(connection, _draggingGroup.Id));
        UpdateVstCanvasSize();
        e.Handled = true;
    }

    private void Group_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _draggingGroup = null;
        _dragElementOrigins.Clear();
        if (sender is Border border)
        {
            border.ReleaseMouseCapture();
        }

        FinishVstCanvasDrag();
        e.Handled = true;
    }

    private void Node_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: PluginNodeSnapshot node } border)
        {
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            AddQuickGroupNode(node);
            e.Handled = true;
            return;
        }

        if (e.ClickCount > 1)
        {
            SelectPluginNode(node.Slot, rebuildCanvas: false);
            OpenPluginEditorWithSavedData(node);
            e.Handled = true;
            return;
        }

        ClearCanvasSelectionState();
        SelectPluginNode(node.Slot, rebuildCanvas: false);
        RefreshCanvasMultiSelection();
        _draggingNode = node;
        _nodeDragMoved = false;
        var point = e.GetPosition(RoutingCanvas);
        _dragOffset = new Point(point.X - node.X, point.Y - node.Y);
        CaptureDragOrigins(_nodeVisualElements.TryGetValue(node.Slot, out var elements) ? elements : [border]);
        border.CaptureMouse();
        e.Handled = true;
    }

    private void Node_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingNode is null || e.LeftButton != MouseButtonState.Pressed)
        {
            return;
        }

        var point = e.GetPosition(RoutingCanvas);
        var minX = (int)(VstCanvasWallMargin + VstEndpointCardWidth + 34);
        _draggingNode.X = Math.Max(minX, (int)(point.X - _dragOffset.X));
        _draggingNode.Y = Math.Max(30, (int)(point.Y - _dragOffset.Y));
        _nodeDragMoved = true;
        if (!TryGetDragOriginMinimum(out var origin))
        {
            e.Handled = true;
            return;
        }

        MoveDragElements(
            _draggingNode.X - origin.X - DragPreviewXCorrection,
            _draggingNode.Y - origin.Y);
        UpdateNodePinPositionCache(_draggingNode, _draggingNode.X - DragPreviewXCorrection, _draggingNode.Y);
        RefreshCanvasConnectionPaths(connection => ConnectionTouchesNode(connection, _draggingNode.Slot));
        UpdateVstCanvasSize();
        e.Handled = true;
    }

    private void Node_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var droppedNode = _draggingNode;
        var dropPoint = e.GetPosition(RoutingCanvas);
        _draggingNode = null;
        _dragElementOrigins.Clear();
        if (sender is Border border)
        {
            border.ReleaseMouseCapture();
        }
        if (droppedNode is not null &&
            _settings.CanvasAutomaticGrouping &&
            _nodeDragMoved &&
            GroupForNode(droppedNode.Slot) is null &&
            GroupAtPoint(dropPoint, droppedNode.Mode) is { } targetGroup)
        {
            _nodeDragMoved = false;
            AddNodeToGroup(droppedNode, targetGroup);
            e.Handled = true;
            return;
        }

        if (droppedNode is not null &&
            _settings.CanvasAutomaticGrouping &&
            _nodeDragMoved &&
            GroupForNode(droppedNode.Slot) is null &&
            NodeAtPoint(dropPoint, droppedNode) is { } targetNode)
        {
            _nodeDragMoved = false;
            var result = MessageBox.Show(
                this,
                $"Create a VST group from:\n\n{targetNode.Name}\n{droppedNode.Name}",
                "Create VST Group",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (result == MessageBoxResult.Yes)
            {
                CreatePluginGroupFromNodes(targetNode, droppedNode);
                e.Handled = true;
                return;
            }
        }

        _nodeDragMoved = false;
        FinishVstCanvasDrag();
        e.Handled = true;
    }

    private void VstNode_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_draggingNode is null && _draggingGroup is null) return;
        _draggingNode = null;
        _draggingGroup = null;
        _nodeDragMoved = false;
        _dragElementOrigins.Clear();
        FinishVstCanvasDrag();
    }

    private PluginGroupSnapshot? GroupAtPoint(Point point, CallbackMode mode)
    {
        return _settings.PluginGroups
            .Where(group => group.Mode == mode && GroupBelongsToCurrentCanvas(group))
            .Reverse()
            .OrderByDescending(group => _canvasCardStacking.GetValueOrDefault($"group:{group.Id}"))
            .FirstOrDefault(group =>
                point.X >= group.X &&
                point.X <= group.X + VstGroupWidth &&
                point.Y >= group.Y &&
                point.Y <= group.Y + VstGroupHeight(group));
    }

    private PluginNodeSnapshot? NodeAtPoint(Point point, PluginNodeSnapshot droppedNode)
    {
        return _settings.PluginNodes
            .Where(node =>
                node.Slot != droppedNode.Slot &&
                node.Mode == droppedNode.Mode &&
                NodeBelongsToCurrentCanvas(node) &&
                GroupForNode(node.Slot) is null)
            .Reverse()
            .OrderByDescending(node => _canvasCardStacking.GetValueOrDefault($"node:{node.Slot}"))
            .FirstOrDefault(node =>
                point.X >= node.X &&
                point.X <= node.X + VstNodeWidth &&
                point.Y >= node.Y &&
                point.Y <= node.Y + VstNodeHeight(node));
    }

    private void CreatePluginGroupFromNodes(PluginNodeSnapshot firstNode, PluginNodeSnapshot secondNode)
    {
        var members = new[] { firstNode, secondNode };
        var group = new PluginGroupSnapshot
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = UniquePluginGroupName($"{PluginDisplayBaseName(firstNode.Name)} Group"),
            Mode = firstNode.Mode,
            X = Math.Max(300, members.Min(static node => node.X) - 12),
            Y = Math.Max(80, members.Min(static node => node.Y) - 12),
            InputPins = Math.Min(2, Math.Max(1, firstNode.MainInputPins)),
            OutputPins = Math.Min(2, Math.Max(1, secondNode.OutputPins))
        };
        if (!GroupNodesPreservingConnections(group, members,
                appendChain: _settings.CanvasAutomaticRouting && !NodesHaveExistingRouting(members)))
        {
            RebuildRoutingCanvas();
            return;
        }

        _selectedPluginGroupId = group.Id;
        _selectedPluginNodeSlot = null;
        AppendLog($"Created VST group: {group.Name}.");
        RefreshEngineCallbackMode();
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
    }

    private static bool SameQuickEndpoint(QuickGroupEndpoint left, QuickGroupEndpoint right)
    {
        return left.Mode == right.Mode &&
               left.OutputSide == right.OutputSide &&
               string.Equals(left.Endpoint.Key(left.Mode), right.Endpoint.Key(right.Mode), StringComparison.Ordinal);
    }

    private static void AddQuickEndpointSelection(List<QuickGroupEndpoint> endpoints, QuickGroupEndpoint endpoint)
    {
        endpoints.RemoveAll(existing => SameQuickEndpoint(existing, endpoint));
        endpoints.Add(endpoint);
    }

    private bool IsQuickEndpointSelected(CallbackMode mode, IoEndpoint endpoint, bool outputSide)
    {
        var selected = new QuickGroupEndpoint(mode, endpoint, outputSide);
        var listSelected = (outputSide ? _quickConnectDestinationEndpoints : _quickConnectSourceEndpoints)
            .Any(existing => SameQuickEndpoint(existing, selected));
        if (listSelected)
        {
            return true;
        }

        return outputSide
            ? _quickGroupDestinationEndpoint is { } quickDestination && SameQuickEndpoint(quickDestination, selected)
            : _quickGroupSourceEndpoint is { } quickSource && SameQuickEndpoint(quickSource, selected);
    }

    private void AddQuickGroupEndpoint(EndpointDragInfo info)
    {
        if (_workspaceView != WorkspaceView.Vst)
        {
            return;
        }

        RoutingCanvas.Focus();
        var endpoint = new QuickGroupEndpoint(info.Mode, info.Endpoint, info.OutputSide);
        if (info.OutputSide)
        {
            AddQuickEndpointSelection(_quickConnectDestinationEndpoints, endpoint);
            _quickGroupDestinationEndpoint = endpoint;
            AppendLog($"Quick VST destination {_quickConnectDestinationEndpoints.Count}: {info.Endpoint.DisplayName}.");
        }
        else
        {
            AddQuickEndpointSelection(_quickConnectSourceEndpoints, endpoint);
            _quickGroupSourceEndpoint = endpoint;
            AppendLog($"Quick VST source {_quickConnectSourceEndpoints.Count}: {info.Endpoint.DisplayName}. Ctrl-click VSTs or plugin-list choices, then press Enter.");
        }

        RebuildRoutingCanvas();
    }

    private void AddQuickGroupNode(PluginNodeSnapshot node)
    {
        if (_workspaceView != WorkspaceView.Vst || !NodeBelongsToCurrentCanvas(node))
        {
            return;
        }

        RoutingCanvas.Focus();
        if (_quickGroupNodeSlots.Remove(node.Slot))
        {
            _quickOrderedItems.Remove(new QuickChainItem(node.Slot, string.Empty));
            _selectedPluginNodeSlot = null;
            RebuildVstNodeList(); RebuildRoutingCanvas();
            return;
        }
        _quickGroupNodeSlots.Add(node.Slot);
        AddQuickOrderedItem(new QuickChainItem(node.Slot, string.Empty));
        SelectPluginNode(node.Slot, rebuildCanvas: false);
        AppendLog($"Quick VST node {_quickGroupNodeSlots.Count}: {node.Name}.");
        RebuildVstNodeList();
        RebuildRoutingCanvas();
    }

    private void AddQuickGroupExistingGroup(PluginGroupSnapshot group)
    {
        if (_workspaceView != WorkspaceView.Vst || !GroupBelongsToCurrentCanvas(group))
        {
            return;
        }

        RoutingCanvas.Focus();
        if (_quickGroupIds.Remove(group.Id))
        {
            _quickOrderedItems.Remove(new QuickChainItem(-1, group.Id));
            _selectedPluginGroupId = null;
            RebuildVstNodeList(); RebuildRoutingCanvas();
            return;
        }
        _quickGroupIds.Add(group.Id);
        AddQuickOrderedItem(new QuickChainItem(-1, group.Id));
        SelectPluginGroup(group.Id, rebuildCanvas: false);
        AppendLog($"Quick VST group {_quickGroupIds.Count}: {group.Name}.");
        RebuildVstNodeList();
        RebuildRoutingCanvas();
    }

    private void AddQuickGroupPluginChoice(PluginChoice choice)
    {
        _quickGroupPluginChoices.RemoveAll(existing => SamePluginChoice(existing, choice));
        _quickGroupPluginChoices.Add(choice);
        RefreshQuickGroupPluginListSelection();
        AppendLog($"Quick VST group plugin {_quickGroupPluginChoices.Count}: {choice.Name}.");
    }


    private async Task<bool> CompleteQuickGroupChainAsync()
    {
        if (!HasCanvasSelection && _quickGroupPluginChoices.Count == 0 &&
            _quickGroupNodeSlots.Count == 0 && _quickGroupIds.Count == 0) return false;
        if (PluginBrowserBusy) { AppendLog(BusyPluginBrowserMessage()); return true; }

        // Browser selections load as ordinary nodes. Enter never creates a group.
        var choices = _quickGroupPluginChoices.ToArray();
        var start = QuickGroupLooseNodeStartPoint(_quickGroupNodeSlots.Count);
        for (var index = 0; index < choices.Length; index++)
        {
            var node = await AddPluginNodeAsync(choices[index], new Point(start.X + index * (VstNodeWidth + 34), start.Y));
            if (node is null) continue;
            _quickGroupNodeSlots.Add(node.Slot);
            AddQuickOrderedItem(new QuickChainItem(node.Slot, string.Empty));
        }
        _quickGroupPluginChoices.Clear();
        RefreshQuickGroupPluginListSelection();

        if (ShouldCompleteQuickEndpointConnections()) return CompleteQuickEndpointConnections();
        if (ShouldCompleteQuickOrderedConnections()) return CompleteQuickOrderedConnections();
        if (ShouldCompleteQuickGroupConnections()) return CompleteQuickGroupConnections();
        if (ShouldCompleteQuickDirectConnections()) return CompleteQuickDirectConnections();
        AppendLog("Select VSTs/groups in chain order and endpoints to connect. Use Create Group to group the selection.");
        return true;
    }

    private bool ShouldCompleteQuickEndpointConnections()
    {
        return _quickGroupPluginChoices.Count == 0 &&
               _quickGroupNodeSlots.Count == 0 &&
               _quickGroupIds.Count == 0 &&
               _quickConnectSourceEndpoints.Count > 0 &&
               _quickConnectDestinationEndpoints.Count > 0;
    }

    private bool CompleteQuickEndpointConnections()
    {
        var cableCount = ConnectQuickEndpointPassthroughs(_quickConnectSourceEndpoints, _quickConnectDestinationEndpoints);
        ClearQuickGroupChain(log: false);
        AppendLog($"Quick-connected direct endpoint cables: {cableCount} cable(s).");
        RefreshEngineCallbackMode();
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
        return true;
    }

    private int ConnectQuickEndpointPassthroughs(IReadOnlyList<QuickGroupEndpoint> sources, IReadOnlyList<QuickGroupEndpoint> destinations)
    {
        var count = 0;
        foreach (var source in sources.Where(static endpoint => !endpoint.OutputSide))
        {
            foreach (var destination in destinations.Where(static endpoint => endpoint.OutputSide))
            {
                if (EndpointToEndpointRouteMode(source.Mode, destination.Mode) == CallbackMode.None)
                {
                    AppendLog($"Direct endpoint routing is not available from {source.Endpoint.DisplayName} to {destination.Endpoint.DisplayName} on this canvas.");
                    continue;
                }

                var pinCount = Math.Min(source.Endpoint.ChannelCount, destination.Endpoint.ChannelCount);
                for (var pin = 0; pin < pinCount; pin++)
                {
                    var sourceChannel = source.Endpoint.Range.Start + pin;
                    var destinationChannel = destination.Endpoint.Range.Start + pin;
                    if (IsInputPatchBypassChannel(source.Mode, sourceChannel, out var sourceExplanation))
                    {
                        AppendLog(sourceExplanation);
                        continue;
                    }

                    if (IsInputPatchBypassChannel(destination.Mode, destinationChannel, out var destinationExplanation))
                    {
                        AppendLog(destinationExplanation);
                        continue;
                    }

                    if (FindEndpointToEndpointConnection(source.Mode, destination.Mode, sourceChannel, destinationChannel) is not null)
                    {
                        continue;
                    }

                    _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
                    {
                        Kind = ConnectionEndpointToEndpoint,
                        FromKind = PinEndpointSource,
                        FromMode = source.Mode,
                        FromChannel = sourceChannel,
                        FromPin = pin,
                        ToKind = PinEndpointDestination,
                        ToMode = destination.Mode,
                        ToChannel = destinationChannel,
                        ToPin = pin,
                        From = EndpointSourceKey(source.Mode, sourceChannel),
                        To = EndpointDestinationKey(destination.Mode, destinationChannel)
                    });
                    count++;
                }
            }
        }

        return count;
    }

    private bool ShouldCompleteQuickGroupConnections()
    {
        return _quickGroupPluginChoices.Count == 0 &&
               _quickGroupNodeSlots.Count == 0 &&
               _quickGroupIds.Count > 0 &&
               (_quickConnectSourceEndpoints.Count > 0 || _quickConnectDestinationEndpoints.Count > 0);
    }

    private bool CompleteQuickGroupConnections()
    {
        var previousConnections = _settings.CanvasConnections.ToList();
        var groups = _quickGroupIds
            .Select(id => _settings.PluginGroups.FirstOrDefault(group => group.Id == id))
            .Where(static group => group is not null)
            .Cast<PluginGroupSnapshot>()
            .Where(GroupBelongsToCurrentCanvas)
            .DistinctBy(static group => group.Id)
            .ToList();
        if (groups.Count == 0)
        {
            AppendLog("Quick VST group connect has no valid group selected on this canvas.");
            ClearQuickGroupChain(log: false);
            return true;
        }

        var inputCables = 0;
        var outputCables = 0;
        foreach (var group in groups)
        {
            inputCables += ConnectQuickGroupSources(group, _quickConnectSourceEndpoints);
            outputCables += ConnectQuickGroupDestinations(group, _quickConnectDestinationEndpoints);
        }

        RefreshOpenGroupEditors(previousConnections);

        ClearQuickGroupChain(log: false);
        AppendLog($"Quick-connected VST group cables: {inputCables} input cable(s), {outputCables} output cable(s).");
        RefreshEngineCallbackMode();
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
        return true;
    }

    private bool ShouldCompleteQuickDirectConnections()
    {
        if (_quickGroupPluginChoices.Count > 0 || _quickGroupIds.Count > 0 || _quickGroupNodeSlots.Count == 0)
        {
            return false;
        }

        if (_quickConnectSourceEndpoints.Count == 0 && _quickConnectDestinationEndpoints.Count == 0)
        {
            return false;
        }

        if (_quickGroupNodeSlots.Count == 1)
        {
            return true;
        }

        return _quickConnectSourceEndpoints.Count != 1 ||
               _quickConnectDestinationEndpoints.Count != 1 ||
               _quickGroupSourceEndpoint is null ||
               _quickGroupDestinationEndpoint is null;
    }

    private bool CompleteQuickDirectConnections()
    {
        var nodes = _quickGroupNodeSlots
            .Select(slot => _settings.PluginNodes.FirstOrDefault(node => node.Slot == slot))
            .Where(static node => node is not null)
            .Cast<PluginNodeSnapshot>()
            .Where(NodeBelongsToCurrentCanvas)
            .DistinctBy(static node => node.Slot)
            .ToList();
        if (nodes.Count == 0)
        {
            AppendLog("Quick VST connect has no valid VST selected on this canvas.");
            ClearQuickGroupChain(log: false);
            return true;
        }

        var inputCables = _quickConnectSourceEndpoints.Count == 0
            ? 0
            : ConnectQuickSourcesToNode(nodes.First(), _quickConnectSourceEndpoints);
        var outputCables = _quickConnectDestinationEndpoints.Count == 0
            ? 0
            : ConnectQuickNodeToDestinations(nodes.Last(), _quickConnectDestinationEndpoints);

        ClearQuickGroupChain(log: false);
        AppendLog($"Quick-connected VST cables: {inputCables} input cable(s), {outputCables} output cable(s).");
        RefreshEngineCallbackMode();
        RebuildVstNodeList();
        RebuildRoutingCanvas();
        QueueSave();
        return true;
    }

    private int ConnectQuickSourcesToNode(PluginNodeSnapshot node, IReadOnlyList<QuickGroupEndpoint> sources)
    {
        var count = 0;
        foreach (var source in sources.Where(static endpoint => !endpoint.OutputSide))
        {
            var pinCount = Math.Min(source.Endpoint.ChannelCount, node.MainInputPins);
            for (var pin = 0; pin < pinCount; pin++)
            {
                var channel = source.Endpoint.Range.Start + pin;
                if (IsInputPatchBypassChannel(source.Mode, channel, out var explanation))
                {
                    AppendLog(explanation);
                    continue;
                }

                var visualPin = node.SidechainInputPins + pin;
                if (NativeInputPinForVisualPin(node, visualPin) < 0)
                {
                    continue;
                }

                if (FindEndpointToNodeConnection(source.Mode, channel, node.Slot, visualPin) is null)
                {
                    _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
                    {
                        Kind = ConnectionEndpointToNode,
                        FromKind = PinEndpointSource,
                        FromMode = source.Mode,
                        FromChannel = channel,
                        FromPin = pin,
                        ToKind = PinNodeInput,
                        ToMode = node.Mode,
                        ToSlot = node.Slot,
                        ToPin = visualPin,
                        From = EndpointSourceKey(source.Mode, channel),
                        To = NodeInputKey(node.Slot, visualPin)
                    });
                    SetPluginInputRouteActive(node.Slot, channel, visualPin, active: true);
                    count++;
                }
            }
        }

        return count;
    }

    private int ConnectQuickNodeToDestinations(PluginNodeSnapshot node, IReadOnlyList<QuickGroupEndpoint> destinations)
    {
        var count = 0;
        foreach (var destination in destinations.Where(static endpoint => endpoint.OutputSide))
        {
            var pinCount = Math.Min(destination.Endpoint.ChannelCount, node.OutputPins);
            for (var pin = 0; pin < pinCount; pin++)
            {
                var channel = destination.Endpoint.Range.Start + pin;
                if (IsInputPatchBypassChannel(destination.Mode, channel, out var explanation))
                {
                    AppendLog(explanation);
                    continue;
                }

                if (FindNodeToEndpointConnection(node.Slot, pin, destination.Mode, channel) is null)
                {
                    _settings.CanvasConnections.Add(new CanvasConnectionSnapshot
                    {
                        Kind = ConnectionNodeToEndpoint,
                        FromKind = PinNodeOutput,
                        FromMode = node.Mode,
                        FromSlot = node.Slot,
                        FromPin = pin,
                        ToKind = PinEndpointDestination,
                        ToMode = destination.Mode,
                        ToChannel = channel,
                        ToPin = pin,
                        From = NodeOutputKey(node.Slot, pin),
                        To = EndpointDestinationKey(destination.Mode, channel)
                    });
                    SetPluginOutputRouteActive(node.Slot, pin, channel, active: true);
                    count++;
                }
            }
        }

        return count;
    }

    private Point QuickGroupLooseNodeStartPoint(int existingNodeCount)
    {
        var x = Math.Max(300, VstCanvasWallMargin + VstEndpointCardWidth + 72 + (existingNodeCount * (VstNodeWidth + 34)));
        var y = Math.Max(80, _lastCanvasClick.Y + 28);
        return new Point(x, y);
    }
    private Point QuickGroupNodeStartPoint(QuickGroupEndpoint source, QuickGroupEndpoint destination, int existingNodeCount)
    {
        var y = Math.Max(80, _lastCanvasClick.Y + 28);
        var x = VstCanvasWallMargin + VstEndpointCardWidth + 72 + (existingNodeCount * (VstNodeWidth + 34));
        if (_pinPositions.TryGetValue(EndpointSourceKey(source.Mode, source.Endpoint.Range.Start), out var sourcePoint) &&
            _pinPositions.TryGetValue(EndpointDestinationKey(destination.Mode, destination.Endpoint.Range.Start), out var destinationPoint))
        {
            x = Math.Max(300, Math.Min(sourcePoint.X, destinationPoint.X) + 86 + (existingNodeCount * (VstNodeWidth + 34)));
            y = Math.Max(80, Math.Min(sourcePoint.Y, destinationPoint.Y));
        }

        return new Point(x, y);
    }

    private bool ClearQuickGroupChain(bool log)
    {
        if (_quickGroupSourceEndpoint is null &&
            _quickGroupDestinationEndpoint is null &&
            _quickConnectSourceEndpoints.Count == 0 &&
            _quickConnectDestinationEndpoints.Count == 0 &&
            _quickGroupNodeSlots.Count == 0 &&
            _quickGroupIds.Count == 0 &&
            _quickGroupPluginChoices.Count == 0 && _boxCableKeys.Count == 0 && _boxDirectCableKeys.Count == 0)
        {
            return false;
        }

        _quickGroupSourceEndpoint = null;
        _quickGroupDestinationEndpoint = null;
        _quickConnectSourceEndpoints.Clear();
        _quickConnectDestinationEndpoints.Clear();
        _quickGroupNodeSlots.Clear();
        _quickGroupIds.Clear();
        _quickOrderedItems.Clear();
        _quickGroupPluginChoices.Clear();
        _boxCableKeys.Clear(); _boxDirectCableKeys.Clear();
        _selectedPluginNodeSlot = null; _selectedPluginGroupId = null;
        ClearSelectedConnectionKeys();
        RefreshQuickGroupPluginListSelection();
        if (log)
        {
            AppendLog("Quick VST selection cleared.");
        }

        RebuildVstNodeList();
        RebuildRoutingCanvas();
        return true;
    }
    private int ConnectQuickGroupSources(PluginGroupSnapshot group, IReadOnlyList<QuickGroupEndpoint> sources)
    {
        var count = 0;
        foreach (var source in sources.Where(static endpoint => !endpoint.OutputSide))
        {
            count += ConnectQuickGroupSource(group, source);
        }

        return count;
    }

    private int ConnectQuickGroupDestinations(PluginGroupSnapshot group, IReadOnlyList<QuickGroupEndpoint> destinations)
    {
        var count = 0;
        foreach (var destination in destinations.Where(static endpoint => endpoint.OutputSide))
        {
            count += ConnectQuickGroupDestination(group, destination);
        }

        return count;
    }
    private int ConnectQuickGroupSource(PluginGroupSnapshot group, QuickGroupEndpoint source)
    {
        var count = 0;
        var pinCount = Math.Min(group.InputPins, source.Endpoint.ChannelCount);
        for (var pin = 0; pin < pinCount; pin++)
        {
            var channel = source.Endpoint.Range.Start + pin;
            if (IsInputPatchBypassChannel(source.Mode, channel, out var explanation))
            {
                AppendLog(explanation);
                continue;
            }

            var connection = new CanvasConnectionSnapshot
            {
                Kind = ConnectionEndpointToGroupInput,
                FromKind = PinEndpointSource,
                FromMode = source.Mode,
                FromChannel = channel,
                FromPin = pin,
                ToKind = PinGroupInput,
                ToGroupId = group.Id,
                ToMode = group.Mode,
                ToPin = pin,
                From = EndpointSourceKey(source.Mode, channel),
                To = GroupInputKey(group.Id, pin)
            };
            if (FindGroupEdgeConnection(connection) is not null)
            {
                continue;
            }

            _settings.CanvasConnections.Add(connection);
            SetGroupEdgeConnectionActive(connection, active: true);
            count++;
        }

        return count;
    }

    private int ConnectQuickGroupDestination(PluginGroupSnapshot group, QuickGroupEndpoint destination)
    {
        var count = 0;
        var pinCount = Math.Min(group.OutputPins, destination.Endpoint.ChannelCount);
        for (var pin = 0; pin < pinCount; pin++)
        {
            var channel = destination.Endpoint.Range.Start + pin;
            if (IsInputPatchBypassChannel(destination.Mode, channel, out var explanation))
            {
                AppendLog(explanation);
                continue;
            }

            var connection = new CanvasConnectionSnapshot
            {
                Kind = ConnectionGroupOutputToEndpoint,
                FromKind = PinGroupOutput,
                FromGroupId = group.Id,
                FromMode = group.Mode,
                FromPin = pin,
                ToKind = PinEndpointDestination,
                ToMode = destination.Mode,
                ToChannel = channel,
                ToPin = pin,
                From = GroupOutputKey(group.Id, pin),
                To = EndpointDestinationKey(destination.Mode, channel)
            };
            if (FindGroupEdgeConnection(connection) is not null)
            {
                continue;
            }

            _settings.CanvasConnections.Add(connection);
            SetGroupEdgeConnectionActive(connection, active: true);
            count++;
        }

        return count;
    }
    private void EndpointCard_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not Border { Tag: EndpointDragInfo info } border)
        {
            return;
        }

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            AddQuickGroupEndpoint(info);
            e.Handled = true;
            return;
        }

        if (e.ClickCount > 1)
        {
            ToggleCanvasEndpointPins(info.Mode, info.Endpoint);
            e.Handled = true;
            return;
        }

        ClearCanvasSelectionState();
        RefreshCanvasMultiSelection();
        _draggingEndpointMode = info.Mode;
        _draggingEndpoint = info.Endpoint;
        _draggingEndpointKey = info.Endpoint.Key(info.Mode);
        _endpointDragStartPoint = e.GetPosition(RoutingCanvas);
        _endpointDragStartOffset = EndpointCanvasYOffset(_draggingEndpointKey);
        _endpointDragMoved = false;
        CaptureDragOrigins(_endpointVisualElements.TryGetValue(_draggingEndpointKey, out var elements) ? elements : [border]);
        _endpointDragPinOrigins.Clear();
        for (int channel = info.Endpoint.Range.Start; channel <= info.Endpoint.Range.End; channel++)
            foreach (var key in new[] { EndpointSourceKey(info.Mode, channel), EndpointDestinationKey(info.Mode, channel) })
                if (_pinPositions.TryGetValue(key, out var origin)) _endpointDragPinOrigins[key] = origin;
        border.CaptureMouse();
        e.Handled = true;
    }

    private void EndpointCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (_draggingEndpointKey is null || e.LeftButton != MouseButtonState.Pressed)
        {
            if (_draggingEndpointKey is not null && e.LeftButton != MouseButtonState.Pressed)
            {
                ResetEndpointDragState();
            }

            return;
        }

        var deltaY = e.GetPosition(RoutingCanvas).Y - _endpointDragStartPoint.Y;
        if (Math.Abs(deltaY) > 2.0)
        {
            _endpointDragMoved = true;
        }

        var offset = Math.Max(-320.0, _endpointDragStartOffset + deltaY);
        _settings.EndpointCanvasYOffsets[_draggingEndpointKey] = offset;
        MoveDragElements(0, offset - _endpointDragStartOffset);
        RefreshDraggedEndpointWires(offset - _endpointDragStartOffset);
        UpdateVstCanvasSize();
        e.Handled = true;
    }

    private void EndpointCard_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var endpointMode = _draggingEndpointMode;
        var endpoint = _draggingEndpoint;
        var moved = _endpointDragMoved;
        ResetEndpointDragState();

        if (sender is Border border && border.IsMouseCaptured)
        {
            border.ReleaseMouseCapture();
        }

        if (endpoint is not null && !moved)
        {
            SelectCanvasEndpoint(endpointMode, endpoint);
        }
        else
        {
            FinishVstCanvasDrag();
        }

        e.Handled = true;
    }

    private void EndpointCard_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_draggingEndpointKey is null)
        {
            return;
        }

        ResetEndpointDragState();
        FinishVstCanvasDrag();
    }

    private void ResetEndpointDragState()
    {
        _draggingEndpointKey = null;
        _draggingEndpoint = null;
        _draggingEndpointMode = CallbackMode.None;
        _endpointDragMoved = false;
        _endpointDragPinOrigins.Clear();
        _dragElementOrigins.Clear();
    }

    private void CaptureDragOrigins(IEnumerable<FrameworkElement> elements)
    {
        _dragElementOrigins.Clear();
        foreach (var element in elements)
        {
            var left = Canvas.GetLeft(element);
            var top = Canvas.GetTop(element);
            _dragElementOrigins[element] = new Point(
                double.IsNaN(left) ? 0.0 : left,
                double.IsNaN(top) ? 0.0 : top);
        }
    }

    private bool TryGetDragOriginMinimum(out Point origin)
    {
        origin = default;
        if (_dragElementOrigins.Count == 0)
        {
            return false;
        }

        // Edge-mounted pins extend outside the card; drag from the card, not a pin.
        var card = _dragElementOrigins.Keys.OfType<Border>().FirstOrDefault();
        origin = card is not null ? _dragElementOrigins[card] : new Point(
            _dragElementOrigins.Values.Min(static point => point.X),
            _dragElementOrigins.Values.Min(static point => point.Y));
        return true;
    }

    private void MoveDragElements(double deltaX, double deltaY)
    {
        foreach (var (element, origin) in _dragElementOrigins)
        {
            Canvas.SetLeft(element, origin.X + deltaX);
            Canvas.SetTop(element, origin.Y + deltaY);
            if (element is Ellipse { Tag: CanvasPinInfo pin })
            {
                pin.Point = new Point(origin.X + deltaX + element.Width / 2, origin.Y + deltaY + element.Height / 2);
                _pinPositions[PinPositionKey(pin)] = pin.Point;
            }
        }
    }

    private readonly Dictionary<string, Point> _endpointDragPinOrigins = [];
    private readonly Dictionary<Path, (string From, string To, Border? Badge)> _endpointWirePaths = [];

    private void RefreshDraggedEndpointWires(double deltaY)
    {
        foreach (var (key, origin) in _endpointDragPinOrigins)
            _pinPositions[key] = new Point(origin.X, origin.Y + deltaY);
        RefreshCanvasConnectionPaths(connection =>
            (connection.Kind is ConnectionEndpointToNode or ConnectionEndpointToGroupInput or ConnectionEndpointToEndpoint &&
             _endpointDragPinOrigins.ContainsKey(EndpointSourceKey(connection.FromMode, connection.FromChannel))) ||
            (connection.Kind is ConnectionNodeToEndpoint or ConnectionGroupOutputToEndpoint or ConnectionEndpointToEndpoint &&
             _endpointDragPinOrigins.ContainsKey(EndpointDestinationKey(connection.ToMode, connection.ToChannel))));
        foreach (var (path, wire) in _endpointWirePaths)
        {
            if (!_endpointDragPinOrigins.ContainsKey(wire.From) && !_endpointDragPinOrigins.ContainsKey(wire.To)) continue;
            if (!_pinPositions.TryGetValue(wire.From, out var start) || !_pinPositions.TryGetValue(wire.To, out var end)) continue;
            path.Data = CreateWireGeometry(start, end);
            if (wire.Badge is not { } badge) continue;
            Canvas.SetLeft(badge, (start.X + end.X) * .5 - 13);
            Canvas.SetTop(badge, (start.Y + end.Y) * .5 - 9);
        }
    }

    private void ApplyEngineState()
    {
        RefreshEngineCallbackMode();

        foreach (var settings in _settingsByEndpoint.Values)
        {
            if (IsInputPatchBypassEndpoint(settings.Mode, settings.Endpoint, out _))
            {
                _engine.ClearChannelSettings(settings.Mode, settings.Endpoint);
            }
            else
            {
                _engine.ApplyChannelSettings(settings);
            }
        }

        var routes = AllDirectRoutes().ToArray();
        _engine.ApplyRoutes(routes);
        UpdateRouteSummary();
    }

    private void UpdateRouteSummary()
    {
        var routes = AllDirectRoutes().ToArray();
        var normalRouteCount = routes.Count(static route => route.Mode == CallbackMode.Input);
        var mainCallbackRouteCount = routes.Count(static route => route.Mode == CallbackMode.Main);
        RouteSummaryTextBlock.Text = routes.Length == 0
            ? "No direct routes armed."
            : $"{routes.Length} direct route(s) armed. Input+Output: {normalRouteCount}. Main callback: {mainCallbackRouteCount}.";
        CrossRouteSummaryTextBlock.Text = routes.Length == 0
            ? "Route selected input channels directly to output buses, with optional mute-normal."
            : $"{routes.Length} direct route(s) armed after the VST section. Input+Output: {normalRouteCount}. Main callback: {mainCallbackRouteCount}.";
    }

    private void AppendLog(string message)
    {
        RuntimeLog.Write(message);
        LogTextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message}{Environment.NewLine}");
        LogTextBox.ScrollToEnd();
        if (LogTextBox.IsVisible)
        {
            QueueStableVerticalScrollBarStyle(LogTextBox);
        }
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_isShuttingDown && _settings.CloseToTray)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        _shutdownWatchdog.Arm();
        _shutdownWatchdog.SetStage("closing the main window");
        base.OnClosing(e);
        if (e.Cancel)
        {
            _shutdownWatchdog.Cancel();
            _isShuttingDown = false;
            return;
        }

        _isShuttingDown = true;
        // Preserve the current layout and last captured plugin data before any
        // native call can block. The normal full save below still captures live data.
        _shutdownWatchdog.SetStage("saving the cached workspace");
        PrepareSettingsForSave();
        FxHostSettingsStore.Save(_settings);
        _shutdownWatchdog.SetStage("removing the VoiceMeeter button");
        RemoveVoicemeeterCustomButton();
    }

    protected override void OnClosed(EventArgs e)
    {
        _shutdownWatchdog.Arm();
        _shutdownWatchdog.SetStage("stopping meters and diagnostics");
#if FXHOST_REWORKED
        StopReworked();
#endif
        ClearPendingPluginRestores();
        StopEndpointMeters();
        StopEndpointPeakWatches();
        StopDspPerformance();
        _isShuttingDown = true;
        _updateLifetime.Cancel();
        _updateLifetime.Dispose();
        _shutdownWatchdog.SetStage("removing the VoiceMeeter button");
        RemoveVoicemeeterCustomButton();
        _shutdownWatchdog.SetStage("applying pending channel changes");
        FlushQueuedChannelChanges();
        _channelApplyTimer.Stop();
        _pluginRestoreTimer.Stop();
        _statusTimer.Stop();
        _saveTimer.Stop();
        StopPluginStateAutosave();
        _canvasHistoryTimer?.Stop();
        _pluginEditHistoryTimer?.Stop();
        _startupDelayTimer?.Stop();
        CloseFloatingPluginPanel();
        _shutdownWatchdog.SetStage("saving live plugin settings");
        SaveSettings();
        _shutdownWatchdog.SetStage("closing auxiliary windows");
        _vbanTextListener?.Dispose();
        _vfxCommandsWindow?.Close();
        CloseSignalMonitors();
        _shutdownWatchdog.SetStage("stopping the native audio engine");
        _engine.Dispose();
        DisposeTrayIcon();
        _shutdownWatchdog.SetStage("finishing application shutdown");
        RuntimeLog.Write("FX Host shutdown cleanup completed.");
        base.OnClosed(e);
    }
}
