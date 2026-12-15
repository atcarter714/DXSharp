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
    internal RenderResource(string name, GpuResource? fixedResource) {
        Name = name;
        FixedResource = fixedResource;
    }
    /// <summary>Diagnostic name of the imported resource.</summary>
    public string Name { get; }
    internal GpuResource? FixedResource { get; }
}

/// <summary>Per-execution physical bindings for a compiled graph's logical imports.</summary>
public sealed class RenderBindings {
    readonly Dictionary<RenderResource, GpuResource> resources = new();

    /// <summary>Binds or replaces a dynamic resource. The graph borrows the allocation.</summary>
    public void Set(RenderResource handle, GpuResource resource) {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(resource);
        if (handle.FixedResource is not null) throw new InvalidOperationException("Cannot replace a fixed import.");
        resources[handle] = resource;
    }

    internal GpuResource Resolve(RenderResource handle) =>
        handle.FixedResource ?? (resources.TryGetValue(handle, out var resource) ? resource :
            throw new InvalidOperationException($"Missing render resource binding '{handle.Name}'."));
}

/// <summary>Builds a single-queue frame graph. Resources are borrowed, never disposed by the graph.</summary>
public sealed class RenderGraph<TFrame> {
    readonly List<Pass> _passes = [];
    readonly Dictionary<string, Pass> _names = new(StringComparer.Ordinal);
    readonly Dictionary<RenderResource, (ResourceState Initial, ResourceState Final)> _resources = new();
    readonly Dictionary<GpuResource, RenderResource> _fixed = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<string> _resourceNames = new(StringComparer.Ordinal);

    /// <summary>Imports a resource with its state at entry and required state at exit.</summary>
    public RenderGraph<TFrame> Import(GpuResource resource, ResourceState initial, ResourceState final) {
        ArgumentNullException.ThrowIfNull(resource);
        var handle = new RenderResource($"Fixed{_fixed.Count}", resource);
        _fixed.Add(resource, handle);
        _resources.Add(handle, (initial, final));
        return this;
    }

    /// <summary>Declares a resource whose allocation is supplied at execution time.</summary>
    public RenderResource Import(string name, ResourceState initial, ResourceState final) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!_resourceNames.Add(name)) throw new ArgumentException($"Duplicate render resource '{name}'.", nameof(name));
        RenderResource handle = new(name, null);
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
        Pass pass = new(name, record, layer, ResolveFixed);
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

        // Concrete resources may be imported after pass declaration, as in the original API.
        internal readonly Dictionary<GpuResource, (ResourceState State, RenderAccess Access)> FixedUses = new(ReferenceEqualityComparer.Instance);

        internal Pass(string name, Action<TFrame> record, int layer, Func<GpuResource, RenderResource> resolve) {
            _resolve = resolve;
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
        Dictionary<RenderResource, List<(int Pass, ResourceState State, RenderAccess Access)>> history = new();
        for (int i = 0; i < count; ++i) {
            var pass = _passes[i];
            foreach (string name in pass.Dependencies) {
                if (!indices.TryGetValue(name, out int predecessor))
                    throw new InvalidOperationException($"Pass '{pass.Name}' depends on unknown pass '{name}'.");
                Edge(predecessor, i);
            }
            foreach (var (resource, use) in uses[i]) {
                if (!_resources.ContainsKey(resource))
                    throw new InvalidOperationException($"Pass '{pass.Name}' uses an unimported resource.");
                if (!history.TryGetValue(resource, out var prior)) history.Add(resource, prior = []);
                foreach (var previous in prior)
                    if (previous.Access != RenderAccess.Read || use.Access != RenderAccess.Read || previous.State != use.State)
                        Edge(previous.Pass, i);
                prior.Add((i, use.State, use.Access));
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
            var previous = states[resource];
            if (previous.State != state.Final) final.Add(new(resource, previous.State, state.Final, false));
            else if (state.Final == ResourceState.UnorderedAccess && previous.Access != RenderAccess.Read)
                final.Add(new(resource, state.Final, state.Final, true));
        }
        return new(steps.ToArray(), final.ToArray(), _resources.Keys.ToArray());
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
    readonly Barrier[] _final;
    readonly IReadOnlyList<string> _order;
    readonly RenderResource[] _resources;
    readonly bool _dynamic;

    internal CompiledRenderGraph(Step[] steps, Barrier[] final, RenderResource[] resources) {
        _resources = resources;
        _dynamic = resources.Any(resource => resource.FixedResource is null);
        _steps = steps;
        _final = final;
        _order = Array.AsReadOnly(steps.Select(step => step.Name).ToArray());
    }

    /// <summary>Compiled execution order, useful for diagnostics and tooling.</summary>
    public IReadOnlyList<string> Order => _order;

    /// <summary>Records all passes and exit barriers into the supplied command list.</summary>
    public void Execute(GraphicsCommandList commands, TFrame frame) => Execute(commands, frame, null);

    /// <summary>Records with physical bindings. Distinct handles must not alias a physical allocation.</summary>
    public void Execute(GraphicsCommandList commands, TFrame frame, RenderBindings? bindings) {
        ArgumentNullException.ThrowIfNull(commands);
        if (_dynamic) {
            ArgumentNullException.ThrowIfNull(bindings);
            HashSet<GpuResource> seen = new(ReferenceEqualityComparer.Instance);
            foreach (var handle in _resources)
                if (!seen.Add(bindings.Resolve(handle)))
                    throw new InvalidOperationException($"Aliased render resource '{handle.Name}'.");
        }
        foreach (var step in _steps) {
            foreach (var barrier in step.Barriers) barrier.Record(commands, bindings);
            step.Record(frame);
        }
        foreach (var barrier in _final) barrier.Record(commands, bindings);
    }
}
