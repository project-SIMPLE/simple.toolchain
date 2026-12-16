using System.Collections.Generic;
using UnityEngine;

public class CoordinateConverter
{
    // optional: define a scale between GAMA and Unity for the location given
    public float GamaCRSCoefX = 1.0f;
    public float GamaCRSCoefY = 1.0f;
    public float GamaCRSCoefZ = 1.0f;
    public float GamaCRSOffsetX = 0.0f;
    public float GamaCRSOffsetY = 0.0f;
    public float GamaCRSOffsetZ = 0.0f;

    public int precision;

    public CoordinateConverter(int p, float x, float y, float ox, float oy)
    {
        precision = p;
        GamaCRSCoefX = x;
        GamaCRSCoefY = -1 * y;
        GamaCRSOffsetX = ox;
        GamaCRSOffsetY = oy;
    }

    public CoordinateConverter(int p, float x, float y, float z, float ox, float oy, float oz)
    {
        precision = p;
        GamaCRSCoefX = x;
        GamaCRSCoefY = -1 * y;
        GamaCRSCoefZ = z;
        GamaCRSOffsetX = ox;
        GamaCRSOffsetY = oy;
        GamaCRSOffsetZ = oz;
    }

    public Vector2 fromGAMACRS2D(int x, int y)
    {
        float invP = 1.0f / precision;
        return new Vector2(GamaCRSCoefX * x * invP + GamaCRSOffsetX, GamaCRSCoefY * y * invP + GamaCRSOffsetY);
    }

    public Vector3 fromGAMACRS(int x, int y, int z)
    {
        float invP = 1.0f / precision;
        return new Vector3(
            GamaCRSCoefX * x * invP + GamaCRSOffsetX,
            GamaCRSCoefZ * z * invP + GamaCRSOffsetZ,
            GamaCRSCoefY * y * invP + GamaCRSOffsetY);
    }

    public void toGAMACRS3D(Vector3 pos, out int x, out int y, out int z)
    {
        x = (int)((pos.x - GamaCRSOffsetX) / GamaCRSCoefX * precision);
        y = (int)((pos.z - GamaCRSOffsetY) / GamaCRSCoefY * precision);
        z = (int)((pos.y - GamaCRSOffsetZ) / GamaCRSCoefZ * precision);
    }

    public List<int> toGAMACRS(Vector3 pos)
    {
        List<int> position = new List<int>(2)
        {
            (int)((pos.x - GamaCRSOffsetX) / GamaCRSCoefX * precision),
            (int)((pos.z - GamaCRSOffsetY) / GamaCRSCoefY * precision)
        };
        return position;
    }

    public List<int> toGAMACRS3D(Vector3 pos)
    {
        toGAMACRS3D(pos, out int gx, out int gy, out int gz);
        return new List<int>(3) { gx, gy, gz };
    }
}
