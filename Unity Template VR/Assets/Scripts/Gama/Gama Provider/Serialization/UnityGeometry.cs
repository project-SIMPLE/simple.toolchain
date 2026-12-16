using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
[System.Serializable]
public class UnityGeometry 
{
  
    public List<UnityPoint> points;
    public List<int> heights;
    public List<string> names;
     
    public UnityGeometry(GameObject obj, CoordinateConverter converter)
    {
         
        points = new List<UnityPoint>();
        heights = new List<int>();
        names = new List<string>();
        addObject(obj, converter);
    }

   private void addObject(GameObject obj, CoordinateConverter converter)
    {
        if (obj == null) return;

        float yV = obj.transform.localScale.y;
        Vector3 v = obj.transform.localScale;
        v.y = 0.0f;
        obj.transform.localScale = v;

        MeshFilter mf = obj.GetComponent<MeshFilter>();
        Mesh mesh = mf != null ? mf.sharedMesh : null;

        if (mesh != null)
        {
            Vector3[] vertices = mesh.vertices;
            int meshHeight = (int)mesh.bounds.size.y;
            Transform mfTransform = mf.transform;

            for (int index = 0; index < mesh.subMeshCount; index++)
            {
                int[] triangles = mesh.GetTriangles(index);
                for (int i = 0; i < triangles.Length; i++)
                {
                    names.Add(obj.name);
                    heights.Add(meshHeight);

                    Vector3 wv = mfTransform.TransformPoint(vertices[triangles[i]]);
                    points.Add(new UnityPoint(wv, converter));
                }
            }

            points.Add(new UnityPoint());
        }

        v.y = yV;
        obj.transform.localScale = v;
        for (int i = 0; i < obj.transform.childCount; i++)
        {
            addObject(obj.transform.GetChild(i).gameObject, converter);
        }
    }


    public string ToJSON()
    {
        return JsonUtility.ToJson(this);
    }
}

[System.Serializable]
public class UnityPoint
{
    public List<int> c;

    public UnityPoint()
    {
        c = new List<int>();
    }
    public UnityPoint(Vector3 vect, CoordinateConverter converter)
    {
       c = converter.toGAMACRS(vect);
    }   
}
