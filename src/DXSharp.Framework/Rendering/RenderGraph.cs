using DXSharp.Graphics;

namespace DXSharp.Framework.Rendering;

/// <summary>Resource access in a rendering or compute pass.</summary>
public enum RenderAccess {
    /// <summary>Read-only access.</summary>
    Read,
    /// <summary>Write access.</summary>
    Write,
    /// <summary>Read and write access.</summary>
    ReadWrite
}

/// <summary>Logical whole-resource identity. Instances belong to a single graph.</summary>
public sealed class RenderResource {
    internal RenderResource(object owner, string name, GpuResource? fixedResource) {
        Owner = owner;
        Name = name;
        FixedResource = fixedResource;
    }
    /// <summary>Diagnostic name of the imported resource.</summary>
    public string Name { get; }
    internal object Owner { get; }
    internal GpuResource? FixedResource { get; }
}

/// <summary>Reusable physical bindings for logical imports from one graph.</summary>
/// <remarks>Use a separate instance for each concurrent recording. Bindings are frozen while recording.</remarks>
public sealed class RenderBindings {
    readonly object _gate = new();
    readonly Dictionary<RenderResource, GpuResource> _resources = new();
    readonly HashSet<GpuResource> _seen = new(ReferenceEqualityComparer.Instance);
    object? _owner;
    bool _recording;

    /// <summary>Binds or replaces a dynamic resource. The graph borrows the allocation.</summary>
    public void Set(RenderResource handle, GpuResource resource) {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(resource);
        lock (_gate) {
            if (_recording) throw new InvalidOperationException("Cannot change render bindings while recording.");
            if (handle.FixedResource is not null) throw new InvalidOperationException("Cannot replace a fixed import.");
            if (_owner is not null && !ReferenceEquals(_owner, handle.Owner))
                throw new ArgumentException("The handle belongs to a different render graph.", nameof(handle));
            _resources[handle] = resource;
            _owner = handle.Owner;
        }
    }

    internal GpuResource Resolve(RenderResource handle) =>
        handle.FixedResource ?? (_resources.TryGetValue(handle, out var resource) ? resource :
            throw new InvalidOperationException($"Missing render resource binding '{handle.Name}'."));

    internal void Begin(object owner, GraphicsCommandList commands, ReadOnlySpan<RenderImport> imports) {
        lock (_gate) {
            if (_recording) throw new InvalidOperationException("Render bindings are already in use.");
            if (_owner is not null && !ReferenceEquals(_owner, owner))
                throw new ArgumentException("The bindings belong to a different render graph.");
            try {
                foreach (var import in imports) {
                    var resource = Resolve(import.Handle);
                    import.Validate(commands, resource);
                    if (!_seen.Add(resource)) throw new InvalidOperationException($"Aliased render resource '{import.Handle.Name}'.");
                }
                _recording = true;
            } finally { _seen.Clear(); }
        }
    }

    internal void End() {
        lock (_gate) _recording = false;
    }
}

internal readonly record struct RenderImport(RenderResource Handle, bool RequiresUnorderedAccess) {
    internal void Validate(GraphicsCommandList commands, GpuResource resource) {
        commands.RequireSameDevice(resource);
        if (RequiresUnorderedAccess && !resource.SupportsUnorderedAccess)
            throw new InvalidOperationException($"Render resource '{Handle.Name}' does not support unordered access.");
    }
}

/// <summary>Builds a single-queue frame graph. Resources are borrowed, never disposed by the graph.</summary>
public sealed class RenderGraph<TFrame> {
    readonly object _owner = new();
    readonly List<Pass> _passes = [];
    readonly Dictionary<string, Pass> _names = new(StringComparer.Ordinal);
    readonly Dictionary<RenderResource, (ResourceState Initial, ResourceState Final)> _resources = new();
    readonly Dictionary<GpuResource, RenderResource> _fixed = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<string> _resourceNames = new(StringComparer.Ordinal);
    int _nextFixedName;

    /// <summary>Imports a resource with its state at entry and required state at exit.</summary>
    public RenderGraph<TFrame> Import(GpuResource resource, ResourceState initial, ResourceState final) {
        ArgumentNullException.ThrowIfNull(resource);
        if (_fixed.ContainsKey(resource)) throw new ArgumentException("The resource is already imported.", nameof(resource));
        string name;
        do { name = $"Fixed{_nextFixedName++}"; } while (!_resourceNames.Add(name));
        var handle = new RenderResource(_owner, name, resource);
        _fixed.Add(resource, handle);
        _resources.Add(handle, (initial, final));
        return this;
    }

