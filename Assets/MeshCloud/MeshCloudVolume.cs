using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Serialization;

namespace TA.MeshCloud
{
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Mesh Cloud Volume")]
    public sealed partial class MeshCloudVolume : MonoBehaviour
    {
        enum CloudShape
        {
            Cumulus,
            CloudLayer,
            PhotonLayer,
            PhotonCongestus,
            PhotonCloudLayers,
            PhotonWorldWeather
        }
        enum LodMode
        {
            Anchor,
            OrthographicScreen
        }
        enum ExtractionMethod
        {
            MarchingCubes,
            SpacetimeSlices,
            MarchingTetrahedra,
            DiamondLod,
            ScholzDiamondLod,
            [InspectorName("Marching Tetrahedra LOD")]
            MarchingTetrahedraLod,
            [InspectorName("Uniform BCC Marching Tetrahedra")]
            UniformBccMarchingTetrahedra
        }

        const int MaxLodLevels = 4;
        static readonly Color[] LodColors =
        {
            new Color(0.19f, 0.82f, 1),
            new Color(0.74f, 0.47f, 1),
            new Color(0.38f, 0.82f, 0.57f),
            new Color(0.96f, 0.42f, 0.62f)
        };

        const int TableWords = 256 * 6 + 512 * 13;
        static readonly int[] FaceX = { -1, 1, 0, 0 };
        static readonly int[] FaceZ = { 0, 0, -1, 1 };
        static readonly int LodTint = Shader.PropertyToID("_LodTint");
        static readonly int ShowLod = Shader.PropertyToID("_ShowLod");
        static readonly int CloudDensity = Shader.PropertyToID("_CloudDensity");
        static readonly int InverseFieldSize = Shader.PropertyToID("_InverseFieldSize");
        static readonly int ShapeScale = Shader.PropertyToID("_ShapeScale");

        [Header("Volume")]
        [SerializeField] CloudShape shape;
        [SerializeField, Range(3, 15)] int chunksAcross = 3;
        [SerializeField, Min(0.1f)] float chunkSize = 16;
        [SerializeField, Range(1, 4), Tooltip("Volume height in chunk sizes. The volume is centered on the object's local Y origin.")]
        int verticalChunks = 1;
        [SerializeField, Range(8, 32)] int fineCells = 24;
        [SerializeField, Range(-1.5f, 1.5f)] float coverage;
        [SerializeField, Range(0, 2)] float detail = 0.75f;
        [SerializeField] Material materialOverride;

        [Header("Photon Shape")]
        [SerializeField] Material photonProfile;
        [SerializeField, Range(0.02f, 0.7f)] float photonIsoDensity = 0.16f;
        [SerializeField, Tooltip("Local Y offset from the Photon cloud base, in Unity units.")]
        float photonBaseOffset;
        [SerializeField, Range(0.25f, 4)] float photonLayerDepth = 1;
        [SerializeField, Range(0, 1), Tooltip("Adds a continuous low-cloud deck before Photon altitude shaping and erosion.")]
        float photonDeck;
        [SerializeField, Min(0), Tooltip("Extra low-cloud thickness driven by the coverage texture, in Unity units.")]
        float photonDeckRelief;

        [Header("World Cloud Weather")]
        [SerializeField, Min(1)] float weatherScale = 460;
        [SerializeField] float deckCoreHeight = -64;
        [SerializeField, Min(1)] float thinDeckThickness = 38;
        [SerializeField, Min(0)] float deckThicknessVariation = 96;
        [SerializeField, Range(0, 1)] float convection = 0.85f;

        [Header("Photon Middle Clouds")]
        [SerializeField, Min(1)] float middleCloudAltitude = 3200;
        [SerializeField, Min(0.01f)] float middleCloudThickness = 0.15f;
        [SerializeField, Range(0, 2)] float middleCloudCoverage = 1;
        [SerializeField, Min(0.01f)] float middleCloudSize = 1;
        [SerializeField, Range(0, 2)] float middleCloudDetail = 1.5f;

        [Header("Photon Cumulus Congestus")]
        [SerializeField, Min(1)] float congestusAltitude = 400;
        [SerializeField, Min(0.01f), Tooltip("Photon thickness multiplier. Layer depth in Photon meters is Altitude × Thickness.")]
        float congestusThickness = 32;
        [SerializeField, Range(0, 2)] float congestusCoverage = 1;
        [SerializeField, Min(0.01f)] float congestusSize = 1;
        [SerializeField, Range(0, 2)] float congestusDetail = 1;
        [SerializeField, Min(0)] float cumulusWindSpeed = 25;
        [SerializeField, Range(0, 360)] float cumulusWindAngle = 30;

        [Header("Photon Weather")]
        [SerializeField, Range(0, 1)] float weatherTemperature = 0.88f;
        [SerializeField, Range(0, 1)] float weatherHumidity = 0.56f;
        [SerializeField, Range(0, 1)] float weatherWind = 0.95f;
        [SerializeField, Range(0, 2)] float weatherLowCloudCoverage = 1;

        [Header("Photon Atmosphere Placement")]
        [SerializeField, Min(1)] float photonMetersPerUnit = 120;
        [SerializeField, Tooltip("Local Y position of Photon sea level, in Unity units.")]
        float congestusSeaLevel = -48;
        [SerializeField, Tooltip("Position of this volume in Photon's 30–50 km distance band, in Photon meters.")]
        Vector2 congestusOrigin = new Vector2(0, 40000);
        [FormerlySerializedAs("towerHeight"), SerializeField, HideInInspector]
        float legacyTowerHeight;

        [Header("LOD")]
        [SerializeField] LodMode lodMode;
        [SerializeField, Range(1, MaxLodLevels)] int lodLevels = 2;
        [SerializeField, Range(1, 4)] int lodRingWidth = 1;
        [SerializeField] Camera lodCamera;
        [SerializeField, Min(1)] float maxCoarseCellPixels = 20;
        [SerializeField] Transform lodAnchor;
        [SerializeField, Range(0, 3)] int fineSpan = 1;
        [SerializeField] bool stitchLod = true;
        [SerializeField] bool showLod;

        [Header("Wind")]
        [SerializeField] bool animate = true;
        [SerializeField] Vector3 wind = new Vector3(0.8f, 0.1f, 0.35f);
        [SerializeField, Range(1, 60)] float updatesPerSecond = 15;

        [Header("Surface Extraction")]
        [Tooltip("Marching Tetrahedra uses a fixed grid. Marching Tetrahedra LOD uses conforming longest-edge refinement. Diamond LOD extracts from hexahedral cells.")]
        [FormerlySerializedAs("spacetimeSlices")]
        [SerializeField] ExtractionMethod extractionMethod;

        sealed class Chunk
        {
            public GameObject Object;
            public MeshFilter Filter;
            public MeshRenderer Renderer;
            public Mesh Mesh;
            public GraphicsBuffer Vertices;
            public GraphicsBuffer Indices;
            public GraphicsBuffer ShellArguments;
            public GraphicsBuffer SpacetimeTetrahedra;
            public GraphicsBuffer SpacetimeWork;
            public GraphicsBuffer DiamondLeaves;
            public GraphicsBuffer DiamondEdges;
            public GraphicsBuffer DiamondEdgePoints;
            public GraphicsBuffer PaperRestVertices;
            public List<DiamondTet> UploadedDiamondLeaves;
            public int LodLevel = -1;
            public int Step;
            public int Mask = -1;
            public int Capacity;
            public int DiamondLeafCount, DiamondEdgeCount;
            public bool TetrahedralLodMesh;
        }

