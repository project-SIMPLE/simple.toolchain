/*
 * PolyExtruderLight.cs
 *
 * Optimized lightweight implementation combining bottom, top, and surround
 * into a single reusable Mesh without temporary GameObjects, duplicate
 * triangulation, or per-object Material leaks.
 */

using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

public class PolyExtruderLight : MonoBehaviour
{
    #region Properties

    [Header("Prism Configuration")]
    public string prismName;          // reference to name of the prism
    public Color32 prismColor;        // reference to prism color
    public float polygonArea;         // reference to area of (top) polygon
    public Vector2 polygonCentroid;   // reference to centroid of (top) polygon

    [Header("Material Configuration")]
    public string fallbackShader = "Universal Render Pipeline/Lit";

    // Custom material reference (may be null to use cached shared fallback)
    private Material prismMaterial;

    private static readonly float DEFAULT_BOTTOM_Y = 0.0f;
    private static readonly float DEFAULT_TOP_Y = 1.0f;
    private const int BurstJobVertexThreshold = 256;
    private float extrusionHeightY = 1.0f;

    // Original polygon vertices (2D)
    private Vector2[] originalPolygonVertices;
    public Vector2[] OriginalPolygonVertices { get { return originalPolygonVertices; } }

    // Cached component & mesh references
    private Transform prismTransform;
    private MeshFilter prismMeshFilter;
    private MeshRenderer prismMeshRenderer;
    private Mesh prismMesh;

    // Shared static caches to avoid GPU material leaks and per-call allocations
    private static readonly Dictionary<string, Material> FallbackMaterialCache = new Dictionary<string, Material>();
    private static readonly Dictionary<(string, uint), Material> EditModeColorMaterialCache = new Dictionary<(string, uint), Material>();
    private static MaterialPropertyBlock sharedPropertyBlock;
    private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
    private static readonly int ColorId = Shader.PropertyToID("_Color");
    private static readonly List<List<Vector2>> EmptyHoles = new List<List<Vector2>>(0);

    // Reusable scratch buffers for mesh construction (main thread only)
    private static readonly List<Vector2> ScratchPoints2D = new List<Vector2>(64);
    private static readonly List<Vector3> ScratchVertices = new List<Vector3>(256);
    private static readonly List<int> ScratchIndices = new List<int>(512);

    #endregion

    #region BurstJobs

    [BurstCompile]
    public struct CalculateAreaCentroidJob : IJob
    {
        [ReadOnly] public NativeArray<Vector2> vertices;
        // results[0] = doubleArea, results[1] = centroidX, results[2] = centroidY
        public NativeArray<float> results;

        public void Execute()
        {
            float doubleArea = 0f;
            float centroidX = 0f;
            float centroidY = 0f;
            int len = vertices.Length;
            for (int i = 0; i < len; i++)
            {
                Vector2 vCurr = vertices[i];
                Vector2 vNext = vertices[(i + 1) % len];
                float cross = vCurr.x * vNext.y - vNext.x * vCurr.y;
                doubleArea += cross;
                centroidX += (vCurr.x + vNext.x) * cross;
                centroidY += (vCurr.y + vNext.y) * cross;
            }
            results[0] = doubleArea;
            results[1] = centroidX;
            results[2] = centroidY;
        }
    }

    [BurstCompile]
    public struct AreVerticesClockwiseJob : IJob
    {
        [ReadOnly] public NativeArray<Vector2> vertices;
        // result[0] will hold the computed edgesSum.
        public NativeArray<float> result;

        public void Execute()
        {
            float edgesSum = 0f;
            int len = vertices.Length;
            for (int i = 0; i < len; i++)
            {
                Vector2 vCurr = vertices[i];
                Vector2 vNext = vertices[(i + 1) % len];
                edgesSum += (vNext.x - vCurr.x) * (vNext.y + vCurr.y);
            }
            result[0] = edgesSum;
        }
    }

    #endregion

    #region Lifecycle

    private void OnDestroy()
    {
        if (prismMesh != null)
        {
            SafeDestroy(prismMesh);
            prismMesh = null;
        }
    }

    #endregion

    #region MeshCreator

