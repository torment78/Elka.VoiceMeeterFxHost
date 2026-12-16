using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;

namespace Elka.VoiceMeeterFxHost.App;

public partial class MainWindow
{
    private readonly List<(EndpointMeterAddress Address, EndpointMeterView View, EndpointPeakState Peak, EndpointPeakIndicator Indicator)> _endpointMeters = [];
    private readonly Dictionary<EndpointMeterAddress, EndpointMeterView> _endpointMeterViewsForRebuild = [];
    private readonly Dictionary<(VoicemeeterKind Kind, EndpointMeterAddress Address), EndpointPeakState> _endpointPeakStates = [];
    private readonly float[] _endpointMeterPeaks = new float[8];
    private bool _endpointMetersInitialized;
    private volatile bool _endpointMeterRendering;
    private long _endpointMeterRenderBucket = -1;
    private EndpointMeterReader? _endpointMeterReader;
    private IEndpointPeakSource _endpointPeakSource = new NativeEndpointPeakSource();
    private bool _endpointMeterUpdateQueued;

    private void InitializeEndpointMeters()
    {
        if (_endpointMetersInitialized) return;
        _endpointMetersInitialized = true;
        IsVisibleChanged += (_, _) => UpdateEndpointMeterActivity();
        StateChanged += (_, _) => UpdateEndpointMeterActivity();
        RoutingCanvas.IsVisibleChanged += (_, _) => QueueEndpointMeterUpdate();
        UpdateEndpointMeterActivity();
    }

    private void RenderEndpointMeters(object? sender, EventArgs args)
    {
        if (!_endpointMeterRendering || _endpointMeterReader is not { } reader) return;
        if (reader.Failure is { } failure)
        {
            StopEndpointMeters();
            AppendLog($"Endpoint meters unavailable: {failure.Message}");
            return;
        }
        long timestamp = Stopwatch.GetTimestamp();
        long bucket = timestamp / Math.Max(1, Stopwatch.Frequency / EndpointMeterReader.RefreshHz);
        if (bucket == _endpointMeterRenderBucket) return;
        _endpointMeterRenderBucket = bucket;
        double now = timestamp / (double)Stopwatch.Frequency;
#if FXHOST_REWORKED
        for (int i = 0; i < _visibleMeterGroups.Length; i++)
        {
            bool fresh = reader.Take(i, _endpointMeterPeaks);
            foreach (var item in _visibleMeterGroups[i])
            {
                item.View.Advance(fresh ? _endpointMeterPeaks : null, now);
                item.Indicator.Refresh();
            }
        }
#else
        for (int i = 0; i < _endpointMeters.Count; i++)
        {
            var item = _endpointMeters[i];
            bool fresh = reader.Take(i, _endpointMeterPeaks);
            item.View.Advance(fresh ? _endpointMeterPeaks : null, now);
            item.Indicator.Refresh();
        }
#endif
    }

    private void StopEndpointMeterRendering()
    {
#if FXHOST_REWORKED
        _dragMeterTimer?.Stop();
#endif
        if (_endpointMeterRendering) CompositionTarget.Rendering -= RenderEndpointMeters;
        _endpointMeterRendering = false;
        _endpointMeterRenderBucket = -1;
    }

