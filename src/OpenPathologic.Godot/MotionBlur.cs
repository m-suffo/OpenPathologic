using Godot;

namespace OpenPathologic.Godot;

/// <summary>The original's "Motion Blur" option: what the camera's own movement drags over the picture. How the original draws it is not
/// known; the strength is ours. The hands stay sharp. Made and released on the main thread; draws on the render one.</summary>
internal sealed partial class MotionBlur : CompositorEffect
{
    // Ours: how long the shutter stays open, the longest smear as a part of the picture, and what is nearer than this does not smear.
    private const float ShutterSeconds = 0.008f, LongestSmear = 0.03f, NearestMeters = 0.25f;
    // Beyond these a frame is a cut or a jump to another place.
    private const float CutMeters = 1, CutRadians = 0.5f;
    private const int GroupSize = 8;
    private static readonly StringName Context = "motion_blur", Smeared = "smeared";
    private const string Source = """
        #version 450
        layout(local_size_x = 8, local_size_y = 8) in;
        layout(rgba16f, set = 0, binding = 0) uniform restrict writeonly image2D target;
        layout(set = 0, binding = 1) uniform sampler2D picture;
        layout(set = 0, binding = 2) uniform sampler2D depth;
        layout(push_constant, std430) uniform Move {
            vec4 right, up, back; // from this frame's view space to the last one's, by rows
            vec4 lens;            // tangents of half the view, and what turns a depth into metres
            vec4 smear;           // width, height, part of the movement, longest
        } move;
        float metres(vec2 at) { return move.lens.z / (textureLod(depth, at, 0.0).r + move.lens.w); }
        void main() {
            ivec2 pixel = ivec2(gl_GlobalInvocationID.xy);
            if (any(greaterThanEqual(pixel, ivec2(move.smear.xy)))) return;
            vec2 at = (vec2(pixel) + 0.5) / move.smear.xy;
            vec4 color = textureLod(picture, at, 0.0);
            if (move.smear.z > 0.0) {
                float z = metres(at);
                vec4 here = vec4((at.x * 2.0 - 1.0) * move.lens.x * z, (1.0 - at.y * 2.0) * move.lens.y * z, -z, 1.0);
                vec3 before = vec3(dot(move.right, here), dot(move.up, here), dot(move.back, here));
                if (z > NEAREST && before.z < -0.01) {
                    vec2 was = vec2(before.x / (-before.z * move.lens.x), -before.y / (-before.z * move.lens.y)) * 0.5 + 0.5;
                    vec2 way = (at - was) * move.smear.z;
                    float size = length(way);
                    if (size > move.smear.w) way *= move.smear.w / size;
                    if (size * move.smear.x > 1.0) {
                        vec4 sum = color;
                        float count = 1.0;
                        for (int i = -4; i <= 4; i++) {
                            vec2 other = at + way * float(i) / 8.0;
                            if (i == 0 || metres(other) <= NEAREST) continue;
                            sum += textureLod(picture, other, 0.0);
                            count += 1.0;
                        }
                        color = sum / count;
                    }
                }
            }
            imageStore(target, pixel, color);
        }
        """;
    private readonly RenderingDevice _device = RenderingServer.GetRenderingDevice();
    private Rid _shader, _pipeline, _sampler;
    private Transform3D? _last;
    private ulong _lastTicks;

    internal MotionBlur()
    {
        EffectCallbackType = EffectCallbackTypeEnum.PostTransparent;
        AccessResolvedColor = AccessResolvedDepth = true;
        RenderingServer.CallOnRenderThread(Callable.From(Build));
    }

    /// <summary>Frames smeared so far, for checks.</summary>
    internal int Frames { get; private set; }