    /// <summary>Declares a resource whose allocation is supplied at execution time.</summary>
    public RenderResource Import(string name, ResourceState initial, ResourceState final) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!_resourceNames.Add(name)) throw new ArgumentException($"Duplicate render resource '{name}'.", nameof(name));
        RenderResource handle = new(_owner, name, null);
        _resources.Add(handle, (initial, final));
        return handle;
    }

    RenderResource ResolveFixed(GpuResource resource) {
        ArgumentNullException.ThrowIfNull(resource);
        return _fixed.TryGetValue(resource, out var handle) ? handle :
            throw new InvalidOperationException("Pass uses an unimported resource.");
    }

    /// <summary>Registers a named pass. Lower layers take precedence among ready passes.</summary>
    public Pass AddPass(string name, Action<TFrame> record, int layer = 0) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(record);
        Pass pass = new(name, record, layer, _owner, ResolveFixed);
        _names.Add(name, pass);
        _passes.Add(pass);
        return pass;
    }

    /// <summary>A mutable pass declaration. Compile snapshots its contents.</summary>
    public sealed class Pass {
        internal readonly string Name;
        internal readonly Action<TFrame> Record;
        internal readonly int Layer;
        internal readonly List<string> Dependencies = [];
        internal readonly Dictionary<RenderResource, (ResourceState State, RenderAccess Access)> Uses = new();
        readonly Func<GpuResource, RenderResource> _resolve;
        readonly object _owner;

        // Concrete resources may be imported after pass declaration, as in the original API.
        internal readonly Dictionary<GpuResource, (ResourceState State, RenderAccess Access)> FixedUses = new(ReferenceEqualityComparer.Instance);

        internal Pass(string name, Action<TFrame> record, int layer, object owner, Func<GpuResource, RenderResource> resolve) {
            _resolve = resolve;
            _owner = owner;
            Name = name;
            Record = record;
            Layer = layer;
        }

        /// <summary>Requires the named pass to finish before this pass records.</summary>
        public Pass After(params string[] names) {
            ArgumentNullException.ThrowIfNull(names);
            foreach (string name in names) {
                ArgumentException.ThrowIfNullOrWhiteSpace(name);
                Dependencies.Add(name);
            }
            return this;
        }

        /// <summary>Declares a whole-resource access and the required D3D12 state.</summary>
        public Pass Use(GpuResource resource, ResourceState state, RenderAccess access) {
            ArgumentNullException.ThrowIfNull(resource);
            if (!Enum.IsDefined(access)) throw new ArgumentOutOfRangeException(nameof(access));
            FixedUses.Add(resource, (state, access));
            return this;
        }

        /// <summary>Declares a logical whole-resource access.</summary>
        public Pass Use(RenderResource resource, ResourceState state, RenderAccess access) {
            ArgumentNullException.ThrowIfNull(resource);
            if (!ReferenceEquals(_owner, resource.Owner))
                throw new ArgumentException("The handle belongs to a different render graph.", nameof(resource));
            if (!Enum.IsDefined(access)) throw new ArgumentOutOfRangeException(nameof(access));
            Uses.Add(resource, (state, access));
            return this;
        }

        internal Dictionary<RenderResource, (ResourceState State, RenderAccess Access)> SnapshotUses() {
            var snapshot = new Dictionary<RenderResource, (ResourceState State, RenderAccess Access)>(Uses);
            foreach (var (resource, use) in FixedUses) snapshot.Add(_resolve(resource), use);
            return snapshot;
        }

        /// <summary>Declares a logical read.</summary>
        public Pass Read(RenderResource resource, ResourceState state) => Use(resource, state, RenderAccess.Read);
        /// <summary>Declares a logical write.</summary>
        public Pass Write(RenderResource resource, ResourceState state) => Use(resource, state, RenderAccess.Write);
        /// <summary>Declares a logical read/write.</summary>
        public Pass ReadWrite(RenderResource resource, ResourceState state) => Use(resource, state, RenderAccess.ReadWrite);

        /// <summary>Declares a read-only resource access.</summary>
        public Pass Read(GpuResource resource, ResourceState state) => Use(resource, state, RenderAccess.Read);
        /// <summary>Declares a resource write.</summary>
        public Pass Write(GpuResource resource, ResourceState state) => Use(resource, state, RenderAccess.Write);
        /// <summary>Declares a read/write resource access.</summary>
        public Pass ReadWrite(GpuResource resource, ResourceState state) => Use(resource, state, RenderAccess.ReadWrite);
    }

    /// <summary>Validates dependencies and compiles an immutable recording schedule.</summary>
    /// <remarks>Conflicting accesses are ordered by registration order. Explicit dependencies may reorder independent passes.
    /// A resource state change also imposes ordering, including between two reads.</remarks>
    public CompiledRenderGraph<TFrame> Compile() {
        int count = _passes.Count;
        HashSet<int>[] outgoing = new HashSet<int>[count];
        int[] incoming = new int[count];
        for (int i = 0; i < count; ++i) outgoing[i] = [];
        Dictionary<string, int> indices = new(StringComparer.Ordinal);
        for (int i = 0; i < count; ++i) indices.Add(_passes[i].Name, i);
        void Edge(int from, int to) {
            if (outgoing[from].Add(to)) ++incoming[to];
        }

        var uses = _passes.Select(pass => pass.SnapshotUses()).ToArray();
        HashSet<RenderResource> unordered = [];
        Dictionary<RenderResource, AccessFrontier> hazards = new();
        for (int i = 0; i < count; ++i) {
            var pass = _passes[i];
            foreach (string name in pass.Dependencies) {
                if (!indices.TryGetValue(name, out int predecessor))
                    throw new InvalidOperationException($"Pass '{pass.Name}' depends on unknown pass '{name}'.");
                Edge(predecessor, i);
            }
            foreach (var (resource, use) in uses[i]) {
                if (use.State == ResourceState.UnorderedAccess) unordered.Add(resource);
                if (!_resources.ContainsKey(resource))
                    throw new InvalidOperationException($"Pass '{pass.Name}' uses an unimported resource.");
                if (!hazards.TryGetValue(resource, out var frontier)) hazards.Add(resource, frontier = new());
                frontier.Add(i, use.State, use.Access, Edge);
            }
        }

        PriorityQueue<int, (int Layer, int Index)> ready = new();
        for (int i = 0; i < count; ++i)
            if (incoming[i] == 0) ready.Enqueue(i, (_passes[i].Layer, i));
        List<CompiledRenderGraph<TFrame>.Step> steps = new(count);
        Dictionary<RenderResource, (ResourceState State, RenderAccess Access)> states = new();
        foreach (var (resource, state) in _resources) states.Add(resource, (state.Initial, RenderAccess.Read));
        while (ready.TryDequeue(out int index, out _)) {
            var pass = _passes[index];
            List<CompiledRenderGraph<TFrame>.Barrier> barriers = [];
            foreach (var (resource, use) in uses[index]) {
                var previous = states[resource];
                if (previous.State != use.State)
                    barriers.Add(new(resource, previous.State, use.State, false));
                else if (use.State == ResourceState.UnorderedAccess &&
                         (previous.Access != RenderAccess.Read || use.Access != RenderAccess.Read))
                    barriers.Add(new(resource, use.State, use.State, true));
                states[resource] = use;
            }
            steps.Add(new(pass.Name, pass.Record, barriers.ToArray()));
            foreach (int next in outgoing[index])
                if (--incoming[next] == 0) ready.Enqueue(next, (_passes[next].Layer, next));
        }
        if (steps.Count != count)
            throw new InvalidOperationException("Render graph contains a dependency cycle: " +
                string.Join(", ", Enumerable.Range(0, count).Where(i => incoming[i] != 0).Select(i => _passes[i].Name)));

        List<CompiledRenderGraph<TFrame>.Barrier> final = [];
        foreach (var (resource, state) in _resources) {
            if (state.Initial == ResourceState.UnorderedAccess || state.Final == ResourceState.UnorderedAccess)
                unordered.Add(resource);
            var previous = states[resource];
            if (previous.State != state.Final) final.Add(new(resource, previous.State, state.Final, false));
            else if (state.Final == ResourceState.UnorderedAccess && previous.Access != RenderAccess.Read)
                final.Add(new(resource, state.Final, state.Final, true));
        }
        RenderImport[] imports = _resources.Keys.Select(handle => new RenderImport(handle, unordered.Contains(handle))).ToArray();
        return new(_owner, steps.ToArray(), final.ToArray(), imports);
    }

    // A write is its own frontier. Consecutive readers in the same state form a frontier together.
    // Every pass in a frontier waits for the preceding one, so older conflicts are transitively ordered.
    sealed class AccessFrontier {
        List<int> _current = [];
        List<int> _preceding = [];
        ResourceState _state;
        RenderAccess _access;

        internal void Add(int pass, ResourceState state, RenderAccess access, Action<int, int> edge) {
            if (access != RenderAccess.Read || _access != RenderAccess.Read || state != _state) {
                (_preceding, _current) = (_current, _preceding);
                _current.Clear();
                _access = access;
                _state = state;
            }
            foreach (int predecessor in _preceding) edge(predecessor, pass);
            _current.Add(pass);
        }
    }
}

