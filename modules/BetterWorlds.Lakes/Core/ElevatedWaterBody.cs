using System;
using System.Collections.Generic;
using UnityEngine;

namespace BetterWorlds.Lakes.Core
{
    /// <summary>
    /// The "disc" lake (lakes.json <c>LakeBodies = "disc"</c>, and the automatic fallback when the zone's water template is missing): a round water mesh at the
    /// lake's level using the game's own water material, a round swim trigger, and a <see cref="WaterVolume"/> so characters, boats and floating items interact
    /// with it like with the sea. The basin lake of <see cref="BetterWorlds.Lakes.Water.LakeBodyBuilder"/> is the default; this one hangs at a fixed height whatever the ground.
    ///
    /// Two objects: the root carries the visible surface (on the built-in "Water" layer, as before), a child carries the swim trigger and the WaterVolume on the
    /// "WaterVolume" layer, the one vanilla's <c>Floating.GetLiquidLevel / GetWaterLevel</c> (and with them <c>Ship</c>) search with a physics overlap. Until this
    /// release the volume sat on the "Water" layer, so swimming worked but no boat or floating item ever found the water.
    ///
    /// What it is NOT: it does not clone the zone prefab's WaterVolume, has no WaterTrigger (no splash effects) and no ZNetView. It is a local object created on
    /// every machine from the same lakes.json, which is how all players see the same lake. Everything it creates (meshes, material instance, GameObjects) is
    /// destroyed by <see cref="Destroy"/>.
    /// </summary>
    public class ElevatedWaterBody
    {
        private const float TriggerAbove = 4f;       // the swim trigger reaches this far above the surface
        private const int Segments = 48;

        public readonly LakeDefinition Definition;
        public GameObject? RootObject { get; private set; }
        public WaterVolume? WaterVol { get; private set; }
        private GameObject? _swim;

        private MeshFilter? _meshFilter;
        private MeshRenderer? _renderer;
        private MeshCollider? _trigger;
        private Mesh? _surfaceMesh;
        private Mesh? _triggerMesh;
        private Material? _materialInstance;

        public ElevatedWaterBody(LakeDefinition def)
        {
            Definition = def;
        }

        public void Spawn()
        {
            if (RootObject != null) return;

            Material? source = LakeMaterials.GetWaterMaterialTemplate();
            if (source == null)
            {
                BetterWorlds.Director.Core.BetterWorldsDirector.Log?.LogWarning(
                    $"[BetterLakes] No water material is available yet, so lake '{Definition.Name}' was not created (it is retried when you reload the world).");
                return;
            }

            RootObject = new GameObject($"BetterWorlds_Lake_{Definition.Name}_{Definition.Id}");
            float level = Definition.CurrentLevel > 1f ? Definition.CurrentLevel : Definition.WaterLevel;
            Definition.CurrentLevel = level;
            RootObject.transform.position = new Vector3(Definition.Center.x, level, Definition.Center.z);

            // the visible surface stays on Valheim's "Water" layer (Unity built-in layer 4)
            RootObject.layer = BetterWorlds.Lakes.Water.WaterLayers.Surface;

            // Water surface
            _surfaceMesh = CreateLakeDiscMesh(Mathf.Max(5f, Definition.Radius), Segments, 8);
            _meshFilter = RootObject.AddComponent<MeshFilter>();
            _meshFilter.sharedMesh = _surfaceMesh;

            _renderer = RootObject.AddComponent<MeshRenderer>();
            _renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _renderer.receiveShadows = true;
            // Instantiate now so this lake owns exactly one material that Destroy() can free (WaterVolume uses .material every frame).
            _renderer.sharedMaterial = source;
            _materialInstance = _renderer.material;
            LakeMaterials.Configure(_materialInstance);

            // Round swim trigger (convex prism) and the WaterVolume on a child object of the "WaterVolume" layer: that layer is what Floating (boats, items) and the
            // swim triggers search. The collider must exist before WaterVolume so its Awake() caches it.
            _swim = new GameObject("Swim");
            _swim.transform.SetParent(RootObject.transform, false);
            _swim.layer = BetterWorlds.Lakes.Water.WaterLayers.Volume;
            _triggerMesh = CreateTriggerMesh(Definition.Radius, Mathf.Max(2f, Definition.BedDepth), Segments);
            _trigger = _swim.AddComponent<MeshCollider>();
            _trigger.convex = true;
            _trigger.isTrigger = true;
            _trigger.sharedMesh = _triggerMesh;

            WaterVol = _swim.AddComponent<WaterVolume>();
            WaterVol.m_waterSurface = _renderer;
            WaterVol.m_heightmap = null;
            WaterVol.m_forceDepth = ForceDepth(Definition.BedDepth);
            WaterVol.m_useGlobalWind = false;

            Definition.RuntimeInstance = RootObject;
        }

