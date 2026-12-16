namespace Elka.VoiceMeeterFxHost.App;

// A projection of the live graph, never another set of plugin instances. Endpoint indices
// follow the current VoiceMeeter edition, not the first audio channel or a user label.
internal sealed record ChainEndpoint(string Id, CallbackMode Mode, IoEndpoint Endpoint);
internal sealed record ChainCable(CanvasConnectionSnapshot Wire, string From, string To,
    bool Sidechain, string? Link, int FromPin, int ToPin);

internal sealed class ReworkedGraph
{
    internal IReadOnlyList<ChainEndpoint> Endpoints { get; }
    internal Dictionary<string, PluginNodeSnapshot> Nodes { get; }
    internal Dictionary<string, PluginGroupSnapshot> Groups { get; }
    internal List<ChainCable> Cables { get; } = [];
    private readonly Dictionary<string, List<string>> _members = [];
    private readonly Dictionary<string, string> _containers = [];
    private readonly Dictionary<string, List<string>> _owners = [];
    private readonly VoicemeeterKind _kind;

    internal static string Key(PluginNodeSnapshot node) => "vst:" + node.WorkspaceId;
    internal static string Key(PluginGroupSnapshot group) => "group:" + group.Id;
    internal string Card(string id) => _containers.GetValueOrDefault(id, id);
    internal IReadOnlyList<string> Members(string id) => _members[id];
    internal IEnumerable<string> Owners(string id) => _owners.TryGetValue(id, out var owners) ? owners : [];
    internal IEnumerable<string> Cards(string id) => Members(id).Select(Card).Distinct();

    internal ReworkedGraph(VoicemeeterKind kind, FxHostSettings settings)
    {
        _kind = kind;
        Endpoints = new[] { CallbackMode.Input, CallbackMode.Output }.SelectMany(mode =>
            VoicemeeterIoLayout.GetEndpoints(mode, kind).Select((ep, index) =>
                new ChainEndpoint($"{(mode == CallbackMode.Input ? "strip" : "bus")}:{index}", mode, ep))).ToArray();
        var bySlot = settings.PluginNodes.Where(n => n.Mode is CallbackMode.Input or CallbackMode.Output)
            .ToDictionary(n => n.Slot);
        Nodes = bySlot.Values.ToDictionary(Key);
        Groups = settings.PluginGroups.Where(g => g.Mode is CallbackMode.Input or CallbackMode.Output).ToDictionary(Key);
        foreach (var g in Groups.Values)
            foreach (var slot in g.MemberSlots)
                if (bySlot.TryGetValue(slot, out var node)) _containers[Key(node)] = Key(g);

        var channels = Endpoints.SelectMany(ep => Enumerable.Range(ep.Endpoint.Range.Start, ep.Endpoint.ChannelCount)
            .Select(channel => (ep, channel))).ToDictionary(p => (p.ep.Mode, p.channel), p => p.ep);
        var inputs = settings.CanvasConnections.Where(w => w.Kind == "group-input-to-node")
            .ToLookup(w => (w.FromGroupId, w.FromPin));
        var outputs = settings.CanvasConnections.Where(w => w.Kind == "node-to-group-output")
            .ToLookup(w => (w.ToGroupId, w.ToPin));
        var labels = new Dictionary<(string, string), string>();
        foreach (var wire in settings.CanvasConnections)
        {
            if (wire.Kind is "group-input-to-node" or "node-to-group-output" || wire.FromMode != wire.ToMode) continue;
            var source = outputs[(wire.FromGroupId, wire.FromPin)].FirstOrDefault() ?? wire;
            var target = inputs[(wire.ToGroupId, wire.ToPin)].FirstOrDefault() ?? wire;
            var from = Resolve(source.FromSlot, wire.FromChannel, wire.FromGroupId, wire.FromMode);
            var to = Resolve(target.ToSlot, wire.ToChannel, wire.ToGroupId, wire.ToMode);
            if (from is null || to is null) continue;
            bool sc = (wire.ToGroupId.Length > 0 && wire.ToPin >= 100) ||
                (wire.FromGroupId.Length > 0 && wire.FromPin >= 100) ||
                (Nodes.TryGetValue(to, out var receiver) && target.ToPin >= 0 && target.ToPin < receiver.SidechainInputPins);
            string? label = null;
            if (sc && !labels.TryGetValue((from, to), out label))
                labels[(from, to)] = label = $"SC{labels.Count + 1}";
            Cables.Add(new(wire, from, to, sc, label,
                wire.FromChannel >= 0 ? wire.FromChannel - channels[(wire.FromMode, wire.FromChannel)].Endpoint.Range.Start : source.FromPin,
                wire.ToChannel >= 0 ? wire.ToChannel - channels[(wire.ToMode, wire.ToChannel)].Endpoint.Range.Start : target.ToPin));
        }

        string? Resolve(int slot, int channel, string groupId, CallbackMode mode)
        {
            if (channel >= 0) return channels.GetValueOrDefault((mode, channel))?.Id;
            if (bySlot.TryGetValue(slot, out var node) && node.Mode == mode) return Key(node);
            return Groups.ContainsKey("group:" + groupId) ? "group:" + groupId : null;
        }

        // Walk forward from the send and backwards from the return separately. Do not
        // cross another endpoint, follow a sidechain, or pull in other mixer inputs.
        var main = Cables.Where(c => !c.Sidechain).Select(c => (c.From, c.To)).Distinct().ToList();
        var next = main.ToLookup(e => e.From, e => e.To);
        var previous = main.ToLookup(e => e.To, e => e.From);
        foreach (var ep in Endpoints)
        {
            _owners[ep.Id] = [ep.Id];
            var reachable = Walk(ep.Id, next);
            reachable.UnionWith(Walk(ep.Id, previous));
            var ordered = _members[ep.Id] = [];
            var degree = reachable.ToDictionary(id => id, id => previous[id].Count(reachable.Contains));
            var ready = new Queue<string>(reachable.Where(id => degree[id] == 0));
            while (ready.TryDequeue(out var id))
            {
                ordered.Add(id);
                foreach (var dest in next[id])
                    if (degree.ContainsKey(dest) && --degree[dest] == 0) ready.Enqueue(dest);
            }
            ordered.AddRange(reachable.Except(ordered).ToArray());
            foreach (var id in ordered)
            {
                if (!_owners.TryGetValue(id, out var owners)) _owners[id] = owners = [];
                owners.Add(ep.Id);
            }
        }

        HashSet<string> Walk(string endpointId, ILookup<string, string> edges)
        {
            var visited = new HashSet<string>();
            var queue = new Queue<string>(edges[endpointId]);
            while (queue.TryDequeue(out var id))
            {
                if ((!Nodes.ContainsKey(id) && !Groups.ContainsKey(id)) || !visited.Add(id)) continue;
                foreach (var adjacent in edges[id]) queue.Enqueue(adjacent);
            }
            return visited;
        }
    }

