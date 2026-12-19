using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Elka.VoiceMeeterFxHost.App;

public partial class MainWindow
{
    private sealed partial class ChainWindow
    {
        private const double CardWidth = 132, Pitch = 175, FirstPinY = 40, MarginX = 28, Clearance = 16;
        private readonly Dictionary<string, Brush> _outlines = [];
        private readonly Dictionary<string, Brush> _cableColors = [];
        private readonly List<Button> _rightLabels = [];

        private void DrawDiagram(List<string> ids)
        {
            _outlines.Clear();
            _cableColors.Clear();
            _rightLabels.Clear();
            var links = _graph.Cables.Where(c => c.Sidechain &&
                (_graph.Owners(c.From).Contains(Endpoint.Id) || _graph.Owners(c.To).Contains(Endpoint.Id)))
                .Select(c => c.Link!).Distinct().ToList();
            double y = 42 + 22 * links.Count;
            DrawEndpoint(Send, new Point(MarginX, y));
            foreach (var id in ids) DrawProcessor(id, default);
            DrawEndpoint(Return, new Point(MarginX, y));
            PlaceProcessors(ids, y);
            PositionReturn();
            SizeDiagram();
            if (!Patched)
                for (var pin = 0; pin < VisibleEndpointPins; pin++)
                {
                    int channel = Endpoint.Endpoint.Range.Start + pin;
                    if (_host.ChannelHasExplicitGraphConnection(Endpoint.Mode, channel)) continue;
                    var from = EndpointSourceKey(Endpoint.Mode, channel);
                    var to = EndpointDestinationKey(Endpoint.Mode, channel);
                    if (!_anchors.ContainsKey(from) || !_anchors.ContainsKey(to)) continue;
                    var path = _host.CreateNormalledWirePath(Anchor(from), Anchor(to),
                        _host.HueStrokeBrush(_host.EndpointRouteHueKey(Endpoint.Mode, channel)));
                    _wires.Add((path, null, () => ChainCurve(Anchor(from), Anchor(to))));
                    _canvas.Children.Insert(0, path);
                }

            var drawn = new HashSet<(string, bool)>();
            foreach (var cable in _graph.Cables)
            {
                var wire = cable.Wire;
                bool left = _anchors.ContainsKey(wire.From), right = _anchors.ContainsKey(wire.To);
                if (!left && !right) continue;
                if (left && right)
                {
                    AddCable(wire, () => Anchor(wire.From), () => Anchor(wire.To), cable.Sidechain);
                    continue;
                }
                if (!cable.Sidechain || cable.Link == null) continue;
                var local = left ? cable.From : cable.To;
                if (!_graph.Owners(local).Contains(Endpoint.Id)) continue;
                var remote = left ? cable.To : cable.From;
                string? peer = _graph.Owners(remote).FirstOrDefault(key => key != Endpoint.Id);
                var target = _graph.Endpoints.FirstOrDefault(ep => ep.Id == peer);
                var name = _graph.Nodes.GetValueOrDefault(remote)?.DisplayName ?? target?.Endpoint.Name ?? remote;
                var tip = $"{cable.Link}  {(left ? "To" : "From")} {target?.Endpoint.Name} / {name}";
                double lane = 17 + links.IndexOf(cable.Link) * 22;
                var localKey = left ? wire.From : wire.To;
                Func<Point> outside = () => new Point(left ? _canvas.Width : 0, lane);
                Func<Point> inside = () => Anchor(localKey);
                AddCable(wire, left ? inside : outside, left ? outside : inside, true, left);
                if (!drawn.Add((cable.Link, left))) continue;
                var badge = new Button
                {
                    Content = left ? $"{cable.Link}  \u25B6" : $"\u25B6  {cable.Link}", ToolTip = tip,
                    Background = Ink("PanelAltBrush"), BorderBrush = Ink("DelayAccentBrush"),
                    Foreground = Ink("DelayAccentBrush"), Height = 20, MinHeight = 0, Width = 62,
                    Padding = new Thickness(2, 0, 2, 0), FontSize = 11, Cursor = Cursors.Hand
                };
                badge.Click += (_, _) => { if (peer != null) _host.OpenChain(peer, false); };
                if (left) _rightLabels.Add(badge);
                Canvas.SetLeft(badge, left ? _canvas.Width - 72 : 10);
                Canvas.SetTop(badge, lane - 10);
                Panel.SetZIndex(badge, 4);
                _canvas.Children.Add(badge);
            }
        }

