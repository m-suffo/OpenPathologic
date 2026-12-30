using Godot;

namespace OpenPathologic.Godot;

/// <summary>A character of the game as an actor of a film: poses made once, bone by bone, and blended while it plays, and a head that
/// turns on its own. The head of the original hangs on a bone that, in most models, also carries the arms. The film owns the node.</summary>
internal sealed class FilmFigure
{
    /// <summary>The render layer of the heads, for lights that leave them out, and of the bodies, for lights that leave them or the set out.</summary>
    internal const uint HeadLayer = 2, BodyLayer = 4;

    // Hypothesis: the original adds its light to the colors of the screen, not to linear ones as we do, so its faces darken slowly
    // toward the edge of the light. Ours cut there, and showed every triangle. The power undoes the step from linear to screen, and
    // the factor gives back what a face loses with it (matched by eye). The alpha of the skin cuts the teeth and the lashes.
    private const string Falling = """

        void light() {
            DIFFUSE_LIGHT += 1.5 * facing(dot(NORMAL, LIGHT)) * ATTENUATION * lamp(LIGHT_COLOR) / PI;
        }
        """;

    private static readonly Shader Skin = new()
    {
        Code = """
            shader_type spatial;
            varying float eye;
            uniform sampler2D skin : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
            // The head turns as one piece, and turned the foot of the neck out of the collar. Undo the turn little by little down the neck.
            uniform vec3 neck;
            uniform vec4 turn = vec4(0.0, 1.0, 0.0, 0.0);
            uniform vec3 shift;
            uniform float foot;
            uniform float height = 0.3;
            uniform float shut;
            // How much thinner the foot of the neck gets, for a choker to go round it.
            uniform float slim;
            vec3 turned(vec3 v, float angle) {
                return v * cos(angle) + cross(turn.xyz, v) * sin(angle) + turn.xyz * dot(turn.xyz, v) * (1.0 - cos(angle));
            }
            // In the video the eyes stay whiter and lighter than the skin around them. How much is matched by eye.
            vec3 lamp(vec3 color) {
                return mix(color, vec3(dot(color, vec3(0.3333))) * 1.2, 0.5 * eye) * mix(1.0, 0.7, eye);
            }
            // The light goes round the eyeballs there: the one on the dark side of the face is lit too.
            float facing(float angle) {
                return pow(max(mix(angle, 0.6 + 0.4 * angle, 0.7 * eye), 0.0), 2.2);
            }
            void vertex() {
                // Every head has its eyeballs in the same corner of the texture.
                eye = step(-0.14, UV.y);
                // The chin and the jaw stand forward of the neck and belong to the head.
                float up = VERTEX.y - foot + 0.9 * max(neck.z - VERTEX.z - 0.045, 0.0);
                float back = 1.0 - smoothstep(0.05, 0.33, up / height);
                VERTEX = neck + turned(VERTEX - neck, -turn.w * back) - turned(shift, -turn.w) * back;
                VERTEX.xz = mix(VERTEX.xz, neck.xz, slim * back);
                NORMAL = turned(NORMAL, -turn.w * back);
            }
            void fragment() {
                vec4 color = texture(skin, UV);
                // Closed lids still leave a crack at the corner of the eye. No white shows there in the video.
                ALBEDO = mix(color.rgb, vec3(0.1, 0.045, 0.03), shut * step(0.5, eye));
                ALPHA = color.a;
                ALPHA_SCISSOR_THRESHOLD = 0.5;
            }
            """ + Falling
    };

    // Lights the hair and the clothes like the skin. The strands that end half transparent also need their depth first.
    private static readonly Shader Solid = Plain("", ""), Loose = Plain("render_mode depth_prepass_alpha;", "ALPHA = color.a;"),
        Holed = Plain("", "ALPHA = color.a;\n                ALPHA_SCISSOR_THRESHOLD = 0.5;");

    private static Shader Plain(string mode, string alpha) => new()
    {
        Code = $$"""
            shader_type spatial;
            {{mode}}
            uniform sampler2D image : source_color, filter_linear_mipmap_anisotropic, repeat_enable;
            vec3 lamp(vec3 color) {
                return color;
            }
            float facing(float angle) {
                return pow(max(angle, 0.0), 2.2);
            }
            void fragment() {
                vec4 color = texture(image, UV);
                ALBEDO = color.rgb;
                {{alpha}}
            }
            """ + Falling
    };

    // Ours: the video shows no light on the small folds about the eyes and the mouth, as when the light is worked out at each vertex of a
    // coarse mesh (hypothesis). On our finer one they turned into hard lines.
    private const int UsualSoftPasses = 4;
    // How far the shapes of our eyes turn them.
    private const float EyeDegrees = 22.5f;

