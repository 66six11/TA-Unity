using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEditor;
using UnityEngine;

namespace TA.MeshCloud
{
    static class MeshCloudValidation
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Vertex
        {
            public Vector3 Position;
            public Vector3 Normal;
            public float Transition;
        }

        [MenuItem("Tools/Mesh Cloud/Validate Transvoxel Seams")]
        public static void Run()
        {
            var host = new GameObject("Mesh Cloud Validation");
            var anchor = new GameObject("LOD Anchor");
            try
            {
                var cloud = host.AddComponent<MeshCloudVolume>();
                var settings = new SerializedObject(cloud);
                settings.FindProperty("lodAnchor").objectReferenceValue = anchor.transform;
                settings.FindProperty("animate").boolValue = false;
                settings.ApplyModifiedPropertiesWithoutUndo();

                settings.FindProperty("fineCells").intValue = 32;
                settings.ApplyModifiedPropertiesWithoutUndo();
                Verify(cloud, "center fine chunk", true);
                anchor.transform.position = new Vector3(-24, 0, -24);
                Verify(cloud, "corner fine chunk", true);

                settings.FindProperty("fineSpan").intValue = 2;
                settings.FindProperty("fineCells").intValue = 20;
                settings.FindProperty("coverage").floatValue = 0.35f;
                settings.ApplyModifiedPropertiesWithoutUndo();
                Verify(cloud, "shifted 2x2 fine region", true);

                settings.FindProperty("stitchLod").boolValue = false;
                settings.ApplyModifiedPropertiesWithoutUndo();
                Verify(cloud, "stitching disabled", false, true);

                settings.FindProperty("fineSpan").intValue = 0;
                settings.ApplyModifiedPropertiesWithoutUndo();
                Verify(cloud, "all coarse", false);
                settings.FindProperty("fineSpan").intValue = 3;
                settings.ApplyModifiedPropertiesWithoutUndo();
                Verify(cloud, "all fine", false);

                settings.FindProperty("shape").enumValueIndex = 1;
                settings.FindProperty("chunksAcross").intValue = 7;
                settings.FindProperty("chunkSize").floatValue = 32;
                settings.FindProperty("fineSpan").intValue = 2;
                settings.FindProperty("stitchLod").boolValue = true;
                settings.ApplyModifiedPropertiesWithoutUndo();
                anchor.transform.position = new Vector3(0, 0, -55);
                Verify(cloud, "wide cloud layer", true);

                anchor.transform.position = new Vector3(36, 0, 24);
                Verify(cloud, "wide cloud layer after LOD moves", true);
                VerifyOrthographic(cloud, settings, anchor.AddComponent<Camera>());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
                UnityEngine.Object.DestroyImmediate(anchor);
            }
        }