        readonly Dictionary<(int, int), Stack<DiamondBuffers>> diamondBufferPool = new();
        long pooledDiamondBytes;
        const long MaxPooledDiamondBytes = 64L * 1024 * 1024;

        sealed class DiamondBuffers
        {
            public Mesh Mesh;
            public GraphicsBuffer Vertices, Indices;

            public long ByteCount => (long)Vertices.count * Vertices.stride + (long)Indices.count * Indices.stride;

            public void Dispose()
            {
                Vertices.Dispose();
                Indices.Dispose();
                DestroyOwned(Mesh);
            }
        }

        readonly Plane[] lodFrustum = new Plane[6];
        Camera tetrahedralLodCamera;
        int tetrahedralScreenLevel;
        Chunk[] chunks = Array.Empty<Chunk>();
        MaterialPropertyBlock properties;
        ComputeShader compute;
        Material defaultMaterial;
        RenderTexture density;
        RenderTexture densityNext;
        RenderTexture previousDiamondDensity;
        GraphicsBuffer diamondRefreshDispatch, diamondRefreshWork;
        Vector3Int[] diamondRefreshGroups;
        int classifyDiamondRefreshKernel;
        GraphicsBuffer cases;
        GraphicsBuffer counter;
        int sampleKernel, samplePhotonKernel, resetKernel, regularKernel, transitionKernel, clearKernel, shellArgsKernel;
        int liveShellCount;
        int buildSpacetimeKernel, spacetimeWorkKernel, sliceSpacetimeKernel, tetrahedralKernel;
        int bccVertexKernel, bccTetrahedralKernel;
        ExtractionMethod allocatedExtraction;
        int sampledTimeInterval = -1;
        int resolution;
        int verticalResolution;
        Matrix4x4 sampledWeatherTransform;
        int layer;
        bool dirty = true;
        bool initializationFailed;
        bool warnedMissingPhotonProfile;
        float phase;
        float nextUpdate;

        void OnValidate()
        {
            chunksAcross = Mathf.Clamp(chunksAcross, 3, 15);
            verticalChunks = Mathf.Clamp(verticalChunks, 1, 4);
            lodLevels = Mathf.Clamp(lodLevels, 1, MaxLodLevels);
            lodRingWidth = Mathf.Clamp(lodRingWidth, 1, 4);
            int coarseStride = UsesTetrahedra || UsesBccTetrahedra ? 1 : 1 << (lodLevels - 1);
            // Every LOD must hit the same samples at the edge of its chunk.
            fineCells = Mathf.Clamp(Groups(fineCells, coarseStride) * coarseStride, 8, 32);
            dirty = true;
            initializationFailed = false;
        }

        void OnEnable()
        {
            if (shape == CloudShape.PhotonLayer && legacyTowerHeight > 0)
            {
                shape = CloudShape.PhotonCongestus;
                congestusThickness = legacyTowerHeight * photonMetersPerUnit / congestusAltitude;
                congestusSeaLevel = photonBaseOffset - chunkSize * (5f / 16f) - congestusAltitude / photonMetersPerUnit;
                legacyTowerHeight = 0;
            }
            dirty = true;
            initializationFailed = false;
            nextUpdate = 0;
        }

        bool UsesSpacetime => extractionMethod == ExtractionMethod.SpacetimeSlices;
        bool UsesTetrahedra => extractionMethod == ExtractionMethod.MarchingTetrahedra;
        bool UsesBccTetrahedra => extractionMethod == ExtractionMethod.UniformBccMarchingTetrahedra;
        bool UsesTetrahedralLod => extractionMethod == ExtractionMethod.MarchingTetrahedraLod;
        bool UsesDiamondLod => extractionMethod == ExtractionMethod.DiamondLod || UsesTetrahedralLod;
        bool UsesUniformGrid => UsesSpacetime || UsesTetrahedra || UsesBccTetrahedra;
        int SpatialResolution => UsesSpacetime ? Mathf.Min(fineCells, 8) : fineCells;
        int VerticalCellCount => shape == CloudShape.PhotonWorldWeather && extractionMethod == ExtractionMethod.MarchingCubes
            ? Mathf.Max(SpatialResolution * verticalChunks, 2 * (1 << (lodLevels - 1)))
            : SpatialResolution * verticalChunks;

        void Update() => RebuildIfNeeded();

        [ContextMenu("Rebuild Mesh Cloud")]
        public void Rebuild()
        {
            dirty = true;
            initializationFailed = false;
            RebuildIfNeeded();
        }

