using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;

namespace Elka.VoiceMeeterFxHost.App;

public partial class MainWindow
{
    private sealed partial class ChainWindow
    {
        private Point _origin;
        private readonly Dictionary<string, Point> _dragging = [];
        private Rectangle? _box;
        private Path? _preview;
        private CanvasPinInfo? _source;
        private bool _gestureActive;

        private void ClearSelection()
        {
            _selection.Clear();
            _selectedWires.Clear();
            UpdateSelection();
        }

        private void UpdateSelection()
        {
            var accent = Ink("VolumeAccentBrush");
            foreach (var (id, card) in _cards)
            {
                bool selected = _selection.Contains(id);
                var frame = (Border)card.Children[0];
                frame.BorderBrush = selected ? accent : _outlines[id];
                frame.BorderThickness = new Thickness(selected ? 2 : 1.5);
                Panel.SetZIndex(card, selected ? 2 : 1);
            }
            foreach (var (path, cable, _) in _wires)
            {
                if (cable == null) continue;
                bool selected = _selectedWires.Contains(cable);
                path.Stroke = selected ? accent : _cableColors[CanvasConnectionKey(cable)];
                path.StrokeThickness = selected ? 4.4 : 2.4;
            }
            int total = _selection.Count + _selectedWires.Count;
            _status.Text = Patched ? "Bus only / Use Output FX" : total > 0 ? $"{total} selected" :
                $"{_cards.Count - 2} {(_cards.Count == 3 ? "processor" : "processors")}  /  {Endpoint.Endpoint.ChannelCount} channels";
        }

        private void BeginGesture(MouseButtonEventArgs e)
        {
            _canvas.Focus();
            _origin = e.GetPosition(_canvas);
            _gestureActive = _canvas.CaptureMouse();
        }

        private void StartMove(string id, MouseButtonEventArgs e)
        {
            if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                if (!_selection.Remove(id)) _selection.Add(id);
                _canvas.Focus();
                UpdateSelection();
                return;
            }
            if (!_selection.Contains(id)) { ClearSelection(); _selection.Add(id); }
            UpdateSelection();
            if (id == Send) return;
            BeginGesture(e);
            if (!_gestureActive) return;
            foreach (var selected in _selection.Where(key => id == Return ? key == Return : key is not Send and not Return))
                _dragging[selected] = new Point(Canvas.GetLeft(_cards[selected]), Canvas.GetTop(_cards[selected]));
        }

        private void StartCable(string key, CanvasPinInfo pin, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (Busy || Patched || !CanStartWire(pin)) return;
            BeginGesture(e);
            if (!_gestureActive) return;
            _source = pin;
            pin.Point = Anchor(key);
            _preview = _host.CreateWirePath(pin.Point, _origin, true, _host.WireStrokeBrush(_host.PinHueKey(pin)));
            Panel.SetZIndex(_preview, 5);
            _canvas.Children.Add(_preview);
        }