        private static float ForceDepth(float bedDepth) => Mathf.Clamp(bedDepth / 15f, 0.15f, 1.0f);

        public void RebuildGeometry()
        {
            if (RootObject == null) return;

            RootObject.transform.position = new Vector3(Definition.Center.x, Definition.CurrentLevel, Definition.Center.z);

            if (_meshFilter != null)
            {
                if (_surfaceMesh != null) UnityEngine.Object.Destroy(_surfaceMesh);
                _surfaceMesh = CreateLakeDiscMesh(Mathf.Max(5f, Definition.Radius), Segments, 8);
                _meshFilter.sharedMesh = _surfaceMesh;
            }

            if (_trigger != null)
            {
                if (_triggerMesh != null) UnityEngine.Object.Destroy(_triggerMesh);
                _triggerMesh = CreateTriggerMesh(Definition.Radius, Mathf.Max(2f, Definition.BedDepth), Segments);
                _trigger.sharedMesh = null;
                _trigger.sharedMesh = _triggerMesh;
            }

            if (WaterVol != null)
            {
                // WaterVolume reads its depth once (Start); without this a changed Bed Depth would keep the old shading. The members are private in the real game: AccessTools.
                WaterVol.m_forceDepth = ForceDepth(Definition.BedDepth);
                BetterWorlds.Lakes.Water.WaterAccess.Refresh(WaterVol);
            }
        }

        public void SetLevel(float newLevel)
        {
            Definition.CurrentLevel = newLevel;
            if (RootObject != null)
            {
                var p = RootObject.transform.position;
                p.y = newLevel;
                RootObject.transform.position = p;
            }
        }

        /// <summary>Destroys the GameObject and everything it owns (meshes, material instance).</summary>
        public void Destroy()
        {
            if (RootObject != null)
            {
                UnityEngine.Object.Destroy(RootObject);
                RootObject = null;
            }
            Definition.RuntimeInstance = null;
            if (_surfaceMesh != null) UnityEngine.Object.Destroy(_surfaceMesh);
            if (_triggerMesh != null) UnityEngine.Object.Destroy(_triggerMesh);
            if (_materialInstance != null) UnityEngine.Object.Destroy(_materialInstance);
            _surfaceMesh = null;
            _triggerMesh = null;
            _materialInstance = null;
            WaterVol = null;
            _swim = null;
            _renderer = null;
            _trigger = null;
            _meshFilter = null;
        }

