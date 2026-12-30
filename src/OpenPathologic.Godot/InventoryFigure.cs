using Godot;
using OpenPathologic.Formats;
using OpenPathologic.Runtime;
using Position = System.Numerics.Vector3;

namespace OpenPathologic.Godot;

/// <summary>The figure of the inventory's bag view (<see cref="InventoryBag"/>): the protagonist's model, standing in its idle pose
/// in a viewport of its own and darkened almost to a silhouette, or, when the model does not load, the drawn figure of
/// <see cref="InventoryFigureDrawing"/>. The body is the
/// scenes' <c>NPC_Bakalavr</c>; the render of 2026-12-22 shows its front. Not thread-safe.</summary>
internal static class InventoryFigure
{
    // Design rows of the figure area (680 high): the model's top and feet land where the drawn figure has them, under the slots.
    private const float TopRow = 48;
    private const float FeetRow = 658;
    private const float AreaHeight = 680;
    // Multiplies the render: almost black, with the light's edge still showing.
    private static readonly Color Shade = new(0.36f, 0.35f, 0.35f);

    /// <summary>Builds the figure control for the area. <paramref name="kind"/> is <c>model:&lt;actor&gt;</c> or <c>drawing</c>.</summary>
    internal static Control Create(string directory, Protagonist hero, out string kind)
    {
        string failure = "no_model";
        try
        {
            // The NPC's Extras name the head (bakalavr.lsh, potroshitel.lsh); the player's have the eye height but no usable head.
            if (RoomCharacter.Build(directory, hero.Figure, Position.Zero, new Position(0, 0, -1), hero.FigureExtras) is { } model)
            {
                kind = "model:" + hero.Figure;
                return Stage(model);
            }
        }
        catch (Exception error) when (error is PathologicDataException or KeyNotFoundException or IOException or ArgumentException)
        {
            failure = error.GetType().Name;
        }
        GD.Print($"inventory_figure actor={hero.Figure} failed={failure}");
        kind = "drawing";
        return new InventoryFigureDrawing { MouseFilter = Control.MouseFilterEnum.Ignore };
    }

    // A transparent viewport with its own world: the model, a dim key light from the front left, a strong rim light from behind
    // and an orthographic camera framing it from head to feet.
    private static SubViewportContainer Stage(MeshInstance3D model)
    {
        var container = new SubViewportContainer { Stretch = true, MouseFilter = Control.MouseFilterEnum.Ignore, Modulate = Shade };
        var viewport = new SubViewport
        {
            OwnWorld3D = true,
            TransparentBg = true,
            Msaa3D = Viewport.Msaa.Msaa4X,
            RenderTargetUpdateMode = SubViewport.UpdateMode.WhenVisible
        };
        container.AddChild(viewport);
        var root = new Node3D();
        viewport.AddChild(root);
        root.AddChild(model);

        Transform3D placed = model.Transform;
        Aabb box = model.GetAabb();
        // A skinned body may report an empty box: assume a 1.8 m figure standing on its origin.
        if (box.Size.Y < 0.5f) box = new Aabb(new Vector3(-0.3f, 0, -0.3f), new Vector3(0.6f, 1.8f, 0.6f));
        float height = box.Size.Y;
        Vector3 bottom = placed * (box.Position + new Vector3(box.Size.X / 2, 0, box.Size.Z / 2));
        Vector3 forward = -placed.Basis.Z.Normalized();
        Vector3 right = forward.Cross(Vector3.Up).Normalized();

        // The figure fills the rows TopRow..FeetRow of the area: the view is taller than the figure, and its centre sits that much lower.
        float viewHeight = height * AreaHeight / (FeetRow - TopRow);
        float centreFromFeet = (AreaHeight / 2 - (AreaHeight - FeetRow)) / (FeetRow - TopRow) * height;
        Vector3 target = bottom + Vector3.Up * centreFromFeet;
        Vector3 eye = target + forward * 4;
        var camera = new Camera3D
        {
            Projection = Camera3D.ProjectionType.Orthogonal,
            KeepAspect = Camera3D.KeepAspectEnum.Height,
            Size = viewHeight,
            Near = 0.05f,
            Far = 20,
            Transform = new Transform3D(Basis.LookingAt(target - eye, Vector3.Up), eye),
            Current = true
        };
        root.AddChild(camera);

        var key = new DirectionalLight3D { LightEnergy = 0.55f, LightColor = new Color(0.9f, 0.88f, 0.84f) };
        key.Transform = new Transform3D(Basis.LookingAt(-(forward + Vector3.Up * 0.6f - right * 0.5f), Vector3.Up), Vector3.Zero);
        root.AddChild(key);
        var rim = new DirectionalLight3D { LightEnergy = 1.6f, LightColor = new Color(0.85f, 0.85f, 0.9f) };
        rim.Transform = new Transform3D(Basis.LookingAt(forward - Vector3.Up * 0.3f + right * 0.4f, Vector3.Up), Vector3.Zero);
        root.AddChild(rim);
        root.AddChild(new WorldEnvironment
        {
            Environment = new global::Godot.Environment
            {
                BackgroundMode = global::Godot.Environment.BGMode.ClearColor,
                AmbientLightSource = global::Godot.Environment.AmbientSource.Color,
                AmbientLightColor = new Color(0.3f, 0.3f, 0.32f),
                AmbientLightEnergy = 0.4f
            }
        });
        GD.Print(string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"inventory_figure height_m={height:0.###} view_m={viewHeight:0.###} forward={forward}"));
        return container;
    }
}