        private static Rect Bounds(Canvas card) =>
            new(Canvas.GetLeft(card), Canvas.GetTop(card), card.Width, card.Height);

        private static void Place(Canvas card, Point point)
        {
            Canvas.SetLeft(card, point.X);
            Canvas.SetTop(card, point.Y);
        }

        private Point ClearInput(Point point, Canvas card)
        {
            var input = Bounds(_cards[Send]);
            point.X = Math.Max(14, point.X);
            point.Y = Math.Max(26, point.Y);
            if (point.Y < input.Bottom + Clearance && point.Y + card.Height > input.Top - Clearance)
                point.X = Math.Max(point.X, input.Right + Clearance);
            return point;
        }

        private void PlaceProcessors(List<string> ids, double top)
        {
            // Reserve all known positions first, even if a new VST sorts before them.
            var occupied = new List<Rect>();
            foreach (var id in ids)
            {
                if (!_positions.TryGetValue(id, out var point)) continue;
                var card = _cards[id];
                Place(card, ClearInput(point, card));
                occupied.Add(Bounds(card));
            }
            if (occupied.Count == ids.Count) return;

            // New VSTs fill gaps, then wrap before the output rather than stretching the chain.
            double width = _scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : 1140 - 24;
            double limit = width - MarginX - Pitch + Clearance;
            if (_positions.TryGetValue(Return, out var manual))
            {
                var output = _cards[Return];
                occupied.Add(new Rect(manual, new Size(output.Width, output.Height)));
                limit = manual.X;
            }
            int columns = Math.Max(1, (int)((limit - MarginX - CardWidth - Clearance) / Pitch));
            double rowPitch = ids.Max(id => _cards[id].Height) + 24;
            int cell = 0;
            foreach (var id in ids)
            {
                if (_positions.ContainsKey(id)) continue;
                var card = _cards[id];
                Rect candidate;
                do
                {
                    var point = new Point(MarginX + (1 + cell % columns) * Pitch, top + cell / columns * rowPitch);
                    candidate = new Rect(point, new Size(card.Width, card.Height));
                    cell++;
                } while (occupied.Any(rect => Rect.Inflate(rect, Clearance, Clearance).IntersectsWith(candidate)));
                Place(card, candidate.Location);
                _positions[id] = candidate.Location;
                occupied.Add(candidate);
            }
        }

        private void PositionReturn()
        {
            var output = _cards[Return];
            if (!_positions.TryGetValue(Return, out var point))
            {
                double last = _cards.Where(p => p.Key != Return).Max(p => Canvas.GetLeft(p.Value));
                Place(output, new Point(last + Pitch, Canvas.GetTop(_cards[Send])));
                return;
            }

            // Keep the preferred spot when another card temporarily blocks it.
            point = ClearInput(point, output);
            foreach (var (id, card) in _cards.OrderBy(item => Canvas.GetLeft(item.Value)))
            {
                if (id is Send or Return) continue;
                var other = Bounds(card);
                if (point.Y < other.Bottom + Clearance && point.Y + output.Height > other.Top - Clearance &&
                    point.X + output.Width > other.Left - Clearance)
                    point.X = Math.Max(point.X, other.Right + Clearance);
            }
            Place(output, point);
        }

        private void SizeDiagram()
        {
            _canvas.Width = Math.Max(_scroll.ViewportWidth, _cards.Values.Max(c => Canvas.GetLeft(c) + c.Width) + MarginX);
            _canvas.Height = Math.Max(162, _cards.Values.Max(c => Canvas.GetTop(c) + c.Height) + 38);
        }

