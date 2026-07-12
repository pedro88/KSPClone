#nullable enable annotations

using System.Collections.Generic;
using UnityEngine;
using KSPClone.Construction;

namespace KSPClone.Client
{
    /// <summary>
    /// Client-side wrapper over <see cref="PartMeshBuilder"/>: turns the pure
    /// mesh data into cached UnityEngine.Mesh instances, one per part type.
    /// Replaces the primitive shapes in the VAB preview — colours still come
    /// from <see cref="PartVisuals.Color"/>. Meshes are built at real content
    /// scale (metres), so callers must NOT apply the primitive scale hack.
    /// </summary>
    public static class ProceduralPartVisuals
    {
        private static readonly Dictionary<PartTypeId, Mesh> Cache = new();

        public static Mesh MeshFor(PartType type)
        {
            if (Cache.TryGetValue(type.Id, out var cached)) return cached;

            var data = PartMeshBuilder.Build(type);
            var verts = new Vector3[data.VertexCount];
            for (int i = 0; i < verts.Length; i++)
                verts[i] = new Vector3(data.Vertices[i*3], data.Vertices[i*3+1], data.Vertices[i*3+2]);

            var mesh = new Mesh { name = $"part_{type.Id.Value}" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(data.Triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            Cache[type.Id] = mesh;
            return mesh;
        }

        private static Material? _baseMaterial;
        private static Material BaseMaterial
        {
            get
            {
                if (_baseMaterial != null) return _baseMaterial;
                var m = new Material(Shader.Find("Standard"));
                // Metal-panel look: moderately reflective, fairly smooth. Per-part
                // tint still comes from Renderer.material.color (an instanced copy),
                // so metallic/smoothness set here are shared across every part.
                m.SetFloat("_Metallic", 0.65f);
                m.SetFloat("_Glossiness", 0.45f);
                return _baseMaterial = m;
            }
        }

        /// <summary>Builds a ready-to-parent preview GameObject for a part.</summary>
        public static GameObject CreatePartObject(PartType type)
        {
            var go = new GameObject($"VabPart_{type.Id.Value}");
            go.AddComponent<MeshFilter>().sharedMesh = MeshFor(type);
            go.AddComponent<MeshRenderer>().material = BaseMaterial;
            // Box collider sized to the part for picking — cheaper than MeshCollider.
            var col = go.AddComponent<BoxCollider>();
            col.size = new Vector3((float)(type.RadiusM * 2), (float)type.HeightM, (float)(type.RadiusM * 2));
            return go;
        }
    }
}