        void RebuildIfNeeded()
        {
            if (!isActiveAndEnabled || initializationFailed) return;
            if (extractionMethod == ExtractionMethod.ScholzDiamondLod)
            {
                if (compute != null) OnDisable();
                UpdatePaperCloud();
                return;
            }
            ReleasePaperCloud();
            if (compute == null && !Initialize()) return;
            bool gridChanged = chunks.Length != chunksAcross * chunksAcross ||
                               resolution != SpatialResolution || verticalResolution != VerticalCellCount ||
                               allocatedExtraction != extractionMethod;
            if ((gridChanged || density == null || !density.IsCreated() ||
                 (densityNext != null && !densityNext.IsCreated())) && !AllocateVolume()) return;

            int requestedShells = TryGetComponent(out BumpNoiseCloud shells) ? shells.LiveShellCount : 0;
            bool shellCountChanged = liveShellCount != requestedShells;
            liveShellCount = requestedShells;
            bool refreshLayer = layer != gameObject.layer;
            layer = gameObject.layer;
            bool running = Application.IsPlaying(gameObject) && animate;
            bool worldMoved = shape == CloudShape.PhotonWorldWeather && sampledWeatherTransform != transform.localToWorldMatrix;
            bool fieldChanged = dirty || worldMoved || (running && Time.time >= nextUpdate);
            bool compareDiamondDensity = fieldChanged && !dirty && UsesTetrahedralLod &&
                liveShellCount == 0 && !shellCountChanged && previousDiamondDensity != null &&
                previousDiamondDensity.IsCreated();
            bool spacetimeWindowChanged = false;
            if (UsesSpacetime)
            {
                float sampleRate = Mathf.Max(1, updatesPerSecond);
                double ticks = running ? Time.timeAsDouble * sampleRate : 0;
                int interval = (int)System.Math.Floor(ticks);
                compute.SetFloat("_SliceTime", Mathf.Clamp((float)(ticks - interval), 0.0001f, 0.9999f));
                if (dirty || worldMoved || sampledTimeInterval != interval)
                {
                    if (!dirty && !worldMoved && sampledTimeInterval == interval - 1)
                        (density, densityNext) = (densityNext, density);
                    else
                        SampleField(density, interval / sampleRate);
                    SampleField(densityNext, (interval + 1) / sampleRate);
                    compute.SetTexture(buildSpacetimeKernel, "_Field", density);
                    compute.SetTexture(buildSpacetimeKernel, "_FieldNext", densityNext);
                    compute.SetTexture(sliceSpacetimeKernel, "_Field", density);
                    compute.SetTexture(sliceSpacetimeKernel, "_FieldNext", densityNext);
                    sampledTimeInterval = interval;
                    spacetimeWindowChanged = true;
                    fieldChanged = true;
                }
                fieldChanged |= running;
            }
            else if (fieldChanged)
            {
                if (compareDiamondDensity)
                    Graphics.CopyTexture(density, previousDiamondDensity);
                phase = running ? Time.time : 0;
                if (running) nextUpdate = Time.time + 1 / updatesPerSecond;
                SampleField(density, phase);
                if (compareDiamondDensity)
                    ClassifyDiamondRefresh();
            }

            var (detailRegion, visibleLevel) = UsesUniformGrid ? (default(RectInt), 0) : SelectDetailRegion();
            if (UsesDiamondLod) UpdateDiamondFront(detailRegion, visibleLevel);
            int LevelAt(int x, int z) => UsesUniformGrid ? 0 : DetailLevelAt(detailRegion, visibleLevel, x, z);

            float spacing = chunkSize / resolution;
            float chunkCenter = (chunksAcross - 1) * 0.5f;
            for (int z = 0; z < chunksAcross; z++)
            for (int x = 0; x < chunksAcross; x++)
            {
                int index = x + z * chunksAcross;
                int level = LevelAt(x, z);
                int step = UsesDiamondLod ? 1 : 1 << level;
                int mask = 0;
                if (!UsesDiamondLod && level > 0 && stitchLod)
                {
                    for (int face = 0; face < 4; face++)
                        if (LevelAt(x + FaceX[face], z + FaceZ[face]) == level - 1) mask |= 1 << face;
                }

                Chunk chunk = chunks[index] ??= CreateChunk(x, z);
                if (refreshLayer) chunk.Object.layer = layer;
                bool diamondChanged = UsesDiamondLod && (chunk.Step != step ||
                    !SameLeaves(chunk.UploadedDiamondLeaves, diamondLeaves[index]));
                int leafCount = UsesDiamondLod ? diamondLeaves[index].Count : 0;
                int sharedVertices = UsesTetrahedralLod ? diamondEdgePoints[index].Count / 2 + 1 : 0;
                int leafCapacity = UsesTetrahedralLod ? Groups(leafCount, 64) * 64 : leafCount;
                int vertexCapacity = UsesTetrahedralLod ? Groups(sharedVertices - 1, 64) * 64 + 1 : 0;
                bool lodChanged = chunk.Step != step || (diamondChanged && (UsesTetrahedralLod
                    ? chunk.Capacity != leafCapacity * 2 || chunk.Mesh.vertexCount != vertexCapacity
                    : chunk.DiamondLeaves?.count != leafCapacity));
                if (diamondChanged && UsesTetrahedralLod) CacheDiamondTopology(chunk);
                if (lodChanged) AllocateMesh(chunk, step, leafCapacity, vertexCapacity);
                if (diamondChanged)
                {
                    chunk.DiamondLeafCount = leafCount;
                    chunk.DiamondEdgeCount = sharedVertices - 1;
                    if (UsesTetrahedralLod)
                        BindDiamondTopology(chunk, index);
                    else
                        chunk.DiamondLeaves.SetData(diamondLeaves[index]);
                }
                if (UsesDiamondLod) chunk.UploadedDiamondLeaves = diamondLeaves[index];
                if (dirty || lodChanged || shellCountChanged)
                    chunk.Renderer.forceRenderingOff = liveShellCount > 0;
                // The displayed front can remain finer than the current setting while
                // the replacement front builds. Give it the finest diagnostic tint.
                if (UsesTetrahedralLod)
                    level = Mathf.Max(0, TetrahedralLodDepth - diamondTargets[index] / 3);
                if (dirty || lodChanged || diamondChanged || chunk.LodLevel != level)
                {
                    chunk.LodLevel = level;
                    Vector3 center = new Vector3(x - chunkCenter, 0, z - chunkCenter) * chunkSize;
                    chunk.Mesh.bounds = new Bounds(center, LocalChunkSize(Vector3.one * (step * spacing)));
                    chunk.Renderer.sharedMaterial = materialOverride != null ? materialOverride : defaultMaterial;
                    properties.SetFloat(ShowLod, showLod ? 1 : 0);
                    properties.SetColor(LodTint, LodColors[level]);
                    properties.SetTexture(CloudDensity, density);
                    properties.SetVector(InverseFieldSize, new Vector4(
                        1f / (density.width * spacing), 1f / (density.height * spacing),
                        1f / (density.volumeDepth * spacing), 0));
                    properties.SetFloat(ShapeScale, chunkSize / 16f);
                    chunk.Renderer.SetPropertyBlock(properties);
                }
                if (fieldChanged || lodChanged || diamondChanged || shellCountChanged || mask != chunk.Mask)
                {
                    chunk.Mask = mask;
                    BuildMesh(chunk, x, z, spacetimeWindowChanged || lodChanged,
                        compareDiamondDensity && !lodChanged && !diamondChanged);
                }
            }
            if (stagingDiamondFront != null && ReferenceEquals(stagingDiamondFront.Leaves, diamondLeaves))
                ReleaseStagedDiamondTopology();
            dirty = false;
        }

        internal void DrawShells(RenderParams parameters, Matrix4x4 matrix, float thickness)
        {
            GeometryUtility.CalculateFrustumPlanes(parameters.camera, lodFrustum);
            foreach (var chunk in chunks)
            {
                if (chunk?.ShellArguments == null) continue;
                parameters.worldBounds = BumpNoiseCloud.ExpandedWorldBounds(chunk.Mesh.bounds, matrix, thickness);
                if (GeometryUtility.TestPlanesAABB(lodFrustum, parameters.worldBounds))
                    Graphics.RenderMeshIndirect(parameters, chunk.Mesh, chunk.ShellArguments);
            }
        }

        int DetailLevelAt(RectInt region, int visibleLevel, int x, int z)
        {
            if (region.width == 0) return lodLevels - 1;
            int dx = Mathf.Max(region.xMin - x, x - region.xMax + 1);
            int dz = Mathf.Max(region.yMin - z, z - region.yMax + 1);
            int distance = Mathf.Max(0, Mathf.Max(dx, dz));
            return Mathf.Min(lodLevels - 1, visibleLevel + Groups(distance, lodRingWidth));
        }

        (RectInt region, int level) SelectDetailRegion()
        {
            Camera camera = lodCamera != null ? lodCamera : Camera.main;
            if (lodMode == LodMode.OrthographicScreen && camera != null && camera.orthographic)
                return SelectOrthographicRegion(camera);

            tetrahedralLodCamera = null;
            Transform anchor = lodAnchor != null ? lodAnchor : camera?.transform;
            Vector3 observer = anchor != null ? transform.InverseTransformPoint(anchor.position) : Vector3.zero;
            float centerOffset = (chunksAcross - fineSpan) * 0.5f;
            int firstX = Mathf.Clamp(Mathf.RoundToInt(observer.x / chunkSize + centerOffset), 0, chunksAcross - fineSpan);
            int firstZ = Mathf.Clamp(Mathf.RoundToInt(observer.z / chunkSize + centerOffset), 0, chunksAcross - fineSpan);
            return (new RectInt(firstX, firstZ, fineSpan, fineSpan), 0);
        }

