#nullable enable annotations

using System.Collections.Generic;
using UnityEngine;
using KSPClone.SimCore;
using KSPClone.Terrain;

namespace KSPClone.Server
{
    /// <summary>
    /// Server-authoritative ground collision: keeps MeshColliders alive for
    /// the max-depth terrain patches under every tracked observer (a physics
    /// bubble's vessels) below the activation altitude. Collision geometry is
    /// PatchMeshBuilder output — bitwise the render mesh, so what clients see
    /// is exactly what the server collides against.
    ///
    /// Patch GameObjects are anchored at (float)(patch.Center - renderOrigin)
    /// with patch-relative vertices: float-safe, and compatible with origin
    /// rebases (re-anchor on shift). Bake cost is bounded by patch size
    /// (~600 tris) and spread across frames.
    /// </summary>
    public sealed class TerrainColliderManager : MonoBehaviour
    {
        [SerializeField] private double activationAltitudeM = 12_000;
        [SerializeField] private double footprintRadiusM = 200;
        [SerializeField] private float selectIntervalSeconds = 0.25f;
        [SerializeField] private int bakesPerFrame = 2;

        private TerrainParams _params;
        private int _maxDepth;
        private System.Func<IEnumerable<Vector3d>>? _observersBodyLocal;
        private System.Func<Vector3d>? _renderOrigin;

        private readonly Dictionary<PatchId, GameObject> _live = new();
        private readonly Queue<PatchId> _bakeQueue = new();
        private readonly HashSet<PatchId> _wanted = new();
        private float _sinceSelect;

        public void Bind(TerrainParams p, System.Func<IEnumerable<Vector3d>> observersBodyLocal,
                         System.Func<Vector3d> renderOrigin)
        {
            _params = p;
            _maxDepth = LodSelector.MaxDepthFor(p);
            _observersBodyLocal = observersBodyLocal;
            _renderOrigin = renderOrigin;
        }

        /// <summary>Analytic ground query for gameplay systems (no mesh involved).</summary>
        public double AltitudeAboveGround(Vector3d bodyLocalPos)
            => TerrainCollision.AltitudeAboveGround(_params, bodyLocalPos);

        private void FixedUpdate()
        {
            if (_observersBodyLocal is null) return;
            _sinceSelect += Time.fixedDeltaTime;
            if (_sinceSelect >= selectIntervalSeconds) Reselect();

            for (int i = 0; i < bakesPerFrame && _bakeQueue.Count > 0; i++)
            {
                var id = _bakeQueue.Dequeue();
                if (_wanted.Contains(id) && !_live.ContainsKey(id)) Bake(id);
            }
        }

        private void Reselect()
        {
            _sinceSelect = 0f;
            _wanted.Clear();
            foreach (var pos in _observersBodyLocal!())
            {
                if (TerrainCollision.AltitudeAboveGround(_params, pos) > activationAltitudeM) continue;
                foreach (var id in TerrainCollision.SelectAround(_params, pos, footprintRadiusM, _maxDepth))
                    _wanted.Add(id);
            }

            var dead = new List<PatchId>();
            foreach (var kv in _live) if (!_wanted.Contains(kv.Key)) dead.Add(kv.Key);
            foreach (var id in dead) { Destroy(_live[id]); _live.Remove(id); }
            foreach (var id in _wanted) if (!_live.ContainsKey(id)) _bakeQueue.Enqueue(id);
        }

        private void Bake(PatchId id)
        {
            var patch = PatchMeshBuilder.Build(_params, id);
            var go = new GameObject($"Col_{id}") { layer = gameObject.layer };
            go.transform.SetParent(transform, false);
            var rel = patch.Center - _renderOrigin!();
            go.transform.localPosition = new Vector3((float)rel.X, (float)rel.Y, (float)rel.Z);

            var mesh = new Mesh { indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
            var verts = new Vector3[patch.VertexCount];
            for (int i = 0; i < patch.VertexCount; i++)
                verts[i] = new Vector3(patch.Vertices[i*3], patch.Vertices[i*3+1], patch.Vertices[i*3+2]);
            mesh.SetVertices(verts);
            mesh.SetTriangles(patch.Triangles, 0);

            var col = go.AddComponent<MeshCollider>();
            col.sharedMesh = mesh; // bake happens here, bounded by patch size
            _live[id] = go;
        }
    }
}