    private readonly Skeleton3D _rig;
    private readonly MeshInstance3D _body, _head;
    private readonly HeadFace? _face;
    private readonly MeshInstance3D[] _own = [];
    private readonly int _ownHead = -1;
    private readonly Transform3D _ownRest;
    private readonly int _headBone;
    private readonly Transform3D _headRest;
    private readonly Vector3 _neck;
    private readonly float _foot, _height;
    private readonly List<ShaderMaterial> _skins = [];
    private readonly List<FilmHand> _hands = [];

    /// <param name="extras">The declaration of the head, when it is not the one named like the figure.</param>
    internal FilmFigure(string directory, string name, string? extras = null)
    {
        (Root, _rig) = FilmStage.Figure(directory, name, extras: extras);
        _body = _rig.GetParent<MeshInstance3D>();
        // The film is fitted shot by shot to the original bodies: ours comes only with a head, which then moves like theirs.
        if (OwnModel.Of(_body) is { } own && own.GetNodeOrNull<MeshInstance3D>(OwnModel.Head) is { } ownHead)
        {
            _own = OwnModel.Parts(own);
            foreach (MeshInstance3D part in _own)
            {
                part.Layers = part.Name == OwnModel.Head || part.Name == OwnModel.Hair ? HeadLayer : BodyLayer;
                part.CustomAabb = _body.CustomAabb;
            }
            _ownHead = Carrier(ownHead);
            _ownRest = FilmStage.Pose(_rig, _ownHead);
        }
        else OwnModel.Remove(_body);
        _body.Layers = BodyLayer;
        _head = SplitHead(_body, out _headBone);
        _head.Visible = _own.Length == 0;
        _face = HeadFace.Of(_head);
        if (_face != null) _face.SoftPasses = UsualSoftPasses;
        _headRest = FilmStage.Pose(_rig, _headBone);
        Aabb box = _head.Mesh.GetAabb();
        (_foot, _height) = (box.Position.Y, box.Size.Y);
        // Ours: the head turns about a point a little above its base, inside the neck.
        _neck = new Vector3(_headRest.Origin.X, box.Position.Y + box.Size.Y * 0.3f, _headRest.Origin.Z);
    }

    // The bone that carries the most of a mesh.
    private static int Carrier(MeshInstance3D part)
    {
        var carried = new Dictionary<int, float>();
        for (int i = 0; i < part.Mesh.GetSurfaceCount(); i++)
        {
            using global::Godot.Collections.Array surface = part.Mesh.SurfaceGetArrays(i);
            int[] binds = surface[(int)Mesh.ArrayType.Bones].AsInt32Array();
            float[] weights = surface[(int)Mesh.ArrayType.Weights].AsFloat32Array();
            for (int j = 0; j < binds.Length; j++) carried[binds[j]] = carried.GetValueOrDefault(binds[j]) + weights[j];
        }
        return part.Skin.GetBindBone(carried.MaxBy(each => each.Value).Key);
    }

    // The body is the first surface; the parts of the head follow it, all on one bone.
    private static MeshInstance3D SplitHead(MeshInstance3D model, out int bone)
    {
        bone = 0;
        var whole = (ArrayMesh)model.Mesh;
        var body = new ArrayMesh();
        var head = new ArrayMesh();
        for (int i = 0; i < whole.GetSurfaceCount(); i++)
        {
            using global::Godot.Collections.Array surface = whole.SurfaceGetArrays(i);
            ArrayMesh part = i == 0 ? body : head;
            if (i > 0)
            {
                bone = surface[(int)Mesh.ArrayType.Bones].AsInt32Array()[0];
                surface[(int)Mesh.ArrayType.Bones] = default;
                surface[(int)Mesh.ArrayType.Weights] = default;
            }
            RoomGeometry.AddTriangles(part, surface);
            part.SurfaceSetMaterial(part.GetSurfaceCount() - 1, whole.SurfaceGetMaterial(i));
        }
        model.Mesh = body;
        var split = new MeshInstance3D { Mesh = head, Layers = HeadLayer };
        model.AddChild(split);
        // The face moves the last surfaces of the mesh it hangs from.
        HeadFace.Of(model)?.Reparent(split, false);
        return split;
    }