    /// <summary>
    /// Create a prism based on the input parameters, building directly into a single mesh.
    /// </summary>
    public void createPrism(string prismName, float height, Vector2[] vertices, Color32 color, Material mat = null, bool applyColor = true)
    {
        this.prismName = prismName;
        this.extrusionHeightY = height;
        this.originalPolygonVertices = vertices;
        this.prismColor = color;
        this.polygonArea = 0.0f;
        this.polygonCentroid = Vector2.zero;
        this.prismTransform = this.transform;
        this.prismMeshFilter = this.gameObject.GetComponent<MeshFilter>() ?? this.gameObject.AddComponent<MeshFilter>();
        this.prismMeshRenderer = this.gameObject.GetComponent<MeshRenderer>() ?? this.gameObject.AddComponent<MeshRenderer>();
        this.prismMaterial = mat;

        if (vertices == null || vertices.Length < 3)
        {
            Debug.LogWarning("[PolyExtruderLight] createPrism failed. Not enough vertices for prism: " + this.prismName);
            return;
        }

        // Ensure vertices are clockwise
        if (!areVerticesOrderedClockwise(this.originalPolygonVertices))
            System.Array.Reverse(this.originalPolygonVertices);

        // Calculate area and centroid
        if (calculateAreaAndCentroid(this.originalPolygonVertices))
        {
            initPrism(applyColor);
        }
        else
        {
            Debug.LogWarning("[PolyExtruderLight] createPrism failed. Area is zero for prism: " + this.prismName);
        }
    }

    private bool areVerticesOrderedClockwise(Vector2[] vertices)
    {
        int len = vertices.Length;
        if (len < BurstJobVertexThreshold)
        {
            float sum = 0f;
            for (int i = 0; i < len; i++)
            {
                Vector2 vCurr = vertices[i];
                Vector2 vNext = vertices[(i + 1) % len];
                sum += (vNext.x - vCurr.x) * (vNext.y + vCurr.y);
            }
            return sum >= 0f;
        }

        NativeArray<Vector2> nativeVertices = new NativeArray<Vector2>(vertices, Allocator.TempJob);
        NativeArray<float> result = new NativeArray<float>(1, Allocator.TempJob);
        var job = new AreVerticesClockwiseJob
        {
            vertices = nativeVertices,
            result = result
        };
        job.Run();
        float edgesSum = result[0];
        result.Dispose();
        nativeVertices.Dispose();
        return edgesSum >= 0f;
    }

    private bool calculateAreaAndCentroid(Vector2[] vertices)
    {
        float doubleArea = 0f;
        float centroidX = 0f;
        float centroidY = 0f;
        int len = vertices.Length;

        if (len < BurstJobVertexThreshold)
        {
            for (int i = 0; i < len; i++)
            {
                Vector2 vCurr = vertices[i];
                Vector2 vNext = vertices[(i + 1) % len];
                float cross = vCurr.x * vNext.y - vNext.x * vCurr.y;
                doubleArea += cross;
                centroidX += (vCurr.x + vNext.x) * cross;
                centroidY += (vCurr.y + vNext.y) * cross;
            }
        }
        else
        {
            NativeArray<Vector2> nativeVertices = new NativeArray<Vector2>(vertices, Allocator.TempJob);
            NativeArray<float> results = new NativeArray<float>(3, Allocator.TempJob);

            var job = new CalculateAreaCentroidJob
            {
                vertices = nativeVertices,
                results = results
            };
            job.Run();

            doubleArea = results[0];
            centroidX = results[1];
            centroidY = results[2];

            results.Dispose();
            nativeVertices.Dispose();
        }

        float area = (doubleArea < 0f) ? -0.5f * doubleArea : 0.5f * doubleArea;
        this.polygonArea = area;

        float sixTimesArea = doubleArea * 3f;
        bool valid = !Mathf.Approximately(area, 0f);
        if (valid)
        {
            this.polygonCentroid = new Vector2(centroidX / sixTimesArea, centroidY / sixTimesArea);
        }

        return valid;
    }

    private void initPrism(bool applyColor = true)
    {
        BuildCombinedMesh();
        applyFinalMaterial();
        updateHeight(this.extrusionHeightY);
        if (applyColor)
        {
            updateColor(this.prismColor);
        }
        setAnchorPosToCentroid();
    }

    private void applyFinalMaterial()
    {
        if (this.prismMaterial != null)
        {
            this.prismMeshRenderer.sharedMaterial = this.prismMaterial;
            return;
        }

        this.prismMeshRenderer.sharedMaterial = GetOrCreateFallbackMaterial(fallbackShader);
    }

