using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

namespace TA.FeaturePrimitiveTerrain
{
    internal sealed class FeatureTerrainGrid
    {
        private const int BlockSize = 16;
        private static readonly ProfilerMarker SampleMarker = new("Feature Terrain.Sample Heights");
        private static readonly ProfilerMarker NormalMarker = new("Feature Terrain.Update Normals");
        private static readonly ProfilerMarker UploadMarker = new("Feature Terrain.Upload Mesh");
        private static readonly ParallelOptions WorkerOptions = new()
        {
            MaxDegreeOfParallelism = Math.Max(1, Math.Min(8, Environment.ProcessorCount - 1))
        };

        [StructLayout(LayoutKind.Sequential)]
        private struct Vertex
        {
            public Vector3 Position;
            public Vector3 Normal;
        }

        private readonly Vertex[] vertices;
        private readonly ulong[] dirtyRows;
        private readonly Vector2[] rowHeightRanges;
        private Task updateTask;
        private readonly ulong allColumns;
        private readonly int blockColumns;
        private readonly float stepX;
        private readonly float stepZ;
        private float minHeight = float.PositiveInfinity;
        private float maxHeight = float.NegativeInfinity;

        public int Resolution { get; }
        public Mesh Mesh { get; }
        public bool IsUpdating => updateTask != null;
        public bool IsReady => updateTask?.IsCompleted ?? false;

