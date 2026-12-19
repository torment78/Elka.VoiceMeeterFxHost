using System.Buffers;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Threading;

namespace Elka.VoiceMeeterFxHost.App;

public partial class MainWindow
{
    private sealed partial class RemoteController
    {
        [DllImport("ElkaVoiceMeeterFxHost.Native.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
        private static extern int ElkaFx_RemoteVstControl(int slot, [MarshalAs(UnmanagedType.LPUTF8Str)] string command,
            [Out] byte[] buffer, int capacity);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern nint GetModuleHandle(string name);

        private static bool NativeAvailable()
        {
            var module = GetModuleHandle("ElkaVoiceMeeterFxHost.Native.dll");
            return module != 0 && NativeLibrary.TryGetExport(module, nameof(ElkaFx_RemoteVstControl), out _);
        }

        private static JsonElement Native(PluginNodeSnapshot node, string command)
        {
            var buffer = ArrayPool<byte>.Shared.Rent(256 * 1024);
            try
            {
                var length = ElkaFx_RemoteVstControl(node.Slot, command, buffer, buffer.Length);
                if (length == -2) throw new RemoteFault("BUSY", "Plugin control is busy.");
                if (length <= 0) throw new RemoteFault("PLUGIN_ERROR", "Plugin does not support this operation.");
                return JsonSerializer.Deserialize<JsonElement>(buffer.AsSpan(0, length));
            }
            catch (Exception ex) when (ex is JsonException or EntryPointNotFoundException or DllNotFoundException)
            {
                throw new RemoteFault("PLUGIN_ERROR", "Remote plugin bridge unavailable.");
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
        }

        internal Func<PluginNodeSnapshot, string, JsonElement> Control = Native;
        private sealed record Page(Guid Instance, int Offset);
        private sealed class Watch(double[] values)
        {
            internal double[] Values = values;
            internal readonly HashSet<RemotePeer> Peers = [];
        }
        private readonly Dictionary<Page, Watch> _watches = [];
        private readonly Dictionary<(Guid Id, int Index), RemotePeer> _gestures = [];
        private readonly DispatcherTimer _poll = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        private readonly Dictionary<Guid, (long Timestamp, RemotePlugin Info)> _details = [];

        private RemotePlugin Details(RemotePlugin item)
        {
            if (item.Failed || !_control) return item;
            if (!_details.TryGetValue(item.InstanceId, out var cached) || Environment.TickCount64 - cached.Timestamp >= 1000)
            {
                try
                {
                    var data = Control(Resolve(item.InstanceId), "info 0");
                    var info = item with
                    {
                        Manufacturer = data.GetProperty("manufacturer").GetString(),
                        ClassId = data.GetProperty("classId").GetString(),
                        HasEditor = data.GetProperty("hasEditor").GetBoolean(),
                        HasParameters = data.GetProperty("hasParameters").GetBoolean(),
                        LatencySamples = data.GetProperty("latencySamples").GetInt32(),
                        PresetName = data.TryGetProperty("presetName", out var preset) ? preset.GetString() : null
                    };
                    _details[item.InstanceId] = cached = (Environment.TickCount64, info);
                }
                catch (RemoteFault) { return item; }
            }
            return item with { Manufacturer = cached.Info.Manufacturer, ClassId = cached.Info.ClassId, HasEditor = cached.Info.HasEditor,
                HasParameters = cached.Info.HasParameters, LatencySamples = cached.Info.LatencySamples, PresetName = cached.Info.PresetName };
        }

        private static Guid Instance(RemoteRequest r) => Guid.TryParseExact(r.Required("instanceId"), "D", out var id)
            ? id : throw RemoteRequest.Invalid("instanceId");

        private void Parameters(RemotePeer peer, RemoteRequest r)
        {
            var instanceId = Instance(r);
            var n = Resolve(instanceId);
            if (r.Type == "FX_BYPASS")
            {
                var bypass = r.Flag("bypassed");
                if (bypass != n.Bypassed) _host.SetNodeBypass(n, bypass);
                Refresh(new(_host._kind, _host._settings));
                peer.Send("ACK", r.Id, new { instanceId, bypassed = n.Bypassed, revision = Revision });
                return;
            }
            if (r.Type is "FX_GET_PARAMETERS" or "FX_GET_PRESETS" or "FX_SET_PRESET")
            {
                int offset = r.Payload.TryGetProperty("offset", out _) ? r.Int("offset", 0, 1000000) : 0;
                if (r.Type != "FX_GET_PARAMETERS")
                {
                    bool change = r.Type == "FX_SET_PRESET";
                    if (change)
                    {
                        if (_gestures.Keys.Any(k => k.Id == instanceId)) throw new RemoteFault("BUSY", "Parameter edit active.");
                        offset = r.Int("program", 0, 1000000);
                    }
                    var programs = Control(n, (change ? "program " : "programs ") + offset);
                    if (change)
                    {
                        _host.EndPluginSavedDataPending(n);
                        _details.Remove(instanceId);
                        _host.QueueSave();
                        foreach (var p in Server.Subscribers)
                            p.Send("FX_PLUGIN_STATE_CHANGED", null, new { instanceId, revision = Revision, program = offset });
                    }
                    peer.Send(change ? "ACK" : "FX_PRESETS_RESULT", r.Id, new { instanceId, offset, programs });
                    return;
                }
                var list = Control(n, "list " + offset);
                var parameters = list.GetProperty("parameters");
                var page = new Page(instanceId, offset);
                bool watch = r.Payload.TryGetProperty("watch", out _) ? r.Flag("watch") : peer.Subscribed;
                if (watch && !peer.Subscribed) throw new RemoteFault("NOT_SUBSCRIBED", "Subscribe before watching parameters.");
                if (watch && parameters.GetArrayLength() > 0)
                {
                    if (!_watches.TryGetValue(page, out var entry))
                    {
                        if (_watches.Count >= 16) throw new RemoteFault("LIMIT", "Too many watched parameter pages.");
                        _watches[page] = entry = new Watch(parameters.EnumerateArray().Select(p => p.GetProperty("normalized").GetDouble()).ToArray());
                    }
                    entry.Peers.Add(peer);
                    _poll.Start();
                }
                else if (_watches.TryGetValue(page, out var old))
                {
                    old.Peers.Remove(peer);
                    if (old.Peers.Count == 0) _watches.Remove(page);
                }
                peer.Send("FX_PARAMETERS_RESULT", r.Id, new { instanceId, offset, count = list.GetProperty("count"), parameters });
                return;
            }

            int index = r.Int("parameterId", 0, 1000000);
            var key = (instanceId, index);
            var owner = _gestures.GetValueOrDefault(key);
            if (owner != null && owner != peer) throw new RemoteFault("BUSY", "Another device is editing this parameter.");
            if (r.Type == "FX_BEGIN_EDIT")
            {
                if (owner != null || _gestures.Count >= 32) throw new RemoteFault("BUSY", "Edit already active or limit reached.");
                Control(n, "begin " + index);
                _gestures.Add(key, peer);
            }
            else if (r.Type == "FX_END_EDIT")
            {
                if (owner == null) throw new RemoteFault("NO_EDIT", "No edit in progress.");
                Control(n, "end " + index);
                _gestures.Remove(key);
            }
            else
            {
                // One-shot sets (switches, resets, steps) are independent actions.
                // Only combine samples from a gesture this connection owns.
                var latest = owner == peer ? peer.LatestDrag(r) : r;
                var value = latest.Normalized("normalized");
                var op = owner == null ? "set" : "drag";
                var reply = Control(n, FormattableString.Invariant($"{op} {index} {value:R}"));
                _host.EndPluginSavedDataPending(n);
                var actual = reply.GetProperty("normalized").GetDouble();
                NotifyValue(instanceId, index, actual, peer);
                var replyValue = new { instanceId, parameterId = index, normalized = actual };
                peer.ReplyToBatch(r, "ACK", _ => replyValue);
                return;
            }
            peer.Send("ACK", r.Id, new { instanceId, parameterId = index });
        }

        private void NotifyValue(Guid id, int index, double value, RemotePeer? origin)
        {
            var notified = new HashSet<RemotePeer>();
            foreach (var (page, watch) in _watches)
            {
                int i = index - page.Offset;
                if (page.Instance != id || i < 0 || i >= watch.Values.Length || Math.Abs(value - watch.Values[i]) < 1e-7) continue;
                watch.Values[i] = value;
                foreach (var p in watch.Peers)
                    if (p != origin && notified.Add(p)) p.Send("FX_PARAMETER_CHANGED", null, new { instanceId = id,
                        parameterId = index, normalized = value });
            }
        }

        private void PollParameters(object? sender, EventArgs args)
        {
            if (_disposed || _host._loading || _host.PluginBrowserBusy || _host._isShuttingDown) return;
            foreach (var (page, entry) in _watches.ToArray())
            {
                if (!_instances.ContainsKey(page.Instance) || entry.Peers.Count == 0) { _watches.Remove(page); continue; }
                try
                {
                    var data = Control(Resolve(page.Instance), "values " + page.Offset);
                    var values = data.GetProperty("parameters");
                    if (values.GetArrayLength() != entry.Values.Length)
                    {
                        _watches.Remove(page);
                        foreach (var p in entry.Peers)
                            p.Send("FX_PARAMETER_CHANGED", null, new { instanceId = page.Instance, offset = page.Offset, resync = true });
                        continue;
                    }
                    // A preset may change a whole page. Emit at most one message per watched page per tick.
                    List<(int Index, double Value)>? changed = null;
                    for (int i = 0; i < entry.Values.Length; i++)
                    {
                        var value = values[i].GetDouble();
                        if (Math.Abs(value - entry.Values[i]) < 1e-7) continue;
                        entry.Values[i] = value;
                        (changed ??= []).Add((page.Offset + i, value));
                    }
                    if (changed == null) continue;
                    foreach (var p in entry.Peers)
                    {
                        // Do not pull the active slider back to a polled value.
                        // Other clients still see the plugin's live changes.
                        var updates = _gestures.Count == 0 ? changed :
                            changed.Where(c => _gestures.GetValueOrDefault((page.Instance, c.Index)) != p).ToList();
                        if (updates.Count == 0) continue;
                        if (updates.Count == 1)
                            p.Send("FX_PARAMETER_CHANGED", null, new { instanceId = page.Instance,
                                parameterId = updates[0].Index, normalized = updates[0].Value });
                        else
                            p.Send("FX_PARAMETER_CHANGED", null, new { instanceId = page.Instance,
                                changes = updates.Select(x => new { parameterId = x.Index, normalized = x.Value }) });
                    }
                }
                catch (RemoteFault) { /* Busy or failed: retain last values. */ }
            }
            if (_watches.Count == 0) _poll.Stop();
        }

        private void ReleaseEdits(RemotePeer? peer, Guid? instance = null)
        {
            foreach (var (key, owner) in _gestures.ToArray())
            {
                if ((peer != null && owner != peer) || (instance != null && instance != key.Id)) continue;
                try { Control(Resolve(key.Id), "end " + key.Index); }
                catch (RemoteFault) { }
                _gestures.Remove(key);
            }
            foreach (var (page, entry) in _watches.ToArray())
            {
                if (instance != null && instance != page.Instance) continue;
                if (peer != null) entry.Peers.Remove(peer);
                if (peer == null || entry.Peers.Count == 0) _watches.Remove(page);
            }
            if (_watches.Count == 0) _poll.Stop();
        }
    }
}
