#if FXHOST_REWORKED
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace Elka.VoiceMeeterFxHost.App;

public partial class MainWindow
{
    internal void CheckReworked()
    {
        var initial = _interactionChecks;
        var nativeBefore = CanvasInteractionChecks.NativeAudioAttempts;
        var placementFile = Path.Combine(AppContext.BaseDirectory, "placements", Guid.NewGuid().ToString("N"), "windows.json");
        AuxiliaryWindowPlacement.Install(placementFile);
        var mic = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Input, _kind)[0];
        var aux = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Input, _kind)[6];
        var bus = VoicemeeterIoLayout.GetEndpoints(CallbackMode.Output, _kind)[0];
        var gate = new PluginNodeSnapshot { Slot = 9, InstanceId = 4, Name = "Pro-G", PluginStateBase64 = "private-state" };
        var eq = new PluginNodeSnapshot { Slot = 0, InstanceId = 5, Name = "Pro-Q 4", CustomName = "Mic EQ" };
        var comp = new PluginNodeSnapshot { Slot = 3, InstanceId = 2, Name = "Pro-C 2", SidechainInputPins = 2, InputPins = 4 };
        var limiter = new PluginNodeSnapshot { Slot = 5, InstanceId = 8, Name = "Limiter", Mode = CallbackMode.Output };
        _settings.PluginNodes = [eq, comp, limiter, gate];
        _settings.CanvasConnections.Clear();
        _settings.NodeVuMetersEnabled = true;
        ConnectQuickSourcesToNode(gate, [new(CallbackMode.Input, mic, false)]);
        ConnectQuickNodeToDestinations(eq, [new(CallbackMode.Input, mic, true)]);
        ConnectQuickSourcesToNode(comp, [new(CallbackMode.Input, aux, false)]);
        ConnectQuickNodeToDestinations(comp, [new(CallbackMode.Input, aux, true)]);
        ConnectQuickSourcesToNode(limiter, [new(CallbackMode.Output, bus, false)]);
        for (int pin = 0; pin < 2; ++pin)
        {
            var source = QuickOrderedPin(new CanvasPinInfo { Mode = gate.Mode, Node = gate }, pin, true);
            ConnectQuickOrderedPins(source, QuickOrderedPin(new CanvasPinInfo { Mode = eq.Mode, Node = eq }, pin, false));
            ConnectQuickOrderedPins(source, new CanvasPinInfo { Kind = PinNodeInput, Mode = comp.Mode, Node = comp, Pin = pin });
        }
        var graph = new ReworkedGraph(_kind, _settings);
        CheckRemoteChains(graph, gate, eq);
        Assert(graph.Endpoints.Count == 16, "All Potato strips and buses");
        Assert(graph.Members("strip:0").SequenceEqual([ReworkedGraph.Key(gate), ReworkedGraph.Key(eq)]), "Cable order, not slot or insertion order");
        Assert(graph.Members("strip:6").SequenceEqual([ReworkedGraph.Key(comp)]), "Sidechain sender excluded");
        Assert(graph.Members("bus:0").SequenceEqual([ReworkedGraph.Key(limiter)]), "Separate bus mode, same channel numbers");
        Assert(graph.Related("strip:0").Distinct().SequenceEqual(["strip:6"]), "Remote sidechain");
        Assert(graph.Cables.Count(c => c.Sidechain && c.Link == "SC1") == 2, "Stereo sidechain pair");
        Assert(!OpenChain("strip:88") && _chains.Count == 0, "Invalid strip ignored");
        Assert(OpenChain("strip:0") && _chains.Count == 2, "Opens both sidechain windows");
        Assert(OpenChain("strip:6") && _chains.Count == 2, "Reuses existing windows");
        var first = _chains["strip:0"];
        var second = _chains["strip:6"];
        first.VerifyView(4, 2, "mic");
        second.VerifyView(3, 2, "aux");
        var mainLayout = _settings.PluginNodes.Select(n => (n.X, n.Y)).ToList();
        var chainBefore = _settings.CanvasConnections.ToList();
        var eqId = ReworkedGraph.Key(eq);
        var layout = first.VerifyCompactLayout(eqId);
        first.Close();
        AuxiliaryWindowPlacement.Install(placementFile);
        OpenChain("strip:0", false);
        first = _chains["strip:0"];
        first.VerifyRestoredLayout(layout, eqId);
        var pending = new PluginNodeSnapshot { Slot = 12, Name = "Unwired" };
        _settings.PluginNodes.Add(pending);
        first.StageForTest(pending);
        var stagedId = ReworkedGraph.Key(pending);
        var staged = ((IChainLayout)first).CapturePositions()[stagedId];
        first.Close();
        AuxiliaryWindowPlacement.Install(placementFile);
        OpenChain("strip:0", false);
        first = _chains["strip:0"];
        Assert(((IChainLayout)first).CapturePositions()[stagedId] == staged, "Unwired VST stays in its original strip window");
        _settings.PluginNodes.Remove(pending);
        first.Refresh(graph);
        Assert(!((IChainLayout)first).CapturePositions().ContainsKey(stagedId), "Removed VST no longer staged");
        Assert(mainLayout.SequenceEqual(_settings.PluginNodes.Select(n => (n.X, n.Y))) &&
            chainBefore.SequenceEqual(_settings.CanvasConnections), "Chain positions never change the main diagram or graph");
        first.VerifyPluginPicker();
        _endpointPeakSource = new MeterTestSource();
        InitializeEndpointMeters();
        first.VerifyWindowMovement();
        Assert(first.Meters.Count == 2 && second.Meters.Count == 2, "Send and return meter views");
        Assert(first.Meters[0].Address.Stream == 0 && first.Meters[1].Address.OutputSide, "Input callback addresses");
        var original = _settings.CanvasConnections.ToArray();
        var loop = new DispatcherFrame();
        var work = VerifyPipe();
        work.ContinueWith(_ => Dispatcher.BeginInvoke(() => loop.Continue = false));
        Dispatcher.PushFrame(loop);
        work.GetAwaiter().GetResult();
        Assert(_chains["bus:0"].Meters[0].Address.Stream == 1, "Pipe opened A1 with output stream");
        Assert(original.SequenceEqual(_settings.CanvasConnections), "Opening windows never edits wiring");
        _chains["bus:0"].VerifyEditing(limiter);
        Assert(original.Where(c => c.FromMode == CallbackMode.Input).SequenceEqual(
            _settings.CanvasConnections.Where(c => c.FromMode == CallbackMode.Input)), "Bus edits keep input graph unchanged");

        var group = new PluginGroupSnapshot { Mode = CallbackMode.Input, Name = "Mic" };
        PluginGroupRouting.AddMembers(group, [gate, eq], _settings.PluginNodes, _settings.PluginGroups,
            _settings.CanvasConnections, appendChain: false);
        graph = new ReworkedGraph(_kind, _settings);
        Assert(graph.Cards("strip:0").SequenceEqual([ReworkedGraph.Key(group)]), "Group displayed once");
        Assert(graph.Members("strip:0").SequenceEqual([ReworkedGraph.Key(gate), ReworkedGraph.Key(eq)]), "Group mapping exposes real plugin order");
        Assert(graph.Related("strip:6").Contains("strip:0"), "Sidechain through group port");
        first.Refresh(graph);
        first.VerifyView(3, 2, "group");
        Assert(OpenChainEditor("strip:0", ReworkedGraph.Key(eq), node => Assert(node == eq, "Correct grouped member")),
            "Grouped VST editor is addressable via its original ID");
        StopReworked();
        StopEndpointMeters();
        StopEndpointPeakWatches();
        Assert(_chains.Count == 0, "No orphaned windows on shutdown");
        Assert(CanvasInteractionChecks.NativeAudioAttempts == nativeBefore, "Windows and edits do not call a detached audio engine");
        Console.WriteLine($"PASS: {_interactionChecks - initial} Reworked checks; isolated graph, real WPF windows and pipe. No audio engine.");

        async Task VerifyPipe()
        {
            var name = $"FxHost.Test.{Guid.NewGuid():N}";
            var editors = new List<PluginNodeSnapshot>();
            using var pipe = new ReworkedPipe(Dispatcher, key => OpenChain(key),
                (id, pluginId) => OpenChainEditor(id, pluginId, editors.Add), graph.Snapshot(IsPluginFailed), name);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            async Task<NamedPipeClientStream> Request(string request)
            {
                var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
                await client.ConnectAsync(timeout.Token);
                await client.WriteAsync(Encoding.UTF8.GetBytes(request + "\n"), timeout.Token);
                return client;
            }
            using var watch = await Request("{\"v\":1,\"op\":\"watch\"}");
            using var reader = new StreamReader(watch);
            var data = await reader.ReadLineAsync(timeout.Token);
            Assert(data != null && data.Contains("Mic EQ") && !data.Contains("private-state"), "Wire contract includes labels, excludes plugin state");
            gate.Bypassed = true;
            pipe.Publish(graph.Snapshot(IsPluginFailed));
            Assert((await reader.ReadLineAsync(timeout.Token))!.Contains("\"bypassed\":true"), "Watcher receives edits");
            foreach (var op in new[] { "delete", "open" })
            {
                using var action = await Request(JsonSerializer.Serialize(new { v = 1, op, id = "bus:0" }));
                using var response = new StreamReader(action);
                using var reply = JsonDocument.Parse((await response.ReadLineAsync(timeout.Token))!);
                Assert(reply.RootElement.GetProperty("ok").GetBoolean() == (op == "open"), $"Command {op}");
            }
            async Task<bool> Editor(string id, string? pluginId)
            {
                using var action = await Request(JsonSerializer.Serialize(new { v = 1, op = "openEditor", id, pluginId }));
                using var response = new StreamReader(action);
                using var reply = JsonDocument.Parse((await response.ReadLineAsync(timeout.Token))!);
                return reply.RootElement.GetProperty("ok").GetBoolean();
            }
            var count = _chains.Count;
            var alias = eq.CustomName;
            eq.CustomName = gate.DisplayName;
            Assert(await Editor("strip:0", ReworkedGraph.Key(eq)) && editors.Single() == eq,
                "An identical VST name still opens the selected instance");
            eq.CustomName = alias;
            Assert(!await Editor("strip:6", ReworkedGraph.Key(gate)), "Sidechain is not chain membership");
            Assert(!await Editor("strip:0", null) && !await Editor("strip:0", "vst:removed"), "Reject missing VST IDs");
            Assert(await Editor("bus:0", ReworkedGraph.Key(limiter)) && editors.Last() == limiter,
                "Bus VST opens independently of input channels");
            var savedWires = _settings.CanvasConnections;
            _settings.CanvasConnections = savedWires.Where(w => w.FromMode != CallbackMode.Output).ToList();
            try
            {
                Assert(!await Editor("bus:0", ReworkedGraph.Key(limiter)), "Reject stale clicks after disconnection");
            }
            finally { _settings.CanvasConnections = savedWires; }
            Assert(editors.Count == 2 && _chains.Count == count, "Only valid editor clicks dispatch; no chain window created");
        }
    }

    private sealed partial class ChainWindow
    {
        internal void StageForTest(PluginNodeSnapshot pending)
        {
            Stage(pending, new Point(390, 280));
            Refresh(new ReworkedGraph(_host._kind, _host._settings));
        }

        private void DragTo(string id, Point point)
        {
            _dragging[id] = Bounds(_cards[id]).Location;
            MoveCards(point - _dragging[id]);
            _dragging.Clear();
        }

        internal Dictionary<string, Point> VerifyCompactLayout(string id)
        {
            var before = Bounds(_cards[Return]);
            DragTo(Return, before.Location);
            _host.Assert(!_positions.ContainsKey(Return), "Click does not pin the output");
            DragTo(id, new Point(205, 178));
            _host.Assert(Bounds(_cards[Return]).Left < before.Left, "Wrapping a VST pulls the output back");
            DragTo(Return, new Point(184, 178));
            _host.Assert(!Bounds(_cards[Return]).IntersectsWith(Bounds(_cards[id])), "Output clears second row");
            DragTo(Return, new Point(423, 170));
            DragTo(id, new Point(197, 164));
            Width += 60;
            UpdateLayout();
            _host.Assert(Bounds(_cards[Return]).Location == new Point(423, 170), "Manual output stays put on resize");
            return ((IChainLayout)this).CapturePositions();
        }

        internal void VerifyRestoredLayout(Dictionary<string, Point> expected, string id)
        {
            UpdateLayout();
            _host.Assert(expected.Count == 3 && expected.All(p => Bounds(_cards[p.Key]).Location == p.Value),
                "Second row and manual output survive closing and reading the placement file again");
            _host.Assert(Bounds(_cards[id]).Location == new Point(197, 164), "VST layout restored by identity");
            ArrangeChain();
            _host.Assert(!_positions.ContainsKey(Return), "Arrange restores automatic output");
            DragTo(id, new Point(504, 156));
            _host.Assert(Bounds(_cards[Return]).Left == 504 + Pitch, "Output follows the rightmost VST again");
        }

        internal void VerifyWindowMovement()
        {
            Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var reader = _host._endpointMeterReader;
            bool handled = false;
            void Message(int code) => MoveHook(IntPtr.Zero, code, IntPtr.Zero, IntPtr.Zero, ref handled);
            Message(0x0231);
            _host.Assert(reader != null && _host._endpointMeterRendering && _host._dragMeterTimer == null,
                "Resize alone does not throttle the meters");
            Message(0x0216);
            var timer = _host._dragMeterTimer;
            _host.Assert(timer is { IsEnabled: true } && timer.Interval == TimeSpan.FromMilliseconds(50),
                "Title-bar motion switches only the display to 20 Hz");
            double x = Left, y = Top;
            var children = _canvas.Children.Cast<UIElement>().ToArray();
            var curves = _wires.Select(w => w.Path.Data).ToArray();
            var meters = Meters.ToArray();
            for (int i = 1; i <= 16; ++i)
            {
                Left = x + i % 8;
                Top = y + i % 4;
                Message(0x0216);
                Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                _host.Assert(children.SequenceEqual(_canvas.Children.Cast<UIElement>()) &&
                    curves.SequenceEqual(_wires.Select(w => w.Path.Data)) && meters.SequenceEqual(Meters),
                    "Moving the strip window retains all cards, meters and cable geometry");
            }
            Message(0x0232);
            _host.Assert(!handled && timer is { IsEnabled: false } && _host._movingChain == null &&
                _host._endpointMeterRendering && ReferenceEquals(reader, _host._endpointMeterReader),
                "Move completion restores rendering and retains the peak reader");
            Message(0x0216);
            Message(0x001F);
            _host.Assert(timer is { IsEnabled: false } && _host._movingChain == null, "Cancelled move restores rendering");
        }

        internal void VerifyPluginPicker()
        {
            var original = _host._chainPlugins;
            _host._chainPlugins = Enumerable.Range(0, 1000).Select(i =>
                new PluginChoice(i, $"Plugin {i:D4} - Long vendor and effect name for the compact list", "VST3")).ToArray();
            var anchor = Descendants(this).OfType<Button>().First(b => b.Content is string s && s.Contains("Add VST"));
            var popup = ChoosePlugin(anchor) ?? throw new InvalidOperationException("Picker unavailable");
            try
            {
                var root = (FrameworkElement)popup.Child;
                void Layout()
                {
                    root.UpdateLayout();
                    Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    root.UpdateLayout();
                }
                Layout();
                var list = Descendants(root).OfType<ListBox>().Single();
                var viewer = Descendants(list).OfType<ScrollViewer>().First();
                var bar = Descendants(viewer).OfType<ScrollBar>().Single(b => b.Orientation == Orientation.Vertical);
                _host.Assert(viewer.ScrollableHeight > 0 && viewer.ScrollableWidth == 0 && bar.IsVisible,
                    "Long plugin names keep a single vertical scrollbar");
                _host.Assert(Descendants(list).OfType<ListBoxItem>().Count() < 100, "Large VST library stays virtualized");
                foreach (double fraction in new[] { 0.0, 0.5, 1.0 })
                {
                    viewer.ScrollToVerticalOffset(viewer.ScrollableHeight * fraction);
                    Layout();
                    var track = (Track)bar.Template.FindName("PART_Track", bar);
                    var thumb = track.Thumb;
                    var chrome = (Border)thumb.Template.FindName("ThumbChrome", thumb);
                    var bounds = chrome.TransformToAncestor(bar).TransformBounds(new Rect(chrome.RenderSize));
                    _host.Assert(double.IsNaN(track.ViewportSize) && Math.Abs(thumb.ActualHeight - 36) < 0.1 &&
                        bounds.Left >= 0 && bounds.Right <= bar.ActualWidth + 0.1 &&
                        bounds.Top >= 0 && bounds.Bottom <= bar.ActualHeight + 0.1 &&
                        chrome.CornerRadius.BottomLeft == 4 && chrome.CornerRadius.BottomRight == 4,
                        $"Add VST thumb stays completely inside its track at {fraction:P0}");
                }
                _host.Assert(viewer.VerticalOffset == viewer.ScrollableHeight &&
                    list.ItemContainerGenerator.ContainerFromIndex(999) != null, "Last VST reachable");
                RenderPluginBrowserElement(root, "reworked-picker-bottom.png");
                var search = Descendants(root).OfType<TextBox>().First();
                search.Text = "Plugin 0999";
                Layout();
                _host.Assert(list.Items.Count == 1 && !bar.IsVisible, "One search result needs no scrollbar");
                search.Clear();
                Layout();
                _host.Assert(bar.IsVisible && ReferenceEquals(bar.Style, FindResource("StableVerticalScrollBar")),
                    "Restoring results keeps rounded scrollbar");
            }
            finally
            {
                popup.IsOpen = false;
                _host._chainPlugins = original;
            }
        }

        internal void VerifyView(int cards, int triangles, string name)
        {
            UpdateLayout();
            _host.Assert(_cards.Count == cards, $"Card count: {name}");
            _host.Assert(_cards.Values.Sum(c => c.Children.OfType<Polygon>().Count()) == triangles, $"Triangles: {name}");
            var image = new RenderTargetBitmap((int)ActualWidth, (int)ActualHeight, 96, 96, PixelFormats.Pbgra32);
            image.Render((Visual)Content);
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(AppContext.BaseDirectory, $"reworked-{name}.png"));
            png.Save(file);
        }

        internal void VerifyEditing(PluginNodeSnapshot node)
        {
            var id = ReworkedGraph.Key(node);
            _selection.AddRange([Send, id, Return]);
            Connect();
            Refresh(new ReworkedGraph(_host._kind, _host._settings));
            _host.Assert(_wires.Count(w => w.Cable != null) == 4, "A1 Enter adds missing stereo return without duplicating inputs");
            _selection.AddRange([Send, id, Return]);
            Delete(true);
            Refresh(new ReworkedGraph(_host._kind, _host._settings));
            _host.Assert(_cards.ContainsKey(id) && _wires.All(w => w.Cable == null), "Disconnected processor stays editable");
            _selection.AddRange([Send, id, Return]);
            Connect();
            Refresh(new ReworkedGraph(_host._kind, _host._settings));
            _host.Assert(_wires.Count(w => w.Cable != null) == 4, "Reconnect cut processor");
            _selection.Add(id);
            Delete(false);
            _host.Assert(!_host._settings.PluginNodes.Contains(node), "Delete removes real node");
        }
    }
}
#endif
