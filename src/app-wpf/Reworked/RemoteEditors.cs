using System.Collections.Concurrent;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Elka.VoiceMeeterFxHost.App;

public partial class MainWindow
{
    private sealed partial class RemoteController
    {
        private sealed record Invitation(RemotePeer Peer, string Request, Guid Instance, Window Window, DispatcherTimer Timeout);
        private readonly Dictionary<Guid, Invitation> _invitations = [];
        private readonly ConcurrentDictionary<Guid, RemoteEditorStream> _editors = new();
        private readonly Dictionary<Guid, long> _asked = [];
        private readonly bool _canStream;

        private void EditorCommand(RemotePeer peer, RemoteRequest request)
        {
            if (!_canStream || !_control) throw new RemoteFault("EDITORS_DISABLED", "Remote editors unavailable.");
            if (request.Type == "FX_OPEN_EDITOR")
            {
                var id = Instance(request);
                var node = Resolve(id);
                var formats = EditorFormats.Read(request.Payload);
                int fps = request.Payload.TryGetProperty("preferredFps", out _) ? request.Int("preferredFps", 1, 60) : 30;
                var device = Server.PairedDevice(peer);
                if (_editors.Count + _invitations.Count >= _options.MaxEditors ||
                    _editors.Values.Any(e => e.Instance == id || e.Owner.Device == peer.Device) ||
                    _invitations.Values.Any(i => i.Instance == id || i.Peer.Device == peer.Device))
                    throw new RemoteFault("BUSY", "Editor request already active or session limit reached.");
                if (_asked.TryGetValue(peer.Connection, out long last) && Environment.TickCount64 - last < (device.AskBeforeEditor ? 5000 : 500))
                    throw new RemoteFault("RATE_LIMIT", "Wait before requesting an editor again.");
                _asked[peer.Connection] = Environment.TickCount64;
                if (device.AskBeforeEditor) Invite(peer, request.Id, id, node, fps, formats);
                else OpenSharedEditor(peer, request.Id, id, node, fps, formats);
                return;
            }
            if (request.Type == "FX_CLOSE_EDITOR") { CloseEditor(OwnedEditor(peer, request).Id, request.Id); return; }
            var active = OwnedEditor(peer, request);
            Resolve(active.Instance);
            active.Input(request);
            peer.Send("ACK", request.Id, new { editorSessionId = active.Id, sequence = request.Int("sequence", 1, int.MaxValue) });
        }

        private RemoteEditorStream OwnedEditor(RemotePeer peer, RemoteRequest request)
        {
            if (!_canStream || !_control) throw new RemoteFault("EDITORS_DISABLED", "Remote editors unavailable.");
            if (!Guid.TryParseExact(request.Required("editorSessionId"), "D", out var session) ||
                !_editors.TryGetValue(session, out var active) || active.Owner != peer)
                throw new RemoteFault("STALE_EDITOR", "Not your active editor.");
            return active;
        }

        private async Task DispatchPointer(RemotePeer peer, RemoteRequest request)
        {
            var active = OwnedEditor(peer, request);
            if (request.Text("action") == "pointerMove") await active.Move(request).ConfigureAwait(false);
            else active.Input(request);
            peer.ReplyToBatch(request, "ACK", r => new { editorSessionId = active.Id, sequence = r.Int("sequence", 1, int.MaxValue) });
        }

        private void Invite(RemotePeer peer, string request, Guid id, PluginNodeSnapshot node, int fps, EditorFormats formats)
        {
            var body = new StackPanel { Margin = new Thickness(16) };
            var consent = new Window
            {
                Title = "FX Host Remote", Width = 395, SizeToContent = SizeToContent.Height, Content = body,
                ResizeMode = ResizeMode.NoResize, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.CenterScreen, Background = _host.ThemeBrushOr("PanelBrush", "#1A2025")
            };
            var label = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = _host.ThemeBrushOr("TextBrush", "#FFFFFF"),
                Margin = new Thickness(0, 0, 0, 12) };
            var device = Server.PairedDevice(peer).Name;
            label.Text = $"{device} ({peer.Address}) wants to view and control {node.DisplayName} / ID {node.InstanceId}. " +
                "Only approve a device you trust.";
            body.Children.Add(label);
            var allow = _host.CreateSaveManagerButton("Allow this editor");
            var close = _host.CreateSaveManagerButton("Decline");
            close.Margin = new Thickness(0, 8, 0, 0);
            body.Children.Add(allow);
            body.Children.Add(close);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            var invite = new Invitation(peer, request, id, consent, timer);
            _invitations.Add(id, invite);
            timer.Tick += (_, _) =>
            {
                if (!_invitations.Remove(id)) return;
                consent.Close();
                peer.Send("FX_EDITOR_ERROR", request, new { instanceId = id, code = "APPROVAL_TIMEOUT", message = "Approval timed out." });
            };
            close.Click += (_, _) => consent.Close();
            consent.Closed += (_, _) =>
            {
                timer.Stop();
                if (_invitations.Remove(id))
                    peer.Send("FX_EDITOR_ERROR", request, new { instanceId = id, code = "DECLINED", message = "Local user declined." });
            };
            allow.Click += (_, _) =>
            {
                if (!_invitations.Remove(id)) return;
                consent.Close();
                OpenSharedEditor(peer, request, id, node, fps, formats);
            };
            consent.Show();
            timer.Start();
            peer.Send("ACK", request, new { instanceId = id, pendingApproval = true });
        }