        private void ResizeEdges()
        {
            PositionReturn();
            SizeDiagram();
            foreach (var badge in _rightLabels) Canvas.SetLeft(badge, _canvas.Width - 72);
            foreach (var (path, _, geometry) in _wires) path.Data = geometry();
        }

        private int VisibleEndpointPins => _host._settingsByEndpoint.TryGetValue(Endpoint.Endpoint.Key(Endpoint.Mode), out var settings)
            ? settings.CanvasPinCount : Math.Min(2, Endpoint.Endpoint.ChannelCount);

        private void DrawEndpoint(string id, Point point)
        {
            bool returned = id == Return;
            var mode = Endpoint.Mode;
            var endpoint = Endpoint.Endpoint;
            var hue = _host.EndpointDisplayHue(mode, endpoint, returned);
            int count = VisibleEndpointPins;
            var card = Card(id, point, count, endpoint.Name, returned ? "RETURN" : "INPUT",
                _host.HueFillBrush(hue) ?? Ink("PanelBrush"), _host.HueStrokeBrush(hue) ?? Ink("StrokeBrush"),
                () => _host.BuildEndpointContextMenu(mode, endpoint, returned, Stream),
                () => _host.ToggleCanvasEndpointPins(mode, endpoint));
            if (Patched) { card.Opacity = 0.5; card.ToolTip = "Use Output FX for this patch"; return; }
            for (int i = 0; i < endpoint.ChannelCount; ++i)
                AddPin(card, new CanvasPinInfo { Kind = returned ? PinEndpointDestination : PinEndpointSource,
                    Mode = mode, Channel = endpoint.Range.Start + i, Pin = i, Label = endpoint.Name },
                    returned, i, count, EndpointPinLabel(count, i), false);
            var address = new EndpointMeterAddress(Stream, returned, endpoint.Range.Start, endpoint.ChannelCount);
            var view = new EndpointMeterView(count, _host.SignalMonitorHue(mode, endpoint, returned))
                { Width = CardWidth - 42, IsHitTestVisible = false };
            if (_host._settings.NodeVuMetersEnabled) Put(card, view, returned ? 32 : 10, FirstPinY - 5);
            if (!_host._endpointPeakStates.TryGetValue((_host._kind, address), out var peak))
                _host._endpointPeakStates[(_host._kind, address)] = peak = new EndpointPeakState();
            var border = (Border)card.Children[0];
            var indicator = new EndpointPeakIndicator(peak, border.Background, border.BorderBrush, endpoint.Name, () =>
            {
                _host._peakHoldSession.Reset(address);
                _host.RefreshEndpointPeakIndicators();
            });
            Put(card, indicator, returned ? 7 : CardWidth - 19, 9);
            Meters.Add(new ChainMeter(address, view, indicator));
        }