        /// <summary>Flat disc (centre vertex + concentric rings) facing up; UVs span 0..1 over the bounding square as the water shader expects.</summary>
        private static Mesh CreateLakeDiscMesh(float radius, int angularSegments, int radialRings)
        {
            var mesh = new Mesh { name = "LakeWaterDisc" };
            var verts = new List<Vector3>();
            var normals = new List<Vector3>();
            var tangents = new List<Vector4>();
            var uvs = new List<Vector2>();
            var tris = new List<int>();

            verts.Add(Vector3.zero);
            normals.Add(Vector3.up);
            tangents.Add(new Vector4(1f, 0f, 0f, -1f));
            uvs.Add(new Vector2(0.5f, 0.5f));

            for (int r = 1; r <= radialRings; r++)
            {
                float ringRadius = radius * ((float)r / radialRings);
                for (int s = 0; s < angularSegments; s++)
                {
                    float angle = (float)s / angularSegments * Mathf.PI * 2f;
                    float x = Mathf.Cos(angle) * ringRadius;
                    float z = Mathf.Sin(angle) * ringRadius;
                    verts.Add(new Vector3(x, 0f, z));
                    normals.Add(Vector3.up);
                    tangents.Add(new Vector4(1f, 0f, 0f, -1f));
                    uvs.Add(new Vector2(0.5f + (x / radius) * 0.5f, 0.5f + (z / radius) * 0.5f));
                }
            }

            for (int s = 0; s < angularSegments; s++)
            {
                tris.Add(0);
                tris.Add(1 + ((s + 1) % angularSegments));
                tris.Add(1 + s);
            }

            for (int r = 1; r < radialRings; r++)
            {
                int inner = 1 + (r - 1) * angularSegments;
                int outer = 1 + r * angularSegments;
                for (int s = 0; s < angularSegments; s++)
                {
                    int ns = (s + 1) % angularSegments;
                    int i0 = inner + s, i1 = inner + ns, o0 = outer + s, o1 = outer + ns;
                    tris.Add(i0); tris.Add(o1); tris.Add(o0);
                    tris.Add(i0); tris.Add(i1); tris.Add(o1);
                }
            }

            mesh.SetVertices(verts);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Round prism for the swim trigger: radius R, from (bed depth + 2 m) below the surface to 4 m above it. Convex by construction.</summary>
        private static Mesh CreateTriggerMesh(float radius, float depth, int segments)
        {
            var mesh = new Mesh { name = "LakeSwimTrigger" };
            float top = TriggerAbove, bottom = -(depth + 2f);
            var verts = new Vector3[segments * 2 + 2];
            for (int s = 0; s < segments; s++)
            {
                float a = (float)s / segments * Mathf.PI * 2f;
                float x = Mathf.Cos(a) * radius, z = Mathf.Sin(a) * radius;
                verts[s] = new Vector3(x, top, z);
                verts[segments + s] = new Vector3(x, bottom, z);
            }
            verts[segments * 2] = new Vector3(0f, top, 0f);
            verts[segments * 2 + 1] = new Vector3(0f, bottom, 0f);

            var tris = new List<int>(segments * 12);
            for (int s = 0; s < segments; s++)
            {
                int n = (s + 1) % segments;
                // top cap
                tris.Add(segments * 2); tris.Add(n); tris.Add(s);
                // bottom cap
                tris.Add(segments * 2 + 1); tris.Add(segments + s); tris.Add(segments + n);
                // side
                tris.Add(s); tris.Add(n); tris.Add(segments + s);
                tris.Add(n); tris.Add(segments + n); tris.Add(segments + s);
            }
            mesh.vertices = verts;
            mesh.triangles = tris.ToArray();
            mesh.RecalculateBounds();
            mesh.RecalculateNormals();
            return mesh;
        }
    }

    /// <summary>Finds (once per world) the game's water material to copy, and configures copies for a lake.</summary>
    internal static class LakeMaterials
    {
        private static Material? template;

        /// <summary>Forgets the cached template (call on world unload: the material belongs to the world's scene).</summary>
        public static void Reset() => template = null;

        /// <summary>The game's zone water material: from the zone prefab if possible, else from a live WaterVolume, else any loaded Custom/Water material.</summary>
        public static Material? GetWaterMaterialTemplate()
        {
            if (template != null) return template;

            try
            {
                GameObject? zonePrefab = ZoneSystem.instance != null ? ZoneSystem.instance.m_zonePrefab : null;
                if (zonePrefab != null)
                {
                    foreach (WaterVolume wv in zonePrefab.GetComponentsInChildren<WaterVolume>(true))
                    {
                        if (wv != null && wv.m_waterSurface != null && wv.m_waterSurface.sharedMaterial != null)
                            return template = wv.m_waterSurface.sharedMaterial;
                    }
                }
            }
            catch (Exception)
            {
                // fall through to the other sources
            }

            if (WaterVolume.Instances != null)
            {
                for (int i = 0; i < WaterVolume.Instances.Count; i++)
                {
                    WaterVolume wv = WaterVolume.Instances[i];
                    if (wv != null && wv.m_waterSurface != null && wv.m_waterSurface.sharedMaterial != null)
                        return template = wv.m_waterSurface.sharedMaterial;
                }
            }

            Material[] all = Resources.FindObjectsOfTypeAll<Material>();
            for (int i = 0; i < all.Length; i++)
            {
                Material m = all[i];
                if (m != null && m.shader != null && m.shader.name == "Custom/Water" && m.name.IndexOf("lod", StringComparison.OrdinalIgnoreCase) < 0)
                    return template = m;
            }

            Shader? shader = Shader.Find("Custom/Water");
            if (shader != null) return template = new Material(shader);
            return null;
        }

        /// <summary>Per-lake tweaks of a copy of the zone water material.</summary>
        public static void Configure(Material material)
        {
            if (material.HasProperty("_IsLod")) material.SetFloat("_IsLod", 0f);
            if (material.HasProperty("_UseGlobalWind")) material.SetFloat("_UseGlobalWind", 0f);
            // The water shader sinks and fades water more than _WaterEdge (9100 m) from the world centre; a lake out there must stay up.
            if (material.HasProperty("_WaterEdge")) material.SetFloat("_WaterEdge", 1.0e7f);
        }
    }
}