        private void BackgroundDown(object sender, MouseButtonEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, _canvas)) return;
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) ClearSelection();
            _canvas.Focus();
            if (!_host._settings.CanvasBoxSelectionEnabled) return;
            BeginGesture(e);
            if (!_gestureActive) return;
            _box = new Rectangle { Stroke = Ink("DelayAccentBrush"), StrokeThickness = 1,
                Fill = new SolidColorBrush(Color.FromArgb(34, 34, 166, 179)), IsHitTestVisible = false };
            Panel.SetZIndex(_box, 6);
            Put(_canvas, _box, _origin.X, _origin.Y);
        }

        private void MovePointer(object sender, MouseEventArgs e)
        {
            if (!_gestureActive) return;
            var point = e.GetPosition(_canvas);
            if (_preview != null && _source != null)
                _preview.Data = CreateWireGeometry(_source.Point, point);
            else if (_box != null)
            {
                var rect = new Rect(_origin, point);
                Canvas.SetLeft(_box, rect.Left);
                Canvas.SetTop(_box, rect.Top);
                _box.Width = rect.Width;
                _box.Height = rect.Height;
            }
            else if (_dragging.Count > 0) MoveCards(point - _origin);
        }

        private void MoveCards(Vector delta)
        {
            // A click to select or expand the return must not pin it.
            if (_dragging.ContainsKey(Return) && !_positions.ContainsKey(Return) &&
                Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            foreach (var (id, location) in _dragging)
            {
                var moved = ClearInput(location + delta, _cards[id]);
                Place(_cards[id], moved);
                _positions[id] = moved;
            }
            ResizeEdges();
            if (_dragging.ContainsKey(Return)) _positions[Return] = Bounds(_cards[Return]).Location;
        }

        private string? CardAt(Point point, string? except = null) => _cards.FirstOrDefault(pair =>
            pair.Key != except && pair.Key is not Send and not Return &&
            new Rect(Canvas.GetLeft(pair.Value), Canvas.GetTop(pair.Value), pair.Value.Width, pair.Value.Height)
                .Contains(point)).Key;

        private void ReleasePointer(object sender, MouseButtonEventArgs e)
        {
            if (!_gestureActive) return;
            var point = e.GetPosition(_canvas);
            var source = _source;
            bool box = _box != null;
            string? moved = _dragging.Count == 1 ? _dragging.Keys.First() : null;
            EndGesture();
            if (!Busy && _host._settings.CanvasAutomaticGrouping && moved != null &&
                (point - _origin).Length > 4 && Item(moved)?.Node is { } dropped &&
                CardAt(point, moved) is { } target && Item(target) is { } destination)
            {
                if (destination.Group is { } group) _host.AddNodeToGroup(dropped, group);
                else if (destination.Node is { } first && MessageBox.Show(this,
                    $"Create a group from {first.DisplayName} and {dropped.DisplayName}?", "Create VST Group",
                    MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes &&
                    _host.CreateCanvasGroup([first, dropped]) is { } created)
                    _staged.Add(ReworkedGraph.Key(created));
            }
            if (source != null && !Busy)
            {
                // Capture stays with the sender. Resolve the actual destination window
                // in screen coordinates so the two monitors may have different DPIs.
                var screen = _canvas.PointToScreen(point);
                foreach (var window in _host._chains.Values.OrderByDescending(w => w == this))
                {
                    if (window.Endpoint.Mode != Endpoint.Mode || !window.IsVisible ||
                        window.WindowState == WindowState.Minimized || window.Patched) continue;
                    var local = window._canvas.PointFromScreen(screen);
                    if (window.InputHitTest(window.PointFromScreen(screen)) is not Shape { Tag: CanvasPinInfo to }) continue;
                    if (window != this && !((to.Node != null && IsSidechainVisualInputPin(to.Node, to.Pin)) ||
                        (to.Group != null && to.Pin >= GroupSidechainPinBase))) continue;
                    to.Point = local;
                    if (CanCompleteWire(source, to)) _host.ConnectCanvasPins(source, to);
                    break;
                }
            }
            if (box && (point - _origin).Length > 4)
            {
                var rect = new Rect(_origin, point);
                foreach (var (id, card) in _cards.OrderBy(p => Canvas.GetLeft(p.Value)))
                {
                    if (id is Send or Return) continue;
                    if (rect.IntersectsWith(new Rect(Canvas.GetLeft(card), Canvas.GetTop(card), card.Width, card.Height))
                        && !_selection.Contains(id)) _selection.Add(id);
                }
                var geometry = new RectangleGeometry(rect);
                foreach (var (path, cable, _) in _wires)
                    if (cable != null && geometry.FillContainsWithDetail(path.Data.GetWidenedPathGeometry(new Pen(Brushes.Black, 3)))
                        != IntersectionDetail.Empty) _selectedWires.Add(cable);
                UpdateSelection();
                if (_selection.Count + _selectedWires.Count > 0) ShowActions();
            }
            e.Handled = true;
        }

        private void EndGesture()
        {
            if (!_gestureActive) return;
            _gestureActive = false;
            if (_preview != null) _canvas.Children.Remove(_preview);
            if (_box != null) _canvas.Children.Remove(_box);
            _dragging.Clear();
            _box = null;
            _source = null;
            _preview = null;
            if (_canvas.IsMouseCaptured) _canvas.ReleaseMouseCapture();
        }
    }
}