        (RectInt region, int level) SelectOrthographicRegion(Camera camera)
        {
            var localToWorld = transform.localToWorldMatrix;
            Vector3 axisX = localToWorld.MultiplyVector(Vector3.right);
            Vector3 axisY = localToWorld.MultiplyVector(Vector3.up);
            Vector3 axisZ = localToWorld.MultiplyVector(Vector3.forward);
            Vector3 viewDirection = camera.transform.forward;

            // The projected edge length is constant across an orthographic view.
            float edgeX = Vector3.ProjectOnPlane(axisX, viewDirection).sqrMagnitude;
            float edgeY = Vector3.ProjectOnPlane(axisY, viewDirection).sqrMagnitude;
            float edgeZ = Vector3.ProjectOnPlane(axisZ, viewDirection).sqrMagnitude;
            float projectedScale = Mathf.Sqrt(Mathf.Max(edgeX, Mathf.Max(edgeY, edgeZ)));
            int lodResolution = UsesTetrahedralLod ? TetrahedralRootDivisions << TetrahedralLodDepth : resolution;
            float spacing = chunkSize / lodResolution;
            float pixelsPerUnit = camera.scaledPixelHeight / (2f * camera.orthographicSize);
            float fineEdgePixels = spacing * projectedScale * pixelsPerUnit;
            bool keepTetrahedralLevel = UsesTetrahedralLod && tetrahedralLodCamera == camera;
            int level = keepTetrahedralLevel ? Mathf.Min(tetrahedralScreenLevel, lodLevels - 1) : 0;
            // Allow the projected size to grow slightly before refining a coarse view again.
            const float refineThresholdScale = 1.1f;
            while (level > 0 && fineEdgePixels * (1 << level) > maxCoarseCellPixels * refineThresholdScale)
                level--;
            while (level + 1 < lodLevels && fineEdgePixels * (1 << (level + 1)) <= maxCoarseCellPixels)
                level++;
            if (UsesTetrahedralLod)
            {
                tetrahedralLodCamera = camera;
                tetrahedralScreenLevel = level;
            }
            if (level == lodLevels - 1) return (default, level);

            GeometryUtility.CalculateFrustumPlanes(camera, lodFrustum);
            float center = (chunksAcross - 1) * 0.5f;
            Vector3 localSize = LocalChunkSize(Vector3.one * ((1 << (level + 1)) * spacing));
            Vector3 worldSize = Abs(axisX) * localSize.x + Abs(axisY) * localSize.y + Abs(axisZ) * localSize.z;
            int xMin = chunksAcross, zMin = chunksAcross, xMax = -1, zMax = -1;
            for (int z = 0; z < chunksAcross; z++)
            for (int x = 0; x < chunksAcross; x++)
            {
                Vector3 localCenter = new Vector3(x - center, 0, z - center) * chunkSize;
                var bounds = new Bounds(localToWorld.MultiplyPoint3x4(localCenter), worldSize);
                if (!GeometryUtility.TestPlanesAABB(lodFrustum, bounds)) continue;
                xMin = Mathf.Min(xMin, x);
                zMin = Mathf.Min(zMin, z);
                xMax = Mathf.Max(xMax, x);
                zMax = Mathf.Max(zMax, z);
            }

            // Fill the rectangle to keep the transition boundary contiguous.
            return (xMax < 0 ? default : new RectInt(xMin, zMin, xMax - xMin + 1, zMax - zMin + 1), level);
        }

        Vector3 LocalChunkSize(Vector3 padding) => new Vector3(chunkSize, verticalResolution * chunkSize / resolution, chunkSize) + padding;

        static Vector3 Abs(Vector3 value) => new Vector3(Mathf.Abs(value.x), Mathf.Abs(value.y), Mathf.Abs(value.z));

        bool Initialize()
        {
            var source = Resources.Load<ComputeShader>("MeshCloud/CloudMesher");
            var table = Resources.Load<TextAsset>("MeshCloud/TransvoxelCases");
            var shader = Resources.Load<Shader>("MeshCloud/MeshCloudSurface");
            const GraphicsFormatUsage densityUsage =
                GraphicsFormatUsage.LoadStore | GraphicsFormatUsage.Sample | GraphicsFormatUsage.Linear;
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supports3DTextures ||
                !SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat, densityUsage) ||
                source == null || table == null || shader == null ||
                table.bytes.Length != TableWords * sizeof(uint))
            {
                Debug.LogError("Mesh Cloud requires compute shaders, a filterable R32 float 3D storage texture and the MeshCloud resources.", this);
                initializationFailed = true;
                return false;
            }

            compute = Instantiate(source);
            compute.hideFlags = HideFlags.HideAndDontSave;
            sampleKernel = compute.FindKernel("SampleCloud");
            samplePhotonKernel = compute.FindKernel("SamplePhotonCloud");
            resetKernel = compute.FindKernel("ResetOutput");
            classifyDiamondRefreshKernel = compute.FindKernel("ClassifyDiamondRefresh");
            regularKernel = compute.FindKernel("RegularCells");
            transitionKernel = compute.FindKernel("TransitionCells");
            clearKernel = compute.FindKernel("ClearUnused");
            shellArgsKernel = compute.FindKernel("WriteShellArguments");
            buildSpacetimeKernel = compute.FindKernel("BuildSpacetimeCells");
            spacetimeWorkKernel = compute.FindKernel("WriteSpacetimeDispatch");
            sliceSpacetimeKernel = compute.FindKernel("SliceSpacetimeCells");
            tetrahedralKernel = compute.FindKernel("MarchTetrahedralCells");
            bccVertexKernel = compute.FindKernel("WriteBccVertices");
            bccTetrahedralKernel = compute.FindKernel("MarchBccTetrahedra");
            diamondKernel = compute.FindKernel("DiamondHexahedra");
            diamondTetrahedralKernel = compute.FindKernel("DiamondTetrahedra");
            diamondVertexKernel = compute.FindKernel("DiamondTetrahedralVertices");

            var words = new uint[TableWords];
            Buffer.BlockCopy(table.bytes, 0, words, 0, TableWords * sizeof(uint));
            cases = new GraphicsBuffer(GraphicsBuffer.Target.Structured, TableWords, sizeof(uint));
            cases.SetData(words);
            counter = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            compute.SetBuffer(resetKernel, "_Counter", counter);
            compute.SetBuffer(regularKernel, "_Cases", cases);
            compute.SetBuffer(transitionKernel, "_Cases", cases);
            compute.SetBuffer(diamondKernel, "_Cases", cases);

