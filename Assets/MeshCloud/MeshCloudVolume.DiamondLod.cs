using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace TA.MeshCloud
{
    public sealed partial class MeshCloudVolume
    {
        // Dyadic coordinates keep split points and shared faces identical across roots.
        const int DiamondRootSize = 512;
        const int HexesPerTet = 4 * 2 * 2 * 2;
        const int DiamondTetStride = 12 * sizeof(int);

        [StructLayout(LayoutKind.Sequential)]
        readonly struct DiamondTet : IEquatable<DiamondTet>
        {
            public readonly Vector3Int A, B, C, D;

            public DiamondTet(Vector3Int a, Vector3Int b, Vector3Int c, Vector3Int d)
            {
                A = a;
                B = b;
                C = c;
                D = d;
            }

            public Vector3Int this[int i] => i switch { 0 => A, 1 => B, 2 => C, _ => D };

            public bool Equals(DiamondTet other) => A == other.A && B == other.B && C == other.C && D == other.D;
            public override bool Equals(object other) => other is DiamondTet tet && Equals(tet);
            public override int GetHashCode() => HashCode.Combine(A, B, C, D);
        }

        readonly struct DiamondEdge : IEquatable<DiamondEdge>, IComparable<DiamondEdge>
        {
            public readonly Vector3Int A, B;
            readonly int lengthSquared;

            public DiamondEdge(Vector3Int a, Vector3Int b)
            {
                if (ComparePoint(a, b) > 0) (a, b) = (b, a);
                A = a;
                B = b;
                lengthSquared = (a - b).sqrMagnitude;
            }

            static int ComparePoint(Vector3Int a, Vector3Int b)
            {
                int x = a.x.CompareTo(b.x);
                if (x != 0) return x;
                int y = a.y.CompareTo(b.y);
                return y != 0 ? y : a.z.CompareTo(b.z);
            }

            public int CompareTo(DiamondEdge other)
            {
                int length = lengthSquared.CompareTo(other.lengthSquared);
                if (length != 0) return length;
                int a = ComparePoint(A, other.A);
                return a != 0 ? a : ComparePoint(B, other.B);
            }

            public bool Equals(DiamondEdge other) => A == other.A && B == other.B;
            public override bool Equals(object other) => other is DiamondEdge edge && Equals(edge);
            public override int GetHashCode() => HashCode.Combine(A, B);
        }

        readonly struct DiamondLeaf
        {
            public readonly DiamondTet Tet;
            public readonly DiamondEdge Longest;
            public readonly int ChunkIndex, Depth;

            public DiamondLeaf(DiamondTet tet, int chunkIndex, int depth)
            {
                Tet = tet;
                ChunkIndex = chunkIndex;
                Depth = depth;
                Longest = new DiamondEdge(tet.A, tet.B);
                for (int a = 0; a < 3; a++)
                for (int b = a + 1; b < 4; b++)
                {
                    var edge = new DiamondEdge(tet[a], tet[b]);
                    if (edge.CompareTo(Longest) > 0) Longest = edge;
                }
            }
        }

        static readonly Vector3Int[] DiamondAxes = { Vector3Int.right, Vector3Int.up, Vector3Int.forward };
        static readonly int[] DiamondAxisOrder = { 0, 1, 0, 2, 1, 0, 1, 2, 2, 0, 2, 1 };
        List<DiamondTet>[] diamondLeaves;
        int[][] diamondEdgeIndices;
        List<Vector3Int>[] diamondEdgePoints;
        int[] diamondTargets, desiredDiamondTargets;
        DiamondFront coarseDiamondFront, recentDiamondFront;
        DiamondHierarchy diamondHierarchy;
        Task<DiamondFront> diamondBuild;
        CancellationTokenSource diamondCancellation;
        int diamondKernel, diamondTetrahedralKernel, diamondVertexKernel;
        const long MaxCachedDiamondTopologyBytes = 64L * 1024 * 1024;
        readonly Dictionary<List<DiamondTet>, DiamondTopologyBuffers> diamondTopologyCache = new();
        long cachedDiamondTopologyBytes;
        DiamondFront stagingDiamondFront;
        DiamondTopologyBuffers[] stagedDiamondTopology;
        int stagedDiamondChunks;

        struct DiamondTopologyBuffers
        {
            public GraphicsBuffer Leaves, Edges, Points;
            public long ByteCount => (long)Leaves.count * Leaves.stride + (long)Edges.count * Edges.stride +
                (long)Points.count * Points.stride;

            public void Dispose()
            {
                Leaves?.Dispose();
                Edges?.Dispose();
                Points?.Dispose();
            }
        }

        DiamondTopologyBuffers GetDiamondTopology(DiamondFront front, int index)
        {
            List<DiamondTet> leaves = front.Leaves[index];
            if (diamondTopologyCache.Remove(leaves, out DiamondTopologyBuffers topology))
                cachedDiamondTopologyBytes -= topology.ByteCount;
            else
            {
                try
                {
                    topology.Leaves = CreateDiamondTopologyBuffer(leaves, DiamondTetStride);
                    topology.Edges = CreateDiamondTopologyBuffer(front.EdgeIndices[index], sizeof(int));
                    topology.Points = CreateDiamondTopologyBuffer(front.EdgePoints[index], 3 * sizeof(int));
                }
                catch
                {
                    topology.Dispose();
                    throw;
                }
            }
            return topology;
        }

        void BindDiamondTopology(Chunk chunk, int index)
        {
            DiamondTopologyBuffers topology = stagedDiamondTopology[index];
            stagedDiamondTopology[index] = default;
            chunk.DiamondLeaves = topology.Leaves;
            chunk.DiamondEdges = topology.Edges;
            chunk.DiamondEdgePoints = topology.Points;
        }

        void StageDiamondFront(DiamondFront front, bool immediate = false)
        {
            if (!ReferenceEquals(stagingDiamondFront, front))
            {
                ReleaseStagedDiamondTopology();
                stagingDiamondFront = front;
                stagedDiamondTopology = new DiamondTopologyBuffers[front.Leaves.Length];
            }

            // Leave the old conforming front visible until every changed chunk is ready.
            const int bytesPerUpdate = 4 * 1024 * 1024;
            const int uploadsPerUpdate = 16;
            long uploadedBytes = 0;
            int uploads = 0;
            while (stagedDiamondChunks < front.Leaves.Length)
            {
                int index = stagedDiamondChunks;
                List<DiamondTet> leaves = front.Leaves[index];
                if (chunks[index] == null || chunks[index].Step != 1 ||
                    !SameLeaves(chunks[index].UploadedDiamondLeaves, leaves))
                {
                    bool cached = diamondTopologyCache.ContainsKey(leaves);
                    if (!immediate && !cached && (uploadedBytes >= bytesPerUpdate || uploads >= uploadsPerUpdate))
                        break;
                    var topology = GetDiamondTopology(front, index);
                    stagedDiamondTopology[index] = topology;
                    if (!cached)
                    {
                        uploadedBytes += topology.ByteCount;
                        uploads++;
                    }
                }
                stagedDiamondChunks++;
            }
            if (stagedDiamondChunks == front.Leaves.Length)
                ApplyDiamondFront(front);
#if UNITY_EDITOR
            else if (!Application.IsPlaying(gameObject))
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
#endif
        }

        void ReleaseStagedDiamondTopology()
        {
            if (stagedDiamondTopology != null)
                foreach (DiamondTopologyBuffers topology in stagedDiamondTopology) topology.Dispose();
            stagedDiamondTopology = null;
            stagingDiamondFront = null;
            stagedDiamondChunks = 0;
        }

        void CacheDiamondTopology(Chunk chunk)
        {
            if (chunk.DiamondEdges == null) return;
            var topology = new DiamondTopologyBuffers
            {
                Leaves = chunk.DiamondLeaves,
                Edges = chunk.DiamondEdges,
                Points = chunk.DiamondEdgePoints
            };
            long bytes = topology.ByteCount;
            while (diamondTopologyCache.Count > 0 && cachedDiamondTopologyBytes + bytes > MaxCachedDiamondTopologyBytes)
            {
                using var entries = diamondTopologyCache.GetEnumerator();
                entries.MoveNext();
                var entry = entries.Current;
                diamondTopologyCache.Remove(entry.Key);
                cachedDiamondTopologyBytes -= entry.Value.ByteCount;
                entry.Value.Dispose();
            }
            if (bytes <= MaxCachedDiamondTopologyBytes)
            {
                diamondTopologyCache.Add(chunk.UploadedDiamondLeaves, topology);
                cachedDiamondTopologyBytes += bytes;
            }
            else topology.Dispose();
            chunk.DiamondLeaves = chunk.DiamondEdges = chunk.DiamondEdgePoints = null;
            chunk.UploadedDiamondLeaves = null;
        }

        sealed class DiamondFront
        {
            public readonly int[] Targets;
            public readonly List<DiamondTet>[] Leaves;
            public int[][] EdgeIndices;
            public List<Vector3Int>[] EdgePoints;

            public DiamondFront(int[] targets)
            {
                Targets = targets;
                Leaves = new List<DiamondTet>[targets.Length];
                for (int i = 0; i < Leaves.Length; i++) Leaves[i] = new List<DiamondTet>();
            }
        }

        // Owned by one worker at a time. Published fronts contain independent lists
        // and can be rendered while the worker edits the hierarchy.
        sealed class DiamondHierarchy
        {
            const int EdgesPerTet = 6;

            struct Node
            {
                public DiamondLeaf Leaf;
                public int FirstChild;
                public DiamondSplit ParentSplit;

                public Node(DiamondLeaf leaf, DiamondSplit parentSplit = null)
                {
                    Leaf = leaf;
                    FirstChild = -1;
                    ParentSplit = parentSplit;
                }
            }

            sealed class DiamondSplit
            {
                public readonly int[] Parents;
                public int RefinedChildren;
                public bool Active = true;
                public bool Queued;

                public DiamondSplit(int[] parents) => Parents = parents;
            }

            readonly List<Node> nodes = new();
            readonly List<DiamondSplit> paperSplits = new();
            readonly HashSet<DiamondSplit>[] splitsByChunk;
            readonly Queue<DiamondSplit> mergeCandidates = new();
            readonly Stack<int> freePairs = new();
            readonly Dictionary<DiamondEdge, int> incident = new();
            readonly List<int> pending = new();
            readonly int[] roots;
            readonly bool[] changed;
            readonly bool indexEdges;
            int[] nextIncident = new int[1024];
            DiamondFront previous;

            public DiamondHierarchy(DiamondFront coarse, bool indexEdges = true)
            {
                previous = coarse;
                this.indexEdges = indexEdges;
                roots = new int[coarse.Leaves.Length + 1];
                changed = new bool[coarse.Leaves.Length];
                if (indexEdges)
                {
                    splitsByChunk = new HashSet<DiamondSplit>[changed.Length];
                    for (int chunk = 0; chunk < changed.Length; chunk++)
                        splitsByChunk[chunk] = new HashSet<DiamondSplit>();
                }
            }

            public DiamondFront Update(int[] targets, CancellationToken cancellation, PaperView? view = null)
            {
                if (nodes.Count == 0)
                {
                    for (int chunk = 0; chunk < changed.Length; chunk++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        roots[chunk] = nodes.Count;
                        foreach (DiamondTet tet in previous.Leaves[chunk])
                        {
                            int index = nodes.Count;
                            nodes.Add(new Node(new DiamondLeaf(tet, chunk, 0)));
                            Link(index);
                        }
                    }
                    roots[changed.Length] = nodes.Count;
                }

                Array.Clear(changed, 0, changed.Length);
                pending.Clear();
                Coarsen(targets, view, cancellation);

                for (int chunk = 0; chunk < changed.Length; chunk++)
                {
                    if (!view.HasValue && !changed[chunk] && targets[chunk] <= previous.Targets[chunk]) continue;
                    for (int root = roots[chunk]; root < roots[chunk + 1]; root++)
                        QueueRefinement(root, targets[chunk], view);
                }
                for (int i = 0; i < pending.Count; i++)
                {
                    if ((i & 255) == 0) cancellation.ThrowIfCancellationRequested();
                    Node node = nodes[pending[i]];
                    if (node.FirstChild < 0) SplitDiamond(node.Leaf.Longest, targets, view);
                }

                var result = new DiamondFront(targets);
                for (int chunk = 0; chunk < changed.Length; chunk++)
                {
                    if (changed[chunk])
                    {
                        for (int root = roots[chunk]; root < roots[chunk + 1]; root++)
                            CollectLeaves(root, result.Leaves[chunk]);
                        if (SameLeaves(previous.Leaves[chunk], result.Leaves[chunk]))
                            result.Leaves[chunk] = previous.Leaves[chunk];
                    }
                    else
                        result.Leaves[chunk] = previous.Leaves[chunk];
                }
                if (indexEdges) IndexDiamondEdges(result, previous, cancellation);
                return previous = result;
            }

            void Coarsen(int[] targets, PaperView? view, CancellationToken cancellation)
            {
                if (view.HasValue)
                {
                    // The paper evaluates the observer against individual tetrahedra.
                    for (int i = paperSplits.Count - 1; i >= 0; i--)
                    {
                        if ((i & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                        DiamondSplit split = paperSplits[i];
                        if (CanMerge(split, targets, view)) Merge(split);
                    }
                    paperSplits.RemoveAll(split => !split.Active);
                    return;
                }
                if (splitsByChunk == null) return;

                for (int chunk = 0; chunk < changed.Length; chunk++)
                {
                    if (targets[chunk] >= previous.Targets[chunk]) continue;
                    foreach (DiamondSplit split in splitsByChunk[chunk]) QueueMerge(split);
                }
                int visited = 0;
                while (mergeCandidates.TryDequeue(out DiamondSplit candidate))
                {
                    if ((visited++ & 1023) == 0) cancellation.ThrowIfCancellationRequested();
                    candidate.Queued = false;
                    if (!CanMerge(candidate, targets, null)) continue;
                    Merge(candidate);
                    // A formerly blocked parent can become mergeable, even across a chunk boundary.
                    foreach (int parent in candidate.Parents) QueueMerge(nodes[parent].ParentSplit);
                }
            }

            void QueueMerge(DiamondSplit split)
            {
                if (split == null || !split.Active || split.Queued || split.RefinedChildren != 0) return;
                split.Queued = true;
                mergeCandidates.Enqueue(split);
            }

            bool CanMerge(DiamondSplit split, int[] targets, PaperView? view)
            {
                if (split.RefinedChildren != 0) return false;
                foreach (int parent in split.Parents)
                {
                    Node node = nodes[parent];
                    if (view?.NeedsSplit(node.Leaf, true) ?? node.Leaf.Depth < targets[node.Leaf.ChunkIndex]) return false;
                }
                return true;
            }

            void Merge(DiamondSplit split)
            {
                foreach (int parent in split.Parents)
                {
                    Node node = nodes[parent];
                    int child = node.FirstChild;
                    Unlink(child);
                    Unlink(child + 1);
                    nodes[child] = nodes[child + 1] = default;
                    freePairs.Push(child);
                    node.FirstChild = -1;
                    nodes[parent] = node;
                    if (node.ParentSplit != null) node.ParentSplit.RefinedChildren--;
                    Link(parent);
                    changed[node.Leaf.ChunkIndex] = true;
                    splitsByChunk?[node.Leaf.ChunkIndex].Remove(split);
                }
                split.Active = false;
            }

            void QueueRefinement(int index, int target, PaperView? view)
            {
                Node node = nodes[index];
                if (!(view?.NeedsSplit(node.Leaf, false) ?? node.Leaf.Depth < target)) return;
                if (node.FirstChild < 0) pending.Add(index);
                else
                {
                    QueueRefinement(node.FirstChild, target, view);
                    QueueRefinement(node.FirstChild + 1, target, view);
                }
            }

            void CollectLeaves(int index, List<DiamondTet> leaves)
            {
                Node node = nodes[index];
                if (node.FirstChild < 0) leaves.Add(node.Leaf.Tet);
                else
                {
                    CollectLeaves(node.FirstChild, leaves);
                    CollectLeaves(node.FirstChild + 1, leaves);
                }
            }

            void SplitDiamond(DiamondEdge edge, int[] targets, PaperView? view)
            {
                // Dependency edges strictly precede this one in the longest-edge order.
                // Following adjacency visits only tetrahedra that actually meet the edge.
                while (incident.TryGetValue(edge, out int first))
                {
                    DiamondEdge blocker = edge;
                    int count = 0;
                    for (int link = first; link != 0; link = nextIncident[link - 1])
                    {
                        DiamondEdge longest = nodes[(link - 1) / EdgesPerTet].Leaf.Longest;
                        if (longest.CompareTo(blocker) > 0) blocker = longest;
                        count++;
                    }
                    if (!blocker.Equals(edge))
                    {
                        SplitDiamond(blocker, targets, view);
                        continue;
                    }

                    var parents = new int[count];
                    int index = 0;
                    for (int link = first; link != 0; link = nextIncident[link - 1])
                        parents[index++] = (link - 1) / EdgesPerTet;
                    var split = new DiamondSplit(parents);
                    foreach (int parent in parents)
                    {
                        Node node = nodes[parent];
                        Unlink(parent);
                        SplitLeaf(node.Leaf, out DiamondLeaf left, out DiamondLeaf right);
                        if (!freePairs.TryPop(out int child))
                        {
                            child = nodes.Count;
                            nodes.Add(default);
                            nodes.Add(default);
                        }
                        nodes[child] = new Node(left, split);
                        nodes[child + 1] = new Node(right, split);
                        node.FirstChild = child;
                        nodes[parent] = node;
                        if (node.ParentSplit != null) node.ParentSplit.RefinedChildren++;
                        Link(child);
                        Link(child + 1);
                        QueueRefinement(child, targets[left.ChunkIndex], view);
                        QueueRefinement(child + 1, targets[right.ChunkIndex], view);
                        changed[node.Leaf.ChunkIndex] = true;
                        splitsByChunk?[node.Leaf.ChunkIndex].Add(split);
                    }
                    if (splitsByChunk == null) paperSplits.Add(split);
                    return;
                }
            }

            public List<(int Start, int End)> PaperBufferFront(int chunk, Dictionary<DiamondTet, PaperMesh> surfaces)
            {
                var front = new List<(int, int)>();
                int leaf = 0;
                Vector2Int total = default;
                for (int root = roots[chunk]; root < roots[chunk + 1]; root++)
                    total += CollectPaperBuffers(root, surfaces, front, ref leaf);
                // A chunk can group several tetrahedral roots into one buffer.
                if (total.x > 0 && total.x <= PaperBatchCapacity && total.y <= PaperBatchCapacity)
                {
                    front.Clear();
                    front.Add((0, leaf));
                }
                return front;
            }

            Vector2Int CollectPaperBuffers(int index, Dictionary<DiamondTet, PaperMesh> surfaces,
                List<(int, int)> front, ref int leaf)
            {
                int firstLeaf = leaf, firstGroup = front.Count;
                Node node = nodes[index];
                Vector2Int size;
                if (node.FirstChild < 0)
                {
                    PaperMesh mesh = surfaces[node.Leaf.Tet];
                    size = new Vector2Int(mesh.Vertices.Length, mesh.Indices.Length);
                    leaf++;
                }
                else
                {
                    size = CollectPaperBuffers(node.FirstChild, surfaces, front, ref leaf);
                    size += CollectPaperBuffers(node.FirstChild + 1, surfaces, front, ref leaf);
                }
                if (size.x > 0 && size.x <= PaperBatchCapacity && size.y <= PaperBatchCapacity)
                {
                    front.RemoveRange(firstGroup, front.Count - firstGroup);
                    front.Add((firstLeaf, leaf));
                }
                return size;
            }

            void Link(int index)
            {
                DiamondTet tet = nodes[index].Leaf.Tet;
                int slot = index * EdgesPerTet;
                if (slot + EdgesPerTet > nextIncident.Length)
                    Array.Resize(ref nextIncident, Math.Max(slot + EdgesPerTet, nextIncident.Length * 2));
                for (int a = 0; a < 3; a++)
                for (int b = a + 1; b < 4; b++)
                {
                    var edge = new DiamondEdge(tet[a], tet[b]);
                    incident.TryGetValue(edge, out int first);
                    nextIncident[slot] = first;
                    incident[edge] = ++slot;
                }
            }

            void Unlink(int index)
            {
                DiamondTet tet = nodes[index].Leaf.Tet;
                int slot = index * EdgesPerTet;
                for (int a = 0; a < 3; a++)
                for (int b = a + 1; b < 4; b++, slot++)
                {
                    var edge = new DiamondEdge(tet[a], tet[b]);
                    int first = incident[edge];
                    int next = nextIncident[slot];
                    if (first == slot + 1)
                    {
                        if (next == 0) incident.Remove(edge);
                        else incident[edge] = next;
                        continue;
                    }
                    int previousLink = first - 1;
                    while (nextIncident[previousLink] != slot + 1)
                        previousLink = nextIncident[previousLink] - 1;
                    nextIncident[previousLink] = next;
                }
            }
        }

        const int TetrahedralRootDivisions = 2;
        int TetrahedralLodDepth => Mathf.Min(lodLevels - 1, (int)Mathf.Log(fineCells / TetrahedralRootDivisions, 2));

        void UpdateDiamondFront(RectInt detailRegion, int visibleLevel)
        {
            int span = chunksAcross * chunksAcross;
            desiredDiamondTargets ??= new int[span];
            int finest = UsesTetrahedralLod ? TetrahedralLodDepth : lodLevels - 1;

            for (int z = 0; z < chunksAcross; z++)
            for (int x = 0; x < chunksAcross; x++)
            {
                int level = DetailLevelAt(detailRegion, visibleLevel, x, z);
                int index = x + z * chunksAcross;
                desiredDiamondTargets[index] = 3 * Mathf.Max(0, finest - level);
            }

            if (!UsesTetrahedralLod)
            {
                if (!SameTargets(diamondTargets, desiredDiamondTargets))
                    ApplyDiamondFront(BuildDiamondFront((int[])desiredDiamondTargets.Clone(), chunksAcross, verticalChunks, false, default));
                return;
            }

            // Display the coarsest conforming mesh while the initial detail front builds.
            coarseDiamondFront ??= BuildDiamondFront(new int[span], chunksAcross, verticalChunks, true, default);
            bool initialFront = diamondLeaves == null;
            if (initialFront)
                StageDiamondFront(coarseDiamondFront, true);

            if (diamondBuild != null)
            {
                if (diamondBuild.IsCompleted)
                {
                    if (diamondBuild.IsCompletedSuccessfully)
                    {
                        var front = diamondBuild.Result;
                        recentDiamondFront = front;
                    }
                    else if (diamondBuild.IsFaulted)
                    {
                        Debug.LogException(diamondBuild.Exception.GetBaseException(), this);
                        diamondHierarchy = null;
                    }
                    StopDiamondBuild();
                }
            }

            if (!initialFront)
            {
                if (SameTargets(diamondTargets, desiredDiamondTargets))
                    ReleaseStagedDiamondTopology();
                else if (SameTargets(coarseDiamondFront.Targets, desiredDiamondTargets))
                    StageDiamondFront(coarseDiamondFront);
                else if (stagingDiamondFront != null && ImprovesDiamondCoverage(stagingDiamondFront))
                    StageDiamondFront(stagingDiamondFront);
                else
                {
                    ReleaseStagedDiamondTopology();
                    if (recentDiamondFront != null && ImprovesDiamondCoverage(recentDiamondFront))
                        StageDiamondFront(recentDiamondFront);
                }
            }

            if (diamondBuild == null &&
                !SameTargets(diamondTargets, desiredDiamondTargets) &&
                !SameTargets(stagingDiamondFront?.Targets, desiredDiamondTargets) &&
                !SameTargets(recentDiamondFront?.Targets, desiredDiamondTargets))
            {
                int[] targets = (int[])desiredDiamondTargets.Clone();
                diamondCancellation = new CancellationTokenSource();
                CancellationToken cancellation = diamondCancellation.Token;
                var hierarchy = diamondHierarchy ??= new DiamondHierarchy(coarseDiamondFront);
                diamondBuild = Task.Run(() => hierarchy.Update(targets, cancellation), cancellation);
#if UNITY_EDITOR
                if (!Application.IsPlaying(gameObject)) UnityEditor.EditorApplication.update += RefreshDiamondPreview;
#endif
            }
        }

        bool ImprovesDiamondCoverage(DiamondFront candidate)
        {
            if (SameTargets(candidate.Targets, desiredDiamondTargets)) return true;
            int improvement = 0;
            for (int i = 0; i < desiredDiamondTargets.Length; i++)
            {
                int desired = desiredDiamondTargets[i];
                int current = diamondTargets[i];
                int next = candidate.Targets[i];
                improvement += Math.Max(0, desired - current) - Math.Max(0, desired - next);
            }
            // Prioritize missing detail in the current view. Exact matches can
            // still coarsen excess detail once the camera settles.
            return improvement > 0;
        }

        static bool SameTargets(int[] a, int[] b) => a != null && a.AsSpan().SequenceEqual(b);

        static bool SameLeaves(List<DiamondTet> a, List<DiamondTet> b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!a[i].Equals(b[i])) return false;
            return true;
        }

#if UNITY_EDITOR
        void RefreshDiamondPreview()
        {
            if (diamondBuild?.IsCompleted == true)
            {
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
                UnityEditor.SceneView.RepaintAll();
            }
        }
#endif

        void ApplyDiamondFront(DiamondFront front)
        {
            diamondTargets = front.Targets;
            diamondLeaves = front.Leaves;
            diamondEdgeIndices = front.EdgeIndices;
            diamondEdgePoints = front.EdgePoints;
        }

        void StopDiamondBuild()
        {
            if (diamondBuild == null) return;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= RefreshDiamondPreview;
#endif
            diamondCancellation.Cancel();
            diamondCancellation.Dispose();
            diamondCancellation = null;
            diamondBuild = null;
        }

        void ReleaseDiamondFront()
        {
            StopDiamondBuild();
            ReleaseStagedDiamondTopology();
            foreach (DiamondTopologyBuffers topology in diamondTopologyCache.Values) topology.Dispose();
            diamondTopologyCache.Clear();
            cachedDiamondTopologyBytes = 0;
            tetrahedralLodCamera = null;
            coarseDiamondFront = recentDiamondFront = null;
            diamondHierarchy = null;
            diamondTargets = desiredDiamondTargets = null;
            diamondLeaves = null;
            diamondEdgeIndices = null;
            diamondEdgePoints = null;
        }

        static DiamondFront BuildDiamondFront(int[] targets, int across, int height, bool tetrahedral, CancellationToken cancellation)
        {
            int divisions = tetrahedral ? TetrahedralRootDivisions : 1;
            int rootSize = DiamondRootSize / divisions;
            var leaves = new List<DiamondLeaf>(targets.Length * height * divisions * divisions * divisions * 6);
            for (int z = 0; z < across * divisions; z++)
            {
                cancellation.ThrowIfCancellationRequested();
                for (int y = 0; y < height * divisions; y++)
                for (int x = 0; x < across * divisions; x++)
                {
                    var origin = new Vector3Int(x, y, z) * rootSize;
                    int chunk = x / divisions + z / divisions * across;
                    for (int i = 0; i < DiamondAxisOrder.Length; i += 2)
                    {
                        Vector3Int b = origin + DiamondAxes[DiamondAxisOrder[i]] * rootSize;
                        Vector3Int c = b + DiamondAxes[DiamondAxisOrder[i + 1]] * rootSize;
                        var tet = new DiamondTet(origin, b, c, origin + Vector3Int.one * rootSize);
                        leaves.Add(new DiamondLeaf(tet, chunk, 0));
                    }
                }
            }

            var next = new List<DiamondLeaf>();
            var requested = new HashSet<DiamondEdge>();
            var blocked = new HashSet<DiamondEdge>();
            var dependencies = new Dictionary<DiamondEdge, DiamondEdge>();
            while (true)
            {
                cancellation.ThrowIfCancellationRequested();
                requested.Clear();
                foreach (DiamondLeaf leaf in leaves)
                    if (leaf.Depth < targets[leaf.ChunkIndex]) requested.Add(leaf.Longest);
                if (requested.Count == 0) break;

                // A diamond can split once its edge is the designated longest edge of
                // every incident leaf. Refine the longer blocking edges first.
                dependencies.Clear();
                int visited = 0;
                foreach (DiamondLeaf leaf in leaves)
                {
                    if ((visited++ & 4095) == 0) cancellation.ThrowIfCancellationRequested();
                    for (int a = 0; a < 3; a++)
                    for (int b = a + 1; b < 4; b++)
                    {
                        var edge = new DiamondEdge(leaf.Tet[a], leaf.Tet[b]);
                        if (edge.Equals(leaf.Longest)) continue;
                        if (!dependencies.TryGetValue(edge, out DiamondEdge current) || leaf.Longest.CompareTo(current) > 0)
                            dependencies[edge] = leaf.Longest;
                    }
                }

                blocked.Clear();
                var pending = new List<DiamondEdge>(requested);
                for (int i = 0; i < pending.Count; i++)
                {
                    DiamondEdge edge = pending[i];
                    if (!dependencies.TryGetValue(edge, out DiamondEdge dependency)) continue;
                    blocked.Add(edge);
                    if (requested.Add(dependency)) pending.Add(dependency);
                }

                next.Clear();
                foreach (DiamondLeaf leaf in leaves)
                {
                    if ((visited++ & 4095) == 0) cancellation.ThrowIfCancellationRequested();
                    DiamondEdge edge = leaf.Longest;
                    if (!requested.Contains(edge) || blocked.Contains(edge))
                    {
                        next.Add(leaf);
                        continue;
                    }
                    SplitLeaf(leaf, out DiamondLeaf left, out DiamondLeaf right);
                    next.Add(left);
                    next.Add(right);
                }
                (leaves, next) = (next, leaves);
            }

            var front = new DiamondFront(targets);
            foreach (DiamondLeaf leaf in leaves) front.Leaves[leaf.ChunkIndex].Add(leaf.Tet);
            if (tetrahedral) IndexDiamondEdges(front, null, cancellation);
            return front;
        }

        static void SplitLeaf(DiamondLeaf leaf, out DiamondLeaf left, out DiamondLeaf right)
        {
            DiamondEdge edge = leaf.Longest;
            Vector3Int c = default, d = default;
            bool found = false;
            for (int k = 0; k < 4; k++)
            {
                Vector3Int p = leaf.Tet[k];
                if (p == edge.A || p == edge.B) continue;
                if (found) d = p;
                else c = p;
                found = true;
            }
            Vector3Int midpoint = (edge.A + edge.B) / 2;
            left = new DiamondLeaf(new DiamondTet(edge.A, midpoint, c, d), leaf.ChunkIndex, leaf.Depth + 1);
            right = new DiamondLeaf(new DiamondTet(midpoint, edge.B, c, d), leaf.ChunkIndex, leaf.Depth + 1);
        }

        static void IndexDiamondEdges(DiamondFront front, DiamondFront previous, CancellationToken cancellation)
        {
            front.EdgeIndices = new int[front.Leaves.Length][];
            front.EdgePoints = new List<Vector3Int>[front.Leaves.Length];
            var indices = new Dictionary<DiamondEdge, int>();
            for (int chunk = 0; chunk < front.Leaves.Length; chunk++)
            {
                cancellation.ThrowIfCancellationRequested();
                if (previous != null && ReferenceEquals(front.Leaves[chunk], previous.Leaves[chunk]))
                {
                    front.EdgeIndices[chunk] = previous.EdgeIndices[chunk];
                    front.EdgePoints[chunk] = previous.EdgePoints[chunk];
                    continue;
                }
                indices.Clear();
                List<DiamondTet> tets = front.Leaves[chunk];
                var edges = new int[tets.Count * 6];
                var points = new List<Vector3Int>();
                int offset = 0;
                foreach (DiamondTet tet in tets)
                {
                    for (int a = 0; a < 3; a++)
                    for (int b = a + 1; b < 4; b++)
                    {
                        var edge = new DiamondEdge(tet[a], tet[b]);
                        if (indices.TryGetValue(edge, out int index)) edges[offset++] = index;
                        else
                        {
                            index = indices.Count + 1;
                            indices.Add(edge, index);
                            edges[offset++] = index;
                            points.Add(edge.A);
                            points.Add(edge.B);
                        }
                    }
                }
                front.EdgeIndices[chunk] = edges;
                front.EdgePoints[chunk] = points;
            }
        }
    }
}