        static void VerifyOrthographic(MeshCloudVolume cloud, SerializedObject settings, Camera camera)
        {
            const int fineCells = 16;
            camera.orthographic = true;
            camera.orthographicSize = 75;
            camera.farClipPlane = 1500;
            camera.transform.rotation = Quaternion.Euler(35.26439f, 45, 0);
            camera.transform.position = -camera.transform.forward * 620;

            var target = new RenderTexture(1360, 820, 24);
            try
            {
                camera.targetTexture = target;
                settings.FindProperty("lodMode").enumValueIndex = 1;
                settings.FindProperty("lodCamera").objectReferenceValue = camera;
                settings.FindProperty("maxCoarseCellPixels").floatValue = 18;
                settings.FindProperty("chunksAcross").intValue = 13;
                settings.FindProperty("chunkSize").floatValue = 48;
                settings.FindProperty("fineCells").intValue = fineCells;
                settings.ApplyModifiedPropertiesWithoutUndo();

                const int fineVertices = fineCells * fineCells * fineCells * 5 * 3;
                HashSet<string> FineChunks()
                {
                    var names = new HashSet<string>();
                    foreach (var filter in cloud.GetComponentsInChildren<MeshFilter>())
                        if (filter.sharedMesh.vertexCount == fineVertices) names.Add(filter.name);
                    return names;
                }

                Verify(cloud, "isometric view", true);
                var initial = FineChunks();
                if (initial.Count == 0 || initial.Count == 13 * 13)
                    throw new InvalidOperationException("Expected a partial fine region in the isometric view.");

                camera.transform.position -= camera.transform.forward * 200;
                cloud.Rebuild();
                if (!initial.SetEquals(FineChunks()))
                    throw new InvalidOperationException("A camera dolly changed the orthographic LOD region.");

                camera.transform.position += camera.transform.right * 95;
                Verify(cloud, "panned isometric view", true);
                if (initial.SetEquals(FineChunks()))
                    throw new InvalidOperationException("A camera pan did not move the orthographic LOD region.");

                camera.orthographicSize = 200;
                Verify(cloud, "zoomed-out isometric view", false);
                if (FineChunks().Count != 0)
                    throw new InvalidOperationException("Zoomed-out projected cells should use coarse LOD.");
                Debug.Log($"MESH_CLOUD_ORTHOGRAPHIC {initial.Count} fine chunks; dolly invariant, pan changed region, zoom selected coarse");

                var photon = AssetDatabase.LoadAssetAtPath<Material>("Assets/MeshCloud/Photon Mesh Stratocumulus.mat");
                if (photon == null)
                    throw new InvalidOperationException("Expected the Photon mesh stratocumulus profile.");
                settings.FindProperty("shape").enumValueIndex = 2;
                settings.FindProperty("photonProfile").objectReferenceValue = photon;
                settings.FindProperty("photonIsoDensity").floatValue = 0.22f;
                settings.FindProperty("coverage").floatValue = -0.15f;
                settings.FindProperty("detail").floatValue = 0.63f;
                settings.ApplyModifiedPropertiesWithoutUndo();
                camera.orthographicSize = 81;
                camera.transform.position = new Vector3(5, 0, -22) - camera.transform.forward * 620;
                Verify(cloud, "Photon stratocumulus isometric view", true);
                camera.orthographicSize = 180;
                Verify(cloud, "Photon stratocumulus zoomed out", false);

                settings.FindProperty("shape").enumValueIndex = 3;
                settings.FindProperty("photonIsoDensity").floatValue = 0.10f;
                settings.FindProperty("lodLevels").intValue = 4;
                settings.FindProperty("chunksAcross").intValue = 15;
                settings.FindProperty("verticalChunks").intValue = 3;
                settings.ApplyModifiedPropertiesWithoutUndo();
                camera.orthographicSize = 33;
                camera.transform.position = -camera.transform.forward * 620;
                Verify(cloud, "Photon Congestus through four LOD levels", true,
                    minimumTop: 25, expectedTransitionLevels: 3);

                settings.FindProperty("weatherHumidity").floatValue = 0.95f;
                settings.ApplyModifiedPropertiesWithoutUndo();
                Verify(cloud, "Photon Congestus suppressed by low-cloud coverage", false, expectEmpty: true);
            }
            finally
            {
                camera.targetTexture = null;
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        static void Verify(MeshCloudVolume cloud, string label, bool seams, bool expectCracks = false,
            float minimumTop = float.NegativeInfinity,
            int expectedTransitionLevels = 0, bool expectEmpty = false)
        {
            cloud.Rebuild();
            var points = new Dictionary<Vector3Int, int>();
            var edges = new Dictionary<(int, int), (int count, int winding)>();
            var transitionCapacities = new HashSet<int>();
            float top = float.NegativeInfinity;
            int triangles = 0;
            int transitionTriangles = 0;
            float facing = 0;

            int Point(Vector3 p)
            {
                if (!float.IsFinite(p.x) || !float.IsFinite(p.y) || !float.IsFinite(p.z))
                    throw new InvalidOperationException($"{label}: non-finite mesh position");
                top = Mathf.Max(top, p.y);
                var key = Vector3Int.RoundToInt(p * 20000);
                if (!points.TryGetValue(key, out int index)) points.Add(key, index = points.Count);
                return index;
            }

            void Edge(int a, int b)
            {
                var key = a < b ? (a, b) : (b, a);
                edges.TryGetValue(key, out var edge);
                edges[key] = (edge.count + 1, edge.winding + (a < b ? 1 : -1));
            }

            foreach (var filter in cloud.GetComponentsInChildren<MeshFilter>())
            {
                using var vb = filter.sharedMesh.GetVertexBuffer(0);
                using var ib = filter.sharedMesh.GetIndexBuffer();
                var vertices = new Vertex[vb.count];
                var indices = new int[ib.count];
                vb.GetData(vertices);
                ib.GetData(indices);
                for (int i = 0; i < indices.Length; i += 3)
                {
                    if (indices[i] == indices[i + 1]) continue;
                    var a = vertices[indices[i]];
                    var b = vertices[indices[i + 1]];
                    var c = vertices[indices[i + 2]];
                    int ia = Point(a.Position), ibx = Point(b.Position), ic = Point(c.Position);
                    if (ia == ibx || ibx == ic || ic == ia) continue;
                    Edge(ia, ibx);
                    Edge(ibx, ic);
                    Edge(ic, ia);
                    triangles++;
                    if (a.Transition > 0.5f)
                    {
                        transitionTriangles++;
                        transitionCapacities.Add(vb.count);
                    }
                    else facing += Vector3.Dot(Vector3.Cross(b.Position - a.Position, c.Position - a.Position), a.Normal + b.Normal + c.Normal);
                }
            }

            int open = 0, inconsistent = 0;
            foreach (var edge in edges.Values)
            {
                if (edge.count != 2) open++;
                else if (edge.winding != 0) inconsistent++;
            }

            Debug.Log($"MESH_CLOUD {label}: {triangles} triangles, {transitionTriangles} transition, {open} unmatched edges, {inconsistent} winding errors, facing {facing:F1}, top {top:F1}, transition levels {transitionCapacities.Count}");
            bool invalidSurface = triangles == 0 || facing <= 0 || seams != (transitionTriangles > 0) ||
                expectCracks != (open > 0) || inconsistent != 0 || top < minimumTop ||
                (expectedTransitionLevels > 0 && transitionCapacities.Count != expectedTransitionLevels);
            if (expectEmpty ? triangles != 0 : invalidSurface)
                throw new InvalidOperationException($"Mesh Cloud topology check failed for {label}.");
        }
    }
}