        private void OpenSharedEditor(RemotePeer peer, string request, Guid id, PluginNodeSnapshot node, int fps, EditorFormats formats)
        {
            RemoteEditorStream? stream = null;
            bool opened = false;
            try
            {
                if (_disposed || !_control || _host._loading || _host.PluginBrowserBusy || _host._isShuttingDown)
                    throw new RemoteFault("BUSY", "Host busy.");
                Server.PairedDevice(peer);
                if (Resolve(id) != node) throw new RemoteFault("STALE_INSTANCE", "Plugin changed.");
                JsonElement native = default;
                if (_host._engine.IsPluginEditorOpen(node.Slot))
                    native = Control(node, "window 0");
                else
                    _host.OpenPluginEditorCore(node, () =>
                    {
                        var mode = _options.OffscreenEditors ? 1 : 0;
                        native = Control(node, $"open {mode} {node.Name} - ID {node.InstanceId}");
                        return $"{node.DisplayName}: remote editor opened.";
                    });
                opened = native.GetProperty("created").GetBoolean();
                var target = new RemoteEditorTarget((nint)native.GetProperty("handle").GetInt64(),
                    native.GetProperty("processId").GetInt32(),
                    child => Control(Resolve(id), $"guard 0 {child}"), native.GetProperty("parked").GetBoolean());
                stream = new RemoteEditorStream(Server, peer, id, target, opened, fps, formats);
                stream.Start(request, (finished, error) =>
                    _host.Dispatcher.BeginInvoke(() => CloseEditor(finished.Id, null, error)));
                if (!_editors.TryAdd(stream.Id, stream)) throw new RemoteFault("BUSY", "Session already exists.");
                UpdateSharing();
            }
            catch (Exception ex)
            {
                stream?.Dispose();
                if (opened && _host._settings.PluginNodes.Contains(node)) _host._engine.ClosePluginEditor(node.Slot);
                var code = ex is RemoteFault fault ? fault.Code : "EDITOR_UNAVAILABLE";
                peer.Send("FX_EDITOR_ERROR", request, new { instanceId = id, code, message = "Editor session was not started." });
            }
        }

        private void UpdateSharing()
        {
            var sessions = _editors.Keys.ToArray();
            _host._trayController?.UpdateSharing(sessions.Length, () => _host.PostTrayAction(() =>
            {
                foreach (var session in sessions) CloseEditor(session, null);
            }));
        }

        internal void StopSharing(string device)
        {
            foreach (var stream in _editors.Values.Where(s => s.Owner.Device == device).ToArray())
                CloseEditor(stream.Id, null);
        }

        private void CloseEditor(Guid session, string? request, string? error = null)
        {
            if (!_editors.TryRemove(session, out var stream)) return;
            stream.Dispose();
            UpdateSharing();
            if (stream.OpenedHere && stream.Target.IsCurrent && _instances.TryGetValue(stream.Instance, out var node) &&
                _host._settings.PluginNodes.Contains(node) && _ids[node].Slot == node.Slot && !_host._isShuttingDown)
            {
                try
                {
                    var current = Control(node, "window 0");
                    if ((nint)current.GetProperty("handle").GetInt64() == stream.Target.Window)
                        _host._engine.ClosePluginEditor(node.Slot);
                }
                catch (RemoteFault) { }
            }
            if (error != null) stream.Owner.Send("FX_EDITOR_ERROR", request, new { editorSessionId = session, code = error,
                message = error == "ENCODER_FAILED" ? "H.264 unavailable. Reopen with JPEG_TLS." :
                    "Editor streaming stopped. Check the local editor and capture support." });
            stream.Owner.Send("FX_EDITOR_CLOSED", request, new { editorSessionId = session });
        }

        private void ReleaseEditors(RemotePeer? owner)
        {
            if (owner != null) _asked.Remove(owner.Connection);
            foreach (var invite in _invitations.Values.Where(i => owner == null || i.Peer == owner).ToArray()) invite.Window.Close();
            foreach (var item in _editors.Where(e => owner == null || e.Value.Owner == owner).ToArray()) CloseEditor(item.Key, null);
        }
    }
}