    private static Material GetOrCreateFallbackMaterial(string shaderName)
    {
        if (string.IsNullOrEmpty(shaderName))
            shaderName = "Universal Render Pipeline/Lit";

        if (FallbackMaterialCache.TryGetValue(shaderName, out Material cached) && cached != null)
        {
            return cached;
        }

        Shader shader = Shader.Find(shaderName) ?? Shader.Find("Standard");
        Material mat = new Material(shader);
        mat.name = "PolyExtruder_SharedFallback";
        FallbackMaterialCache[shaderName] = mat;
        return mat;
    }

    #endregion

    #region MeshManipulator

    public void updateHeight(float height)
    {
        if (!Mathf.Approximately(this.extrusionHeightY, height))
        {
            this.extrusionHeightY = height;
        }
        if (this.prismTransform == null)
            this.prismTransform = this.transform;
        this.prismTransform.localScale = new Vector3(1f, this.extrusionHeightY, 1f);
    }

    public void updateColor(Color32 color)
    {
        this.prismColor = color;

        if (this.prismMeshRenderer == null)
            this.prismMeshRenderer = this.GetComponent<MeshRenderer>();

        if (this.prismMeshRenderer == null) return;

        // In Edit Mode (e.g. GAMA Geometry Loader), MaterialPropertyBlock is not serialized into scenes.
        // Cache one material per (shader, color) when using the fallback material so colors persist cleanly
        // without mutating any user-supplied custom Material asset.
        if (!Application.isPlaying && this.prismMaterial == null)
        {
            string shaderKey = string.IsNullOrEmpty(fallbackShader) ? "Universal Render Pipeline/Lit" : fallbackShader;
            uint colorKey = ((uint)color.r << 24) | ((uint)color.g << 16) | ((uint)color.b << 8) | color.a;
            var cacheKey = (shaderKey, colorKey);

            if (!EditModeColorMaterialCache.TryGetValue(cacheKey, out Material editMat) || editMat == null)
            {
                Shader shader = Shader.Find(shaderKey) ?? Shader.Find("Standard");
                editMat = new Material(shader);
                editMat.name = $"PolyExtruder_{color.r}_{color.g}_{color.b}_{color.a}";
                Color c = color;
                if (editMat.HasProperty(BaseColorId)) editMat.SetColor(BaseColorId, c);
                if (editMat.HasProperty(ColorId)) editMat.SetColor(ColorId, c);
                EditModeColorMaterialCache[cacheKey] = editMat;
            }
            this.prismMeshRenderer.sharedMaterial = editMat;
            return;
        }

        if (sharedPropertyBlock == null)
            sharedPropertyBlock = new MaterialPropertyBlock();

        // At runtime, use MaterialPropertyBlock so shared materials/assets are never mutated or leaked.
        this.prismMeshRenderer.GetPropertyBlock(sharedPropertyBlock);
        Color linearColor = color;
        Material mat = this.prismMeshRenderer.sharedMaterial;
        if (mat != null)
        {
            if (mat.HasProperty(BaseColorId))
                sharedPropertyBlock.SetColor(BaseColorId, linearColor);
            if (mat.HasProperty(ColorId))
                sharedPropertyBlock.SetColor(ColorId, linearColor);
        }
        else
        {
            sharedPropertyBlock.SetColor(BaseColorId, linearColor);
            sharedPropertyBlock.SetColor(ColorId, linearColor);
        }
        this.prismMeshRenderer.SetPropertyBlock(sharedPropertyBlock);
    }

    private void setAnchorPosToCentroid()
    {
        this.gameObject.transform.localPosition = new Vector3(
            this.polygonCentroid.x,
            DEFAULT_BOTTOM_Y,
            this.polygonCentroid.y);
    }

    public void updatePrism(MeshFilter meshFilter, Vector2[] vertices)
    {
        if (vertices == null || vertices.Length < 3) return;

        this.originalPolygonVertices = vertices;
        this.prismMeshFilter = meshFilter;

        if (!areVerticesOrderedClockwise(this.originalPolygonVertices))
            System.Array.Reverse(this.originalPolygonVertices);

        if (calculateAreaAndCentroid(this.originalPolygonVertices))
        {
            BuildCombinedMesh();
            setAnchorPosToCentroid();
        }
        else
        {
            Debug.LogWarning("[PolyExtruderLight] updatePrism failed. Area is zero for prism: " + this.prismName);
        }
    }

    #endregion