/// <summary>Immutable single-queue schedule with precomputed whole-resource barriers.</summary>
/// <remarks>Record on an open direct command list. Callbacks must not change declared resource states,
/// close the list, or submit independently. After a recording exception, discard that recording.
/// The caller ensures imported resources are alive and in their declared entry states on every execution.</remarks>
public sealed class CompiledRenderGraph<TFrame> {
    internal readonly record struct Barrier(RenderResource Resource, ResourceState Before, ResourceState After, bool Uav) {
        internal void Record(GraphicsCommandList commands, RenderBindings? bindings) {
            var resource = Resource.FixedResource ?? bindings!.Resolve(Resource);
            if (Uav) commands.UavBarrier(resource);
            else commands.Transition(resource, Before, After);
        }
    }

    internal readonly record struct Step(string Name, Action<TFrame> Record, Barrier[] Barriers);
    readonly Step[] _steps;
    readonly object _owner;
    readonly Barrier[] _final;
    readonly IReadOnlyList<string> _order;
    readonly RenderImport[] _imports;
    readonly bool _dynamic;

    internal CompiledRenderGraph(object owner, Step[] steps, Barrier[] final, RenderImport[] imports) {
        _owner = owner;
        _imports = imports;
        _dynamic = imports.Any(import => import.Handle.FixedResource is null);
        _steps = steps;
        _final = final;
        _order = Array.AsReadOnly(steps.Select(step => step.Name).ToArray());
        int barriers = final.Length;
        int uav = final.Count(barrier => barrier.Uav);
        foreach (var step in steps) {
            barriers += step.Barriers.Length;
            uav += step.Barriers.Count(barrier => barrier.Uav);
        }
        TransitionCount = barriers - uav;
        UavBarrierCount = uav;
    }

