Texture3D<float> _FieldNext;
float _SliceTime;

// A shared Freudenthal triangulation divides each XYZT cell into 24 4-simplices.
static const uint4 SpacetimeAxes[24] =
{
    uint4(1, 2, 4, 8), uint4(1, 2, 8, 4), uint4(1, 4, 2, 8), uint4(1, 4, 8, 2),
    uint4(1, 8, 2, 4), uint4(1, 8, 4, 2), uint4(2, 1, 4, 8), uint4(2, 1, 8, 4),
    uint4(2, 4, 1, 8), uint4(2, 4, 8, 1), uint4(2, 8, 1, 4), uint4(2, 8, 4, 1),
    uint4(4, 1, 2, 8), uint4(4, 1, 8, 2), uint4(4, 2, 1, 8), uint4(4, 2, 8, 1),
    uint4(4, 8, 1, 2), uint4(4, 8, 2, 1), uint4(8, 1, 2, 4), uint4(8, 1, 4, 2),
    uint4(8, 2, 1, 4), uint4(8, 2, 4, 1), uint4(8, 4, 1, 2), uint4(8, 4, 2, 1)
};

RWStructuredBuffer<uint2> _SpacetimeTetrahedra;
RWByteAddressBuffer _SpacetimeDispatch;

uint EncodeEdge(uint a, uint b)
{
    return min(a, b) | (max(a, b) << 4);
}

uint FirstCorner(uint edge) { return edge & 15; }
uint LastCorner(uint edge) { return edge >> 4; }

float EdgeTime(uint edge, float density[16])
{
    uint a = FirstCorner(edge), b = LastCorner(edge);
    return lerp(a >> 3, b >> 3, CrossingWeight(density[a], density[b]));
}

void SortPair(inout float a, inout float b, inout uint edgeA, inout uint edgeB)
{
    if (a < b || (a == b && edgeA <= edgeB)) return;
    float time = a;
    uint edge = edgeA;
    a = b;
    edgeA = edgeB;
    b = time;
    edgeB = edge;
}

void CacheTetrahedron(uint cellAddress, uint4 edges, float density[16])
{
    // Sort by time once. Break ties by lattice edge so the ordering is deterministic.
    float4 times = float4(EdgeTime(edges.x, density), EdgeTime(edges.y, density),
                         EdgeTime(edges.z, density), EdgeTime(edges.w, density));
    SortPair(times.x, times.y, edges.x, edges.y);
    SortPair(times.z, times.w, edges.z, edges.w);
    SortPair(times.x, times.z, edges.x, edges.z);
    SortPair(times.y, times.w, edges.y, edges.w);
    SortPair(times.y, times.z, edges.y, edges.z);
    if (times.x == times.w) return;
    uint index = ReserveTriangles(1);
    _SpacetimeTetrahedra[index] = uint2(cellAddress,
        edges.x | (edges.y << 8) | (edges.z << 16) | (edges.w << 24));
}

void CacheSimplex(uint cellAddress, uint4 axis, float density[16])
{
    uint corners[5] = { 0, axis.x, axis.x | axis.y, axis.x | axis.y | axis.z, 15 };
    uint negative = 0, positive = 0;
    [unroll]
    for (uint i = 0; i < 5; i++)
    {
        uint corner = corners[i];
        if (density[corner] < 0) negative |= 1u << corner;
        else positive |= 1u << corner;
    }
    uint n = countbits(negative), p = 5 - n;
    if (n == 0 || p == 0) return;
    uint shortList = n <= p ? negative : positive;
    uint longList = n <= p ? positive : negative;
    uint x = TakeCorner(shortList);
    if (n == 1 || p == 1)
    {
        uint4 edges;
        [unroll]
        for (uint j = 0; j < 4; j++)
            edges[j] = EncodeEdge(x, TakeCorner(longList));
        CacheTetrahedron(cellAddress, edges, density);
        return;
    }

    // The 2:3 case is a triangular prism. Both sign lists are in lattice order,
    // giving neighbouring prisms the same diagonal on their common quad.
    uint y = TakeCorner(shortList);
    uint3 a, b;
    [unroll]
    for (uint k = 0; k < 3; k++)
    {
        uint z = TakeCorner(longList);
        a[k] = EncodeEdge(x, z);
        b[k] = EncodeEdge(y, z);
    }
    CacheTetrahedron(cellAddress, uint4(a.xyz, b.z), density);
    CacheTetrahedron(cellAddress, uint4(a.xy, b.yz), density);
    CacheTetrahedron(cellAddress, uint4(a.x, b.xyz), density);
}

[numthreads(4, 4, 4)]
void BuildSpacetimeCells(uint3 id : SV_DispatchThreadID)
{
    if (any(id >= uint3(_Cells, _CellsY, _Cells))) return;
    int3 cell = _Origin + (int3)id * _Step;
    float density[16];
    uint inside = 0;
    [unroll]
    for (uint i = 0; i < 8; i++)
    {
        int3 p = cell + CubeCorner(i) * _Step;
        density[i] = Value(p);
        density[i + 8] = _FieldNext.Load(int4(p, 0));
        inside += (density[i] < 0 ? 1 : 0) + (density[i + 8] < 0 ? 1 : 0);
    }
    if (inside == 0 || inside == 16) return;
    uint cellAddress = Address(cell);
    [loop]
    for (uint simplex = 0; simplex < 24; simplex++)
        CacheSimplex(cellAddress | (simplex << 27), SpacetimeAxes[simplex], density);
}

