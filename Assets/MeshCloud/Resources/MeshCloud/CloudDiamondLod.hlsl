struct DiamondTetrahedron
{
    int3 a, b, c, d;
};

StructuredBuffer<DiamondTetrahedron> _DiamondLeaves;
uint _DiamondLeafCount;
float _DiamondToGrid;

int3 HexCorner(int3 a, int3 b, int3 c, int3 d, uint bits)
{
    int3 sum = a;
    if (bits & 1) sum += b;
    if (bits & 2) sum += c;
    if (bits & 4) sum += d;
    return sum * (24 / (1 + countbits(bits)));
}

int3 HexLatticePoint(int3 hex[8], int3 p)
{
    // Integer barycentric arithmetic makes every shared face sample bit-identical.
    int3 result = 0;
    [unroll]
    for (uint i = 0; i < 8; i++)
    {
        int3 weight = (2 - p) + CubeCorner(i) * (2 * p - 2);
        result += hex[i] * (weight.x * weight.y * weight.z);
    }
    return result;
}

bool DiamondPointAfter(int3 a, int3 b)
{
    return a.x != b.x ? a.x > b.x : (a.y != b.y ? a.y > b.y : a.z > b.z);
}

void WriteDiamondVertex(uint index, int3 a, int3 b, float da, float db)
{
    if (DiamondPointAfter(a, b))
    {
        int3 pointSwap = a;
        a = b;
        b = pointSwap;
        float densitySwap = da;
        da = db;
        db = densitySwap;
    }
    float3 p = lerp((float3)a, (float3)b, da / (da - db)) * _DiamondToGrid;
    float3 gradient = SampleDensityGradient(p);
    uint offset = index * 28;
    _Vertices.Store3(offset, asuint(LocalPosition(p)));
    _Vertices.Store3(offset + 12, asuint(gradient * rsqrt(max(dot(gradient, gradient), 1e-12))));
    _Vertices.Store(offset + 24, 0);
}

[numthreads(64, 1, 1)]
void DiamondHexahedra(uint3 id : SV_DispatchThreadID)
{
    uint leaf = id.x / 32;
    if (leaf >= _DiamondLeafCount) return;
    DiamondTetrahedron tet = _DiamondLeaves[leaf];
    int3 corners[4] = { tet.a, tet.b, tet.c, tet.d };
    uint apex = (id.x / 8) & 3;
    int3 a = corners[apex];
    int3 b = corners[(apex + 1) & 3];
    int3 c = corners[(apex + 2) & 3];
    int3 d = corners[(apex + 3) & 3];

    int3 hex[8];
    [unroll]
    for (uint j = 0; j < 8; j++) hex[j] = HexCorner(a, b, c, d, j);

    int3 cell = CubeCorner(id.x & 7);
    int3 position[8];
    float density[8];
    uint signs = 0;
    [unroll]
    for (uint k = 0; k < 8; k++)
    {
        position[k] = HexLatticePoint(hex, cell + CubeCorner(k));
        density[k] = SampleDensity(position[k] * _DiamondToGrid);
        if (density[k] < 0) signs |= 1u << k;
    }
    uint row = signs * 6;
    uint count = _Cases[row];
    if (count == 0) return;

    bool reverse = dot(cross((float3)(b - a), (float3)(c - a)), (float3)(d - a)) < 0;
    uint start = ReserveTriangles(count);
    for (uint tri = 0; tri < count; tri++)
    {
        uint edges = _Cases[row + 1 + tri];
        uint vertex = (start + tri) * 3;
        [unroll]
        for (uint v = 0; v < 3; v++)
        {
            uint edge = (edges >> (v * 8)) & 255;
            uint p = edge >> 4, q = edge & 15;
            WriteDiamondVertex(vertex + v, position[p], position[q], density[p], density[q]);
        }
        _Indices.Store3(vertex * 4, vertex + (reverse ? uint3(0, 2, 1) : uint3(0, 1, 2)));
    }
}

StructuredBuffer<uint> _DiamondEdges;
StructuredBuffer<int3> _DiamondEdgePoints;
uint _DiamondEdgeCount;
float _DiamondTetraToGrid;

Texture3D<float> _PreviousDiamondDensity;
RWByteAddressBuffer _DiamondRefreshDispatch;
StructuredBuffer<uint3> _DiamondRefreshWork;
uint _DiamondRefreshAcross;
groupshared uint diamondRefreshFlags;