    /// <summary>Lights the figure like the original. Call it once its textures are ready.</summary>
    internal void Light()
    {
        if (_body.Mesh.SurfaceGetMaterial(0) is StandardMaterial3D cloth) _body.Mesh.SurfaceSetMaterial(0, Lit(cloth, Holed));
        for (int i = 0; i < _head.Mesh.GetSurfaceCount(); i++)
        {
            if (_head.Mesh.SurfaceGetMaterial(i) is not StandardMaterial3D material) continue;
            // Only the skin is cut by its alpha.
            if (material.Transparency != BaseMaterial3D.TransparencyEnum.AlphaScissor)
            {
                _head.Mesh.SurfaceSetMaterial(i, Lit(material, Loose));
                continue;
            }
            var skin = new ShaderMaterial { Shader = Skin };
            skin.SetShaderParameter("skin", material.AlbedoTexture);
            skin.SetShaderParameter("neck", _neck);
            skin.SetShaderParameter("foot", _foot);
            skin.SetShaderParameter("height", _height);
            _head.Mesh.SurfaceSetMaterial(i, skin);
            _skins.Add(skin);
        }
        foreach (MeshInstance3D part in _own)
            for (int i = 0; i < part.Mesh.GetSurfaceCount(); i++)
                if (part.Mesh.SurfaceGetMaterial(i) is StandardMaterial3D material) part.SetSurfaceOverrideMaterial(i, OwnLook.Lit(material, part.Layers == BodyLayer ? 0.05f : 0));
    }

    private static ShaderMaterial Lit(StandardMaterial3D material, Shader transparent)
    {
        var lit = new ShaderMaterial { Shader = material.Transparency == BaseMaterial3D.TransparencyEnum.Disabled ? Solid : transparent };
        lit.SetShaderParameter("image", material.AlbedoTexture);
        return lit;
    }

    /// <summary>Whether it wears a body of our own.</summary>
    internal bool IsOurs => _own.Length > 0;

    /// <summary>The node to place in the set. The figure looks along -Z and its right hand is at +X.</summary>
    internal Node3D Root { get; }

    /// <summary>Moves the hair, point by point, in meters on the axes of the figure.</summary>
    internal Func<Vector3, Vector3>? Hair { set { if (_face != null) _face.Hair = value; } }

    /// <summary>How many times the light of the face is softened. A deep face keeps its hollows with fewer.</summary>
    internal int SoftPasses { set { if (_face != null) _face.SoftPasses = value; } }

    /// <summary>The bone turns of a pose, from the standing figure.</summary>
    internal Quaternion[] Make(Action<Skeleton3D> pose)
    {
        _rig.ResetBonePoses();
        pose(_rig);
        return [.. Enumerable.Range(0, _rig.GetBoneCount()).Select(_rig.GetBonePoseRotation)];
    }

    /// <summary>Shows a pose on the way to another, with the head turned (degrees: up, to its left, to its left shoulder) and carried by
    /// the neck (meters, on the axes of the figure).</summary>
    internal void Show(Quaternion[] from, Quaternion[] to, float part, Vector3 head, Vector3 shift = default)
    {
        for (int i = 0; i < from.Length; i++) _rig.SetBonePoseRotation(i, from[i].Slerp(to[i], part));
        Quaternion turn = Quaternion.FromEuler(new Vector3(Mathf.DegToRad(head.X), Mathf.DegToRad(head.Y), Mathf.DegToRad(head.Z)));
        _head.Transform = FilmStage.Pose(_rig, _headBone) * _headRest.AffineInverse() *
            new Transform3D(new Basis(turn), _neck + shift) * new Transform3D(Basis.Identity, -_neck);
        // Ours turns on its own joint and stays there: the point and the shifts of the film are for a head that is cut from its body, and
        // tore the neck of one that is not.
        if (_ownHead >= 0)
        {
            Transform3D at = FilmStage.Pose(_rig, _ownHead);
            Basis upright = at.Basis * _ownRest.Basis.Inverse();
            _rig.SetBonePoseRotation(_ownHead, (FilmStage.Pose(_rig, _rig.GetBoneParent(_ownHead)).Basis.Inverse() * upright * new Basis(turn) * _ownRest.Basis).GetRotationQuaternion());
        }
        if (_skins.Count == 0) return;
        float angle = turn.GetAngle();
        Vector3 axis = angle < 0.001f ? Vector3.Up : turn.GetAxis();
        foreach (ShaderMaterial skin in _skins)
        {
            skin.SetShaderParameter("turn", new Vector4(axis.X, axis.Y, axis.Z, angle));
            skin.SetShaderParameter("shift", shift);
        }
    }

    /// <summary>Ours: thins the foot of the neck by a part of its width, which a turned head pushes out of a choker. Call it after <see cref="Light"/>.</summary>
    internal void SlimNeck(float part)
    {
        foreach (ShaderMaterial skin in _skins) skin.SetShaderParameter("slim", part);
    }