    /// <summary>
    /// Builds bottom, surround, and top geometry directly into a single reusable Mesh
    /// with one triangulation pass and zero temporary GameObjects.
    /// </summary>
    private void BuildCombinedMesh()
    {
        int origCount = originalPolygonVertices.Length;
        ScratchPoints2D.Clear();
        if (ScratchPoints2D.Capacity < origCount)
            ScratchPoints2D.Capacity = origCount;

        for (int i = 0; i < origCount; i++)
        {
            ScratchPoints2D.Add(originalPolygonVertices[i] - polygonCentroid);
        }

        // Triangulate once; reuse the exact same triangulation for both top and bottom caps.
        Triangulation.triangulate(ScratchPoints2D, EmptyHoles, DEFAULT_TOP_Y,
            out List<int> capIndices, out List<Vector3> topCapVerts);

        int capVertCount = topCapVerts.Count;
        int capIdxCount = capIndices.Count;
        int boundaryCount = ScratchPoints2D.Count;

        int totalVerts = (capVertCount * 2) + (boundaryCount * 2);
        int totalIndices = (capIdxCount * 2) + (boundaryCount * 6);

        ScratchVertices.Clear();
        ScratchIndices.Clear();
        if (ScratchVertices.Capacity < totalVerts) ScratchVertices.Capacity = totalVerts;
        if (ScratchIndices.Capacity < totalIndices) ScratchIndices.Capacity = totalIndices;

        // 1) Bottom cap (same X/Z as top, Y = DEFAULT_BOTTOM_Y, reversed winding to face downward)
        int bottomOffset = 0;
        for (int i = 0; i < capVertCount; i++)
        {
            Vector3 v = topCapVerts[i];
            ScratchVertices.Add(new Vector3(v.x, DEFAULT_BOTTOM_Y, v.z));
        }
        for (int i = 0; i < capIdxCount; i += 3)
        {
            ScratchIndices.Add(bottomOffset + capIndices[i]);
            ScratchIndices.Add(bottomOffset + capIndices[i + 2]);
            ScratchIndices.Add(bottomOffset + capIndices[i + 1]);
        }

        // 2) Surround quads (side walls)
        int surroundBottomOffset = ScratchVertices.Count;
        for (int i = 0; i < boundaryCount; i++)
        {
            Vector2 p = ScratchPoints2D[i];
            ScratchVertices.Add(new Vector3(p.x, DEFAULT_BOTTOM_Y, p.y));
        }

        int surroundTopOffset = ScratchVertices.Count;
        for (int i = 0; i < boundaryCount; i++)
        {
            Vector2 p = ScratchPoints2D[i];
            ScratchVertices.Add(new Vector3(p.x, DEFAULT_TOP_Y, p.y));
        }

        for (int i = 0; i < boundaryCount; i++)
        {
            int next = (i + 1) % boundaryCount;
            int b0 = surroundBottomOffset + i;
            int b1 = surroundBottomOffset + next;
            int t0 = surroundTopOffset + i;
            int t1 = surroundTopOffset + next;

            ScratchIndices.Add(b0);
            ScratchIndices.Add(b1);
            ScratchIndices.Add(t0);

            ScratchIndices.Add(b1);
            ScratchIndices.Add(t1);
            ScratchIndices.Add(t0);
        }

        // 3) Top cap
        int topOffset = ScratchVertices.Count;
        for (int i = 0; i < capVertCount; i++)
        {
            ScratchVertices.Add(topCapVerts[i]);
        }
        for (int i = 0; i < capIdxCount; i++)
        {
            ScratchIndices.Add(topOffset + capIndices[i]);
        }

        // Reuse existing Mesh instance on updates to avoid VRAM leaks
        if (prismMesh == null)
        {
            prismMesh = new Mesh();
            prismMesh.name = string.IsNullOrEmpty(prismName) ? "PolyExtruderMesh" : prismName + "_Mesh";
        }
        else
        {
            prismMesh.Clear();
        }

        if (ScratchVertices.Count > 65535)
        {
            prismMesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
        }

        prismMesh.SetVertices(ScratchVertices);
        prismMesh.SetTriangles(ScratchIndices, 0);
        prismMesh.RecalculateNormals();
        prismMesh.RecalculateBounds();

        if (this.prismMeshFilter == null)
            this.prismMeshFilter = this.GetComponent<MeshFilter>() ?? this.gameObject.AddComponent<MeshFilter>();

        this.prismMeshFilter.sharedMesh = prismMesh;
    }

    private void SafeDestroy(Object obj)
    {
        if (obj == null) return;

        if (Application.isPlaying)
        {
            Destroy(obj);
        }
        else
        {
            DestroyImmediate(obj);
        }
    }
}