    private void QueueEndpointMeterUpdate()
    {
        if (!_endpointMetersInitialized || _endpointMeterUpdateQueued || _isShuttingDown) return;
        _endpointMeterUpdateQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _endpointMeterUpdateQueued = false;
            UpdateEndpointMeterActivity();
        }, DispatcherPriority.Background);
    }

    private void UpdateEndpointMeterActivity()
    {
        if (!_endpointMetersInitialized) return;
        SyncEndpointPeakWatches();
        _endpointPeakDisplayActive = !_isShuttingDown && IsVisible && WindowState != WindowState.Minimized &&
            RoutingCanvas.IsVisible && _workspaceView == WorkspaceView.Vst;
#if FXHOST_REWORKED
        var chainMeters = _chains.Values.Where(w => w.IsVisible && w.WindowState != WindowState.Minimized)
            .SelectMany(w => w.Meters).ToArray();
        var targets = _endpointPeakDisplayActive
            ? _endpointMeters.Select(m => new ChainMeter(m.Address, m.View, m.Indicator)).Concat(chainMeters)
            : chainMeters;
        _endpointPeakDisplayActive |= chainMeters.Length != 0;
        _visibleMeterGroups = targets.GroupBy(m => m.Address).Select(g => g.ToArray()).ToArray();
#endif
        PollEndpointPeakHolds();
        if (_endpointPeakDisplayActive)
        {
            RefreshEndpointPeakIndicators();
        }
#if FXHOST_REWORKED
        if (!_settings.NodeVuMetersEnabled || _isShuttingDown || _visibleMeterGroups.Length == 0) { StopEndpointMeters(); return; }
        var addresses = _visibleMeterGroups.Select(group => group[0].Address).ToArray();
#else
        bool active = _settings.NodeVuMetersEnabled && !_isShuttingDown && IsVisible && WindowState != WindowState.Minimized &&
            RoutingCanvas.IsVisible && _workspaceView == WorkspaceView.Vst && _endpointMeters.Count > 0;
        if (!active) { StopEndpointMeters(); return; }
        var addresses = _endpointMeters.Select(item => item.Address).ToArray();
#endif
        if (_endpointMeterReader?.Matches(addresses) != true)
        {
            StopEndpointMeters();
            _endpointMeterReader = new EndpointMeterReader(addresses, _endpointPeakSource, PollEndpointPeakHolds);
        }
        if (!_endpointMeterRendering)
        {
            _endpointMeterRendering = true;
#if FXHOST_REWORKED
            UpdateChainMeterCadence();
#else
            CompositionTarget.Rendering += RenderEndpointMeters;
#endif
        }
    }

    private void StopEndpointMeters()
    {
        StopEndpointMeterRendering();
        _endpointMeterReader?.Dispose();
        _endpointMeterReader = null;
        Array.Clear(_endpointMeterPeaks);
        foreach (var item in _endpointMeters) item.View.Clear();
    }

    private void DrawEndpointMeters(IoEndpoint endpoint, CallbackMode mode, bool outputSide,
        int pinCount, double x, double y, Border card, List<FrameworkElement> elements)
    {
        int stream = _vstCanvasMode == CallbackMode.Main || IsInputDirectOutputVstView()
            ? 2 : mode == CallbackMode.Output ? 1 : 0;
        var address = new EndpointMeterAddress(stream, outputSide, endpoint.Range.Start, endpoint.ChannelCount);
        var hue = SignalMonitorHue(mode, endpoint, outputSide);
        double labelEdge = VstCardPinInset + EndpointPinLabelOffset + EndpointPinLabelWidth + EndpointMeterLabelGap;
        var view = _endpointMeterViewsForRebuild.TryGetValue(address, out var previous) && previous.Matches(pinCount, hue)
            ? previous : new EndpointMeterView(pinCount, hue);
        view.Width = VstEndpointCardWidth - labelEdge - EndpointMeterOuterInset;
        Canvas.SetLeft(view, x + (outputSide ? labelEdge : EndpointMeterOuterInset));
        Canvas.SetTop(view, VstCardPinY(y, 0) - EndpointMeterView.RowHeight / 2);
        if (_settings.NodeVuMetersEnabled)
        {
            RoutingCanvas.Children.Add(view);
            elements.Add(view);
        }
        var key = (_kind, address);
        if (!_endpointPeakStates.TryGetValue(key, out var peak))
            _endpointPeakStates[key] = peak = new EndpointPeakState();
        var indicator = new EndpointPeakIndicator(peak, card.Background, card.BorderBrush,
            $"{endpoint.Name} / {(outputSide ? "returned output" : "incoming input")}", () =>
            {
                _peakHoldSession.Reset(address);
                RefreshEndpointPeakIndicators();
            });
        Canvas.SetLeft(indicator, x + (outputSide ? 5 : VstEndpointCardWidth - EndpointPeakIndicator.Diameter - 5));
        Canvas.SetTop(indicator, y + 7);
        RoutingCanvas.Children.Add(indicator);
        elements.Add(indicator);
        _endpointMeters.Add((address, view, peak, indicator));
    }

    private TextBlock EndpointCardTitle(IoEndpoint endpoint, int pinCount)
    {
        string name = endpoint.Name;
        if (endpoint.ChannelCount > 2)
        {
            if (name.StartsWith('A') && name.EndsWith(" 8ch", StringComparison.Ordinal)) name = name[..^4];
            if (name.StartsWith('B')) name = name.Split(' ', 2)[0];
        }
        var title = new TextBlock { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        title.Inlines.Add(new Run(name));
        if (endpoint.ChannelCount > 2)
            title.Inlines.Add(new Run(pinCount > 2 ? $" EXP {pinCount}" : " Min")
            {
                FontSize = 11,
                FontWeight = FontWeights.Normal,
                Foreground = (System.Windows.Media.Brush)FindResource("MutedTextBrush")
            });
        return title;
    }
}