            properties = new MaterialPropertyBlock();
            defaultMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            return true;
        }

        bool AllocateVolume()
        {
            if (UsesSpacetime && !SystemInfo.supportsIndirectArgumentsBuffer)
            {
                Debug.LogError("Space-time cloud slicing requires GPU indirect dispatch.", this);
                initializationFailed = true;
                return false;
            }
            int chunkTotal = chunksAcross * chunksAcross;
            int horizontal = chunksAcross * SpatialResolution + 1;
            int vertical = VerticalCellCount;
            var newDensity = new RenderTexture(horizontal, vertical + 1, 0, GraphicsFormat.R32_SFloat)
            {
                name = "Mesh Cloud Density",
                dimension = TextureDimension.Tex3D,
                volumeDepth = horizontal,
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            if (!newDensity.Create())
            {
                DestroyOwned(newDensity);
                Debug.LogError("Could not allocate the Mesh Cloud 3D density texture.", this);
                initializationFailed = true;
                return false;
            }
            ReleaseDensity();
            density = newDensity;
            if (UsesTetrahedralLod && SystemInfo.supportsIndirectArgumentsBuffer &&
                (SystemInfo.copyTextureSupport & CopyTextureSupport.Copy3D) != 0)
            {
                previousDiamondDensity = new RenderTexture(density.descriptor)
                {
                    name = "Previous Marching Tetrahedra Density",
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (previousDiamondDensity.Create())
                {
                    diamondRefreshDispatch = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments |
                        GraphicsBuffer.Target.Raw, chunkTotal * 12, sizeof(uint));
                    diamondRefreshWork = new GraphicsBuffer(GraphicsBuffer.Target.Structured, chunkTotal, 3 * sizeof(int));
                    diamondRefreshGroups = new Vector3Int[chunkTotal];
                }
            }
            if (UsesSpacetime)
            {
                densityNext = new RenderTexture(density.descriptor)
                {
                    name = "Mesh Cloud Next Density",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (!densityNext.Create())
                {
                    ReleaseDensity();
                    initializationFailed = true;
                    Debug.LogError("Could not allocate the next space-time density sample.", this);
                    return false;
                }
            }
            sampledTimeInterval = -1;
            if (allocatedExtraction == ExtractionMethod.MarchingTetrahedraLod && !UsesTetrahedralLod)
                ReleaseDiamondBufferPool();
            allocatedExtraction = extractionMethod;
            resolution = SpatialResolution;
            verticalResolution = vertical;
            if (chunks.Length != chunkTotal)
            {
                ReleaseChunks();
                chunks = new Chunk[chunkTotal];
            }
            compute.SetInts("_GridSize", horizontal, verticalResolution + 1, horizontal);
            compute.SetInt("_ChunkSize", resolution);
            compute.SetTexture(regularKernel, "_Field", density);
            compute.SetTexture(transitionKernel, "_Field", density);
            compute.SetTexture(tetrahedralKernel, "_Field", density);
            compute.SetTexture(bccVertexKernel, "_Field", density);
            compute.SetTexture(bccTetrahedralKernel, "_Field", density);
            compute.SetTexture(diamondKernel, "_Field", density);
            compute.SetTexture(diamondTetrahedralKernel, "_Field", density);
            compute.SetTexture(diamondVertexKernel, "_Field", density);
            compute.SetFloat("_DiamondToGrid", resolution / (DiamondRootSize * 192f));
            compute.SetFloat("_DiamondTetraToGrid", resolution / (float)DiamondRootSize);
            ReleaseDiamondFront();
            foreach (var chunk in chunks)
                if (chunk != null) chunk.Step = 0;
            dirty = true;
            return true;
        }

        void SampleField(RenderTexture target, float timePhase)
        {
            bool worldWeather = shape == CloudShape.PhotonWorldWeather;
            bool middleClouds = shape == CloudShape.PhotonCloudLayers;
            bool lowClouds = shape == CloudShape.PhotonLayer || middleClouds;
            bool congestus = shape == CloudShape.PhotonCongestus || middleClouds;
            bool photon = (lowClouds || congestus || worldWeather) && BindPhotonProfile();
            int kernel = photon ? samplePhotonKernel : sampleKernel;
            compute.SetInt("_PhotonLayers", (lowClouds ? 1 : 0) | (congestus ? 2 : 0) | (middleClouds ? 4 : 0) | (worldWeather ? 8 : 0));
            if (photon && (congestus || worldWeather)) BindCongestus();
            if (photon && middleClouds) BindMiddleClouds();
            if (worldWeather) BindWorldWeather();
            compute.SetInt("_Shape", shape == CloudShape.Cumulus ? 0 : 1);
            compute.SetFloat("_Spacing", chunkSize / resolution);
            compute.SetFloat("_TimePhase", timePhase);
            compute.SetFloat("_Coverage", coverage);
            compute.SetFloat("_Detail", detail);
            compute.SetVector("_Wind", wind);
            int horizontal = Groups(chunksAcross * resolution + 1, 4);
            compute.SetTexture(kernel, "_Density", target);
            compute.Dispatch(kernel, horizontal, Groups(verticalResolution + 1, 4), horizontal);
        }

        bool BindPhotonProfile()
        {
            if (photonProfile == null || !photonProfile.HasProperty("_Map") ||
                !photonProfile.HasProperty("_Bubbly") || !photonProfile.HasProperty("_Swirley") ||
                !photonProfile.HasProperty("_Coverage") || !photonProfile.HasProperty("_Stratus") ||
                !photonProfile.HasProperty("_Size") || !photonProfile.HasProperty("_Thickness") ||
                !photonProfile.HasProperty("_Detail") || !photonProfile.HasProperty("_Offset") ||
                photonProfile.GetTexture("_Map") is not Texture2D map ||
                photonProfile.GetTexture("_Bubbly") is not Texture3D bubbly ||
                photonProfile.GetTexture("_Swirley") is not Texture3D swirley)
            {
                if (!warnedMissingPhotonProfile)
                    Debug.LogWarning("Assign a material from PhotonCloudShapes to Photon Profile. Using the procedural cloud layer until a valid profile is assigned.", this);
                warnedMissingPhotonProfile = true;
                return false;
            }

            warnedMissingPhotonProfile = false;
            compute.SetTexture(samplePhotonKernel, "_PhotonMap", map);
            compute.SetTexture(samplePhotonKernel, "_PhotonBubbly", bubbly);
            compute.SetTexture(samplePhotonKernel, "_PhotonSwirley", swirley);
            compute.SetVector("_PhotonProfile", new Vector4(
                Mathf.Clamp01(photonProfile.GetFloat("_Coverage") + coverage * 0.2f),
                Mathf.Clamp01(photonProfile.GetFloat("_Stratus")),
                Mathf.Max(photonProfile.GetFloat("_Size"), 0.2f),
                Mathf.Clamp(photonProfile.GetFloat("_Thickness"), 0.08f, 1f)));
            compute.SetFloat("_PhotonErosion", Mathf.Max(0, photonProfile.GetFloat("_Detail")) * detail);
            compute.SetFloat("_PhotonIsoDensity", photonIsoDensity);
            compute.SetFloat("_PhotonDeck", photonDeck);
            compute.SetFloat("_PhotonDeckRelief", photonDeckRelief * (16f / chunkSize));
            compute.SetVector("_PhotonOffset", photonProfile.GetVector("_Offset"));
            float toShape = 16f / chunkSize;
            compute.SetVector("_PhotonVertical", new Vector4(-5 + photonBaseOffset * toShape, photonLayerDepth, 0, 0));
            return true;
        }

        void BindWorldWeather()
        {
            sampledWeatherTransform = transform.localToWorldMatrix;
            compute.SetMatrix("_WeatherLocalToWorld", sampledWeatherTransform);
            int stride = UsesTetrahedra || UsesBccTetrahedra ? 1 : 1 << (lodLevels - 1);
            float spacing = chunkSize / resolution;
            float halfHeight = verticalResolution * spacing * 0.5f;
            // Place the protected core on an interior plane sampled by all LODs.
            float coarseSpacing = spacing * stride;
            int plane = Mathf.Clamp(Mathf.RoundToInt((deckCoreHeight + halfHeight) / coarseSpacing),
                1, verticalResolution / stride - 1);
            float coreY = plane * coarseSpacing - halfHeight;
            float shapeUnits = 16f / chunkSize;
            compute.SetVector("_WorldWeather", new Vector4(weatherScale, coreY * shapeUnits,
                thinDeckThickness * shapeUnits, deckThicknessVariation * shapeUnits));
            compute.SetFloat("_Convection", convection);
        }

        void BindCongestus()
        {
            float angle = cumulusWindAngle * Mathf.Deg2Rad;
            compute.SetVector("_CongestusWind", new Vector4(Mathf.Cos(angle) * cumulusWindSpeed,
                Mathf.Sin(angle) * cumulusWindSpeed, 0, 0));
            compute.SetVector("_CongestusProfile", new Vector4(
                congestusAltitude, congestusAltitude * congestusThickness, congestusCoverage, congestusSize));
            compute.SetVector("_CongestusSpace", new Vector4(photonMetersPerUnit * chunkSize / 16f,
                -congestusSeaLevel * photonMetersPerUnit, congestusOrigin.x, congestusOrigin.y));
            compute.SetFloat("_CongestusDetail", congestusDetail);
            compute.SetFloat("_CongestusBlend", CongestusWeatherBlend());
        }

        void BindMiddleClouds()
        {
            // Photon include/weather/clouds.glsl, middle altitude coverage and shape mix.
            float stratus = Mathf.SmoothStep(0, 1, Mathf.Clamp01((0.5f - weatherTemperature) / 0.16f));
            float humidity = 0.5f + 0.5f * Mathf.Clamp01((weatherHumidity - 0.4f) / 0.6f);
            float windWeight = Mathf.Clamp01((weatherWind - 0.4f) / 0.26f);
            float temperature = Mathf.Clamp01((1 - weatherTemperature) / 0.2f);
            float cumulus = humidity * windWeight * temperature;
            float layer = Mathf.Clamp01((weatherWind * weatherHumidity - 0.25f) / 0.2f);
            float low = Mathf.Clamp01(Mathf.Lerp(0.5f * cumulus, layer, stratus)) * middleCloudCoverage;
            float high = Mathf.Clamp01(Mathf.Lerp(1.5f * cumulus, layer, stratus)) * middleCloudCoverage;
            compute.SetVector("_MiddleCoverage", new Vector4(Mathf.Clamp01(low), Mathf.Clamp01(high), stratus, 0));
            compute.SetVector("_MiddleProfile", new Vector4(
                middleCloudAltitude, middleCloudAltitude * middleCloudThickness, middleCloudSize, middleCloudDetail));
        }

        float CongestusWeatherBlend()
        {
            // Photon include/weather/clouds.glsl, with explicit weather inputs.
            float temperature = Mathf.Clamp01((weatherTemperature - 0.5f) * 2);
            float humidity = Mathf.Clamp01((weatherHumidity - 0.3f) / 0.6f);
            float stratus = Dampen(Mathf.Clamp01(1 - 2 * weatherTemperature)) * Dampen(1 - weatherWind);
            float lowCloudTemperature = 1 - 0.15f * Mathf.Clamp01((weatherTemperature - 0.6f) / 0.4f);
            float lowCloudHumidity = 0.4f * weatherHumidity + 0.5f * weatherHumidity * weatherHumidity;
            float lowCloud = lowCloudTemperature * lowCloudHumidity + 0.3f * stratus * stratus;
            float variation = 0.1f + 0.1f * weatherWind;
            float low = Mathf.Clamp01(lowCloud - 0.1f * variation);
            float high = Mathf.Clamp01(lowCloud + variation);
            float coverage = (0.66f * low + 0.33f * high) * weatherLowCloudCoverage;
            float suppressed = Mathf.Clamp01((coverage - 0.45f) / 0.05f);
            float strength = temperature * humidity * weatherWind * weatherWind;
            return Mathf.Clamp01(1.5f * Dampen(Dampen(strength)) * (1 - suppressed));
        }

        static float Dampen(float value) => value * (2 - value);

        Chunk CreateChunk(int x, int z)
        {
            var child = new GameObject($"Cloud Chunk {x},{z}")
            {
                hideFlags = HideFlags.HideAndDontSave,
                layer = layer
            };
            child.transform.SetParent(transform, false);
            var filter = child.AddComponent<MeshFilter>();
            var renderer = child.AddComponent<MeshRenderer>();
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return new Chunk { Object = child, Filter = filter, Renderer = renderer };
        }

        void AllocateMesh(Chunk chunk, int step, int diamondLeafCount, int sharedVertices)
        {
            if (UsesTetrahedralLod) PoolDiamondBuffers(chunk);
            ReleaseMesh(chunk);
            chunk.TetrahedralLodMesh = UsesTetrahedralLod;
            var key = (diamondLeafCount, sharedVertices);
            if (UsesTetrahedralLod && diamondBufferPool.TryGetValue(key, out var available) &&
                available.TryPop(out var buffers))
            {
                pooledDiamondBytes -= buffers.ByteCount;
                if (available.Count == 0) diamondBufferPool.Remove(key);
                chunk.Step = step;
                chunk.Capacity = diamondLeafCount * 2;
                chunk.Mesh = buffers.Mesh;
                chunk.Mesh.name = chunk.Object.name;
                chunk.Vertices = buffers.Vertices;
                chunk.Indices = buffers.Indices;
                chunk.Filter.sharedMesh = chunk.Mesh;
                return;
            }
            int cells = resolution / step;
            int cellsY = verticalResolution / step;
            // Worst-case table counts keep the cloud complete even at high detail.
            // A chunk outside the next finer rectangle meets it along at most one face.
            int transitionBudget = step > 1 ? cells * cellsY * 12 : 0;
            int cellCount = cells * cells * cellsY;
            // Each of the 24 space-time simplices yields up to three tetrahedra, with up to two slice triangles each.
            const int MaxTetrahedraPerCell = 24 * 3;
            int trianglesPerCell = extractionMethod switch
            {
                ExtractionMethod.SpacetimeSlices => 2 * MaxTetrahedraPerCell,
                ExtractionMethod.MarchingTetrahedra => 6 * 2,
                ExtractionMethod.UniformBccMarchingTetrahedra => 12 * 2,
                _ => 5
            };
            int capacity = UsesDiamondLod ? diamondLeafCount * (UsesTetrahedralLod ? 2 : HexesPerTet * 5)
                : cellCount * trianglesPerCell + transitionBudget;
            if (UsesBccTetrahedra)
                capacity += 8 * (2 * cells * cellsY + cells * cells); // Three possible positive boundary faces.
            int indexCount = capacity * 3;
            int vertexCount = UsesTetrahedralLod ? sharedVertices
                : UsesBccTetrahedra ? 1 + 3 * (cells + 1) * (cellsY + 1) * (cells + 1) +
                    11 * (cells + 2) * (cellsY + 2) * (cells + 2)
                : UsesTetrahedra ? (cells + 1) * (cells + 1) * (cellsY + 1) * 7 + 1 : indexCount;
            var mesh = new Mesh { name = chunk.Object.name, hideFlags = HideFlags.HideAndDontSave };
            mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            mesh.indexBufferTarget |= GraphicsBuffer.Target.Raw;
            mesh.SetVertexBufferParams(vertexCount,
                new VertexAttributeDescriptor(VertexAttribute.Position, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.Normal, VertexAttributeFormat.Float32, 3),
                new VertexAttributeDescriptor(VertexAttribute.TexCoord0, VertexAttributeFormat.Float32, 1));
            mesh.SetIndexBufferParams(indexCount, IndexFormat.UInt32);
            mesh.SetSubMesh(0, new SubMeshDescriptor(0, indexCount) { vertexCount = vertexCount },
                MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices);
            chunk.Step = step;
            chunk.Capacity = capacity;
            chunk.Mesh = mesh;
            chunk.Vertices = mesh.GetVertexBuffer(0);
            chunk.Indices = mesh.GetIndexBuffer();
            if (UsesDiamondLod && !UsesTetrahedralLod)
                chunk.DiamondLeaves = new GraphicsBuffer(GraphicsBuffer.Target.Structured, diamondLeafCount, DiamondTetStride);
            if (UsesSpacetime)
            {
                chunk.SpacetimeTetrahedra = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                    cellCount * MaxTetrahedraPerCell, 2 * sizeof(uint));
                chunk.SpacetimeWork = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw,
                    1, 4 * sizeof(uint));
            }
            chunk.Filter.sharedMesh = mesh;
        }

        static GraphicsBuffer CreateDiamondTopologyBuffer<T>(IReadOnlyList<T> data, int stride)
            where T : unmanaged
        {
            // Topology is read-only for its lifetime. Never overwrite a mapped buffer
            // that a previous frame's compute dispatch may still be reading.
            var replacement = new GraphicsBuffer(GraphicsBuffer.Target.Structured,
                GraphicsBuffer.UsageFlags.LockBufferForWrite, data.Count, stride);
            try
            {
                NativeArray<T> mapped = replacement.LockBufferForWrite<T>(0, data.Count);
                try
                {
                    if (data is T[] array) NativeArray<T>.Copy(array, mapped);
                    else if (data is List<T> list)
                        for (int i = 0; i < list.Count; i++) mapped[i] = list[i];
                }
                finally
                {
                    replacement.UnlockBufferAfterWrite<T>(data.Count);
                }
            }
            catch
            {
                replacement.Dispose();
                throw;
            }
            return replacement;
        }

        void BindOutput(int kernel, Chunk chunk, bool writeVertices)
        {
            compute.SetBuffer(kernel, "_Counter", counter);
            compute.SetBuffer(kernel, "_Indices", chunk.Indices);
            if (writeVertices) compute.SetBuffer(kernel, "_Vertices", chunk.Vertices);
        }

        void ClassifyDiamondRefresh()
        {
            for (int i = 0; i < chunks.Length; i++)
            {
                Chunk chunk = chunks[i];
                diamondRefreshGroups[i] = chunk == null ? default
                    : new Vector3Int(Groups(chunk.DiamondEdgeCount, 64), Groups(chunk.DiamondLeafCount, 64),
                        Groups(chunk.Capacity, 64));
            }
            diamondRefreshWork.SetData(diamondRefreshGroups);
            compute.SetInt("_DiamondRefreshAcross", chunksAcross);
            compute.SetTexture(classifyDiamondRefreshKernel, "_Field", density);
            compute.SetTexture(classifyDiamondRefreshKernel, "_PreviousDiamondDensity", previousDiamondDensity);
            compute.SetBuffer(classifyDiamondRefreshKernel, "_DiamondRefreshWork", diamondRefreshWork);
            compute.SetBuffer(classifyDiamondRefreshKernel, "_DiamondRefreshDispatch", diamondRefreshDispatch);
            compute.Dispatch(classifyDiamondRefreshKernel, chunksAcross, chunksAcross, 1);
        }

        void BuildMesh(Chunk chunk, int x, int z, bool rebuildSpacetimeWindow, bool compareDiamondDensity = false)
        {
            int cells = resolution / chunk.Step;
            int cellsY = verticalResolution / chunk.Step;
            compute.SetInts("_Origin", x * resolution, 0, z * resolution);
            compute.SetInt("_Step", chunk.Step);
            compute.SetInt("_Cells", cells);
            compute.SetInt("_CellsY", cellsY);
            compute.SetInt("_TransitionMask", chunk.Mask);
            compute.SetInt("_Capacity", chunk.Capacity);

            int groups = Groups(cells, 4);
            if (UsesSpacetime && rebuildSpacetimeWindow)
            {
                compute.Dispatch(resetKernel, 1, 1, 1);
                compute.SetBuffer(buildSpacetimeKernel, "_Counter", counter);
                compute.SetBuffer(buildSpacetimeKernel, "_SpacetimeTetrahedra", chunk.SpacetimeTetrahedra);
                compute.Dispatch(buildSpacetimeKernel, groups, Groups(cellsY, 4), groups);
                compute.SetBuffer(spacetimeWorkKernel, "_Counter", counter);
                compute.SetBuffer(spacetimeWorkKernel, "_SpacetimeDispatch", chunk.SpacetimeWork);
                compute.Dispatch(spacetimeWorkKernel, 1, 1, 1);
            }

            compute.Dispatch(resetKernel, 1, 1, 1);
            uint refreshOffset = (uint)(x + z * chunksAcross) * 48;
            if (UsesDiamondLod)
            {
                int kernel = UsesTetrahedralLod ? diamondTetrahedralKernel : diamondKernel;
                BindOutput(kernel, chunk, !UsesTetrahedralLod);
                compute.SetInt("_DiamondLeafCount", chunk.DiamondLeafCount);
                compute.SetBuffer(kernel, "_DiamondLeaves", chunk.DiamondLeaves);
                if (UsesTetrahedralLod)
                {
                    int edgeCount = chunk.DiamondEdgeCount;
                    compute.SetInt("_DiamondEdgeCount", edgeCount);
                    compute.SetBuffer(diamondVertexKernel, "_DiamondEdgePoints", chunk.DiamondEdgePoints);
                    compute.SetBuffer(diamondVertexKernel, "_Vertices", chunk.Vertices);
                    if (compareDiamondDensity)
                        compute.DispatchIndirect(diamondVertexKernel, diamondRefreshDispatch, refreshOffset);
                    else
                        compute.Dispatch(diamondVertexKernel, Groups(edgeCount, 64), 1, 1);
                    compute.SetBuffer(kernel, "_DiamondEdges", chunk.DiamondEdges);
                }
                int work = chunk.DiamondLeafCount * (UsesTetrahedralLod ? 1 : HexesPerTet);
                if (compareDiamondDensity)
                    compute.DispatchIndirect(kernel, diamondRefreshDispatch, refreshOffset + 16);
                else
                    compute.Dispatch(kernel, Groups(work, 64), 1, 1);
            }
            else if (UsesSpacetime)
            {
                BindOutput(sliceSpacetimeKernel, chunk, true);
                compute.SetBuffer(sliceSpacetimeKernel, "_SpacetimeTetrahedra", chunk.SpacetimeTetrahedra);
                compute.SetBuffer(sliceSpacetimeKernel, "_SpacetimeWork", chunk.SpacetimeWork);
                compute.DispatchIndirect(sliceSpacetimeKernel, chunk.SpacetimeWork);
            }
            else if (UsesBccTetrahedra)
            {
                compute.SetBuffer(bccVertexKernel, "_Vertices", chunk.Vertices);
                int edgeGroups = Groups(cells + 2, 4);
                compute.Dispatch(bccVertexKernel, edgeGroups, Groups(cellsY + 2, 4), edgeGroups);
                BindOutput(bccTetrahedralKernel, chunk, false);
                compute.Dispatch(bccTetrahedralKernel, groups, Groups(cellsY, 4), groups);
            }
            else
            {
                int kernel = UsesTetrahedra ? tetrahedralKernel : regularKernel;
                int latticeBoundary = UsesTetrahedra ? 1 : 0;
                int cellGroups = Groups(cells + latticeBoundary, 4);
                BindOutput(kernel, chunk, true);
                compute.Dispatch(kernel, cellGroups, Groups(cellsY + latticeBoundary, 4), cellGroups);
            }
            if (chunk.Mask != 0)
            {
                BindOutput(transitionKernel, chunk, true);
                groups = Groups(cells, 8);
                for (int face = 0; face < 4; face++)
                {
                    if ((chunk.Mask & (1 << face)) == 0) continue;
                    compute.SetInt("_Face", face);
                    compute.Dispatch(transitionKernel, groups, Groups(cellsY, 8), 1);
                }
            }

            if (liveShellCount > 0)
            {
                chunk.ShellArguments ??= new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw,
                    1, GraphicsBuffer.IndirectDrawIndexedArgs.size);
                compute.SetInt("_ShellInstanceCount", liveShellCount);
                compute.SetBuffer(shellArgsKernel, "_Counter", counter);
                compute.SetBuffer(shellArgsKernel, "_ShellArguments", chunk.ShellArguments);
                compute.Dispatch(shellArgsKernel, 1, 1, 1);
            }
            else
            {
                BindOutput(clearKernel, chunk, false);
                if (compareDiamondDensity)
                    compute.DispatchIndirect(clearKernel, diamondRefreshDispatch, refreshOffset + 32);
                else
                    compute.Dispatch(clearKernel, Groups(chunk.Capacity, 64), 1, 1);
                chunk.ShellArguments?.Dispose();
                chunk.ShellArguments = null;
            }
        }

        static int Groups(int count, int tile) => (count + tile - 1) / tile;

        void OnDisable()
        {
            tetrahedralLodCamera = null;
            ReleasePaperCloud();
            ReleaseDiamondFront();
            ReleaseChunks();
            ReleaseDensity();
            cases?.Dispose();
            counter?.Dispose();
            cases = counter = null;
            DestroyOwned(defaultMaterial);
            DestroyOwned(compute);
            defaultMaterial = null;
            compute = null;
            resolution = 0;
        }

        void ReleaseChunks()
        {
            foreach (var chunk in chunks)
            {
                if (chunk == null) continue;
                ReleaseMesh(chunk);
                DestroyOwned(chunk.Object);
            }
            chunks = Array.Empty<Chunk>();
            ReleaseDiamondBufferPool();
        }

        void ReleaseDiamondBufferPool()
        {
            foreach (var available in diamondBufferPool.Values)
                foreach (DiamondBuffers buffers in available) buffers.Dispose();
            diamondBufferPool.Clear();
            pooledDiamondBytes = 0;
        }

        void PoolDiamondBuffers(Chunk chunk)
        {
            if (!chunk.TetrahedralLodMesh || chunk.Mesh == null) return;
            var buffers = new DiamondBuffers
            {
                Mesh = chunk.Mesh,
                Vertices = chunk.Vertices,
                Indices = chunk.Indices
            };
            long bytes = buffers.ByteCount;
            if (pooledDiamondBytes + bytes > MaxPooledDiamondBytes) return;
            var key = (chunk.Capacity / 2, buffers.Vertices.count);
            if (!diamondBufferPool.TryGetValue(key, out var available))
                diamondBufferPool.Add(key, available = new Stack<DiamondBuffers>());
            available.Push(buffers);
            pooledDiamondBytes += bytes;
            chunk.Mesh = null;
            chunk.Vertices = chunk.Indices = null;
        }

        void ReleaseDensity()
        {
            diamondRefreshDispatch?.Dispose();
            diamondRefreshWork?.Dispose();
            diamondRefreshDispatch = null;
            diamondRefreshWork = null;
            diamondRefreshGroups = null;
            if (previousDiamondDensity != null)
            {
                previousDiamondDensity.Release();
                DestroyOwned(previousDiamondDensity);
                previousDiamondDensity = null;
            }
            if (densityNext != null)
            {
                densityNext.Release();
                DestroyOwned(densityNext);
                densityNext = null;
            }
            if (density == null) return;
            density.Release();
            DestroyOwned(density);
            density = null;
        }

        static void ReleaseMesh(Chunk chunk)
        {
            chunk.Filter.sharedMesh = null;
            chunk.Vertices?.Dispose();
            chunk.Indices?.Dispose();
            chunk.ShellArguments?.Dispose();
            chunk.SpacetimeTetrahedra?.Dispose();
            chunk.SpacetimeWork?.Dispose();
            chunk.DiamondLeaves?.Dispose();
            chunk.DiamondEdges?.Dispose();
            chunk.DiamondEdgePoints?.Dispose();
            DestroyOwned(chunk.Mesh);
            chunk.Vertices = chunk.Indices = chunk.ShellArguments = null;
            chunk.SpacetimeTetrahedra = chunk.SpacetimeWork = null;
            chunk.DiamondLeaves = null;
            chunk.DiamondEdges = null;
            chunk.DiamondEdgePoints = null;
            chunk.UploadedDiamondLeaves = null;
            chunk.Mesh = null;
        }

        static void DestroyOwned(UnityEngine.Object asset)
        {
            if (asset == null) return;
            if (Application.isPlaying) Destroy(asset);
            else DestroyImmediate(asset);
        }
    }
}