    public override void _RenderCallback(int effectCallbackType, RenderData renderData)
    {
        if (!_pipeline.IsValid || renderData.GetRenderSceneBuffers() is not RenderSceneBuffersRD buffers || renderData.GetRenderSceneData() is not RenderSceneDataRD scene) return;
        Transform3D now = scene.GetCamTransform();
        Projection lens = scene.GetCamProjection();
        ulong ticks = Time.GetTicksUsec();
        float seconds = (ticks - _lastTicks) / 1e6f;
        Transform3D? last = _last;
        (_last, _lastTicks) = (now, ticks);
        if (last is not { } before || seconds is <= 0 or > 0.2f) return;
        Transform3D move = before.AffineInverse() * now;
        if (move.IsEqualApprox(Transform3D.Identity) || move.Origin.Length() > CutMeters || new Quaternion(move.Basis.Orthonormalized()).GetAngle() > CutRadians) return;
        Vector2I size = buffers.GetInternalSize();
        if (size.X == 0 || size.Y == 0) return;
        float[] values =
        [
            move.Basis.X.X, move.Basis.Y.X, move.Basis.Z.X, move.Origin.X,
            move.Basis.X.Y, move.Basis.Y.Y, move.Basis.Z.Y, move.Origin.Y,
            move.Basis.X.Z, move.Basis.Y.Z, move.Basis.Z.Z, move.Origin.Z,
            // The renderer turns the depth around and the picture upside down, so the matrix is read by its numbers.
            1 / Math.Abs(lens.X.X), 1 / Math.Abs(lens.Y.Y), lens.W.Z, lens.Z.Z,
            size.X, size.Y, Math.Min(1, ShutterSeconds / seconds), LongestSmear
        ];
        // The resolved picture. Without the second argument Godot gives the one of many samples, which cannot be written.
        Rid color = buffers.GetColorLayer(0, false);
        if (!buffers.HasTexture(Context, Smeared))
            buffers.CreateTexture(Context, Smeared, RenderingDevice.DataFormat.R16G16B16A16Sfloat,
                (uint)(RenderingDevice.TextureUsageBits.StorageBit | RenderingDevice.TextureUsageBits.SamplingBit), RenderingDevice.TextureSamples.Samples1, size, 1, 1, true, false);
        Rid smeared = buffers.GetTexture(Context, Smeared);
        Rid depths = buffers.GetDepthLayer(0, false);
        bool isDrawn = Draw(color, smeared);
        // Back again: without a movement the program only copies.
        values[18] = 0;
        if (isDrawn && Draw(smeared, color)) Frames++;

        bool Draw(Rid from, Rid to)
        {
            using var target = new RDUniform { UniformType = RenderingDevice.UniformType.Image, Binding = 0 };
            target.AddId(to);
            using var picture = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 1 };
            picture.AddId(_sampler);
            picture.AddId(from);
            using var depth = new RDUniform { UniformType = RenderingDevice.UniformType.SamplerWithTexture, Binding = 2 };
            depth.AddId(_sampler);
            depth.AddId(depths);
            Rid set = UniformSetCacheRD.GetCache(_shader, 0, [target, picture, depth]);
            if (!set.IsValid) return false;
            byte[] push = new byte[values.Length * sizeof(float)];
            Buffer.BlockCopy(values, 0, push, 0, push.Length);
            long list = _device.ComputeListBegin();
            _device.ComputeListBindComputePipeline(list, _pipeline);
            _device.ComputeListBindUniformSet(list, set, 0);
            _device.ComputeListSetPushConstant(list, push, (uint)push.Length);
            _device.ComputeListDispatch(list, (uint)((size.X + GroupSize - 1) / GroupSize), (uint)((size.Y + GroupSize - 1) / GroupSize), 1);
            _device.ComputeListEnd();
            return true;
        }
    }

    /// <summary>Gives back what it holds on the graphics card and draws no more.</summary>
    internal void Release() => RenderingServer.CallOnRenderThread(Callable.From(() =>
    {
        if (!_pipeline.IsValid) return;
        // The pipeline goes with its shader.
        _device.FreeRid(_shader);
        _device.FreeRid(_sampler);
        _pipeline = default;
    }));

    private void Build()
    {
        // Without a graphics card, as in the checks, there is nothing to draw on.
        if (_device == null) return;
        using var source = new RDShaderSource { Language = RenderingDevice.ShaderLanguage.Glsl, SourceCompute = Source.Replace("NEAREST", NearestMeters.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal) };
        using RDShaderSpirV compiled = _device.ShaderCompileSpirVFromSource(source);
        if (compiled.CompileErrorCompute.Length > 0)
        {
            GD.PushError($"Motion blur: {compiled.CompileErrorCompute}");
            return;
        }
        _shader = _device.ShaderCreateFromSpirV(compiled);
        _pipeline = _device.ComputePipelineCreate(_shader);
        using var state = new RDSamplerState { MinFilter = RenderingDevice.SamplerFilter.Linear, MagFilter = RenderingDevice.SamplerFilter.Linear };
        _sampler = _device.SamplerCreate(state);
    }
}
