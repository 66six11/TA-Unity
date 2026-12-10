using UnityEngine;
using UnityEngine.Rendering;

namespace TA.LargeWorldMeshCloud
{
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public sealed class LargeWorldCloud : MonoBehaviour
    {
        const int RingLimit = 8;
        const int CellsPerGroup = 4;

        [SerializeField] ComputeShader extractor;
        [SerializeField] Material surfaceMaterial;
        [SerializeField] Camera lodCamera;
        [SerializeField, Range(2, RingLimit)] int levels = 5;
        [SerializeField, Range(16, 96)] int cellsAcross = 48;
        [SerializeField, Range(4, 32)] int verticalCells = 22;
        [SerializeField, Min(0.5f), Tooltip("Minimum cell size of the finest ring. Orthographic cameras enlarge it to fit their visible cloud layer.")]
        float finestCell = 6;
        [SerializeField, Min(1)] float thickness = 128;
        [SerializeField, Range(10000, 1000000)] int triangleCapacity = 320000;
        [SerializeField, Tooltip("Cull bricks outside the Game camera in Play Mode. Disable to inspect the entire clipmap in Scene view while playing.")]
        bool frustumCulling = true;
        [SerializeField] bool animate = true;
        [SerializeField, Range(1, 30)] float updatesPerSecond = 6;
        [SerializeField] Vector2 wind = new(4, 1.6f);
        [SerializeField, Range(-1, 1)] float coverage = 0.35f;
        [SerializeField, Range(0, 2)] float detail = 0.8f;
        [SerializeField, Min(0.5f)] float shapeScale = 8;

        readonly Vector4[] rings = new Vector4[RingLimit];
        readonly Vector4[] ringCells = new Vector4[RingLimit];
        readonly Vector4[] frustum = new Vector4[6];
        readonly Plane[] planes = new Plane[6];
        readonly Vector3[] viewCorners = new Vector3[8];
        ComputeShader compute;
        MaterialPropertyBlock properties;
        GraphicsBuffer activeCells, triangles, counters, dispatchArguments, drawArguments;
        int resetKernel, classifyKernel, dispatchKernel, marchKernel, drawKernel;
        int allocatedCells, allocatedTriangles;
        int visibleFrame = -1;
        float nextSample, phase, lastCellSize;
        bool dirty = true, warned;
        Vector3 lastFocus, lastCameraPosition, lastVolumePosition;
        Quaternion lastCameraRotation;
        Matrix4x4 lastProjection;
        Bounds worldBounds;

        void OnValidate()
        {
            cellsAcross = Mathf.Clamp((cellsAcross + 3) / 4 * 4, 16, 96);
            dirty = true;
            warned = false;
        }

        void OnEnable()
        {
            dirty = true;
            warned = false;
            RenderPipelineManager.beginCameraRendering += DrawCloud;
        }

        void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= DrawCloud;
            ReleaseBuffers();
            DestroyOwned(compute);
            compute = null;
            visibleFrame = -1;
        }

        void DrawCloud(ScriptableRenderContext context, Camera camera)
        {
            Camera observer = lodCamera != null ? lodCamera : Camera.main;
            if (observer == null || (camera != observer && camera.cameraType != CameraType.SceneView)) return;
            if (!EnsureResources()) return;

            bool running = Application.IsPlaying(gameObject) && animate;
            Vector3 focus = GetFocus(observer, out float cellSize);
            Vector3 quantizedFocus = new(Mathf.Floor(focus.x / cellSize) * cellSize, 0,
                Mathf.Floor(focus.z / cellSize) * cellSize);
            bool observerChanged = quantizedFocus != lastFocus || cellSize != lastCellSize ||
                ((Application.IsPlaying(gameObject) && frustumCulling) &&
                ((observer.transform.position - lastCameraPosition).sqrMagnitude >= cellSize * cellSize ||
                 Quaternion.Angle(lastCameraRotation, observer.transform.rotation) > 1 ||
                 observer.projectionMatrix != lastProjection));
            bool sampleDue = running && Time.time >= nextSample;
            if (dirty || observerChanged || lastVolumePosition != transform.position || sampleDue)
            {
                if (sampleDue || !running)
                {
                    phase = running ? Time.time : 0;
                    nextSample = Time.time + 1 / Mathf.Max(updatesPerSecond, 1);
                }
                Rebuild(observer, quantizedFocus, cellSize, Application.IsPlaying(gameObject) && frustumCulling);
            }
            if (visibleFrame < 0) return;

            var draw = new RenderParams(surfaceMaterial)
            {
                camera = camera,
                layer = gameObject.layer,
                worldBounds = worldBounds,
                matProps = properties,
                shadowCastingMode = ShadowCastingMode.Off,
                receiveShadows = false
            };
            Graphics.RenderPrimitivesIndirect(draw, MeshTopology.Triangles, drawArguments);
        }