[numthreads(64, 1, 1)]
void ClassifyDiamondRefresh(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
    if (lane == 0) diamondRefreshFlags = 0;
    GroupMemoryBarrierWithGroupSync();

    int3 origin = int3(group.x, 0, group.y) * _ChunkSize;
    int3 chunkEnd = origin + int3(_ChunkSize, _GridSize.y - 1, _ChunkSize);
    // Vertex normals use density one texel past the chunk's boundary.
    int3 lo = max(origin - 1, 0);
    int3 size = min(chunkEnd + 1, _GridSize - 1) - lo + 1;
    uint flags = 0;
    for (uint index = lane; index < size.x * size.y * size.z; index += 64)
    {
        int3 p = lo + int3(index % size.x, (index / size.x) % size.y, index / (size.x * size.y));
        float current = _Field.Load(int4(p, 0));
        float old = _PreviousDiamondDensity.Load(int4(p, 0));
        if (current != old) flags |= 16;
        if (all(p >= origin) && all(p <= chunkEnd))
            flags |= (current < 0 ? 1 : 2) | (old < 0 ? 4 : 8);
        if (flags == 31) break;
    }
    InterlockedOr(diamondRefreshFlags, flags);
    GroupMemoryBarrierWithGroupSync();

    if (lane != 0) return;
    bool changed = (diamondRefreshFlags & 16) != 0;
    bool hasSurface = (diamondRefreshFlags & 3) == 3;
    bool hadSurface = (diamondRefreshFlags & 12) == 12;
    uint chunk = group.x + group.y * _DiamondRefreshAcross;
    uint offset = chunk * 48;
    uint3 work = _DiamondRefreshWork[chunk];
    _DiamondRefreshDispatch.Store3(offset, uint3(changed && hasSurface ? work.x : 0, 1, 1));
    _DiamondRefreshDispatch.Store3(offset + 16, uint3(changed && hasSurface ? work.y : 0, 1, 1));
    _DiamondRefreshDispatch.Store3(offset + 32, uint3(changed && (hasSurface || hadSurface) ? work.z : 0, 1, 1));
}

[numthreads(64, 1, 1)]
void DiamondTetrahedralVertices(uint3 id : SV_DispatchThreadID)
{
    uint edge = id.x;
    if (edge >= _DiamondEdgeCount) return;
    if (edge == 0)
    {
        _Vertices.Store3(0, uint3(0, 0, 0));
        _Vertices.Store3(12, asuint(float3(0, 1, 0)));
        _Vertices.Store(24, 0);
    }
    int3 a = _DiamondEdgePoints[edge * 2];
    int3 b = _DiamondEdgePoints[edge * 2 + 1];
    float da = SampleDensity(a * _DiamondTetraToGrid);
    float db = SampleDensity(b * _DiamondTetraToGrid);
    if ((da < 0) == (db < 0)) return;
    SurfaceVertex vertex;
    vertex.position = lerp((float3)a, (float3)b, CrossingWeight(da, db)) * _DiamondTetraToGrid;
    vertex.normal = SampleDensityGradient(vertex.position);
    StoreSurfaceVertex(edge + 1, vertex, normalize((float3)(b - a)) * (da < 0 ? 1 : -1));
}

uint DiamondEdgeSlot(uint a, uint b)
{
    uint lo = min(a, b), hi = max(a, b);
    // AB AC AD BC BD CD
    return lo * (5 - lo) / 2 + hi - 1;
}

IndexedCrossing DiamondTetraCrossing(uint leaf, uint a, uint b, int3 corners[4], float density[4])
{
    uint edge = _DiamondEdges[leaf * 6 + DiamondEdgeSlot(a, b)];
    if (DiamondPointAfter(corners[a], corners[b]))
    {
        uint swapCorner = a;
        a = b;
        b = swapCorner;
    }

    IndexedCrossing result;
    result.position = lerp((float3)corners[a], (float3)corners[b],
        CrossingWeight(density[a], density[b])) * _DiamondTetraToGrid;
    result.index = edge;
    return result;
}

[numthreads(64, 1, 1)]
void DiamondTetrahedra(uint3 id : SV_DispatchThreadID)
{
    uint leaf = id.x;
    if (leaf >= _DiamondLeafCount) return;

    DiamondTetrahedron tet = _DiamondLeaves[leaf];
    int3 corners[4] = { tet.a, tet.b, tet.c, tet.d };
    float density[4];
    uint inside = 0;
    [unroll]
    for (uint i = 0; i < 4; i++)
    {
        density[i] = SampleDensity(corners[i] * _DiamondTetraToGrid);
        if (density[i] < 0) inside |= 1u << i;
    }
    uint count = countbits(inside);
    if (count == 0 || count == 4) return;

    uint outside = inside ^ 15u;
    uint minor = count <= 2 ? inside : outside;
    uint major = count <= 2 ? outside : inside;
    uint a = TakeCorner(minor);
    uint b = TakeCorner(major);
    uint c = TakeCorner(major);
    IndexedCrossing ab = DiamondTetraCrossing(leaf, a, b, corners, density);
    IndexedCrossing ac = DiamondTetraCrossing(leaf, a, c, corners, density);
    float3 outward = (float3)(corners[b] - corners[a]) * (density[a] < 0 ? 1 : -1);
    if (count != 2)
    {
        IndexedCrossing ad = DiamondTetraCrossing(leaf, a, TakeCorner(major), corners, density);
        EmitIndexedTetrahedralTriangle(ab, ac, ad, outward);
    }
    else
    {
        uint d = TakeCorner(minor);
        IndexedCrossing db = DiamondTetraCrossing(leaf, d, b, corners, density);
        IndexedCrossing dc = DiamondTetraCrossing(leaf, d, c, corners, density);
        EmitIndexedTetrahedralTriangle(ab, ac, dc, outward);
        EmitIndexedTetrahedralTriangle(ab, dc, db, outward);
    }
}