        public FeatureTerrainGrid(int resolution)
        {
            Resolution = resolution;
            blockColumns = (resolution + BlockSize - 1) / BlockSize;
            allColumns = (1UL << blockColumns) - 1UL;
            dirtyRows = new ulong[blockColumns];
            vertices = new Vertex[resolution * resolution];
            rowHeightRanges = new Vector2[resolution];
            stepX = (FeatureTerrainModel.MaxX - FeatureTerrainModel.MinX) / (resolution - 1);
            stepZ = (FeatureTerrainModel.MaxZ - FeatureTerrainModel.MinZ) / (resolution - 1);

            Mesh = new Mesh
            {
                name = "Feature Terrain",
                hideFlags = HideFlags.HideAndDontSave,
                indexFormat = vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            Mesh.MarkDynamic();
            Mesh.SetVertexBufferParams(vertices.Length,
                new VertexAttributeDescriptor(VertexAttribute.Position),
                new VertexAttributeDescriptor(VertexAttribute.Normal));
            Mesh.SetIndices(GridTriangles(resolution, resolution), MeshTopology.Triangles, 0, false);
        }

        public void ClearDirtyRegions() => Array.Clear(dirtyRows, 0, dirtyRows.Length);

        public void Mark(Vector2 min, Vector2 max)
        {
            if (max.x < FeatureTerrainModel.MinX || min.x > FeatureTerrainModel.MaxX
                || max.y < FeatureTerrainModel.MinZ || min.y > FeatureTerrainModel.MaxZ)
                return;

            int firstColumn = BlockAt((min.x - FeatureTerrainModel.MinX) / stepX, false);
            int lastColumn = BlockAt((max.x - FeatureTerrainModel.MinX) / stepX, true);
            int firstRow = BlockAt((min.y - FeatureTerrainModel.MinZ) / stepZ, false);
            int lastRow = BlockAt((max.y - FeatureTerrainModel.MinZ) / stepZ, true);
            ulong mask = ((1UL << (lastColumn - firstColumn + 1)) - 1UL) << firstColumn;
            for (int row = firstRow; row <= lastRow; row++)
                dirtyRows[row] |= mask;
        }

        private int BlockAt(float sample, bool roundUp)
        {
            int index = roundUp ? Mathf.CeilToInt(sample) : Mathf.FloorToInt(sample);
            return Mathf.Clamp(index, 0, Resolution - 1) / BlockSize;
        }

        public bool UpdateMesh(FeatureTerrainModel model, TerrainStage stage, bool full, bool immediate)
        {
            if (full)
            {
                Array.Fill(dirtyRows, allColumns);
                minHeight = float.PositiveInfinity;
                maxHeight = float.NegativeInfinity;
            }

            int firstRow = Array.FindIndex(dirtyRows, mask => mask != 0) * BlockSize;
            if (firstRow < 0)
                return false;
            int endRow = Math.Min(Resolution, (Array.FindLastIndex(dirtyRows, mask => mask != 0) + 1) * BlockSize);

            if (immediate)
            {
                Calculate(model, stage, firstRow, endRow);
                UploadChanges();
                return false;
            }

            updateTask = Task.Run(() => Calculate(model, stage, firstRow, endRow));
            return true;
        }

        public void Commit()
        {
            try
            {
                updateTask.GetAwaiter().GetResult();
                UploadChanges();
            }
            finally
            {
                updateTask = null;
            }
        }

        private void Calculate(FeatureTerrainModel model, TerrainStage stage, int firstRow, int endRow)
        {
            using (SampleMarker.Auto())
                Parallel.For(firstRow, endRow, WorkerOptions, row => SampleRow(model, stage, row));

            for (int row = firstRow; row < endRow; row++)
            {
                if (DirtyAt(row) == 0)
                    continue;
                minHeight = Math.Min(minHeight, rowHeightRanges[row].x);
                maxHeight = Math.Max(maxHeight, rowHeightRanges[row].y);
            }

            using (NormalMarker.Auto())
                Parallel.For(Math.Max(0, firstRow - 1), Math.Min(Resolution, endRow + 1), WorkerOptions, ReadNormals);
        }

        private void SampleRow(FeatureTerrainModel model, TerrainStage stage, int row)
        {
            ulong mask = DirtyAt(row);
            if (mask == 0)
                return;

            float min = float.PositiveInfinity;
            float max = float.NegativeInfinity;
            float z = FeatureTerrainModel.MinZ + row * stepZ;
            for (int block = 0; NextRange(mask, ref block, out int first, out int end);)
            {
                for (int column = first; column < end; column++)
                {
                    float x = FeatureTerrainModel.MinX + column * stepX;
                    float y = model.Evaluate(stage, new Vector2(x, z)).Height;
                    vertices[row * Resolution + column].Position = new Vector3(x, y, z);
                    min = Math.Min(min, y);
                    max = Math.Max(max, y);
                }
            }
            rowHeightRanges[row] = new Vector2(min, max);
        }

        private ulong NormalColumns(int row)
        {
            ulong dirty = DirtyAt(row);
            return (dirty | (dirty << 1) | (dirty >> 1) | DirtyAt(row - 1) | DirtyAt(row + 1)) & allColumns;
        }

        private void ReadNormals(int row)
        {
            ulong normals = NormalColumns(row);
            for (int block = 0; NextRange(normals, ref block, out int first, out int end);)
            {
                for (int column = first; column < end; column++)
                    UpdateNormal(row, column);
            }
        }

        private void UploadChanges()
        {
            using var marker = UploadMarker.Auto();
            int runStart = 0;
            int runEnd = 0;
            for (int row = 0; row < Resolution; row++)
            {
                int offset = row * Resolution;
                ulong normals = NormalColumns(row);
                for (int block = 0; NextRange(normals, ref block, out int first, out int end);)
                {
                    if (offset + first != runEnd)
                    {
                        if (runEnd > runStart)
                            Upload(runStart, runEnd - runStart);
                        runStart = offset + first;
                    }
                    runEnd = offset + end;
                }
            }
            if (runEnd > runStart)
                Upload(runStart, runEnd - runStart);

            Vector3 min = new(FeatureTerrainModel.MinX, minHeight, FeatureTerrainModel.MinZ);
            Vector3 max = new(FeatureTerrainModel.MaxX, maxHeight, FeatureTerrainModel.MaxZ);
            Mesh.bounds = new Bounds((min + max) * 0.5f, max - min);
        }

        private ulong DirtyAt(int row) => row >= 0 && row < Resolution ? dirtyRows[row / BlockSize] : 0UL;

        private bool NextRange(ulong mask, ref int block, out int first, out int end)
        {
            while (block < blockColumns && (mask & (1UL << block)) == 0)
                block++;
            if (block == blockColumns)
            {
                first = end = 0;
                return false;
            }
            first = block * BlockSize;
            while (block < blockColumns && (mask & (1UL << block)) != 0)
                block++;
            end = Mathf.Min(block * BlockSize, Resolution);
            return true;
        }

        private void UpdateNormal(int row, int column)
        {
            int start = row * Resolution;
            Vector3 left = vertices[start + Mathf.Max(column - 1, 0)].Position;
            Vector3 right = vertices[start + Mathf.Min(column + 1, Resolution - 1)].Position;
            Vector3 near = vertices[Mathf.Max(row - 1, 0) * Resolution + column].Position;
            Vector3 far = vertices[Mathf.Min(row + 1, Resolution - 1) * Resolution + column].Position;
            vertices[start + column].Normal = Vector3.Cross(far - near, right - left).normalized;
        }

        private void Upload(int first, int count)
        {
            Mesh.SetVertexBufferData(vertices, first, first, count, 0, MeshUpdateFlags.DontRecalculateBounds);
        }

        internal static int[] GridTriangles(int columns, int rows)
        {
            var triangles = new int[(columns - 1) * (rows - 1) * 6];
            int index = 0;
            for (int row = 0; row < rows - 1; row++)
            {
                for (int column = 0; column < columns - 1; column++)
                {
                    int a = row * columns + column;
                    int b = a + columns;
                    triangles[index++] = a;
                    triangles[index++] = b;
                    triangles[index++] = a + 1;
                    triangles[index++] = a + 1;
                    triangles[index++] = b;
                    triangles[index++] = b + 1;
                }
            }
            return triangles;
        }
    }
}