        private void DrawProcessor(string id, Point point)
        {
            var node = _graph.Nodes.GetValueOrDefault(id);
            var group = _graph.Groups.GetValueOrDefault(id);
            if (node == null && group == null) return;
            var members = group == null ? [node!] : _host.GroupMembers(group).ToList();
            var inputs = (node != null ? VisibleNodeInputPinIds(node) : VisibleGroupInputPinIds(group!)).ToList();
            var outputs = (node != null ? VisibleNodeOutputPinIds(node) : VisibleGroupOutputPinIds(group!)).ToList();
            bool failed = members.Any(m => m.MissingPlugin || _host.IsPluginFailed(m));
            var summary = failed ? "FAILED" : node == null ? $"{members.Count} VSTs" :
                !node.Enabled ? "OFF" : node.Bypassed ? "BYPASS" : $"{node.MainInputPins} in / {node.OutputPins} out";
            var card = Card(id, point, Math.Max(inputs.Count, outputs.Count), node?.DisplayName ?? group!.Name,
                summary, node != null ? _host.NodeBackgroundBrush(node) :
                    _host.GroupBackgroundBrush(members, _host.HueFillBrush(_host.GroupDisplayHue(group!))),
                node != null ? _host.PluginCardOutline(node, false) : _host.GroupCardOutline(group!, false),
                () => node != null ? _host.BuildNodeContextMenu(node) : _host.BuildGroupContextMenu(group!),
                () => { if (node != null) _host.OpenPluginEditorWithSavedData(node); else _host.ShowGroupProperties(group!); });
            card.ToolTip = string.Join("\n", members.Select(m => $"{m.DisplayName} / ID {m.InstanceId}"));
            foreach (var input in new[] { true, false })
            {
                var visible = input ? inputs : outputs;
                var all = node != null ? Enumerable.Range(0, input ? NodeInputVisualPinCount(node) : node.OutputPins)
                    : input ? GroupInputPinIds(group!) : GroupOutputPinIds(group!);
                foreach (int pin in all)
                {
                    string label = node == null ? GroupPinLabel(group!, pin, input) :
                        input ? NodeInputPinLabel(node, pin) : NodeOutputPinLabel(node, pin);
                    var info = node == null ? _host.ResolveGroupCanvasPin(group!, pin, input, default, label)
                        : new CanvasPinInfo { Kind = input ? PinNodeInput : PinNodeOutput, Mode = node.Mode, Node = node,
                            Pin = pin, Label = $"{node.DisplayName} {label}" };
                    int row = visible.IndexOf(pin);
                    bool sc = input && (node == null ? pin >= GroupSidechainPinBase : IsSidechainVisualInputPin(node, pin));
                    AddPin(card, info, input, row < 0 ? visible.Count : row, visible.Count, label, sc);
                }
            }
        }