    /// <summary>Moves the face. <see cref="HeadFace.Show(IReadOnlyList{ValueTuple{string, float}}, float, float, Vector2)"/> says how.</summary>
    internal void Look(IReadOnlyList<(string Unit, float Strength)> mood, float lids, float lips, Vector2 look)
    {
        if (_own.Length > 0) { Look(lids, look); return; }
        _face?.Show(mood, lids, lips, look);
        foreach (ShaderMaterial skin in _skins) skin.SetShaderParameter("shut", Mathf.SmoothStep(0.7f, 0.95f, lids));
    }

    // Our head moves only its lids and its eyes. Its lids rest like those of the original at 0.12, and its eyes
    // are narrower: half closed they hid the iris, and so did a look up seen from below. By eye, against the video.
    private void Look(float lids, Vector2 look)
    {
        float up = look.Y * 0.2f - 2.5f;
        foreach (MeshInstance3D part in _own)
        {
            Set("Blink", Mathf.Pow(Mathf.Clamp((lids - 0.12f) / 0.88f, 0, 1), 1.6f));
            Set("LookLeft", look.X / EyeDegrees);
            Set("LookRight", -look.X / EyeDegrees);
            Set("LookUp", up / EyeDegrees);
            Set("LookDown", -up / EyeDegrees);

            void Set(string shape, float strength)
            {
                if (part.FindBlendShapeByName(shape) is >= 0 and var index) part.SetBlendShapeValue(index, Mathf.Clamp(strength, 0, 1));
            }
        }
    }

    /// <summary>Ours: presses down the collar, whose edge the chin meets when the head bends. In the video the necks stand free. It stays over the
    /// foot of the neck, which is higher at the back. Call it before <see cref="Light"/>.</summary>
    internal void LowerCollar(float keep, float sides = 1) => Reshape(point =>
    {
        var away = new Vector2(point.X - _neck.X, point.Z - _neck.Z);
        float front = away.IsZeroApprox() ? 1 : -away.Y / away.Length(), covers = _foot + 0.045f - 0.0255f * front;
        float part = 1 - Mathf.SmoothStep(0.095f, 0.115f, away.Length());
        part *= Mathf.Lerp(sides, 1, Mathf.SmoothStep(0.6f, 0.95f, front));
        return point.Y > covers ? point with { Y = Mathf.Lerp(point.Y, covers + (point.Y - covers) * keep, part) } : point;
    });

    /// <summary>Ours: sinks the middle of the lid that closes the body inside a choker, which a turned head leaves in sight. Call it before
    /// <see cref="Light"/>.</summary>
    internal void SinkLid() => Reshape(point =>
        point.Y > _foot + 0.06f && new Vector2(point.X - _neck.X, point.Z - _neck.Z).Length() < 0.02f ? point with { Y = point.Y - 0.1f } : point);

    /// <summary>Moves the points of the body in the standing figure. Call it before <see cref="Light"/>.</summary>
    internal void Reshape(Func<Vector3, Vector3> change) => _body.Mesh = Reshaped((ArrayMesh)_body.Mesh, change);

    /// <summary>A copy of a mesh with its points moved.</summary>
    internal static ArrayMesh Reshaped(ArrayMesh whole, Func<Vector3, Vector3> change)
    {
        var moved = new ArrayMesh();
        for (int i = 0; i < whole.GetSurfaceCount(); i++)
        {
            using global::Godot.Collections.Array surface = whole.SurfaceGetArrays(i);
            Vector3[] points = surface[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            for (int j = 0; j < points.Length; j++) points[j] = change(points[j]);
            surface[(int)Mesh.ArrayType.Vertex] = points;
            RoomGeometry.AddTriangles(moved, surface);
            moved.SurfaceSetMaterial(i, whole.SurfaceGetMaterial(i));
        }
        return moved;
    }

    /// <summary>Gives the figure a finer hand, with fingers that move one by one. From then on, call <see cref="Hold"/> after every pose.</summary>
    internal void Refine(FilmHand.Side side) => _hands.Add(new FilmHand(_body, _rig, side));

    /// <summary>Bends the fingers of a finer hand, by the order they came in, on the way from one grip to another.</summary>
    internal void Hold(int hand, Grip from, Grip to, float part) => _hands[hand].Show(from, to, part);

    /// <summary>Shows one pose.</summary>
    internal void Show(Quaternion[] pose, Vector3 head, Vector3 shift = default) => Show(pose, pose, 0, head, shift);
}
