using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace Elka.VoiceMeeterFxHost.App;

internal interface IChainLayout
{
    Dictionary<string, Point> CapturePositions();
    void RestorePositions(IReadOnlyDictionary<string, Point> positions);
}

public partial class MainWindow
{
    private sealed partial class ChainWindow : Window, IChainLayout
    {
        private const string Send = "send", Return = "return";
        private readonly MainWindow _host;
        private readonly Canvas _canvas = new() { AllowDrop = true, Focusable = true, ClipToBounds = true };
        private readonly ScrollViewer _scroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, CanContentScroll = false };
        private readonly TextBlock _status = new() { VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(12, 0, 8, 0) };
        private readonly Dictionary<string, Point> _positions = [];
        private readonly Dictionary<string, Canvas> _cards = [];
        private readonly Dictionary<string, (Canvas Card, Point Offset)> _anchors = [];
        private readonly List<(Path Path, CanvasConnectionSnapshot? Cable, Func<Geometry> Geometry)> _wires = [];
        private readonly List<string> _selection = [];
        private readonly HashSet<CanvasConnectionSnapshot> _selectedWires = [];
        private readonly HashSet<string> _staged = [];
        private ReworkedGraph _graph = null!;
        internal ChainEndpoint Endpoint { get; }
        internal readonly List<ChainMeter> Meters = [];
        internal double DiagramWidth => _canvas.Width;
        internal double DiagramHeight => _canvas.Height;
        private Brush Ink(string key) => (Brush)_host.FindResource(key);
        private bool Busy => _host.PluginBrowserBusy || _host._isShuttingDown;
        private bool Patched => _host.IsInputPatchBypassEndpoint(Endpoint.Mode, Endpoint.Endpoint, out _);
        private int Stream => Endpoint.Mode == CallbackMode.Output ? 1 : 0;

        Dictionary<string, Point> IChainLayout.CapturePositions() =>
            _positions.Where(p => _cards.ContainsKey(p.Key)).ToDictionary();

        void IChainLayout.RestorePositions(IReadOnlyDictionary<string, Point> positions)
        {
            // Restore visual positions only. Membership and cable order come from the live graph.
            _positions.Clear();
            foreach (var (id, point) in positions)
            {
                if (id == Send || !(point.X is >= 0 and <= 100000 && point.Y is >= 0 and <= 100000)) continue;
                if (!_cards.ContainsKey(id))
                {
                    // A VST can have been placed here before the user wired it.
                    var mode = _graph.Nodes.GetValueOrDefault(id)?.Mode ?? _graph.Groups.GetValueOrDefault(id)?.Mode;
                    if (mode != Endpoint.Mode || _graph.Card(id) != id || _graph.Owners(id).Any()) continue;
                    _staged.Add(id);
                }
                _positions[id] = point;
            }
            Refresh(_graph);
        }

