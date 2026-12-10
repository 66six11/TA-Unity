uint TetrahedralVertexIndex(uint3 start, uint direction)
{
    // Each lattice point owns the seven positive edge directions. Slot zero is reserved
    // for the degenerate triangles used to pad the ordinary MeshRenderer index buffer.
    uint width = _Cells + 1;
    uint latticeIndex = start.x + width * (start.y + (_CellsY + 1) * start.z);
    return latticeIndex * 7 + direction;
}

void WriteTetrahedralVertices(uint3 id, int3 start, float density[8], uint crossings)
{
    if (crossings == 0) return;
    float a = density[0];
    while (crossings != 0)
    {
        uint direction = TakeCorner(crossings);
        uint3 delta = CubeCorner(direction);
        int3 end = start + (int3)delta * _Step;
        float fraction = CrossingWeight(a, density[direction]);
        SurfaceVertex vertex;
        vertex.position = lerp((float3)start, (float3)end, fraction);
        vertex.normal = SampleDensityGradient(vertex.position);
        // A sign-changing edge supplies a deterministic outward fallback for a flat gradient.
        float3 fallback = normalize((float3)delta) * (a < 0 ? 1 : -1);
        StoreSurfaceVertex(TetrahedralVertexIndex(id, direction), vertex, fallback);
    }
}

struct IndexedCrossing
{
    float3 position;
    uint index;
};

IndexedCrossing SpatialCrossing(uint3 cell, uint a, uint b, float density[8])
{
    uint lo = min(a, b), hi = max(a, b);
    IndexedCrossing result;
    // Cell-relative coordinates retain the same grid-space arithmetic as the vertex pass.
    int3 start = _Origin + (int3)(cell + CubeCorner(lo)) * _Step;
    int3 end = _Origin + (int3)(cell + CubeCorner(hi)) * _Step;
    result.position = lerp((float3)start, (float3)end, CrossingWeight(density[lo], density[hi]));
    result.index = TetrahedralVertexIndex(cell + CubeCorner(lo), hi ^ lo);
    return result;
}

void EmitIndexedTetrahedralTriangle(IndexedCrossing a, IndexedCrossing b, IndexedCrossing c, float3 outward)
{
    float3 face = cross(b.position - a.position, c.position - a.position);
    if (dot(face, face) < 1e-16) return;
    uint triangleIndex = ReserveTriangles(1);
    _Indices.Store3(triangleIndex * 12, dot(face, outward) < 0 ? uint3(a.index, c.index, b.index) : uint3(a.index, b.index, c.index));
}

static const uint3 SpatialAxes[6] =
{
    uint3(1, 2, 4), uint3(1, 4, 2), uint3(2, 1, 4),
    uint3(2, 4, 1), uint3(4, 1, 2), uint3(4, 2, 1)
};

[numthreads(4, 4, 4)]
void MarchTetrahedralCells(uint3 id : SV_DispatchThreadID)
{
    uint3 last = uint3(_Cells, _CellsY, _Cells);
    if (any(id > last)) return;
    if (all(id == 0))
    {
        _Vertices.Store3(0, uint3(0, 0, 0));
        _Vertices.Store3(12, asuint(float3(0, 1, 0)));
        _Vertices.Store(24, 0);
    }

    int3 cell = _Origin + (int3)id * _Step;
    float density[8];
    uint inside = 0, valid = 0;
    [unroll]
    for (uint i = 0; i < 8; i++)
    {
        uint3 delta = CubeCorner(i);
        density[i] = 0;
        if (any(id + delta > last)) continue;
        valid |= 1u << i;
        density[i] = Value(cell + (int3)delta * _Step);
        if (density[i] < 0) inside |= 1u << i;
    }
    if (inside == 0 || inside == valid) return;
    uint crossings = ((inside & 1) != 0 ? ~inside : inside) & valid;
    WriteTetrahedralVertices(id, cell, density, crossings);

    // Boundary points still own edges, but only an interior point starts a cell.
    // Indices can be emitted before another thread writes the referenced vertex.
    if (valid != 255) return;

    for (uint tetra = 0; tetra < 6; tetra++)
    {
        uint3 axis = SpatialAxes[tetra];
        uint4 corner = uint4(0, axis.x, axis.x | axis.y, 7);
        uint mask = 1u | (1u << corner.y) | (1u << corner.z) | 128u;
        uint negative = inside & mask, positive = mask & ~inside;
        uint count = countbits(negative);
        if (count == 0 || count == 4) continue;
        uint shortList = count <= 2 ? negative : positive;
        uint longList = count <= 2 ? positive : negative;
        uint a = TakeCorner(shortList);
        uint b = TakeCorner(longList), c = TakeCorner(longList);
        IndexedCrossing ab = SpatialCrossing(id, a, b, density);
        IndexedCrossing ac = SpatialCrossing(id, a, c, density);
        // The tetrahedron is a three-edge staircase along the cube axes.
        float3 outward = (density[corner.y] - density[0]) * CubeCorner(axis.x) +
                         (density[corner.z] - density[corner.y]) * CubeCorner(axis.y) +
                         (density[7] - density[corner.z]) * CubeCorner(axis.z);
        if (count != 2)
        {
            EmitIndexedTetrahedralTriangle(ab, ac, SpatialCrossing(id, a, TakeCorner(longList), density), outward);
        }
        else
        {
            uint d = TakeCorner(shortList);
            IndexedCrossing db = SpatialCrossing(id, d, b, density);
            IndexedCrossing dc = SpatialCrossing(id, d, c, density);
            EmitIndexedTetrahedralTriangle(ab, ac, dc, outward);
            EmitIndexedTetrahedralTriangle(ab, dc, db, outward);
        }
    }
}
