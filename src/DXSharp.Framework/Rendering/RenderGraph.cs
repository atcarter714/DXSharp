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

/// <summary>Builds a single-queue frame graph. Resources are borrowed, never disposed by the graph.</summary>
public sealed class RenderGraph<TFrame> {
    readonly List<Pass> _passes = [];
    readonly Dictionary<string, Pass> _names = new(StringComparer.Ordinal);
    readonly Dictionary<GpuResource, (ResourceState Initial, ResourceState Final)> _resources = new(ReferenceEqualityComparer.Instance);

    /// <summary>Imports a resource with its state at entry and required state at exit.</summary>
    public RenderGraph<TFrame> Import(GpuResource resource, ResourceState initial, ResourceState final) {
        ArgumentNullException.ThrowIfNull(resource);
        _resources.Add(resource, (initial, final));
        return this;
    }

    /// <summary>Registers a named pass. Lower layers take precedence among ready passes.</summary>
    public Pass AddPass(string name, Action<TFrame> record, int layer = 0) {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(record);
        Pass pass = new(name, record, layer);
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
        internal readonly Dictionary<GpuResource, (ResourceState State, RenderAccess Access)> Uses = new(ReferenceEqualityComparer.Instance);

        internal Pass(string name, Action<TFrame> record, int layer) {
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
            Uses.Add(resource, (state, access));
            return this;
        }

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

        Dictionary<GpuResource, List<(int Pass, ResourceState State, RenderAccess Access)>> history = new(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < count; ++i) {
            var pass = _passes[i];
            foreach (string name in pass.Dependencies) {
                if (!indices.TryGetValue(name, out int predecessor))
                    throw new InvalidOperationException($"Pass '{pass.Name}' depends on unknown pass '{name}'.");
                Edge(predecessor, i);
            }
            foreach (var (resource, use) in pass.Uses) {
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
        Dictionary<GpuResource, (ResourceState State, RenderAccess Access)> states = new(ReferenceEqualityComparer.Instance);
        foreach (var (resource, state) in _resources) states.Add(resource, (state.Initial, RenderAccess.Read));
        while (ready.TryDequeue(out int index, out _)) {
            var pass = _passes[index];
            List<CompiledRenderGraph<TFrame>.Barrier> barriers = [];
            foreach (var (resource, use) in pass.Uses) {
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
        return new(steps.ToArray(), final.ToArray());
    }
}

/// <summary>Immutable single-queue schedule with precomputed whole-resource barriers.</summary>
/// <remarks>Record on an open direct command list. Callbacks must not change declared resource states,
/// close the list, or submit independently. After a recording exception, discard that recording.
/// The caller ensures imported resources are alive and in their declared entry states on every execution.</remarks>
public sealed class CompiledRenderGraph<TFrame> {
    internal readonly record struct Barrier(GpuResource Resource, ResourceState Before, ResourceState After, bool Uav) {
        internal void Record(GraphicsCommandList commands) {
            if (Uav) commands.UavBarrier(Resource);
            else commands.Transition(Resource, Before, After);
        }
    }

    internal readonly record struct Step(string Name, Action<TFrame> Record, Barrier[] Barriers);
    readonly Step[] _steps;
    readonly Barrier[] _final;
    readonly IReadOnlyList<string> _order;

    internal CompiledRenderGraph(Step[] steps, Barrier[] final) {
        _steps = steps;
        _final = final;
        _order = Array.AsReadOnly(steps.Select(step => step.Name).ToArray());
    }

    /// <summary>Compiled execution order, useful for diagnostics and tooling.</summary>
    public IReadOnlyList<string> Order => _order;

    /// <summary>Records all passes and exit barriers into the supplied command list.</summary>
    public void Execute(GraphicsCommandList commands, TFrame frame) {
        ArgumentNullException.ThrowIfNull(commands);
        foreach (var step in _steps) {
            foreach (var barrier in step.Barriers) barrier.Record(commands);
            step.Record(frame);
        }
        foreach (var barrier in _final) barrier.Record(commands);
    }
}