        internal ChainWindow(MainWindow host, ChainEndpoint endpoint)
        {
            _host = host;
            Endpoint = endpoint;
            Title = $"{endpoint.Endpoint.Name} | FX Host for Reworked";
            Icon = host.Icon;
            Background = Ink("WindowBackgroundBrush");
            Foreground = Ink("TextBrush");
            MinWidth = 485;
            MinHeight = 222;
            UseLayoutRounding = true;
            WindowStartupLocation = WindowStartupLocation.Manual;
            SourceInitialized += (_, _) => (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(MoveHook);
            var layout = new DockPanel();
            var bar = new DockPanel { Margin = new Thickness(12, 9, 12, 9) };
            var name = new TextBlock { Text = endpoint.Endpoint.Name, FontSize = 16,
                FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            bar.Children.Add(name);
            var add = new Button { Content = "+  Add VST", Style = (Style)FindResource("VstButton"), MinWidth = 98 };
            add.Click += (_, _) => ChoosePlugin(add);
            DockPanel.SetDock(add, Dock.Right);
            bar.Children.Add(add);
            var back = new Button { Content = "\uE7A7", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Width = 34, Padding = new Thickness(0), ToolTip = "Back (all canvases)", Margin = new Thickness(0, 0, 8, 0) };
            back.Click += (_, _) => _host.ApplyCanvasHistory();
            DockPanel.SetDock(back, Dock.Right);
            bar.Children.Add(back);
            _status.Foreground = Ink("MutedTextBrush");
            bar.Children.Add(_status);
            DockPanel.SetDock(bar, Dock.Top);
            layout.Children.Add(bar);
            _canvas.Background = Ink("FieldBrush");
            _scroll.Content = _canvas;
            _canvas.VerticalAlignment = VerticalAlignment.Top;
            _canvas.HorizontalAlignment = HorizontalAlignment.Left;
            _scroll.ScrollChanged += (_, e) =>
            {
                if (e.ViewportWidthChange != 0 && _cards.Count > 0) ResizeEdges();
            };
            _scroll.Background = _canvas.Background;
            layout.Children.Add(new Border { Child = _scroll, BorderBrush = Ink("StrokeBrush"),
                BorderThickness = new Thickness(0, 1, 0, 0) });
            Content = layout;
            PreviewMouseLeftButtonDown += (_, _) => _host.CommitCanvasHistory();
            _canvas.DragOver += _host.RoutingCanvas_DragOver;
            _canvas.Drop += OnDrop;
            _canvas.MouseLeftButtonDown += BackgroundDown;
            _canvas.MouseMove += MovePointer;
            _canvas.MouseLeftButtonUp += ReleasePointer;
            _canvas.LostMouseCapture += (_, e) => { if (ReferenceEquals(e.OriginalSource, _canvas)) EndGesture(); };
            _canvas.MouseRightButtonDown += (_, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, _canvas)) { ShowActions(); e.Handled = true; }
            };
            PreviewKeyDown += Shortcuts;
            StateChanged += (_, _) => _host.QueueEndpointMeterUpdate();
            IsVisibleChanged += (_, _) => _host.QueueEndpointMeterUpdate();
            Closed += (_, _) => { SetMoving(false); EndGesture(); Meters.Clear(); };
        }

        private IntPtr MoveHook(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            // WM_MOVING is specific to a window drag, unlike a resize, canvas edit or position restore.
            if (message == 0x0216) SetMoving(true);
            else if (message is 0x0232 or 0x001F) SetMoving(false); // WM_EXITSIZEMOVE / WM_CANCELMODE
            return IntPtr.Zero;
        }

        private void SetMoving(bool moving)
        {
            if (moving == ReferenceEquals(_host._movingChain, this)) return;
            _host._movingChain = moving ? this : null;
            _host.UpdateChainMeterCadence();
        }

        private Popup? ChoosePlugin(FrameworkElement anchor)
        {
            if (Busy) return null;
            var search = new TextBox { Margin = new Thickness(0, 0, 0, 6), ToolTip = "Search scanned VSTs" };
            var list = new ListBox { Height = 240, DisplayMemberPath = nameof(PluginChoice.Name) };
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(list, ScrollBarVisibility.Auto);
            VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling);
            list.Resources[typeof(ScrollBar)] = FindResource("StableVerticalScrollBar");
            list.Loaded += _host.StableScrollHost_Loaded;
            var panel = new DockPanel { Width = 330 };
            DockPanel.SetDock(search, Dock.Top);
            panel.Children.Add(search);
            var choose = new Button { Content = "Add VST", Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(choose, Dock.Bottom);
            panel.Children.Add(choose);
            panel.Children.Add(list);
            var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, StaysOpen = false,
                Child = new Border { Child = panel, Background = Ink("PanelBrush"), BorderBrush = Ink("StrokeBrush"),
                    BorderThickness = new Thickness(1), Padding = new Thickness(10) } };
            void Filter()
            {
                list.ItemsSource = _host._chainPlugins.Where(p =>
                    p.Name.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
                list.SelectedIndex = list.Items.Count > 0 ? 0 : -1;
                choose.IsEnabled = list.Items.Count > 0;
                choose.Content = choose.IsEnabled ? "Add VST" : "No matching scanned VSTs";
            }
            async Task Add()
            {
                if (!popup.IsOpen || Busy || list.SelectedItem is not PluginChoice choice) return;
                popup.IsOpen = false;
                await AddAsync(choice, null);
            }
            search.TextChanged += (_, _) => Filter();
            choose.Click += async (_, _) => await Add();
            list.MouseDoubleClick += async (_, _) => await Add();
            panel.PreviewKeyDown += async (_, e) =>
            {
                if (e.Key == Key.Enter) { e.Handled = true; await Add(); }
                else if (e.Key == Key.Escape) { e.Handled = true; popup.IsOpen = false; }
                else if (e.Key == Key.Down && search.IsKeyboardFocused) { e.Handled = true; list.Focus(); }
            };
            popup.Opened += (_, _) => search.Focus();
            Deactivated += ClosePicker;
            void ClosePicker(object? sender, EventArgs args) => popup.IsOpen = false;
            popup.Closed += (_, _) => Deactivated -= ClosePicker;
            Filter();
            popup.IsOpen = true;
            return popup;
        }