    /// <summary>Compiled execution order, useful for diagnostics and tooling.</summary>
    public IReadOnlyList<string> Order => _order;

    /// <summary>Number of whole-resource transitions recorded per execution, including exit transitions.</summary>
    public int TransitionCount { get; }

    /// <summary>Number of UAV barriers recorded per execution, including exit barriers.</summary>
    public int UavBarrierCount { get; }

    /// <summary>Records all passes and exit barriers into the supplied command list.</summary>
    public void Execute(GraphicsCommandList commands, TFrame frame) => Execute(commands, frame, null);

    /// <summary>Records with physical bindings. Distinct handles must not alias a physical allocation.</summary>
    public void Execute(GraphicsCommandList commands, TFrame frame, RenderBindings? bindings) {
        ArgumentNullException.ThrowIfNull(commands);
        commands.RequireDirectRecording();
        if (_dynamic) {
            ArgumentNullException.ThrowIfNull(bindings);
            bindings.Begin(_owner, commands, _imports);
        } else {
            foreach (var import in _imports) import.Validate(commands, import.Handle.FixedResource!);
        }
        try {
            foreach (var step in _steps) {
                foreach (var barrier in step.Barriers) barrier.Record(commands, bindings);
                step.Record(frame);
            }
            foreach (var barrier in _final) barrier.Record(commands, bindings);
        } finally {
            if (_dynamic) bindings!.End();
        }
    }
}