        Vector3 GetFocus(Camera camera, out float cellSize)
        {
            cellSize = finestCell;
            if (!camera.orthographic) return camera.transform.position;

            float bottom = transform.position.y - thickness * 0.5f;
            float top = transform.position.y + thickness * 0.5f;
            Vector2 minimum = Vector2.positiveInfinity;
            Vector2 maximum = Vector2.negativeInfinity;
            for (int i = 0; i < viewCorners.Length; i++)
            {
                Vector3 corner = camera.ViewportToWorldPoint(new Vector3(i & 1, (i >> 1) & 1,
                    i < 4 ? camera.nearClipPlane : camera.farClipPlane));
                viewCorners[i] = corner;
                if (corner.y >= bottom && corner.y <= top)
                    IncludeHorizontal(corner, ref minimum, ref maximum);
            }
            // Frustum vertices plus the intersections of its 12 edges with the slab.
            for (int i = 0; i < viewCorners.Length; i++)
            {
                for (int bit = 1; bit <= 4; bit <<= 1)
                {
                    if ((i & bit) != 0) continue;
                    Vector3 a = viewCorners[i], b = viewCorners[i | bit];
                    IncludeSlabIntersection(a, b, bottom, ref minimum, ref maximum);
                    IncludeSlabIntersection(a, b, top, ref minimum, ref maximum);
                }
            }
            if (minimum.x > maximum.x) return camera.transform.position;

            Vector2 extent = maximum - minimum;
            // Allow two cells of center snapping and a further cell of margin on either side.
            float requiredCell = Mathf.Max(extent.x, extent.y) / (cellsAcross - 6);
            // Quantize upwards to keep the sampling lattice stable during camera pans.
            cellSize = Mathf.Max(finestCell, Mathf.Ceil(requiredCell * 16) / 16);
            Vector2 center = (minimum + maximum) * 0.5f;
            return new Vector3(center.x, 0, center.y);
        }

        static void IncludeHorizontal(Vector3 point, ref Vector2 minimum, ref Vector2 maximum)
        {
            Vector2 horizontal = new(point.x, point.z);
            minimum = Vector2.Min(minimum, horizontal);
            maximum = Vector2.Max(maximum, horizontal);
        }

