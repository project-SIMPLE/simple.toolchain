using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

public class PolygonGenerator
{
    private const int BurstJobThreshold = 256;

    CoordinateConverter converter;
    float offsetYBackgroundGeom;

    private static PolygonGenerator instance;
    private readonly Dictionary<string, Material> materialCache = new Dictionary<string, Material>();

    public Mesh surroundMesh;
    public Mesh bottomMesh;
    public Mesh topMesh;

    public PolygonGenerator() { }

    public void Init(CoordinateConverter c)
    {
        converter = c;
    }

    public static PolygonGenerator GetInstance()
    {
        if (instance == null)
        {
            instance = new PolygonGenerator();
        }
        return instance;
    }

    public static void DestroyInstance()
    {
        instance = null;
    }

    public GameObject GeneratePolygons(bool editMode, string name, int[] points, PropertiesGAMA prop, int precision)
    {
        Vector2[] pts = ConvertPoints(points);
        return GeneratePolygons(editMode, name, pts, prop, precision);
    }

    /// <summary>
    /// Generate polygons from an array of Vector2 coordinates.
    /// </summary>
    public GameObject GeneratePolygons(bool editMode, string name, Vector2[] meshDataPoints, PropertiesGAMA prop, int precision)
    {
        // GAMA sends red/green/blue = -1 when a custom material is provided without an explicit color override.
        bool hasExplicitColor = prop.red >= 0 && prop.green >= 0 && prop.blue >= 0;
        Color32 col = Color.white;
        if (prop.visible && hasExplicitColor)
        {
            col = new Color32(
                (byte)Mathf.Clamp(prop.red, 0, 255),
                (byte)Mathf.Clamp(prop.green, 0, 255),
                (byte)Mathf.Clamp(prop.blue, 0, 255),
                (byte)Mathf.Clamp(prop.alpha, 0, 255));
        }

        Material mat = null;
        if (prop.visible && !string.IsNullOrEmpty(prop.material))
        {
            if (!materialCache.TryGetValue(prop.material, out mat) || mat == null)
            {
                mat = Resources.Load<Material>(prop.material);
                materialCache[prop.material] = mat;
            }
        }

        // Only override material color if an explicit color was provided or no custom material was loaded.
        bool applyColor = prop.visible && (hasExplicitColor || mat == null);

        float extrHeight = (float)prop.height / precision;
        GameObject obj = GeneratePolygon(name, meshDataPoints, extrHeight, col, mat, applyColor);

        if (!prop.visible)
        {
            MeshRenderer r = obj.GetComponent<MeshRenderer>();
            if (r != null)
                r.enabled = false;
            foreach (MeshRenderer rr in obj.GetComponentsInChildren<MeshRenderer>())
            {
                if (rr != null)
                    rr.enabled = false;
            }
        }

        return obj;
    }

    private GameObject GeneratePolygon(string name, Vector2[] meshDataPoints, float extrusionHeight, Color32 color, Material mat, bool applyColor = true)
    {
        GameObject polyExtruderGO = new GameObject(name);

        if (!Mathf.Approximately(offsetYBackgroundGeom, 0f))
        {
            Vector3 pos = polyExtruderGO.transform.position;
            pos.y += offsetYBackgroundGeom;
            polyExtruderGO.transform.position = pos;
        }

        PolyExtruderLight polyExtruderLight = polyExtruderGO.AddComponent<PolyExtruderLight>();
        polyExtruderLight.createPrism(
            name,
            extrusionHeight,
            meshDataPoints,
            color,
            mat,
            applyColor
        );

        // Keep legacy mesh fields populated for callers that inspect them after GeneratePolygons.
        MeshFilter mf = polyExtruderGO.GetComponent<MeshFilter>();
        if (mf != null && mf.sharedMesh != null)
        {
            surroundMesh = mf.sharedMesh;
            bottomMesh = mf.sharedMesh;
            topMesh = mf.sharedMesh;
        }

        return polyExtruderGO;
    }

    /// <summary>
    /// Update the mesh of a polygon GameObject with PolyExtruderLight.
    /// </summary>
    public void UpdatePolygon(GameObject obj, int[] points)
    {
        PolyExtruderLight polyExtruderGO = obj.GetComponent<PolyExtruderLight>();
        MeshFilter meshFilter = obj.GetComponent<MeshFilter>();

        Vector2[] pts = ConvertPoints(points);

        if (polyExtruderGO != null)
        {
            polyExtruderGO.updatePrism(meshFilter, pts);
        }
    }

    private Vector2[] ConvertPoints(int[] points)
    {
        int vectorCount = points.Length / 2;
        if (vectorCount < BurstJobThreshold)
        {
            Vector2[] pts = new Vector2[vectorCount];
            float invPrecision = 1.0f / converter.precision;
            float coefX = converter.GamaCRSCoefX * invPrecision;
            float coefY = converter.GamaCRSCoefY * invPrecision;
            float offsetX = converter.GamaCRSOffsetX;
            float offsetY = converter.GamaCRSOffsetY;

            for (int idx = 0; idx < vectorCount; idx++)
            {
                int i = idx * 2;
                pts[idx] = new Vector2(points[i] * coefX + offsetX, points[i + 1] * coefY + offsetY);
            }
            return pts;
        }

        NativeArray<int> nativePoints = new NativeArray<int>(points, Allocator.TempJob);
        NativeArray<Vector2> nativeResults = new NativeArray<Vector2>(vectorCount, Allocator.TempJob);

        var job = new CoordinateConversionJob
        {
            points = nativePoints,
            results = nativeResults,
            coefX = converter.GamaCRSCoefX,
            coefY = converter.GamaCRSCoefY,
            offsetX = converter.GamaCRSOffsetX,
            offsetY = converter.GamaCRSOffsetY,
            precision = converter.precision
        };

        JobHandle handle = job.Schedule(vectorCount, 64);
        handle.Complete();

        Vector2[] resultArray = nativeResults.ToArray();

        nativePoints.Dispose();
        nativeResults.Dispose();

        return resultArray;
    }
}