        private Canvas Card(string id, Point point, int rows, string name, string summary,
            Brush fill, Brush outline, Func<ContextMenu> menu, Action open)
        {
            double height = FirstPinY + Math.Max(1, rows - 1) * EndpointMeterView.RowSpacing + 15;
            var card = new Canvas { Width = CardWidth, Height = height, Tag = id };
            var frame = new Border { Width = CardWidth, Height = height, Background = fill, BorderBrush = outline,
                BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(6), Cursor = Cursors.SizeAll };
            Put(card, frame, 0, 0);
            bool endpoint = id is Send or Return;
            Put(card, Label(name, CardWidth - (endpoint ? 44 : 16), 12, Ink("TextBrush"), true), endpoint ? 22 : 8, 6);
            Put(card, Label(summary, CardWidth - 48, 10, summary == "FAILED" ? Ink("DangerBrush") : Ink("MutedTextBrush")),
                24, endpoint ? 21 : FirstPinY - 7);
            frame.MouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (e.ClickCount == 2) { EndGesture(); open(); }
                else StartMove(id, e);
            };
            frame.MouseRightButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (_selection.Contains(id) && _selection.Count > 1) { ShowActions(); return; }
                if (endpoint && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    _host.OpenSignalMonitor(Endpoint.Mode, Endpoint.Endpoint, id == Return, Stream);
                    return;
                }
                var actions = menu();
                actions.PlacementTarget = frame;
                actions.Placement = PlacementMode.MousePoint;
                actions.IsOpen = true;
            };
            Put(_canvas, card, point.X, point.Y);
            _outlines[id] = outline;
            _cards[id] = card;
            return card;
        }

        private static void Put(Canvas parent, FrameworkElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            parent.Children.Add(element);
        }

        private static TextBlock Label(string text, double width, double size, Brush ink, bool bold = false) => new()
        {
            Text = text, Width = width, Foreground = ink, FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false
        };

        private void AddPin(Canvas card, CanvasPinInfo pin, bool input, int row, int count, string text, bool sidechain)
        {
            if (count == 0) return;
            var key = _host.PinPositionKey(pin);
            double x = input ? 0 : CardWidth;
            double y = FirstPinY + Math.Min(row, count - 1) * EndpointMeterView.RowSpacing;
            _anchors[key] = (card, new Point(x, y));
            if (row >= count) return;
            var link = _graph.Cables.FirstOrDefault(c => c.Sidechain && (input ? c.Wire.To : c.Wire.From) == key);
            var ink = sidechain || link != null ? Ink("DelayAccentBrush") : _outlines[(string)card.Tag];
            Shape dot = link == null ? new Ellipse() : new Polygon
                { Points = [new Point(0, 0), new Point(10, 5), new Point(0, 10)], Stretch = Stretch.Fill };
            dot.Width = dot.Height = 11;
            dot.Fill = link == null ? Ink("FieldBrush") : ink;
            dot.Stroke = ink;
            dot.StrokeThickness = 1.5;
            dot.Tag = pin;
            dot.Cursor = Cursors.Hand;
            var peer = link == null ? null : _graph.Owners(input ? link.From : link.To).FirstOrDefault(id => id != Endpoint.Id);
            var other = _graph.Endpoints.FirstOrDefault(ep => ep.Id == peer);
            dot.ToolTip = other == null ? pin.Label : $"{link!.Link} / {(input ? "From" : "To")} {other.Endpoint.Name}";
            dot.MouseLeftButtonDown += (_, e) =>
            {
                if (peer != null && (input || e.ClickCount == 2))
                {
                    e.Handled = true;
                    _host.OpenChain(peer, false);
                }
                else StartCable(key, pin, e);
            };
            dot.MouseRightButtonDown += (_, e) =>
            {
                e.Handled = true;
                var menu = _host.BuildCanvasPinContextMenu(pin);
                menu.PlacementTarget = dot;
                menu.IsOpen = menu.Items.Count > 0;
            };
            Put(card, dot, x - 5.5, y - 5.5);
            Put(card, Label(text, 22, 10, sidechain ? ink : Ink("MutedTextBrush")), input ? 6 : x - 28, y - 7);
        }

        private Point Anchor(string key)
        {
            var (card, offset) = _anchors[key];
            return new Point(Canvas.GetLeft(card) + offset.X, Canvas.GetTop(card) + offset.Y);
        }

        private static PathGeometry ChainCurve(Point start, Point end, bool? outward = null)
        {
            var figure = new PathFigure { StartPoint = start, IsFilled = false };
            if (outward is bool send)
            {
                // Climb in the gap immediately next to the processor, then follow the
                // dedicated link lane to the edge. Both halves use the same SC number.
                var local = send ? start : end;
                var edge = send ? end : start;
                var elbow = new Point(local.X + (send ? 22 : -22), edge.Y);
                var bottom = new Point(elbow.X, local.Y);
                figure.StartPoint = local;
                figure.Segments.Add(new BezierSegment(bottom, elbow, elbow, true));
                figure.Segments.Add(new LineSegment(edge, true));
            }
            else
            {
                double dx = Math.Clamp((end.X - start.X) * 0.48, 12, 80);
                figure.Segments.Add(new BezierSegment(new Point(start.X + dx, start.Y),
                    new Point(end.X - dx, end.Y), end, true));
            }
            return new PathGeometry([figure]);
        }

        private void AddCable(CanvasConnectionSnapshot wire, Func<Point> start, Func<Point> end, bool sc, bool? outward = null)
        {
            var color = sc ? Ink("DelayAccentBrush") : _host.WireStrokeBrush(_host.ConnectionHueKey(wire));
            var path = _host.CreateWirePath(start(), end(), false, color);
            Geometry Geometry() => ChainCurve(start(), end(), outward);
            path.Data = Geometry();
            if (sc) path.StrokeDashArray = new DoubleCollection { 4, 2 };
            path.ToolTip = _host.CanvasConnectionLabel(wire);
            path.MouseLeftButtonDown += (_, e) =>
            {
                _canvas.Focus();
                if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ClearSelection();
                if (!_selectedWires.Add(wire)) _selectedWires.Remove(wire);
                UpdateSelection();
                e.Handled = true;
            };
            path.MouseRightButtonDown += (_, e) =>
            {
                if (!_selectedWires.Contains(wire)) { ClearSelection(); _selectedWires.Add(wire); UpdateSelection(); }
                ShowActions();
                e.Handled = true;
            };
            _cableColors[CanvasConnectionKey(wire)] = color;
            _wires.Add((path, wire, Geometry));
            _canvas.Children.Insert(0, path);
        }
    }
}
