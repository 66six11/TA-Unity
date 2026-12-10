// Integer coordinates in half-cell units distinguish corners (even) and centers (odd).
int3 BccAxis(uint axis)
{
    return CubeCorner(1u << axis);
}

float3 BccGridPosition(int3 latticePosition)
{
    return _Origin + 0.5 * latticePosition;
}

float BccDensity(int3 latticePosition)
{
    float3 grid = BccGridPosition(latticePosition);
    float density = SampleDensity(grid);
    // Only the volume boundary uses exterior centers, to close the last face.
    return any(grid < 0) || any(grid > _GridSize - 1) ? max(density, 1e-4) : density;
}

uint BccCornerEdgeIndex(int3 corner, uint axis)
{
    int width = _Cells + 1;
    return 1 + 3 * (corner.x + width * (corner.y + (_CellsY + 1) * corner.z)) + axis;
}

uint BccCenterEdgeIndex(int3 center, uint direction)
{
    int width = _Cells + 2;
    int cornerSlots = 3 * (_Cells + 1) * (_CellsY + 1) * (_Cells + 1);
    int3 p = center + 1;
    return 1 + cornerSlots + 11 * (p.x + width * (p.y + (_CellsY + 2) * p.z)) + direction;
}

float3 BccIntersection(int3 a, int3 b, float da, float db)
{
    return lerp(BccGridPosition(a), BccGridPosition(b), CrossingWeight(da, db));
}

void WriteBccIntersection(uint index, int3 a, int3 b, float da, float db)
{
    if ((da < 0) == (db < 0)) return;
    SurfaceVertex vertex;
    vertex.position = BccIntersection(a, b, da, db);
    vertex.normal = SampleDensityGradient(vertex.position);
    StoreSurfaceVertex(index, vertex, normalize((float3)(b - a)) * (da < 0 ? 1 : -1));
}

[numthreads(4, 4, 4)]
void WriteBccVertices(uint3 id : SV_DispatchThreadID)
{
    int3 last = int3(_Cells, _CellsY, _Cells);
    int3 corner = (int3)id;
    if (any(corner > last + 1)) return;
    if (all(id == 0))
    {
        _Vertices.Store3(0, uint3(0, 0, 0));
        _Vertices.Store3(12, asuint(float3(0, 1, 0)));
        _Vertices.Store(24, 0);
    }

    if (all(corner <= last))
    {
        float density = BccDensity(2 * corner);
        [unroll]
        for (uint axis = 0; axis < 3; axis++)
        {
            int3 neighbor = corner + BccAxis(axis);
            if (all(neighbor <= last))
                WriteBccIntersection(BccCornerEdgeIndex(corner, axis), 2 * corner, 2 * neighbor,
                    density, BccDensity(2 * neighbor));
        }
    }

    int3 center = corner - 1;
    int3 centerPosition = 2 * center + 1;
    float density = BccDensity(centerPosition);
    [unroll]
    for (uint direction = 0; direction < 8; direction++)
    {
        int3 neighbor = center + CubeCorner(direction);
        if (all(neighbor >= 0) && all(neighbor <= last))
            WriteBccIntersection(BccCenterEdgeIndex(center, direction), centerPosition, 2 * neighbor,
                density, BccDensity(2 * neighbor));
    }
    [unroll]
    for (uint axis = 0; axis < 3; axis++)
    {
        int3 neighbor = center + BccAxis(axis);
        if (all(neighbor <= last))
            WriteBccIntersection(BccCenterEdgeIndex(center, 8 + axis), centerPosition, 2 * neighbor + 1,
                density, BccDensity(2 * neighbor + 1));
    }
}

