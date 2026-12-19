using System.Text.Json;
using System.Windows.Threading;

namespace Elka.VoiceMeeterFxHost.App;

public partial class MainWindow
{
    private sealed partial class RemoteController : IRemoteHost, IDisposable
    {
        private readonly MainWindow _host;
        private readonly RemoteOptions _options;
        internal readonly RemoteServer Server;
        private volatile string _mixer;
        private volatile bool _ready;
        private volatile bool _disposed;
        private long _revision;
        private readonly Dictionary<PluginNodeSnapshot, (int Slot, Guid Id)> _ids = [];
        private Dictionary<Guid, PluginNodeSnapshot> _instances = [];
        private HashSet<(string From, int Output, string To, int Input, bool Sidechain)> _wiring = [];
        private Dictionary<string, RemoteChain> _chainsById = [];
        private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };

        internal static bool EditorAvailable => RemoteEditorStream.Supported();
        private volatile bool _control;
        public object Capabilities => new { fxChainList = true, pluginBypass = _control, parameterControl = _control,
            remoteEditor = _control && _canStream, presetManagement = _control, chainReordering = false, pluginManagement = false };
        public string MixerType => _mixer;
        public bool MixerReady => _ready;
        public long Revision => Interlocked.Read(ref _revision);

        internal RemoteController(MainWindow host, RemoteSettings settings, RemoteOptions options)
        {
            _host = host;
            _options = options;
            _canStream = options.Editors && EditorAvailable;
            _mixer = host._kind.ToString();
            _ready = host._engine.IsAttached && host._voicemeeterKindDetectedFromApi;
            _control = host._engine.IsAttached && NativeAvailable();
            _poll.Tick += PollParameters;
            Server = new RemoteServer(settings, options, this);
            Refresh(new ReworkedGraph(host._kind, host._settings));
            _timer.Tick += (_, _) =>
            {
                _control = _host._engine.IsAttached && NativeAvailable();
                if (!_host.PluginBrowserBusy && !_host._loading && !_host._isShuttingDown)
                    _ready = _host._engine.IsAttached && _host._engine.IsVoicemeeterRemoteReady();
            };
            _timer.Start();
        }

        private sealed record RemotePlugin(Guid InstanceId, string ChannelId, string Name, string OriginalName, string Format,
            int Position, bool Enabled, bool Bypassed, bool Failed, string? Group, int SidechainInputs,
            bool SidechainIn, bool SidechainOut, string? Manufacturer = null, string? ClassId = null,
            bool? HasEditor = null, bool? HasParameters = null, int? LatencySamples = null, string? PresetName = null);
        private sealed record RemoteChain(string ChannelId, string Name, string RoutingPosition, int Channels, RemotePlugin[] Plugins,
            string[] Related);

        private static string Channel(ChainEndpoint endpoint)
        {
            string label = endpoint.Endpoint.Name.Split(' ')[0].ToLowerInvariant();
            if (endpoint.Mode == CallbackMode.Output)
                return (label.StartsWith('a') ? "bus.hardware." : "bus.virtual.") + label;
            return endpoint.Endpoint.ChannelCount == 2 ? $"strip.hardware.{endpoint.Endpoint.Range.Start / 2 + 1}"
                : "strip.virtual." + label;
        }

        internal void Refresh(ReworkedGraph graph)
        {
            _mixer = _host._kind.ToString();
            var ids = graph.Endpoints.ToDictionary(e => e.Id, Channel);
            var outgoing = graph.Cables.Where(c => c.Sidechain).Select(c => c.From).ToHashSet();
            var incoming = graph.Cables.Where(c => c.Sidechain).Select(c => c.To).ToHashSet();
            var live = new Dictionary<Guid, PluginNodeSnapshot>();
            var next = new Dictionary<string, RemoteChain>();
            foreach (var ep in graph.Endpoints)
            {
                var key = ids[ep.Id];
                var plugins = new List<RemotePlugin>();
                foreach (var id in graph.Members(ep.Id))
                {
                    if (!graph.Nodes.TryGetValue(id, out var n)) continue;
                    if (!_ids.TryGetValue(n, out var handle) || handle.Slot != n.Slot)
                        _ids[n] = handle = (n.Slot, Guid.NewGuid());
                    live[handle.Id] = n;
                    plugins.Add(new(handle.Id, key, n.DisplayName, n.Name, n.PluginFormat, plugins.Count,
                        n.Enabled, n.Bypassed, n.MissingPlugin || _host.IsPluginFailed(n),
                        graph.Groups.GetValueOrDefault(graph.Card(id))?.Name, n.SidechainInputPins, incoming.Contains(id), outgoing.Contains(id)));
                }
                next[key] = new(key, ep.Endpoint.Name, ep.Mode == CallbackMode.Input ? "IN-IN" : "OUT-OUT",
                    ep.Endpoint.ChannelCount, plugins.ToArray(), graph.Related(ep.Id).Distinct().Select(i => ids[i]).ToArray());
            }
            // End edits on detached but still loaded VSTs before retiring their identities.
            foreach (var id in _instances.Keys.Where(id => !live.ContainsKey(id)).ToArray())
            {
                ReleaseEdits(null, id);
                _details.Remove(id);
                if (_invitations.TryGetValue(id, out var request)) request.Window.Close();
            }
            foreach (var item in _editors.Where(e => !live.ContainsKey(e.Value.Instance)).ToArray())
                CloseEditor(item.Key, null, "STALE_INSTANCE");
            _instances = live;
            foreach (var node in _ids.Keys.Where(n => !_instances.ContainsKey(_ids[n].Id)).ToArray()) _ids.Remove(node);
            var previous = _chainsById;
            _chainsById = next;
            var wiring = graph.Cables.Select(c => (c.From, c.FromPin, c.To, c.ToPin, c.Sidechain)).ToHashSet();
            var rewired = !_wiring.SetEquals(wiring);
            _wiring = wiring;
            var changes = next.Keys.Union(previous.Keys).Where(key =>
                !previous.TryGetValue(key, out var old) || !next.TryGetValue(key, out var now) ||
                !old.Plugins.SequenceEqual(now.Plugins) || !old.Related.SequenceEqual(now.Related)).ToArray();
            if (changes.Length == 0 && !rewired) return;
            long revision = Interlocked.Increment(ref _revision);
            foreach (var peer in Server.Subscribers)
            {
                // A whole workspace restore must not flood a slow client with hundreds of events.
                if (changes.Length == 0 || changes.Sum(key => 1 + (previous.GetValueOrDefault(key)?.Plugins.Length ?? 0)
                    + (next.GetValueOrDefault(key)?.Plugins.Length ?? 0)) > 24)
                {
                    peer.Send("FX_CHAIN_CHANGED", null, new { revision, resync = true });
                    continue;
                }
                foreach (var channelId in changes)
                {
                    var old = previous.GetValueOrDefault(channelId)?.Plugins ?? [];
                    var now = next.GetValueOrDefault(channelId)?.Plugins ?? [];
                    peer.Send("FX_CHAIN_CHANGED", null, new { channelId, revision });
                    foreach (var p in old.ExceptBy(now.Select(n => n.InstanceId), n => n.InstanceId))
                        peer.Send("FX_PLUGIN_REMOVED", null, new { channelId, revision, p.InstanceId });
                    foreach (var p in now.Except(old))
                        peer.Send(old.Any(n => n.InstanceId == p.InstanceId) ? "FX_PLUGIN_STATE_CHANGED" : "FX_PLUGIN_ADDED",
                            null, new { channelId, revision, plugin = p });
                }
            }
        }

