using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace TA.MeshCloud
{
    public sealed partial class MeshCloudVolume
    {
        const int PaperGrid = 4;
        const int PaperWeightScale = 24 * PaperGrid * PaperGrid * PaperGrid;
        const int PaperBatchCapacity = 16384;
        static readonly Lazy<PaperLattice> paperLattice = new(() => new PaperLattice());
        PaperCloud paperCloud;
        static readonly VertexAttributeDescriptor[] PaperVertexLayout =
        {
            new(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
            new(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3)
        };

        void UpdatePaperCloud()
        {
            var settings = new PaperField(chunksAcross, verticalChunks, chunkSize, coverage, detail, lodLevels, wind);
            if (paperCloud == null || !paperCloud.Field.Equals(settings))
            {
                ReleasePaperCloud();
                var table = Resources.Load<TextAsset>("MeshCloud/TransvoxelCases");
                if (table == null || table.bytes.Length < 256 * 6 * sizeof(uint)) return;
                var cases = new uint[256 * 6];
                Buffer.BlockCopy(table.bytes, 0, cases, 0, cases.Length * sizeof(uint));
                paperCloud = new PaperCloud(settings, cases);
                if (materialOverride == null) defaultMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit"))
                    { hideFlags = HideFlags.HideAndDontSave };
#if UNITY_EDITOR
                UnityEditor.EditorApplication.update += RefreshPaperPreview;
#endif
            }

            PaperCloud cloud = paperCloud;
            bool moving = animate && Application.IsPlaying(gameObject);
            float time = moving ? Time.time : 0;
            bool published = false;
            if (cloud.Work?.IsCompleted == true)
            {
                if (cloud.Work.IsCompletedSuccessfully)
                {
                    PublishPaperCloud(cloud.Work.Result);
                    published = true;
                }
                else if (cloud.Work.IsFaulted)
                {
                    Debug.LogException(cloud.Work.Exception.GetBaseException(), this);
                    ReleasePaperCloud();
                    initializationFailed = true;
                    return;
                }
                cloud.Work = null;
            }
            if (cloud.Rendered != null && (moving || cloud.WasMoving))
                DeformPaperCloud(cloud, moving ? time : cloud.Rendered.Phase, published || !cloud.WasMoving || !moving);
            cloud.WasMoving = moving;
            if (cloud.Work != null) return;

            Camera camera = lodCamera != null ? lodCamera : Camera.main;
            PaperView? view = null;
            if (cloud.Rendered != null)
            {
                if (camera != null)
                {
                    Vector3 observer = transform.InverseTransformPoint(camera.transform.position);
                    float scale = camera.orthographic ? camera.orthographicSize / (chunkSize * 1.6875f) : 1;
                    view = new PaperView(settings, observer, scale, lodLevels);
                }
                bool sameView = Nullable.Equals(cloud.Rendered.View, view);
                float interval = 1f / Mathf.Max(1f, updatesPerSecond);
                if (sameView && (moving ? time < cloud.Rendered.Phase + interval : cloud.Rendered.Phase == 0)) return;
            }
            cloud.Work = Task.Run(() => cloud.Build(view, time), cloud.Cancel.Token);
        }

        readonly struct PaperView : IEquatable<PaperView>
        {
            readonly Vector3 observer;
            readonly float scale;
            readonly float[] thresholds;

            public PaperView(PaperField field, Vector3 observer, float scale, int levels)
            {
                this.observer = (Vector3)Vector3Int.RoundToInt(observer * (16f / field.ChunkSize) + field.HalfExtent);
                this.scale = Mathf.Round(scale * 100) / 100;
                thresholds = new float[(levels - 1) * 3 + 1];
                for (int i = 0; i < thresholds.Length; i++) thresholds[i] = 480 / Mathf.Pow(1.36f, i);
            }

            public bool Equals(PaperView other) => observer == other.observer && scale == other.scale;

            public bool NeedsSplit(DiamondLeaf leaf, bool keep)
            {
                int threshold = leaf.Depth + (keep ? 0 : 1);
                if (threshold >= thresholds.Length) return false;
                DiamondTet tet = leaf.Tet;
                Vector3 center = (Vector3)(tet.A + tet.B + tet.C + tet.D) * 0.25f;
                float r2 = 0;
                for (int i = 0; i < 4; i++) r2 = Math.Max(r2, ((Vector3)tet[i] - center).sqrMagnitude);
                float limit = thresholds[threshold] / Math.Max(0.01f, scale) * (DiamondRootSize / 16f) + MathF.Sqrt(r2);
                return ((observer * (DiamondRootSize / 16f)) - center).sqrMagnitude <= limit * limit;
            }
        }

#if UNITY_EDITOR
        void RefreshPaperPreview()
        {
            if (paperCloud?.Work?.IsCompleted != true || Application.IsPlaying(gameObject)) return;
            UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
            UnityEditor.SceneView.RepaintAll();
        }
#endif

        void PublishPaperCloud(PaperFrame frame)
        {
            PaperCloud cloud = paperCloud;
            for (int i = 0; i < frame.Batches.Length; i++)
            {
                if (ReferenceEquals(frame.Batches[i], cloud.Rendered?.Batches[i])) continue;
                List<Chunk> chunksForTile = cloud.Draws[i];
                PaperMesh[] batches = frame.Batches[i];
                for (int batch = 0; batch < batches.Length; batch++)
                {
                    if (batch == chunksForTile.Count)
                        chunksForTile.Add(CreateChunk(i % chunksAcross, i / chunksAcross));
                    Chunk draw = chunksForTile[batch];
                    if (draw.Mesh == null)
                    {
                        var mesh = new Mesh { name = "Scholz Cloud Batch", hideFlags = HideFlags.HideAndDontSave };
                        mesh.MarkDynamic();
                        mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
                        mesh.SetVertexBufferParams(PaperBatchCapacity, PaperVertexLayout);
                        mesh.SetIndexBufferParams(PaperBatchCapacity, IndexFormat.UInt16);
                        draw.Mesh = mesh;
                        draw.Filter.sharedMesh = mesh;
                    }
                    PaperMesh data = batches[batch];
                    const MeshUpdateFlags flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;
                    draw.Mesh.SetVertexBufferData(data.Vertices, 0, 0, data.Vertices.Length, 0, flags);
                    draw.Mesh.SetIndexBufferData(data.Indices, 0, 0, data.Indices.Length, flags);
                    draw.Mesh.SetSubMesh(0, new SubMeshDescriptor(0, data.Indices.Length)
                        { vertexCount = data.Vertices.Length, bounds = data.Bounds }, flags);
                    draw.Mesh.bounds = data.Bounds;
                    if (cloud.Motion != null)
                        SetPaperRestVertices(draw, data);
                    draw.Renderer.sharedMaterial = materialOverride != null ? materialOverride : defaultMaterial;
                    draw.Renderer.enabled = true;
                }
                for (int batch = batches.Length; batch < chunksForTile.Count; batch++)
                    chunksForTile[batch].Renderer.enabled = false;
            }
            cloud.Rendered = frame;
        }

        void DeformPaperCloud(PaperCloud cloud, float time, bool refresh)
        {
            if (cloud.Motion != null && cloud.Motion.CellsPerChunk != fineCells)
            {
                cloud.Motion.Dispose();
                cloud.Motion = null;
                cloud.MotionInitialized = false;
                refresh = true;
            }
            if (!cloud.MotionInitialized)
            {
                cloud.MotionInitialized = true;
                var source = Resources.Load<ComputeShader>("MeshCloud/CloudMesher");
                const GraphicsFormatUsage usage =
                    GraphicsFormatUsage.LoadStore | GraphicsFormatUsage.Sample | GraphicsFormatUsage.Linear;
                if (source == null || !SystemInfo.supportsComputeShaders || !SystemInfo.supports3DTextures ||
                    !SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat, usage)) return;
                cloud.Motion = new PaperMotion(source, chunksAcross, verticalChunks, fineCells);
                if (!cloud.Motion.Reference.IsCreated() || !cloud.Motion.Current.IsCreated())
                {
                    cloud.Motion.Dispose();
                    cloud.Motion = null;
                    return;
                }
                for (int i = 0; i < cloud.Draws.Length; i++)
                for (int j = 0; j < cloud.Rendered.Batches[i].Length; j++)
                    SetPaperRestVertices(cloud.Draws[i][j], cloud.Rendered.Batches[i][j]);
            }

            PaperMotion motion = cloud.Motion;
            if (motion == null || (!refresh && time < motion.NextTime)) return;
            motion.NextTime = time + 1f / 30f;
            ComputeShader shader = motion.Shader;
            shader.SetInts("_GridSize", motion.Current.width, motion.Current.height, motion.Current.volumeDepth);
            shader.SetInt("_ChunkSize", fineCells);
            shader.SetFloat("_Spacing", chunkSize / fineCells);
            shader.SetFloat("_Coverage", coverage);
            shader.SetFloat("_Detail", detail);
            shader.SetFloat("_PaperFilterRadius", cloud.Field.FinestRadius);
            shader.SetVector("_Wind", wind);
            if (motion.ReferencePhase != cloud.Rendered.Phase)
            {
                motion.ReferencePhase = cloud.Rendered.Phase;
                SamplePaperMotion(motion, motion.Reference, motion.ReferencePhase);
            }
            SamplePaperMotion(motion, motion.Current, time);
            shader.SetTexture(motion.DeformKernel, "_PaperReference", motion.Reference);
            shader.SetTexture(motion.DeformKernel, "_PaperCurrent", motion.Current);
            shader.SetFloat("_PaperTimeDelta", time - motion.ReferencePhase);
            for (int i = 0; i < cloud.Draws.Length; i++)
            for (int j = 0; j < cloud.Rendered.Batches[i].Length; j++)
            {
                Chunk draw = cloud.Draws[i][j];
                int count = cloud.Rendered.Batches[i][j].Vertices.Length;
                shader.SetInt("_PaperVertexCount", count);
                shader.SetBuffer(motion.DeformKernel, "_PaperRestVertices", draw.PaperRestVertices);
                shader.SetBuffer(motion.DeformKernel, "_Vertices", draw.Vertices);
                shader.Dispatch(motion.DeformKernel, Groups(count, 64), 1, 1);
            }
        }

        static void SamplePaperMotion(PaperMotion motion, RenderTexture texture, float time)
        {
            motion.Shader.SetFloat("_TimePhase", time);
            motion.Shader.SetTexture(motion.DensityKernel, "_Density", texture);
            motion.Shader.Dispatch(motion.DensityKernel, Groups(texture.width, 4), Groups(texture.height, 4),
                Groups(texture.volumeDepth, 4));
        }

        void SetPaperRestVertices(Chunk draw, PaperMesh data)
        {
            draw.PaperRestVertices ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, PaperBatchCapacity, 6 * sizeof(float));
            draw.PaperRestVertices.SetData(data.Vertices);
            draw.Vertices?.Dispose();
            draw.Vertices = draw.Mesh.GetVertexBuffer(0);
            Bounds bounds = data.Bounds;
            bounds.Expand(chunkSize * 0.5f);
            draw.Mesh.bounds = bounds;
        }

        sealed class PaperMotion
        {
            public readonly ComputeShader Shader;
            public readonly RenderTexture Reference, Current;
            public readonly int DensityKernel, DeformKernel, CellsPerChunk;
            public float ReferencePhase = float.NaN, NextTime;

            public PaperMotion(ComputeShader source, int across, int height, int cellsPerChunk)
            {
                CellsPerChunk = cellsPerChunk;
                Shader = Instantiate(source);
                Shader.hideFlags = HideFlags.HideAndDontSave;
                DensityKernel = Shader.FindKernel("SamplePaperCloud");
                DeformKernel = Shader.FindKernel("DeformPaperCloud");
                Reference = CreateField(across * cellsPerChunk + 1, height * cellsPerChunk + 1);
                Current = CreateField(across * cellsPerChunk + 1, height * cellsPerChunk + 1);
            }

            static RenderTexture CreateField(int horizontal, int vertical)
            {
                var texture = new RenderTexture(horizontal, vertical, 0, GraphicsFormat.R32_SFloat)
                {
                    dimension = TextureDimension.Tex3D,
                    volumeDepth = horizontal,
                    enableRandomWrite = true,
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave
                };
                texture.Create();
                return texture;
            }

            public void Dispose()
            {
                Reference.Release();
                Current.Release();
                DestroyOwned(Reference);
                DestroyOwned(Current);
                DestroyOwned(Shader);
            }
        }

        void ReleasePaperCloud()
        {
            if (paperCloud == null) return;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= RefreshPaperPreview;
#endif
            paperCloud.Cancel.Cancel();
            paperCloud.Cancel.Dispose();
            paperCloud.Motion?.Dispose();
            foreach (var tile in paperCloud.Draws)
                foreach (Chunk draw in tile)
                {
                    draw.Vertices?.Dispose();
                    draw.PaperRestVertices?.Dispose();
                    DestroyOwned(draw.Mesh);
                    DestroyOwned(draw.Object);
                }
            paperCloud = null;
            DestroyOwned(defaultMaterial);
            defaultMaterial = null;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct PaperVertex
        {
            public Vector3 Position;
            public Vector3 Normal;
        }

        sealed class PaperMesh
        {
            public readonly PaperVertex[] Vertices;
            public readonly ushort[] Indices;
            public readonly Bounds Bounds;

            public PaperMesh(PaperVertex[] vertices, ushort[] indices)
            {
                Vertices = vertices;
                Indices = indices;
                if (vertices.Length == 0) return;
                var bounds = new Bounds(vertices[0].Position, Vector3.zero);
                foreach (var vertex in vertices) bounds.Encapsulate(vertex.Position);
                Bounds = bounds;
            }
        }

        sealed class PaperFrame
        {
            public readonly PaperView? View;
            public readonly float Phase;
            public readonly PaperMesh[][] Batches;
            public PaperFrame(PaperView? view, float phase, PaperMesh[][] batches)
            {
                View = view;
                Phase = phase;
                Batches = batches;
            }
        }

        sealed class PaperCloud
        {
            public readonly PaperField Field;
            public readonly CancellationTokenSource Cancel = new();
            public readonly List<Chunk>[] Draws;
            public Task<PaperFrame> Work;
            public PaperFrame Rendered;
            public PaperMotion Motion;
            public bool MotionInitialized, WasMoving;
            readonly CancellationToken cancellation;
            readonly uint[] cases;
            readonly Dictionary<DiamondTet, PaperMesh>[] surfaces;
            readonly int[] targets;
            DiamondHierarchy hierarchy;
            DiamondFront front;
            PaperFrame generated;

            public PaperCloud(PaperField field, uint[] cases)
            {
                Field = field;
                this.cases = cases;
                cancellation = Cancel.Token;
                int count = field.Across * field.Across;
                targets = new int[count];
                surfaces = new Dictionary<DiamondTet, PaperMesh>[count];
                Draws = new List<Chunk>[count];
                for (int i = 0; i < count; i++)
                {
                    surfaces[i] = new Dictionary<DiamondTet, PaperMesh>();
                    Draws[i] = new List<Chunk>();
                }
            }

            public PaperFrame Build(PaperView? view, float phase)
            {
                DiamondFront next;
                if (front == null)
                {
                    var coarse = BuildDiamondFront(targets, Field.Across, Field.Height, false, cancellation);
                    hierarchy = new DiamondHierarchy(coarse, false);
                }
                bool changedView = generated == null || !Nullable.Equals(generated.View, view);
                bool changedDensity = generated == null || generated.Phase != phase;
                next = changedView ? hierarchy.Update(targets, cancellation, view) : front;
                PaperField field = Field.AtTime(phase);
                var batches = new PaperMesh[targets.Length][];
                var options = new ParallelOptions { CancellationToken = cancellation,
                    MaxDegreeOfParallelism = Math.Max(1, Math.Min(8, Environment.ProcessorCount - 1)) };
                Parallel.For(0, batches.Length, options, index =>
                {
                    List<DiamondTet> leaves = next.Leaves[index];
                    if (!changedDensity && front != null && ReferenceEquals(front.Leaves[index], leaves))
                    {
                        batches[index] = generated.Batches[index];
                        return;
                    }
                    var previous = surfaces[index];
                    var current = new Dictionary<DiamondTet, PaperMesh>(leaves.Count);
                    foreach (DiamondTet tet in leaves)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (changedDensity || !previous.TryGetValue(tet, out PaperMesh mesh))
                            mesh = ExtractPaperMesh(tet, field, cases);
                        current.Add(tet, mesh);
                    }
                    surfaces[index] = current;
                    batches[index] = PackPaperMeshes(leaves, current, hierarchy.PaperBufferFront(index, current));
                });
                front = next;
                return generated = new PaperFrame(view, phase, batches);
            }
        }

        static PaperMesh[] PackPaperMeshes(List<DiamondTet> leaves, Dictionary<DiamondTet, PaperMesh> surfaces,
            List<(int Start, int End)> groups)
        {
            var batches = new PaperMesh[groups.Count];
            var vertices = new List<PaperVertex>();
            var indices = new List<ushort>();
            for (int group = 0; group < groups.Count; group++)
            {
                var (start, end) = groups[group];
                for (int i = start; i < end; i++)
                {
                    PaperMesh cell = surfaces[leaves[i]];
                    int offset = vertices.Count;
                    vertices.AddRange(cell.Vertices);
                    foreach (ushort index in cell.Indices) indices.Add((ushort)(offset + index));
                }
                batches[group] = new PaperMesh(vertices.ToArray(), indices.ToArray());
                vertices.Clear();
                indices.Clear();
            }
            return batches;
        }

        sealed class PaperLattice
        {
            public readonly Vector4[] Weights;
            public readonly Vector2Int[] Edges;
            public readonly int[] CellCorners, CellEdges;

            static Vector3Int Corner(int bits) => new(bits & 1, (bits >> 1) & 1, bits >> 2);

            public PaperLattice()
            {
                var points = new List<Vector4>();
                var pointMap = new Dictionary<Vector4, int>();
                var edges = new List<Vector2Int>();
                var edgeMap = new Dictionary<Vector2Int, int>();
                var corners = new List<int>();
                var cellEdges = new List<int>();
                var order = new List<Vector3Int>();
                for (int z = 0; z < PaperGrid; z++)
                for (int y = 0; y < PaperGrid; y++)
                for (int x = 0; x < PaperGrid; x++)
                    order.Add(new Vector3Int(x, y, z));
                order.Sort((a, b) => HilbertIndex(a).CompareTo(HilbertIndex(b)));
                var ids = new int[8];
                for (int apex = 0; apex < 4; apex++)
                {
                    var hex = new Vector4[8];
                    for (int c = 0; c < 8; c++)
                    {
                        Vector4 weight = default;
                        weight[apex] = 1;
                        int count = 1;
                        for (int axis = 0; axis < 3; axis++)
                            if ((c & (1 << axis)) != 0)
                            {
                                weight[(apex + axis + 1) & 3] = 1;
                                count++;
                            }
                        hex[c] = weight * (24 / count);
                    }
                    foreach (Vector3Int cell in order)
                    {
                        for (int c = 0; c < 8; c++)
                        {
                            Vector3Int p = cell + Corner(c);
                            Vector4 barycentric = default;
                            for (int corner = 0; corner < 8; corner++)
                            {
                                Vector3Int bits = Corner(corner);
                                barycentric += hex[corner] * ((bits.x == 0 ? PaperGrid - p.x : p.x) *
                                    (bits.y == 0 ? PaperGrid - p.y : p.y) * (bits.z == 0 ? PaperGrid - p.z : p.z));
                            }
                            if (!pointMap.TryGetValue(barycentric, out ids[c]))
                            {
                                ids[c] = points.Count;
                                pointMap.Add(barycentric, ids[c]);
                                points.Add(barycentric);
                            }
                            corners.Add(ids[c]);
                        }
                        for (int a = 0; a < 8; a++)
                        for (int b = 0; b < 8; b++)
                        {
                            int axis = a ^ b;
                            if (axis != 1 && axis != 2 && axis != 4)
                            {
                                cellEdges.Add(-1);
                                continue;
                            }
                            var edge = new Vector2Int(Math.Min(ids[a], ids[b]), Math.Max(ids[a], ids[b]));
                            if (!edgeMap.TryGetValue(edge, out int id))
                            {
                                id = edges.Count;
                                edgeMap.Add(edge, id);
                                edges.Add(edge);
                            }
                            cellEdges.Add(id);
                        }
                    }
                }
                Weights = points.ToArray();
                Edges = edges.ToArray();
                CellCorners = corners.ToArray();
                CellEdges = cellEdges.ToArray();
            }

            static int HilbertIndex(Vector3Int p)
            {
                // Axes-to-transpose transform on a two-bit 3D Hilbert lattice.
                for (int axis = 0; axis < 3; axis++)
                {
                    if ((p[axis] & 2) != 0) p.x ^= 1;
                    else
                    {
                        int exchange = (p.x ^ p[axis]) & 1;
                        p.x ^= exchange;
                        p[axis] ^= exchange;
                    }
                }
                p.y ^= p.x;
                p.z ^= p.y;
                if ((p.z & 2) != 0) p = new Vector3Int(p.x ^ 1, p.y ^ 1, p.z ^ 1);
                int index = 0;
                for (int bit = 1; bit >= 0; bit--)
                for (int axis = 0; axis < 3; axis++)
                    index = (index << 1) | ((p[axis] >> bit) & 1);
                return index;
            }
        }

        static PaperMesh ExtractPaperMesh(DiamondTet tet, PaperField field, uint[] cases)
        {
            PaperLattice lattice = paperLattice.Value;
            var points = new Vector3[lattice.Weights.Length];
            var values = new float[points.Length];
            Span<float> lengths = stackalloc float[6];
            int edgeSlot = 0;
            for (int a = 0; a < 3; a++)
            for (int b = a + 1; b < 4; b++)
                lengths[edgeSlot++] = (tet[a] - tet[b]).magnitude * (16f / (DiamondRootSize * PaperGrid));
            int inside = 0;
            for (int i = 0; i < points.Length; i++)
            {
                Vector4 w = lattice.Weights[i];
                var point = new Vector3Int(
                    tet.A.x * (int)w.x + tet.B.x * (int)w.y + tet.C.x * (int)w.z + tet.D.x * (int)w.w,
                    tet.A.y * (int)w.x + tet.B.y * (int)w.y + tet.C.y * (int)w.z + tet.D.y * (int)w.w,
                    tet.A.z * (int)w.x + tet.B.z * (int)w.y + tet.C.z * (int)w.z + tet.D.z * (int)w.w);
                points[i] = (Vector3)point * (16f / (DiamondRootSize * PaperWeightScale)) - field.HalfExtent;
                // The normalized products in Eq. (5) reduce to shared-face weights when a coordinate is zero.
                double ab = w.x * w.y, ac = w.x * w.z, ad = w.x * w.w;
                double bc = w.y * w.z, bd = w.y * w.w, cd = w.z * w.w;
                double sum = ab + ac + ad + bc + bd + cd;
                float radius = sum == 0 ? field.FinestRadius : (float)(
                    (ab * lengths[0] + ac * lengths[1] + ad * lengths[2] + bc * lengths[3] + bd * lengths[4] + cd * lengths[5]) / sum);
                values[i] = field.Sample(points[i], radius);
                if (values[i] < 0) inside++;
            }
            if (inside == 0 || inside == points.Length)
                return emptyPaperMesh;

            var positions = new List<Vector3>();
            var boundary = new List<bool>();
            var edgeVertices = new ushort[lattice.Edges.Length];
            for (int i = 0; i < edgeVertices.Length; i++)
            {
                Vector2Int pair = lattice.Edges[i];
                int a = pair.x, b = pair.y;
                if ((values[a] < 0) == (values[b] < 0)) continue;
                Vector4 wa = lattice.Weights[a], wb = lattice.Weights[b];
                bool border = false;
                for (int axis = 0; axis < 4; axis++)
                    border |= wa[axis] == 0 && wb[axis] == 0;
                Vector3 p = points[a], q = points[b];
                if (p.x > q.x || (p.x == q.x && (p.y > q.y || (p.y == q.y && p.z > q.z))))
                    (a, b, p, q) = (b, a, q, p);
                edgeVertices[i] = (ushort)positions.Count;
                positions.Add(Vector3.LerpUnclamped(p, q, values[a] / (values[a] - values[b])));
                boundary.Add(border);
            }
            bool reverseTet = Vector3.Dot(Vector3.Cross(tet.B - tet.A, tet.C - tet.A), tet.D - tet.A) < 0;
            var triangles = new List<ushort>();
            for (int cell = 0; cell < lattice.CellCorners.Length / 8; cell++)
            {
                int apex = cell / (PaperGrid * PaperGrid * PaperGrid);
                bool reverse = reverseTet ^ ((apex & 1) != 0);
                int row = 0;
                for (int i = 0; i < 8; i++)
                    if (values[lattice.CellCorners[cell * 8 + i]] < 0) row |= 1 << i;
                row *= 6;
                for (int tri = 0; tri < cases[row]; tri++)
                {
                    uint packed = cases[row + tri + 1];
                    int offset = cell * 64;
                    ushort a = edgeVertices[lattice.CellEdges[offset + PackedPaperEdge(packed)]];
                    ushort b = edgeVertices[lattice.CellEdges[offset + PackedPaperEdge(packed >> 8)]];
                    ushort c = edgeVertices[lattice.CellEdges[offset + PackedPaperEdge(packed >> 16)]];
                    triangles.Add(a);
                    triangles.Add(reverse ? c : b);
                    triangles.Add(reverse ? b : c);
                }
            }
            SmoothPaperMesh(positions, boundary, triangles);
            SimplifyPaperMesh(positions, boundary, triangles);
            var vertices = new List<PaperVertex>();
            var remap = new int[positions.Count];
            Array.Fill(remap, -1);
            for (int i = 0; i < triangles.Count; i++)
            {
                int index = triangles[i];
                if (remap[index] == -1)
                {
                    Vector3 p = positions[index];
                    remap[index] = vertices.Count;
                    vertices.Add(new PaperVertex { Position = p * (field.ChunkSize / 16f), Normal = field.Normal(p) });
                }
                triangles[i] = (ushort)remap[index];
            }
            return new PaperMesh(vertices.ToArray(), triangles.ToArray());
        }

        static readonly PaperMesh emptyPaperMesh = new(Array.Empty<PaperVertex>(), Array.Empty<ushort>());
        static int PackedPaperEdge(uint edge) => (int)(((edge >> 4) & 7) * 8 + (edge & 7));

        static void SmoothPaperMesh(List<Vector3> positions, List<bool> boundary, List<ushort> triangles)
        {
            var adjacent = new HashSet<int>[positions.Count];
            for (int i = 0; i < triangles.Count; i += 3)
            for (int j = 0; j < 3; j++)
            {
                int v = triangles[i + j];
                if (boundary[v]) continue;
                var neighbors = adjacent[v] ??= new HashSet<int>();
                neighbors.Add(triangles[i + (j + 1) % 3]);
                neighbors.Add(triangles[i + (j + 2) % 3]);
            }
            Vector3[] original = positions.ToArray();
            for (int v = 0; v < adjacent.Length; v++)
            {
                if (adjacent[v] == null) continue;
                Vector3 average = default;
                foreach (int neighbor in adjacent[v]) average += original[neighbor];
                positions[v] = Vector3.LerpUnclamped(original[v], average / adjacent[v].Count, 0.25f);
            }
        }

        static void SimplifyPaperMesh(List<Vector3> points, List<bool> boundary, List<ushort> triangles)
        {
            // Multiple-choice QEM: compare a small deterministic set of interior edges
            // and collapse the cheapest admissible one onto an endpoint or its midpoint.
            int budget = triangles.Count / 48;
            var neighborsA = new HashSet<ushort>();
            var neighborsB = new HashSet<ushort>();
            var shared = new HashSet<ushort>();
            for (int attempt = 0; attempt < budget && triangles.Count > 3; attempt++)
            {
                ushort bestA = 0, bestB = 0;
                Vector3 bestPoint = default;
                float best = float.PositiveInfinity;
                int faces = triangles.Count / 3;
                for (int choice = 0; choice < 8; choice++)
                {
                    int baseIndex = (int)(((uint)attempt * 2654435761u + (uint)choice * 2246822519u) % (uint)faces) * 3;
                    ushort a = triangles[baseIndex + choice % 3], b = triangles[baseIndex + (choice + 1) % 3];
                    if (boundary[a] || boundary[b]) continue;
                    Vector3 pa = points[a], pb = points[b], pm = 0.5f * (pa + pb);
                    neighborsA.Clear();
                    neighborsB.Clear();
                    shared.Clear();
                    Vector3 errors = default;
                    for (int i = 0; i < triangles.Count; i += 3)
                    {
                        ushort x = triangles[i], y = triangles[i + 1], z = triangles[i + 2];
                        bool hasA = x == a || y == a || z == a;
                        bool hasB = x == b || y == b || z == b;
                        if (!hasA && !hasB) continue;
                        if (hasA) { neighborsA.Add(x); neighborsA.Add(y); neighborsA.Add(z); }
                        if (hasB) { neighborsB.Add(x); neighborsB.Add(y); neighborsB.Add(z); }
                        if (hasA && hasB) shared.Add(x != a && x != b ? x : y != a && y != b ? y : z);
                        Vector3 normal = Vector3.Cross(points[y] - points[x], points[z] - points[x]).normalized;
                        var distance = new Vector3(Vector3.Dot(normal, pa - points[x]),
                            Vector3.Dot(normal, pb - points[x]), Vector3.Dot(normal, pm - points[x]));
                        errors += Vector3.Scale(distance, distance);
                    }
                    neighborsA.IntersectWith(neighborsB);
                    neighborsA.Remove(a);
                    neighborsA.Remove(b);
                    if (shared.Count != 2 || !neighborsA.SetEquals(shared)) continue;
                    for (int option = 0; option < 3; option++)
                    {
                        if (errors[option] >= best) continue;
                        Vector3 candidate = option == 0 ? pa : option == 1 ? pb : pm;
                        if (!PaperCollapseKeepsFaces(points, triangles, a, b, candidate)) continue;
                        best = errors[option];
                        bestA = a;
                        bestB = b;
                        bestPoint = candidate;
                    }
                }
                if (float.IsPositiveInfinity(best)) continue;
                points[bestA] = bestPoint;
                int write = 0;
                for (int i = 0; i < triangles.Count; i += 3)
                {
                    ushort a = triangles[i] == bestB ? bestA : triangles[i];
                    ushort b = triangles[i + 1] == bestB ? bestA : triangles[i + 1];
                    ushort c = triangles[i + 2] == bestB ? bestA : triangles[i + 2];
                    if (a == b || b == c || c == a) continue;
                    triangles[write++] = a;
                    triangles[write++] = b;
                    triangles[write++] = c;
                }
                triangles.RemoveRange(write, triangles.Count - write);
            }
        }

        static bool PaperCollapseKeepsFaces(List<Vector3> points, List<ushort> triangles, ushort a, ushort b, Vector3 position)
        {
            for (int i = 0; i < triangles.Count; i += 3)
            {
                int x = triangles[i], y = triangles[i + 1], z = triangles[i + 2];
                bool moveX = x == a || x == b, moveY = y == a || y == b, moveZ = z == a || z == b;
                if ((moveX ? 1 : 0) + (moveY ? 1 : 0) + (moveZ ? 1 : 0) != 1) continue;
                Vector3 px = points[x], py = points[y], pz = points[z];
                Vector3 nx = moveX ? position : px, ny = moveY ? position : py, nz = moveZ ? position : pz;
                if (Vector3.Dot(Vector3.Cross(py - px, pz - px), Vector3.Cross(ny - nx, nz - nx)) <= 0) return false;
            }
            return true;
        }

        readonly struct PaperField : IEquatable<PaperField>
        {
            public readonly int Across, Height;
            public readonly float ChunkSize, FinestRadius;
            public readonly Vector3 HalfExtent;
            readonly float coverage, detail;
            readonly int levels;
            readonly Vector3 wind, displacement;

            public PaperField(int across, int height, float chunkSize, float coverage, float detail, int levels, Vector3 wind,
                float time = 0)
            {
                Across = across;
                Height = height;
                ChunkSize = chunkSize;
                this.coverage = coverage;
                this.detail = detail;
                this.levels = levels;
                this.wind = wind;
                displacement = wind * time;
                FinestRadius = 16f / (PaperGrid * (1 << (levels - 1)));
                HalfExtent = new Vector3(across, height, across) * 8f;
            }

            public bool Equals(PaperField other) => Across == other.Across && Height == other.Height &&
                ChunkSize == other.ChunkSize && coverage == other.coverage && detail == other.detail &&
                FinestRadius == other.FinestRadius && wind == other.wind;

            public PaperField AtTime(float time) => new(Across, Height, ChunkSize, coverage, detail, levels, wind, time);

            public Vector3 Normal(Vector3 p)
            {
                const float step = 0.1f;
                return new Vector3(
                    Sample(p + Vector3.right * step, FinestRadius) - Sample(p - Vector3.right * step, FinestRadius),
                    Sample(p + Vector3.up * step, FinestRadius) - Sample(p - Vector3.up * step, FinestRadius),
                    Sample(p + Vector3.forward * step, FinestRadius) - Sample(p - Vector3.forward * step, FinestRadius)).normalized;
            }

            public float Sample(Vector3 p, float radius)
            {
                // Use the original cloud deck at low frequencies and filter the three
                // additive detail bands with the Gaussian response in Eq. (3).
                float edgeX = HalfExtent.x - Math.Abs(p.x);
                float edgeY = HalfExtent.y - Math.Abs(p.y);
                float edgeZ = HalfExtent.z - Math.Abs(p.z);
                float closure = -Math.Min(edgeX - 1, Math.Min(edgeY - 0.4f, edgeZ - 1));
                float edge = Math.Min(edgeX, edgeZ);
                Vector3 q = p - displacement;
                Vector3 horizontal = new Vector3(q.x, q.z, 0);
                var distortion = new Vector3(Noise(horizontal * 0.043f + new Vector3(0, 0, 19)) - 0.5f,
                    Noise(horizontal * 0.043f + new Vector3(0, 0, 47)) - 0.5f, 0);
                Vector3 warped = horizontal + distortion * 19;
                float weather = 0.58f * Noise(warped * 0.049f + new Vector3(0, 0, 31)) +
                    0.29f * Noise(warped * 0.106f + new Vector3(0, 0, 107)) +
                    0.13f * Noise(warped * 0.23f + new Vector3(0, 0, 19));
                float column = (0.48f - weather) * 19;
                float bottom = -2.2f + (Noise(horizontal * 0.037f + new Vector3(0, 0, 15)) - 0.5f) * 1.6f;
                float top = 0.9f + 4.2f * Math.Clamp((weather - 0.43f) * 2.8f, 0, 1) +
                    (Noise(horizontal * 0.14f + new Vector3(0, 0, 7)) - 0.5f) * 1.7f;
                float slab = Math.Max(bottom - p.y, p.y - top);
                float blend = Math.Clamp(0.5f + 0.5f * (slab - column) / 2.3f, 0, 1);
                float cloud = column + (slab - column) * blend + 2.3f * blend * (1 - blend);
                float fade = Math.Clamp((edge - 1) / 9, 0, 1);
                cloud += (1 - fade * fade * (3 - 2 * fade)) * 9;
                Vector3 turbulence = p - displacement * 1.8f;
                cloud += detail * (Band(turbulence, radius, 0.29f, 0, 3) +
                    Band(turbulence, radius, 0.64f, 31, 1.25f) + Band(turbulence, radius, 1.26f, 73, 0.45f)) - coverage;
                return Math.Max(cloud, closure);
            }

            static float Band(Vector3 p, float radius, float frequency, float phase, float amplitude)
            {
                float fr = frequency * radius;
                return (Noise(p * frequency + Vector3.one * phase) - 0.5f) * amplitude * MathF.Exp(-fr * fr);
            }

            static float Noise(Vector3 p)
            {
                int x = (int)MathF.Floor(p.x), y = (int)MathF.Floor(p.y), z = (int)MathF.Floor(p.z);
                float u = Ease(p.x - x), v = Ease(p.y - y), w = Ease(p.z - z);
                float a = Mix(Hash(x, y, z), Hash(x + 1, y, z), u);
                float b = Mix(Hash(x, y + 1, z), Hash(x + 1, y + 1, z), u);
                float c = Mix(Hash(x, y, z + 1), Hash(x + 1, y, z + 1), u);
                float d = Mix(Hash(x, y + 1, z + 1), Hash(x + 1, y + 1, z + 1), u);
                return Mix(Mix(a, b, v), Mix(c, d, v), w);
            }

            static float Ease(float x) => x * x * (3 - 2 * x);
            static float Mix(float a, float b, float t) => a + (b - a) * t;

            static float Hash(int x, int y, int z)
            {
                unchecked
                {
                    uint hash = (uint)x * 1597334677u ^ (uint)y * 3812015801u ^ (uint)z * 2798796415u;
                    hash ^= hash >> 16;
                    hash *= 2246822519u;
                    return (hash >> 8) * (1f / 16777216);
                }
            }
        }
    }
}
