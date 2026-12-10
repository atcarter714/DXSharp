using System.Runtime.InteropServices;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.Graphics.Dxgi.Common;
using DXSharp.Interop;
using DXSharp.Shaders;

namespace DXSharp.Graphics;

/// <summary>An owning root signature.</summary>
public sealed class RootSignature : GraphicsObject {
    internal readonly ComOwner<ID3D12RootSignature> Native;
    internal RootSignature( ComOwner<ID3D12RootSignature> owner ) : base( owner ) => Native = owner;
    internal override ComReference Retain( ) => Native.Retain( );
}

/// <summary>An owning pipeline with an independent root-signature lease.</summary>
public sealed class PipelineState : GraphicsObject {
    internal readonly ComOwner<ID3D12PipelineState> Native;
    internal readonly ComOwner<ID3D12RootSignature> RootNative;
    /// <summary>Whether the pipeline is a compute pipeline.</summary>
    public bool IsCompute { get; }
    internal PipelineState( ComOwner<ID3D12PipelineState> owner, ComOwner<ID3D12RootSignature> root, bool compute ) : base( owner ) {
        Native = owner; RootNative = root; IsCompute = compute;
    }
    internal override ComReference Retain( ) => Native.Retain( );
    /// <inheritdoc />
    public override void Dispose( ) { RootNative.Dispose( ); base.Dispose( ); }
}

public sealed unsafe partial class GraphicsDevice {
    [LibraryImport( "d3d12.dll", EntryPoint = "D3D12SerializeVersionedRootSignature" )]
    private static partial int SerializeRoot( in D3D12_VERSIONED_ROOT_SIGNATURE_DESC description, out nint blob, out nint errors );

    /// <summary>Creates an empty graphics signature, or a compute signature with root UAVs u0 through uN.</summary>
    public RootSignature CreateRootSignature( uint computeBufferCount = 0 ) => CreateRootSignature( computeBufferCount, 0 );

    /// <summary>Creates a compute signature with root UAVs followed by inline DWORD constants at b0.</summary>
    public RootSignature CreateRootSignature( uint computeBufferCount, uint computeConstantCount ) {
        if ( computeBufferCount > 32 ) throw new ArgumentOutOfRangeException( nameof(computeBufferCount) );
        if ( computeConstantCount > 64 - 2 * computeBufferCount ) throw new ArgumentOutOfRangeException( nameof(computeConstantCount) );
        uint count = computeBufferCount + (computeConstantCount == 0 ? 0u : 1u);
        Span<D3D12_ROOT_PARAMETER> parameters = stackalloc D3D12_ROOT_PARAMETER[(int)count];
        parameters.Clear( );
        for ( uint i = 0; i < computeBufferCount; ++i ) {
            parameters[(int)i].ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_UAV;
            parameters[(int)i].Anonymous.Descriptor.ShaderRegister = i;
        }
        if ( computeConstantCount != 0 ) parameters[^1] = InlineConstants( computeConstantCount );
        return CreateRootSignature( parameters, count == 0
            ? D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT : 0 );
    }

    /// <summary>Creates a graphics root signature with a pixel shader texture at t0 and a point-clamp sampler at s0.</summary>
    public RootSignature CreateTextureRootSignature( ) => CreateTextureRootSignature( 0, false );

    /// <summary>Creates a graphics signature with optional b0 constants and one pixel shader texture at t0.</summary>
    /// <param name="constantCount">Number of inline DWORDs. Zero omits the constant parameter.</param>
    /// <param name="linearWrap">Uses a linear repeat sampler at s0 when true and point clamp when false.</param>
    /// <returns>The owning root signature. Bind the texture at parameter one when constants are present.</returns>
    public RootSignature CreateTextureRootSignature( uint constantCount, bool linearWrap ) => CreateTextureRootSignature( constantCount, linearWrap, linearWrap );