IndexedCrossing BccCrossing(int3 a, int3 b, float da, float db)
{
    bool aCenter = (a.x & 1) != 0;
    bool bCenter = (b.x & 1) != 0;
    // Match the writer: center first on diagonal edges, lower endpoint first on axis edges.
    if ((!aCenter && bCenter) || (aCenter == bCenter && any(a > b)))
    {
        int3 p = a;
        a = b;
        b = p;
        float d = da;
        da = db;
        db = d;
    }

    IndexedCrossing crossing;
    crossing.position = BccIntersection(a, b, da, db);
    if (aCenter != bCenter)
    {
        int3 center = (a - 1) / 2;
        int3 delta = b / 2 - center;
        crossing.index = BccCenterEdgeIndex(center, delta.x | (delta.y << 1) | (delta.z << 2));
    }
    else
    {
        uint axis = a.y != b.y ? 1 : (a.z != b.z ? 2 : 0);
        crossing.index = aCenter ? BccCenterEdgeIndex((a - 1) / 2, 8 + axis) : BccCornerEdgeIndex(a / 2, axis);
    }
    return crossing;
}

void EmitBccTetrahedron(int3 points[4], float density[4])
{
    uint inside = 0;
    [unroll]
    for (uint i = 0; i < 4; i++)
        if (density[i] < 0) inside |= 1u << i;
    uint count = countbits(inside);
    if (count == 0 || count == 4) return;
    uint outside = inside ^ 15u;
    uint minor = count <= 2 ? inside : outside;
    uint major = count <= 2 ? outside : inside;
    uint a = TakeCorner(minor);
    uint b = TakeCorner(major);
    uint c = TakeCorner(major);
    IndexedCrossing ab = BccCrossing(points[a], points[b], density[a], density[b]);
    IndexedCrossing ac = BccCrossing(points[a], points[c], density[a], density[c]);
    float3 outward = (float3)(points[b] - points[a]) * (density[a] < 0 ? 1 : -1);
    if (count != 2)
    {
        uint d = TakeCorner(major);
        IndexedCrossing ad = BccCrossing(points[a], points[d], density[a], density[d]);
        EmitIndexedTetrahedralTriangle(ab, ac, ad, outward);
    }
    else
    {
        uint d = TakeCorner(minor);
        IndexedCrossing db = BccCrossing(points[d], points[b], density[d], density[b]);
        IndexedCrossing dc = BccCrossing(points[d], points[c], density[d], density[c]);
        EmitIndexedTetrahedralTriangle(ab, ac, dc, outward);
        EmitIndexedTetrahedralTriangle(ab, dc, db, outward);
    }
}

void MarchBccFace(int3 face, uint axis, int3 center, float density, bool positive)
{
    int3 other = center + (positive ? 2 : -2) * BccAxis(axis);
    float otherDensity = BccDensity(other);
    int3 u = 2 * BccAxis((axis + 1) % 3);
    int3 v = 2 * BccAxis((axis + 2) % 3);
    int3 corners[4] = { face, face + u, face + u + v, face + v };
    float samples[4];
    uint signs = density < 0 ? 1 : 2;
    signs |= otherDensity < 0 ? 1 : 2;
    [unroll]
    for (uint i = 0; i < 4; i++)
    {
        samples[i] = BccDensity(corners[i]);
        signs |= samples[i] < 0 ? 1 : 2;
    }
    if (signs != 3) return;
    [unroll]
    for (uint edge = 0; edge < 4; edge++)
    {
        uint next = (edge + 1) & 3;
        int3 points[4] = { center, other, corners[edge], corners[next] };
        float values[4] = { density, otherDensity, samples[edge], samples[next] };
        EmitBccTetrahedron(points, values);
    }
}

[numthreads(4, 4, 4)]
void MarchBccTetrahedra(uint3 id : SV_DispatchThreadID)
{
    if (any(id >= uint3(_Cells, _CellsY, _Cells))) return;
    int3 cell = 2 * (int3)id;
    int3 center = cell + 1;
    float density = BccDensity(center);
    // Own negative-axis faces to emit each four-tetrahedron group once across chunk seams.
    [unroll]
    for (uint axis = 0; axis < 3; axis++)
    {
        MarchBccFace(cell, axis, center, density, false);
        int3 farFace = cell + 2 * BccAxis(axis);
        if (BccGridPosition(farFace)[axis] == _GridSize[axis] - 1)
            MarchBccFace(farFace, axis, center, density, true);
    }
}
