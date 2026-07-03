#nullable enable annotations

using System.Collections.Generic;
using UnityEngine;
using KSPClone.SimCore;
using KSPClone.Terrain;

namespace KSPClone.Client
{
    /// <summary>
    /// Client wrapper over the engine-free terrain: every interval, runs
    /// LodSelector against the observer's body-local position, diffs the
    /// wanted patch set against live patches, and spawns/despawns meshes.
    /// Patch GameObjects sit at (float)(patch.Center - renderOrigin), with
    /// vertices already patch-relative — float-safe near the surface, and
    /// compatible with the floating-origin rebase (re-anchor on shift).
    /// Patch builds are spread across frames to avoid hitches.
    /// </summary>
    public sealed class PlanetTerrainRenderer : MonoBehaviour
    {
        [SerializeField] private float selectIntervalSeconds = 0.5f;
        [SerializeField] private int buildsPerFrame = 2;

        private TerrainParams _params;
        private int _maxDepth;
        private Material? _material;
        private System.Func<Vector3d>? _observerBodyLocal; // doubles from the sim side
        private System.Func<Vector3d>? _renderOrigin;      // body centre in render space

        private readonly Dictionary<PatchId, GameObject> _live = new();
        private readonly Queue<PatchId> _buildQueue = new();
        private readonly HashSet<PatchId> _wanted = new();
        private float _sinceSelect;

        public void Bind(TerrainParams p, System.Func<Vector3d> observerBodyLocal,
                         System.Func<Vector3d> renderOrigin, Material material)
        {
            _params = p;
            _maxDepth = LodSelector.MaxDepthFor(p);
            _observerBodyLocal = observerBodyLocal;
            _renderOrigin = renderOrigin;
            _material = material;
        }

        private void Update()
        {
            if (_observerBodyLocal is null) return;
            _sinceSelect += Time.deltaTime;
            if (_sinceSelect >= selectIntervalSeconds) Reselect();

            for (int i = 0; i < buildsPerFrame && _buildQueue.Count > 0; i++)
            {
                var id = _buildQueue.Dequeue();
                if (_wanted.Contains(id) && !_live.ContainsKey(id)) Spawn(id);
            }
        }

        private void Reselect()
        {
            _sinceSelect = 0f;
            var wanted = LodSelector.Select(_params, _observerBodyLocal!(), _maxDepth);
            _wanted.Clear();
            foreach (var id in wanted) _wanted.Add(id);

            var dead = new List<PatchId>();
            foreach (var kv in _live) if (!_wanted.Contains(kv.Key)) dead.Add(kv.Key);
            foreach (var id in dead) { Destroy(_live[id]); _live.Remove(id); }

            foreach (var id in wanted) if (!_live.ContainsKey(id)) _buildQueue.Enqueue(id);
        }

        private void Spawn(PatchId id)
        {
            var patch = PatchMeshBuilder.Build(_params, id);
            var go = new GameObject(id.ToString());
            go.transform.SetParent(transform, false);

            var origin = _renderOrigin!();
            var rel = patch.Center - origin;
            go.transform.localPosition = new Vector3((float)rel.X, (float)rel.Y, (float)rel.Z);

            var mesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            var verts = new Vector3[patch.VertexCount];
            var cols = new Color[patch.VertexCount];
            for (int i = 0; i < patch.VertexCount; i++)
            {
                verts[i] = new Vector3(patch.Vertices[i*3], patch.Vertices[i*3+1], patch.Vertices[i*3+2]);
                cols[i] = new Color(patch.Colors[i*3], patch.Colors[i*3+1], patch.Colors[i*3+2]);
            }
            mesh.SetVertices(verts);
            mesh.SetColors(cols);
            mesh.SetTriangles(patch.Triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();

            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = _material;
            _live[id] = go;
        }
    }
}