    /// <summary>Creates a texture signature with independent filtering and address-mode choices.</summary>
    /// <param name="constantCount">Inline DWORD constants at b0, or zero.</param>
    /// <param name="linearFiltering">True for linear filtering, false for point filtering.</param>
    /// <param name="wrap">True for repeating UV coordinates, false for clamping to texture edges.</param>
    public RootSignature CreateTextureRootSignature( uint constantCount, bool linearFiltering, bool wrap ) =>
        CreateTextureRootSignature( constantCount, 1, linearFiltering, wrap );

    /// <summary>Creates a graphics texture signature with a single-resource table for each consecutive pixel shader register.</summary>
    public RootSignature CreateTextureRootSignature( uint constantCount, uint textureCount, bool linearFiltering, bool wrap ) {
        if ( textureCount is 0 or > 16 ) throw new ArgumentOutOfRangeException( nameof(textureCount) );
        if ( constantCount > 64 - textureCount ) throw new ArgumentOutOfRangeException( nameof(constantCount) );
        D3D12_DESCRIPTOR_RANGE* ranges = stackalloc D3D12_DESCRIPTOR_RANGE[(int)textureCount];
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[(int)textureCount + 1];
        int textureSlot = constantCount == 0 ? 0 : 1;
        if ( constantCount != 0 ) parameters[0] = InlineConstants( constantCount );
        for ( int i = 0; i < textureCount; ++i ) {
            ranges[i] = new() { RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 1, BaseShaderRegister = (uint)i };
            parameters[textureSlot + i] = new() {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
            };
            parameters[textureSlot + i].Anonymous.DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &ranges[i] };
        }
        var address = wrap ? D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_WRAP
            : D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP;
        D3D12_STATIC_SAMPLER_DESC sampler = new( ) {
            Filter = linearFiltering ? D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_LINEAR : D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_POINT,
            AddressU = address, AddressV = address, AddressW = address,
            MaxAnisotropy = 1, MaxLOD = float.MaxValue,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL
        };
        D3D12_VERSIONED_ROOT_SIGNATURE_DESC description = default;
        description.Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_0;
        description.Anonymous.Desc_1_0 = new( ) {
            NumParameters = (uint)textureSlot + textureCount, pParameters = parameters,
            Flags = D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT,
            NumStaticSamplers = 1, pStaticSamplers = &sampler
        };
        return CreateRootSignature( description );
    }

    /// <summary>Creates a graphics root signature with up to 64 inline DWORDs at b0.</summary>
    public RootSignature CreateGraphicsConstantsRootSignature( uint valueCount ) {
        if ( valueCount is 0 or > 64 ) throw new ArgumentOutOfRangeException( nameof(valueCount) );
        return CreateRootSignature( [InlineConstants( valueCount )], D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT );
    }

    /// <summary>Creates a graphics signature with constants at b0 and a vertex shader buffer at t0.</summary>
    public RootSignature CreateGraphicsBufferRootSignature( uint valueCount ) {
        if ( valueCount is 0 or > 62 ) throw new ArgumentOutOfRangeException( nameof(valueCount) );
        return CreateRootSignature( [InlineConstants( valueCount ), new( ) {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX
        }], D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT );
    }

    private static D3D12_ROOT_PARAMETER InlineConstants( uint count ) {
        D3D12_ROOT_PARAMETER parameter = new( ) { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS };
        parameter.Anonymous.Constants.Num32BitValues = count;
        return parameter;
    }

    private RootSignature CreateRootSignature( ReadOnlySpan<D3D12_ROOT_PARAMETER> parameters, D3D12_ROOT_SIGNATURE_FLAGS flags = 0 ) {
        fixed ( D3D12_ROOT_PARAMETER* pointer = parameters ) {
            D3D12_VERSIONED_ROOT_SIGNATURE_DESC description = default;
            description.Version = D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_0;
            description.Anonymous.Desc_1_0 = new( ) { NumParameters = (uint)parameters.Length, pParameters = pointer, Flags = flags };
            return CreateRootSignature( description );
        }
    }

    /// <summary>Serializes a native root-signature description synchronously. All pointed-to parameter/range data must remain valid for this call.</summary>
    public RootSignature CreateRootSignature( in D3D12_VERSIONED_ROOT_SIGNATURE_DESC description ) {
        int hr = SerializeRoot( description, out nint blobPointer, out nint errorPointer );
        try {
            Results.Check( hr, "SerializeVersionedRootSignature" );
            nint owned = blobPointer;
            blobPointer = 0;
            using var blob = ComOwner<ID3DBlob>.Adopt( owned );
            Guid id = typeof(ID3D12RootSignature).GUID;
            Results.Check( Native.Interface.CreateRootSignature( 0, blob.Interface.GetBufferPointer( ),
                blob.Interface.GetBufferSize( ), &id, out nint rootPointer ), "CreateRootSignature" );
            return new( ComOwner<ID3D12RootSignature>.Adopt( rootPointer ) ) { DeviceIdentity = DeviceIdentity };
        } finally {
            if ( blobPointer != 0 ) UnknownCalls.Release( blobPointer );
            if ( errorPointer != 0 ) UnknownCalls.Release( errorPointer );
        }
    }

    /// <summary>Creates a triangle-list graphics pipeline for SV_VertexID-generated vertices.</summary>
    public PipelineState CreateGraphicsPipeline( RootSignature root, ShaderCompilation vertex, ShaderCompilation pixel,
        PixelFormat targetFormat = PixelFormat.Rgba8Unorm ) =>
        CreateGraphicsPipeline( root, vertex, pixel, targetFormat, depthEnabled: false );

    /// <summary>Creates a triangle-list graphics pipeline with optional D32_FLOAT depth testing and writes.</summary>
    public PipelineState CreateGraphicsPipeline( RootSignature root, ShaderCompilation vertex, ShaderCompilation pixel,
        PixelFormat targetFormat, bool depthEnabled ) =>
        CreateGraphicsPipeline( root, vertex, pixel, ReadOnlySpan<VertexElement>.Empty, targetFormat, depthEnabled );

    /// <summary>Creates a triangle-list pipeline with explicit vertex/instance input elements and optional D32 depth testing.</summary>
    /// <remarks>Every element offset is relative to its stream's start. Bind buffers whose stride and storage match this layout.</remarks>
    public PipelineState CreateGraphicsPipeline( RootSignature root, ShaderCompilation vertex, ShaderCompilation pixel,
        ReadOnlySpan<VertexElement> inputLayout, PixelFormat targetFormat = PixelFormat.Rgba8Unorm, bool depthEnabled = false ) =>
        CreateGraphicsPipeline( root, vertex, pixel, inputLayout, targetFormat,
            new DepthStencilState { DepthEnabled = depthEnabled, DepthWriteEnabled = depthEnabled,
                DepthComparison = depthEnabled ? ComparisonFunction.Less : ComparisonFunction.Always } );

    /// <summary>Creates a pipeline with explicit depth-stencil state and SV_VertexID-generated vertices.</summary>
    public PipelineState CreateGraphicsPipeline( RootSignature root, ShaderCompilation vertex, ShaderCompilation pixel,
        PixelFormat targetFormat, DepthStencilState depthStencil ) =>
        CreateGraphicsPipeline( root, vertex, pixel, ReadOnlySpan<VertexElement>.Empty, targetFormat, depthStencil );

    /// <summary>Creates a triangle-list pipeline with explicit vertex/instance input and depth-stencil state.</summary>
    /// <param name="root">The root signature retained independently by the pipeline.</param>
    /// <param name="vertex">Compiled vertex shader.</param>
    /// <param name="pixel">Compiled pixel shader.</param>
    /// <param name="inputLayout">Vertex and instance stream elements with byte offsets relative to each stream.</param>
    /// <param name="targetFormat">The color target format.</param>
    /// <param name="depthStencil">Single-sample depth-stencil state matching the bound depth-stencil target.</param>
    /// <returns>An independently owned pipeline state.</returns>
    public PipelineState CreateGraphicsPipeline( RootSignature root, ShaderCompilation vertex, ShaderCompilation pixel,
        ReadOnlySpan<VertexElement> inputLayout, PixelFormat targetFormat, DepthStencilState depthStencil ) =>
        CreateGraphicsPipeline( root, vertex, pixel, inputLayout, targetFormat, depthStencil, additiveBlend: false );

    /// <summary>Creates a graphics pipeline with optional additive color blending.</summary>
    public PipelineState CreateGraphicsPipeline( RootSignature root, ShaderCompilation vertex, ShaderCompilation pixel,
        ReadOnlySpan<VertexElement> inputLayout, PixelFormat targetFormat, DepthStencilState depthStencil, bool additiveBlend ) {
        ArgumentNullException.ThrowIfNull( depthStencil );
        var nativeDepthStencil = depthStencil.ToNative( );
        RequireSameDevice( root );
        vertex.RequireSuccess( ); pixel.RequireSuccess( );
        if ( vertex.Bytecode.IsEmpty || pixel.Bytecode.IsEmpty ) throw new ArgumentException( "Both compiled shader objects are required." );
        if ( inputLayout.Length > 32 ) throw new ArgumentOutOfRangeException( nameof(inputLayout) );
        var names = new Utf8String?[inputLayout.Length];
        Span<D3D12_INPUT_ELEMENT_DESC> elements = stackalloc D3D12_INPUT_ELEMENT_DESC[inputLayout.Length];
        elements.Clear( );
        try {
            for ( int i = 0; i < inputLayout.Length; ++i ) {
                var element = inputLayout[i];
                if ( string.IsNullOrEmpty( element.Semantic ) || element.Semantic.Any( c => c == 0 || c > 127 ) )
                    throw new ArgumentException( "Input semantics require nonempty ASCII names without null characters.", nameof(inputLayout) );
                uint width = element.Format switch {
                    VertexFormat.Float2 => 8,
                    VertexFormat.Float3 => 12,
                    VertexFormat.Float4 or VertexFormat.UInt4 => 16,
                    VertexFormat.Unorm8x4 => 4,
                    _ => throw new ArgumentException( "Unsupported vertex format.", nameof(inputLayout) )
                };
                if ( element.Slot >= 32 || element.Offset > 2048 - width )
                    throw new ArgumentException( "An input element exceeds the slot or vertex stride limit.", nameof(inputLayout) );
                names[i] = new Utf8String( element.Semantic );
                elements[i] = new( ) {
                    SemanticName = new PCSTR( names[i]!.Pointer ), SemanticIndex = element.SemanticIndex,
                    Format = (DXGI_FORMAT)element.Format, InputSlot = element.Slot, AlignedByteOffset = element.Offset,
                    InputSlotClass = element.InstanceStepRate == 0 ? D3D12_INPUT_CLASSIFICATION.D3D12_INPUT_CLASSIFICATION_PER_VERTEX_DATA
                        : D3D12_INPUT_CLASSIFICATION.D3D12_INPUT_CLASSIFICATION_PER_INSTANCE_DATA,
                    InstanceDataStepRate = element.InstanceStepRate
                };
            }
            fixed ( D3D12_INPUT_ELEMENT_DESC* input = elements )
            fixed ( byte* vs = vertex.Bytecode.Span, ps = pixel.Bytecode.Span ) {
                D3D12_GRAPHICS_PIPELINE_STATE_DESC description = default;
                description.VS = new( ) { pShaderBytecode = vs, BytecodeLength = (nuint)vertex.Bytecode.Length };
                description.PS = new( ) { pShaderBytecode = ps, BytecodeLength = (nuint)pixel.Bytecode.Length };
                description.InputLayout = new( ) { pInputElementDescs = input, NumElements = (uint)elements.Length };
                description.SampleMask = uint.MaxValue;
                description.RasterizerState.FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID;
                description.RasterizerState.CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE;
                description.RasterizerState.DepthClipEnable = true;
                description.BlendState.RenderTarget.AsSpan( )[0] = new( ) {
                    BlendEnable = additiveBlend, SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE,
                    DestBlend = additiveBlend ? D3D12_BLEND.D3D12_BLEND_ONE : D3D12_BLEND.D3D12_BLEND_ZERO, BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                    SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE, DestBlendAlpha = additiveBlend ? D3D12_BLEND.D3D12_BLEND_ONE : D3D12_BLEND.D3D12_BLEND_ZERO, BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                    LogicOp = D3D12_LOGIC_OP.D3D12_LOGIC_OP_NOOP, RenderTargetWriteMask = 15
                };
                description.DepthStencilState = nativeDepthStencil;
                if ( depthStencil.DepthEnabled || depthStencil.StencilEnabled )
                    description.DSVFormat = (DXGI_FORMAT)depthStencil.Format;
                description.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
                description.NumRenderTargets = 1; description.RTVFormats.AsSpan( )[0] = (DXGI_FORMAT)targetFormat; description.SampleDesc.Count = 1;
                return CreateGraphicsPipeline( root, description );
            }
        } finally {
            foreach ( var name in names ) name?.Dispose( );
        }
    }

    /// <summary>Creates a compute pipeline with an independently owned root signature.</summary>
    public PipelineState CreateComputePipeline( RootSignature root, ShaderCompilation shader ) {
        RequireSameDevice( root );
        shader.RequireSuccess( ); if ( shader.Bytecode.IsEmpty ) throw new ArgumentException( "A compiled shader object is required." );
        fixed ( byte* bytes = shader.Bytecode.Span ) {
            D3D12_COMPUTE_PIPELINE_STATE_DESC description = new( ) {
                CS = new( ) { pShaderBytecode = bytes, BytecodeLength = (nuint)shader.Bytecode.Length }
            };
            return CreateComputePipeline( root, description );
        }
    }
    /// <summary>Creates an owned graphics pipeline from a native Direct3D 12 pipeline description.</summary>
    /// <param name="root">The root signature owned independently by the returned pipeline.</param>
    /// <param name="description">Native pipeline state. Its root-signature pointer is replaced with the supplied root.</param>
    /// <returns>An independently owned graphics pipeline.</returns>
    /// <remarks>All shader bytecode, input elements, semantic names and other pointed-to data must remain
    /// valid until this synchronous call returns. The caller supplies all native pipeline state and defaults.</remarks>
    public PipelineState CreateGraphicsPipeline( RootSignature root, in D3D12_GRAPHICS_PIPELINE_STATE_DESC description ) {
        ArgumentNullException.ThrowIfNull( root );
        RequireSameDevice( root );
        using var lease = root.Native.Borrow( );
        var native = description;
        native.pRootSignature = (ID3D12RootSignature_unmanaged*)lease.Pointer;
        Guid id = typeof(ID3D12PipelineState).GUID;
        Results.Check( Native.Interface.CreateGraphicsPipelineState( native, &id, out nint pointer ), "CreateGraphicsPipelineState" );
        return OwnPipeline( pointer, root, false );
    }

    /// <summary>Creates an owned compute pipeline from a native Direct3D 12 pipeline description.</summary>
    /// <param name="root">The root signature owned independently by the returned pipeline.</param>
    /// <param name="description">Native compute pipeline state. Its root-signature pointer is replaced with the supplied root.</param>
    /// <returns>An independently owned compute pipeline.</returns>
    /// <remarks>All pointed-to data must remain valid until this synchronous call returns.</remarks>
    public PipelineState CreateComputePipeline( RootSignature root, in D3D12_COMPUTE_PIPELINE_STATE_DESC description ) {
        ArgumentNullException.ThrowIfNull( root );
        RequireSameDevice( root );
        using var lease = root.Native.Borrow( );
        var native = description;
        native.pRootSignature = (ID3D12RootSignature_unmanaged*)lease.Pointer;
        Guid id = typeof(ID3D12PipelineState).GUID;
        Results.Check( Native.Interface.CreateComputePipelineState( native, &id, out nint pointer ), "CreateComputePipelineState" );
        return OwnPipeline( pointer, root, true );
    }

    private static PipelineState OwnPipeline( nint pointer, RootSignature root, bool compute ) {
        var owner = ComOwner<ID3D12PipelineState>.Adopt( pointer );
        try { return new( owner, root.Native.Clone( ), compute ) { DeviceIdentity = root.DeviceIdentity }; }
        catch { owner.Dispose( ); throw; }
    }
}
