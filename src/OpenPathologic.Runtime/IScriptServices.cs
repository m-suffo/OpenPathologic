using System.Numerics;
using OpenPathologic.Formats.Scenes;

namespace OpenPathologic.Runtime;

/// <summary>Scene operations used by imported scripts. Positions remain in original scene units.</summary>
public interface IScriptServices
{
    /// <summary>World hosting the scene, if any, for notices to quest actors.</summary>
    WorldStart? World { get; }

    /// <summary>Returns the current scene key.</summary>
    string Self { get; }

    /// <summary>Returns the key representing the main outdoor scene.</summary>
    string GetMainOutdoorScene();

    /// <summary>Returns a unique named point, or null for a missing point.</summary>
    ScenePoint? GetLocator(string scene, string name);

    /// <summary>Adds an actor at a resolved locator and returns its nonzero handle.</summary>
    int AddActor(string name, string scene, Vector3 position, Vector3 direction, string extras);

    /// <summary>Adds a scripted actor without a transform and returns its nonzero handle.</summary>
    int AddBlankActor(string scene, string name, string script);

    /// <summary>Removes the actor associated with a handle.</summary>
    void RemoveActor(int handle);
}
