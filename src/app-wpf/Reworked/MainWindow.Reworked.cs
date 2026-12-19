using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Elka.VoiceMeeterFxHost.App;

public partial class MainWindow
{
    private sealed record ChainMeter(EndpointMeterAddress Address, EndpointMeterView View, EndpointPeakIndicator Indicator);
    private ChainMeter[][] _visibleMeterGroups = [];
    private ChainWindow? _movingChain;
    private DispatcherTimer? _dragMeterTimer;
    private readonly Dictionary<string, ChainWindow> _chains = [];
    private IReadOnlyList<PluginChoice> _chainPlugins = [];
    private ReworkedPipe? _chainPipe;
    private bool _chainRefreshQueued;

    // Leave the 60 Hz peak reader running. During the native move loop, yield
    // to input instead of asking WPF to redraw every monitor refresh.
    private void UpdateChainMeterCadence()
    {
        CompositionTarget.Rendering -= RenderEndpointMeters;
        _dragMeterTimer?.Stop();
        if (!_endpointMeterRendering || _isShuttingDown) return;
        if (_movingChain == null)
        {
            CompositionTarget.Rendering += RenderEndpointMeters;
            return;
        }
        if (_dragMeterTimer == null)
        {
            _dragMeterTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
            _dragMeterTimer.Tick += RenderEndpointMeters;
        }
        _dragMeterTimer.Start();
    }

    private void StartReworked()
    {
        var graph = new ReworkedGraph(_kind, _settings);
        _chainPipe = new ReworkedPipe(Dispatcher, id => OpenChain(id),
            (id, pluginId) => OpenChainEditor(id, pluginId, OpenPluginEditorWithSavedData), graph.Snapshot(IsPluginFailed));
        StartRemote();
    }

    private bool OpenChainEditor(string id, string pluginId, Action<PluginNodeSnapshot> open)
    {
        if (_isShuttingDown || _loading || PluginBrowserBusy) return false;
        // The mixer can still be displaying a previous snapshot after a reroute or slot reuse.
        var graph = new ReworkedGraph(_kind, _settings);
        if (!graph.Nodes.TryGetValue(pluginId, out var node) || !graph.Owners(pluginId).Contains(id) ||
            node.MissingPlugin || IsPluginFailed(node)) return false;
        open(node);
        return true;
    }

    private void StopReworked()
    {
        _remote?.Dispose();
        _remote = null;
        _chainPipe?.Dispose();
        _chainPipe = null;
        foreach (var window in _chains.Values.ToArray()) window.Close();
        _visibleMeterGroups = [];
    }