        public Task Command(RemotePeer peer, RemoteRequest request)
        {
            if (_disposed || peer.Finished || peer.Stop.IsCancellationRequested) return Task.CompletedTask;
            // These actions only target the live session's validated HWND. The
            // press installs a native drag guard, so it must still run on WPF.
            if (request.Type == "FX_EDITOR_INPUT" && request.Text("action") is "pointerMove" or "pointerUp")
                return DispatchPointer(peer, request);
            var priority = request.Type is "FX_EDITOR_INPUT" or "FX_CLOSE_EDITOR" or
                "FX_BEGIN_EDIT" or "FX_SET_PARAMETER" or "FX_END_EDIT"
                ? DispatcherPriority.Normal : DispatcherPriority.Background;
            return _host.Dispatcher.InvokeAsync(() =>
            {
                if (_disposed || _host._isShuttingDown || peer.Finished || peer.Stop.IsCancellationRequested) return;
                if (_host._loading || _host.PluginBrowserBusy) throw new RemoteFault("BUSY", "Host is loading.");
                if (!_control && request.Type != "FX_LIST") throw new RemoteFault("UNAVAILABLE", "Plugin control unavailable.");
                Handle(peer, request);
            }, priority, peer.Stop.Token).Task;
        }

        internal void Handle(RemotePeer peer, RemoteRequest request)
        {
            if (request.Type == "FX_LIST")
            {
                if (!request.Payload.TryGetProperty("channelId", out _))
                    peer.Send("FX_LIST_RESULT", request.Id, new { revision = Revision, channels = _chainsById.Values.Select(c =>
                        new { c.ChannelId, c.Name, c.RoutingPosition, c.Channels, count = c.Plugins.Length, c.Related }) });
                else if (_chainsById.TryGetValue(request.Required("channelId"), out var chain))
                    peer.Send("FX_LIST_RESULT", request.Id, new { revision = Revision, chain.ChannelId, chain.Name,
                        chain.RoutingPosition, chain.Channels, plugins = chain.Plugins.Select(Details).ToArray(), chain.Related });
                else throw new RemoteFault("UNKNOWN_CHANNEL", "Unknown channel.");
                return;
            }
            if (request.Type is "FX_OPEN_EDITOR" or "FX_CLOSE_EDITOR" or "FX_EDITOR_INPUT")
            {
                EditorCommand(peer, request);
                return;
            }
            if (request.Type is "FX_BYPASS" or "FX_GET_PARAMETERS" or "FX_SET_PARAMETER" or "FX_BEGIN_EDIT" or
                "FX_END_EDIT" or "FX_GET_PRESETS" or "FX_SET_PRESET")
            {
                Parameters(peer, request);
                return;
            }
            throw new RemoteFault("UNKNOWN_COMMAND", "Command is not available.");
        }

        private PluginNodeSnapshot Resolve(Guid id)
        {
            if (!_instances.TryGetValue(id, out var node) || !_host._settings.PluginNodes.Contains(node) ||
                !_ids.TryGetValue(node, out var handle) || handle.Id != id || handle.Slot != node.Slot ||
                node.MissingPlugin || _host.IsPluginFailed(node))
                throw new RemoteFault("STALE_INSTANCE", "Re-read the FX list.");
            return node;
        }

        public void Disconnected(RemotePeer peer) => _host.Dispatcher.BeginInvoke(() =>
        {
            ReleaseEditors(peer);
            ReleaseEdits(peer);
        });

        public void Dispose()
        {
            _disposed = true;
            _timer.Stop();
            _poll.Stop();
            ReleaseEditors(null);
            ReleaseEdits(null);
            Server.Dispose();
        }
    }
}