        private async Task AddAsync(PluginChoice choice, Point? at)
        {
            _status.Text = "Loading " + choice.Name;
            var node = await _host.AddPluginNodeAsync(choice, _host.FreeCanvasPoint(Endpoint.Mode), chainMode: Endpoint.Mode);
            if (node == null) { _status.Text = "Could not add VST. See Log."; return; }
            Stage(node, at);
        }

        private async void OnDrop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            if (Busy) return;
            var point = e.GetPosition(_canvas);
            if (_host._settings.CanvasAutomaticGrouping && CardAt(point) is { } target && Item(target)?.Group is { } group)
            {
                if (PluginChoiceFromDrag(e.Data) is { } plugin) await _host.AddPluginNodeAsync(plugin, point, group);
                else await _host.DropPluginFilesAsync(DroppedPluginPaths(e.Data), point, group);
                return;
            }
            if (PluginChoiceFromDrag(e.Data) is { } choice) await AddAsync(choice, point);
            else await _host.DropPluginFilesAsync(DroppedPluginPaths(e.Data), _host.FreeCanvasPoint(Endpoint.Mode),
                chainMode: Endpoint.Mode, onAdded: node =>
                {
                    Stage(node, point);
                    point.Offset(32, 80);
                });
        }

        private void Stage(PluginNodeSnapshot node, Point? at)
        {
            if (!IsLoaded) return;
            var id = ReworkedGraph.Key(node);
            _staged.Add(id);
            if (at.HasValue) _positions[id] = new Point(Math.Max(18, at.Value.X - CardWidth / 2), Math.Max(28, at.Value.Y - 20));
            _host.QueueChainRefresh();
            Dispatcher.BeginInvoke(() =>
            {
                if (_cards.TryGetValue(id, out var card)) card.BringIntoView();
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        internal void Refresh(ReworkedGraph graph)
        {
            EndGesture();
            _graph = graph;
            // Keep a cut chain editable in this window. Do not retain
            // a slot that has been recycled, grouped or moved to an unrelated strip.
            _staged.RemoveWhere(id => (!graph.Nodes.ContainsKey(id) && !graph.Groups.ContainsKey(id))
                || graph.Card(id) != id || (graph.Owners(id).Any() && !graph.Owners(id).Contains(Endpoint.Id)));
            var ids = graph.Cards(Endpoint.Id).ToList();
            _staged.UnionWith(ids);
            ids.AddRange(_staged.Except(ids).OrderBy(id => _positions.GetValueOrDefault(id).X).ToArray());
            _selection.RemoveAll(id => id != Send && id != Return && !ids.Contains(id));
            _selectedWires.RemoveWhere(c => !_host._settings.CanvasConnections.Contains(c));
            _canvas.Children.Clear();
            _cards.Clear(); _anchors.Clear(); _wires.Clear(); Meters.Clear();
            DrawDiagram(ids);
            ResizeEdges();
            _selectedWires.RemoveWhere(c => !_wires.Any(w => w.Cable == c));
            UpdateSelection();
            _host.QueueEndpointMeterUpdate();
        }

        private CanvasPinInfo? Item(string id)
        {
            if (_graph.Nodes.TryGetValue(id, out var node) && _host._settings.PluginNodes.Contains(node))
                return new CanvasPinInfo { Node = node, Mode = node.Mode };
            if (_graph.Groups.TryGetValue(id, out var group) && _host._settings.PluginGroups.Contains(group))
                return new CanvasPinInfo { Group = group, Mode = group.Mode };
            return null;
        }

        private List<CanvasPinInfo> SelectedItems() => _selection.Select(Item).OfType<CanvasPinInfo>().ToList();

        private void Connect()
        {
            var items = SelectedItems();
            if (Busy || items.Any(i => i.Node?.MissingPlugin == true)) return;
            _host.ConnectChain(Endpoint, items, _selection.Contains(Send), _selection.Contains(Return));
            ClearSelection();
        }

        private void Group()
        {
            var items = SelectedItems();
            if (Busy || items.Count < 2 || items.Any(item => item.Node == null)) return;
            if (_host.CreateCanvasGroup(items.Select(i => i.Node!).ToList()) is { } group)
                _staged.Add(ReworkedGraph.Key(group));
        }

        private void Delete(bool onlyCables)
        {
            if (Busy) return;
            var items = onlyCables ? [] : SelectedItems();
            var cables = _selectedWires.Where(_host._settings.CanvasConnections.Contains).ToHashSet();
            if (onlyCables)
                foreach (var c in _graph.Cables)
                    if (_selection.Contains(c.From == Endpoint.Id ? Send : _graph.Card(c.From)) &&
                        _selection.Contains(c.To == Endpoint.Id ? Return : _graph.Card(c.To)) &&
                        _host._settings.CanvasConnections.Contains(c.Wire)) cables.Add(c.Wire);
            if (items.Count == 0 && cables.Count == 0) return;
            var before = _host._settings.CanvasConnections.ToList();
            foreach (var item in items)
                if (item.Node is { } n) _host.CaptureNodeForUndo(n);
                else foreach (var member in _host.GroupMembers(item.Group!)) _host.CaptureNodeForUndo(member);
            foreach (var wire in cables) _host.DisconnectCanvasConnectionCore(wire);
            foreach (var item in items)
                if (item.Node is { } node) _host.RemovePluginNodeCore(node);
                else _host.DeletePluginGroupWithMembersCore(item.Group!);
            ClearSelection();
            _host.ClearCanvasSelectionState();
            _host.RefreshOpenGroupEditors(before);
            _host.FinishCanvasRemoval();
        }

        private void Shortcuts(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { EndGesture(); ClearSelection(); }
            else if (e.Key == Key.Delete) Delete(Keyboard.Modifiers.HasFlag(ModifierKeys.Control));
            else if (e.Key == Key.Enter) Connect();
            else if (e.Key == Key.Z && Keyboard.Modifiers == ModifierKeys.Control) _host.ApplyCanvasHistory();
            else return;
            e.Handled = true;
        }

        private void ShowActions()
        {
            var menu = new ContextMenu { PlacementTarget = _canvas, Placement = PlacementMode.MousePoint };
            var items = SelectedItems();
            if (_selection.Count >= 2)
                menu.Items.Add(_host.CreateNodeMenuItem("Connect Selection", Connect));
            if (items.Count >= 2 && items.All(i => i.Node != null))
                menu.Items.Add(_host.CreateNodeMenuItem("Create Group", Group));
            if (_selectedWires.Count > 0 || _selection.Count >= 2)
                menu.Items.Add(_host.CreateNodeMenuItem("Remove Cables", () => Delete(true)));
            if (items.Count + _selectedWires.Count > 0)
                menu.Items.Add(_host.CreateNodeMenuItem("Delete Selection", () => Delete(false)));
            menu.Items.Add(_host.CreateNodeMenuItem("Add VST", () => ChoosePlugin(_canvas)));
            menu.Items.Add(_host.CreateNodeMenuItem("Arrange Chain", ArrangeChain));
            menu.IsOpen = true;
        }

        private void ArrangeChain()
        {
            _positions.Clear();
            Refresh(_graph);
        }
    }
}