    private void QueueChainRefresh()
    {
        if (_chainRefreshQueued || _isShuttingDown || (_chainPipe == null && _chains.Count == 0)) return;
        _chainRefreshQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _chainRefreshQueued = false;
            if (_isShuttingDown) return;
            var graph = new ReworkedGraph(_kind, _settings);
            _chainPipe?.Publish(graph.Snapshot(IsPluginFailed));
            _remote?.Refresh(graph);
            foreach (var window in _chains.Values.ToArray())
            {
                if (!graph.Endpoints.Contains(window.Endpoint)) window.Close();
                else window.Refresh(graph);
            }
        }, DispatcherPriority.Background);
    }

    private Button CreateChainPicker(Window menu)
    {
        var button = CreateSaveManagerButton("Open FX Chain");
        button.Style = (Style)FindResource("RouteButton");
        button.Click += (_, _) =>
        {
            var graph = new ReworkedGraph(_kind, _settings);
            var popup = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
            foreach (var ep in graph.Endpoints)
            {
                if (ep.Id == "bus:0") popup.Items.Add(new Separator());
                popup.Items.Add(CreateNodeMenuItem($"{ep.Endpoint.Name}  ({graph.Members(ep.Id).Count})", () =>
                {
                    menu.Close();
                    OpenChain(ep.Id);
                }));
            }
            popup.IsOpen = true;
        };
        return button;
    }

    private void OpenChain(CallbackMode mode, IoEndpoint endpoint)
    {
        var graph = new ReworkedGraph(_kind, _settings);
        if (graph.Endpoints.FirstOrDefault(ep => ep.Mode == mode && ep.Endpoint == endpoint) is { } ep)
            OpenChain(ep.Id);
    }

    private bool OpenChain(string id, bool related = true)
    {
        if (_isShuttingDown || _loading) return false;
        var graph = new ReworkedGraph(_kind, _settings);
        var ep = graph.Endpoints.FirstOrDefault(item => item.Id == id);
        if (ep == null) return false;
        var area = SystemParameters.WorkArea;
        ChainWindow Show(ChainEndpoint endpoint, ChainWindow? after)
        {
            if (_chains.TryGetValue(endpoint.Id, out var old) && old.Endpoint != endpoint) old.Close();
            if (!_chains.TryGetValue(endpoint.Id, out var window))
            {
                window = new ChainWindow(this, endpoint);
                _chains.Add(endpoint.Id, window);
                window.Closed += (_, _) =>
                {
                    _chains.Remove(endpoint.Id);
                    QueueEndpointMeterUpdate();
                };
                window.Refresh(graph);
                window.Width = Math.Min(area.Width, Math.Clamp(window.DiagramWidth + 24, 640, 1140));
                window.Height = Math.Min(area.Height, Math.Clamp(window.DiagramHeight + 111, 264, 560));
                window.Left = after?.Left ?? area.Left + (area.Width - window.Width) / 2;
                window.Top = after == null ? area.Top + (area.Height - window.Height) / 3 :
                    after.Top + after.ActualHeight + 8;
                if (window.Top + window.Height > area.Bottom && after != null)
                    window.Top = Math.Max(area.Top, after.Top - window.Height - 8);
                AuxiliaryWindowPlacement.PrepareChain(window, $"Reworked:{_kind}:{endpoint.Id}");
                window.Show();
            }
            if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
            return window;
        }
        var primary = Show(ep, null);
        var anchor = primary;
        if (related)
            foreach (var other in graph.Related(id).Distinct())
                anchor = Show(graph.Endpoints.First(item => item.Id == other), anchor);
        primary.Activate();
        return true;
    }

    private Point FreeCanvasPoint(CallbackMode mode)
    {
        var occupied = _settings.PluginNodes.Where(n => n.Mode == mode)
            .Select(n => new Rect(n.X, n.Y, VstNodeWidth, VstNodeHeight(n)))
            .Concat(_settings.PluginGroups.Where(g => g.Mode == mode)
                .Select(g => new Rect(g.X, g.Y, VstGroupWidth, VstGroupHeight(g)))).ToArray();
        for (int i = 0; ; i++)
        {
            var point = new Point(306 + (i % 4) * 148, 90 + (i / 4) * 108);
            if (!occupied.Any(rect => rect.IntersectsWith(new Rect(point, new Size(126, 94))))) return point;
        }
    }

    private void ConnectChain(ChainEndpoint endpoint, List<CanvasPinInfo> items, bool send, bool receive)
    {
        if (PluginBrowserBusy || IsInputPatchBypassEndpoint(endpoint.Mode, endpoint.Endpoint, out _)) return;
        var source = new QuickGroupEndpoint(endpoint.Mode, endpoint.Endpoint, false);
        var destination = new QuickGroupEndpoint(endpoint.Mode, endpoint.Endpoint, true);
        var before = _settings.CanvasConnections.ToList();
        if (items.Count == 0)
        {
            if (!send || !receive) return;
            ConnectQuickEndpointPassthroughs([source], [destination]);
        }
        else
        {
            if (send)
            {
                if (items[0].Group is { } first) ConnectQuickGroupSource(first, source);
                else ConnectQuickSourcesToNode(items[0].Node!, [source]);
            }
            for (int i = 1; i < items.Count; i++)
            {
                var from = items[i - 1];
                var to = items[i];
                int count = Math.Min(from.Node?.OutputPins ?? from.Group!.OutputPins,
                    to.Node?.MainInputPins ?? to.Group!.InputPins);
                for (int pin = 0; pin < count; pin++)
                    ConnectQuickOrderedPins(QuickOrderedPin(from, pin, true), QuickOrderedPin(to, pin, false));
            }
            if (receive)
            {
                if (items[^1].Group is { } last) ConnectQuickGroupDestination(last, destination);
                else ConnectQuickNodeToDestinations(items[^1].Node!, [destination]);
            }
        }
        RefreshOpenGroupEditors(before);
        RefreshEngineCallbackMode();
        RebuildRoutingCanvas();
        QueueSave();
    }
}