        static void IncludeSlabIntersection(Vector3 a, Vector3 b, float height,
            ref Vector2 minimum, ref Vector2 maximum)
        {
            if ((a.y < height) == (b.y < height)) return;
            float t = (height - a.y) / (b.y - a.y);
            IncludeHorizontal(Vector3.LerpUnclamped(a, b, t), ref minimum, ref maximum);
        }
        bool EnsureResources()
        {
            if (extractor == null || surfaceMaterial == null) return false;
            if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsIndirectArgumentsBuffer)
            {
                if (!warned) Debug.LogWarning("Large World Mesh Cloud needs compute shaders and indirect arguments.", this);
                warned = true;
                return false;
            }
            if (compute == null)
            {
                compute = Instantiate(extractor);
                compute.hideFlags = HideFlags.HideAndDontSave;
                if (SystemInfo.graphicsDeviceType == GraphicsDeviceType.Direct3D11)
                    compute.EnableKeyword("CLOUD_TYPED_ARGUMENTS");
                properties = new MaterialPropertyBlock();
                resetKernel = compute.FindKernel("ResetCloud");
                classifyKernel = compute.FindKernel("ClassifyCloudCells");
                dispatchKernel = compute.FindKernel("WriteExtractionDispatch");
                marchKernel = compute.FindKernel("MarchCloudTetrahedra");
                drawKernel = compute.FindKernel("WriteCloudDraw");
            }
            int cells = levels * cellsAcross * cellsAcross * verticalCells;
            if (activeCells != null && allocatedCells == cells && allocatedTriangles == triangleCapacity) return true;
            ReleaseBuffers();
            activeCells = new GraphicsBuffer(GraphicsBuffer.Target.Structured, cells, 4 * sizeof(uint));
            triangles = new GraphicsBuffer(GraphicsBuffer.Target.Structured, triangleCapacity, 18 * sizeof(float));
            counters = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 3, sizeof(uint));
            // Direct3D 11 exposes indirect argument UAVs as R32_UINT.
            GraphicsBuffer.Target argumentTarget = GraphicsBuffer.Target.IndirectArguments;
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
                argumentTarget |= GraphicsBuffer.Target.Raw;
            dispatchArguments = new GraphicsBuffer(argumentTarget, 3, sizeof(uint));
            drawArguments = new GraphicsBuffer(argumentTarget, GraphicsBuffer.IndirectDrawArgs.size / sizeof(uint), sizeof(uint));
            properties.SetBuffer("_CloudTriangles", triangles);
            allocatedCells = cells;
            allocatedTriangles = triangleCapacity;
            dirty = true;
            return true;
        }

        void Rebuild(Camera observer, Vector3 focus, float cellSize, bool cull)
        {
            int focusX = Mathf.RoundToInt(focus.x / cellSize);
            int focusZ = Mathf.RoundToInt(focus.z / cellSize);
            for (int level = 0; level < levels; level++)
            {
                int stride = 1 << level;
                int halfWidth = cellsAcross / 2 * stride;
                int originX = ((focusX >> (level + 1)) << (level + 1)) - halfWidth;
                int originZ = ((focusZ >> (level + 1)) << (level + 1)) - halfWidth;
                float step = cellSize * stride;
                rings[level] = new Vector4(originX * cellSize, originZ * cellSize, step, cellsAcross * step);
                ringCells[level] = new Vector4(originX, originZ, 0, 0);
            }
            Vector4 outer = rings[levels - 1];
            float baseHeight = transform.position.y - thickness * 0.5f;
            var center = new Vector3(outer.x + outer.w * 0.5f, transform.position.y, outer.y + outer.w * 0.5f);
            worldBounds = new Bounds(center, new Vector3(outer.w, thickness, outer.w));
            if (cull)
            {
                GeometryUtility.CalculateFrustumPlanes(observer, planes);
                for (int i = 0; i < planes.Length; i++)
                    frustum[i] = new Vector4(planes[i].normal.x, planes[i].normal.y, planes[i].normal.z,
                        planes[i].distance + 4 * cellSize);
            }

            compute.SetVectorArray("_Rings", rings);
            compute.SetVectorArray("_RingCells", ringCells);
            compute.SetVectorArray("_Frustum", frustum);
            compute.SetInt("_CullBricks", cull ? 1 : 0);
            compute.SetInt("_Levels", levels);
            compute.SetInt("_CellsAcross", cellsAcross);
            compute.SetInt("_VerticalCells", verticalCells);
            compute.SetInt("_TriangleCapacity", triangleCapacity);
            compute.SetFloat("_CloudBase", baseHeight);
            compute.SetFloat("_VerticalStep", thickness / verticalCells);
            compute.SetFloat("_Phase", phase);
            compute.SetFloat("_Coverage", coverage);
            compute.SetFloat("_Detail", detail);
            compute.SetFloat("_ShapeScale", shapeScale);
            compute.SetVector("_Focus", focus);
            compute.SetVector("_Wind", wind);

            compute.SetBuffer(resetKernel, "_Counters", counters);
            compute.Dispatch(resetKernel, 1, 1, 1);
            compute.SetBuffer(classifyKernel, "_Counters", counters);
            compute.SetBuffer(classifyKernel, "_ActiveCells", activeCells);
            int groups = cellsAcross / CellsPerGroup;
            compute.Dispatch(classifyKernel, groups, groups, levels * verticalCells);
            compute.SetBuffer(dispatchKernel, "_Counters", counters);
            compute.SetBuffer(dispatchKernel, "_DispatchArguments", dispatchArguments);
            compute.Dispatch(dispatchKernel, 1, 1, 1);
            compute.SetBuffer(marchKernel, "_Counters", counters);
            compute.SetBuffer(marchKernel, "_ActiveCells", activeCells);
            compute.SetBuffer(marchKernel, "_CloudTriangles", triangles);
            compute.DispatchIndirect(marchKernel, dispatchArguments);
            compute.SetBuffer(drawKernel, "_Counters", counters);
            compute.SetBuffer(drawKernel, "_DrawArguments", drawArguments);
            compute.Dispatch(drawKernel, 1, 1, 1);

            lastFocus = focus;
            lastCellSize = cellSize;
            lastCameraPosition = observer.transform.position;
            lastCameraRotation = observer.transform.rotation;
            lastProjection = observer.projectionMatrix;
            lastVolumePosition = transform.position;
            visibleFrame = Time.frameCount;
            dirty = false;
        }

        void ReleaseBuffers()
        {
            activeCells?.Dispose();
            triangles?.Dispose();
            counters?.Dispose();
            dispatchArguments?.Dispose();
            drawArguments?.Dispose();
            activeCells = triangles = counters = dispatchArguments = drawArguments = null;
        }

        static void DestroyOwned(Object asset)
        {
            if (asset == null) return;
            if (Application.isPlaying) Destroy(asset);
            else DestroyImmediate(asset);
        }
    }
}
