using UnityEngine;

namespace BetterWorlds.API;

/// <summary>
/// Allows a module to contribute an interactive visual editing tab and in-world gizmos
/// to the unified WorldBuilder Studio HUD.
/// </summary>
public interface IStudioTab
{
    /// <summary>The display label shown on the tab header button.</summary>
    string TabTitle { get; }

    /// <summary>Relative sorting order of the tab in the HUD header.</summary>
    int TabOrder { get; }

    /// <summary>
    /// Renders the module's GUI controls inside the designated window area.
    /// Uses IMGUI controls (buttons, sliders, toggles, text fields).
    /// </summary>
    void DrawTab(Rect clientArea);

    /// <summary>
    /// Renders 3D overlay gizmos (e.g., bounding boxes, radius circles, current arrows) in the game world.
    /// </summary>
    void DrawSceneGizmos();
}
