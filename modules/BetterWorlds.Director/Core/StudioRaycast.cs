using UnityEngine;

namespace BetterWorlds.Director.Core;

/// <summary>Crosshair raycast shared by the Studio tabs (terrain brushes, "place at crosshair" buttons).</summary>
public static class StudioRaycast
{
    private static int mask;

    private static int Mask
    {
        get
        {
            if (mask == 0) mask = LayerMask.GetMask("terrain", "static_solid", "Default");
            return mask;
        }
    }

    /// <summary>
    /// Ray from the screen centre (the crosshair) of <c>GameCamera</c> / <c>Camera.main</c> against terrain and static solid
    /// layers. Triggers are ignored. Returns false when there is no camera or nothing was hit within <paramref name="maxDistance"/>.
    /// </summary>
    public static bool TryGetCrosshairHit(out Vector3 point, float maxDistance = 1000f)
    {
        point = default;
        Camera? cam = null;
        GameCamera? gc = GameCamera.instance;
        if (gc != null) cam = gc.GetComponent<Camera>();
        if (cam == null) cam = Camera.main;
        if (cam == null) return false;
        if (!(maxDistance > 0f) || float.IsInfinity(maxDistance)) maxDistance = 1000f;

        Ray ray = cam.ViewportPointToRay(new Vector3(0.5f, 0.5f, 0f));
        if (Physics.Raycast(ray, out RaycastHit hit, maxDistance, Mask, QueryTriggerInteraction.Ignore))
        {
            point = hit.point;
            return true;
        }
        return false;
    }
}