[numthreads(1, 1, 1)]
void WriteSpacetimeDispatch(uint3 id : SV_DispatchThreadID)
{
    uint count = _Counter[0];
    _SpacetimeDispatch.Store4(0, uint4((count + 63) / 64, 1, 1, count));
}

float3 NextGradient(int3 p)
{
    int3 lo = max(p - 1, 0);
    int3 hi = min(p + 1, _GridSize - 1);
    return float3(
        _FieldNext.Load(int4(hi.x, p.yz, 0)) - _FieldNext.Load(int4(lo.x, p.yz, 0)),
        _FieldNext.Load(int4(p.x, hi.y, p.z, 0)) - _FieldNext.Load(int4(p.x, lo.y, p.z, 0)),
        _FieldNext.Load(int4(p.xy, hi.z, 0)) - _FieldNext.Load(int4(p.xy, lo.z, 0)));
}

struct HyperVertex
{
    float3 position;
    float time;
    float3 normal;
};

float CornerDensity(int3 cell, uint corner)
{
    int3 p = cell + CubeCorner(corner & 7) * _Step;
    return corner < 8 ? Value(p) : _FieldNext.Load(int4(p, 0));
}

float3 SimplexSpatialGradient(int3 cell, uint4 axis)
{
    float3 gradient = 0;
    uint corner = 0;
    float previous = CornerDensity(cell, corner);
    [unroll]
    for (uint i = 0; i < 4; i++)
    {
        corner |= axis[i];
        float next = CornerDensity(cell, corner);
        gradient += (next - previous) * CubeCorner(axis[i] & 7);
        previous = next;
    }
    return gradient;
}

HyperVertex LoadHyperVertex(int3 cell, uint edge)
{
    uint a = FirstCorner(edge), b = LastCorner(edge);
    int3 p = cell + CubeCorner(a & 7) * _Step;
    int3 q = cell + CubeCorner(b & 7) * _Step;
    float da = a < 8 ? Value(p) : _FieldNext.Load(int4(p, 0));
    float db = b < 8 ? Value(q) : _FieldNext.Load(int4(q, 0));
    float fraction = CrossingWeight(da, db);
    float3 ga = a < 8 ? Gradient(p) : NextGradient(p);
    float3 gb = b < 8 ? Gradient(q) : NextGradient(q);
    float3 g = lerp(ga, gb, fraction);

    HyperVertex vertex;
    vertex.position = lerp((float3)p, (float3)q, fraction);
    vertex.time = lerp(a >> 3, b >> 3, fraction);
    vertex.normal = g * rsqrt(max(dot(g, g), 1e-12));
    return vertex;
}

SurfaceVertex IntersectTime(HyperVertex a, HyperVertex b)
{
    float fraction = (_SliceTime - a.time) / (b.time - a.time);
    SurfaceVertex vertex;
    vertex.position = lerp(a.position, b.position, fraction);
    vertex.normal = lerp(a.normal, b.normal, fraction);
    return vertex;
}

void EmitDynamicTriangle(SurfaceVertex a, SurfaceVertex b, SurfaceVertex c, float3 outward)
{
    float3 face = cross(b.position - a.position, c.position - a.position);
    float areaSquared = dot(face, face);
    if (areaSquared < 1e-16) return;
    bool reverse = dot(face, outward) < 0;
    float3 fallback = face * rsqrt(areaSquared) * (reverse ? -1 : 1);
    uint vertex = ReserveTriangles(1) * 3;
    StoreSurfaceVertex(vertex, a, fallback);
    StoreSurfaceVertex(vertex + 1, b, fallback);
    StoreSurfaceVertex(vertex + 2, c, fallback);
    _Indices.Store3(vertex * 4, vertex + (reverse ? uint3(0, 2, 1) : uint3(0, 1, 2)));
}

ByteAddressBuffer _SpacetimeWork;

[numthreads(64, 1, 1)]
void SliceSpacetimeCells(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= _SpacetimeWork.Load(12)) return;
    uint2 record = _SpacetimeTetrahedra[id.x];
    uint address = record.x & 0x07ffffff;
    int3 cell = int3(address % _GridSize.x, (address / _GridSize.x) % _GridSize.y,
                     address / (_GridSize.x * _GridSize.y));
    HyperVertex a = LoadHyperVertex(cell, record.y & 255);
    HyperVertex d = LoadHyperVertex(cell, record.y >> 24);
    if (_SliceTime < a.time || _SliceTime >= d.time) return;
    HyperVertex b = LoadHyperVertex(cell, (record.y >> 8) & 255);
    HyperVertex c = LoadHyperVertex(cell, (record.y >> 16) & 255);
    float3 outward = SimplexSpatialGradient(cell, SpacetimeAxes[record.x >> 27]);

    // The four dynamic triangles are encoded by the four time-ordered vertices.
    SurfaceVertex ad = IntersectTime(a, d);
    if (_SliceTime < b.time)
        EmitDynamicTriangle(IntersectTime(a, b), IntersectTime(a, c), ad, outward);
    else if (_SliceTime < c.time)
    {
        SurfaceVertex ac = IntersectTime(a, c);
        SurfaceVertex bd = IntersectTime(b, d);
        EmitDynamicTriangle(ac, ad, IntersectTime(b, c), outward);
        EmitDynamicTriangle(IntersectTime(b, c), ad, bd, outward);
    }
    else
        EmitDynamicTriangle(ad, IntersectTime(b, d), IntersectTime(c, d), outward);
}