    internal IEnumerable<string> Related(string endpointId)
    {
        foreach (var cable in Cables.Where(c => c.Sidechain))
        {
            if (Owners(cable.From).Contains(endpointId))
                foreach (var other in Owners(cable.To)) if (other != endpointId) yield return other;
            if (Owners(cable.To).Contains(endpointId))
                foreach (var other in Owners(cable.From)) if (other != endpointId) yield return other;
        }
    }

    // Explicit allow-list: do not serialize plugin settings, filenames or live objects.
    internal object Snapshot(Func<PluginNodeSnapshot, bool> failed) => new
    {
        v = 1, type = "snapshot", profile = _kind.ToString(),
        chains = Endpoints.Select(e => new { id = e.Id, name = e.Endpoint.Name, channels = e.Endpoint.ChannelCount,
            plugins = Members(e.Id).Where(Nodes.ContainsKey), related = Related(e.Id).Distinct() }),
        plugins = Nodes.Select(pair => new { id = pair.Key, name = pair.Value.DisplayName, instanceId = pair.Value.InstanceId,
            enabled = pair.Value.Enabled, bypassed = pair.Value.Bypassed, failed = pair.Value.MissingPlugin || failed(pair.Value),
            group = _containers.GetValueOrDefault(pair.Key), sidechainInputs = pair.Value.SidechainInputPins }),
        groups = Groups.Select(pair => new { id = pair.Key, name = pair.Value.Name }),
        cables = Cables.Select(c => new { from = c.From, to = c.To, fromPin = c.FromPin, toPin = c.ToPin, sidechain = c.Sidechain, link = c.Link })
    };
}
