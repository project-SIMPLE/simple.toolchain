using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

public class GAMAGeometryLoader
{
    private const string AgentToSendInfo = "simulation[0].unity_linker[0]";
    private const int DefaultTimeoutSeconds = 60;

    public float offsetYBackgroundGeom = 0.0f;
    public float GamaCRSCoefX = 1.0f;
    public float GamaCRSCoefY = 1.0f;
    public float GamaCRSCoefZ = 1.0f;
    public float GamaCRSOffsetX = 0.0f;
    public float GamaCRSOffsetY = 0.0f;

    protected WorldJSONInfo infoWorld;
    protected Dictionary<string, PropertiesGAMA> propertyMap;
    protected AllProperties propertiesGAMA;
    protected ConnectionParameter parameters;
    protected CoordinateConverter converter;

    private PolygonGenerator polyGen;

    public void GenerateGeometries(string ip_, string port_, float x, float y, float ox, float oy, float yOffset)
    {
        _ = GenerateGeometriesAsync(ip_, port_, x, y, ox, oy, yOffset, CancellationToken.None);
    }

    public async Task<bool> GenerateGeometriesAsync(
        string ip_,
        string port_,
        float x,
        float y,
        float ox,
        float oy,
        float yOffset,
        CancellationToken externalToken,
        Action<string> onStatusChanged = null)
    {
        GamaCRSCoefX = x;
        GamaCRSCoefY = y;
        GamaCRSOffsetX = ox;
        GamaCRSOffsetY = oy;
        offsetYBackgroundGeom = yOffset;

        infoWorld = null;
        parameters = null;
        propertyMap = null;
        converter = null;

        string uriString = "ws://" + ip_ + ":" + port_ + "/";
        Debug.Log("GAMAGeometryLoader: Connecting to " + uriString);
        onStatusChanged?.Invoke("Connecting to " + uriString + "...");

        using (var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(DefaultTimeoutSeconds)))
        using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken, timeoutCts.Token))
        using (var client = new ClientWebSocket())
        {
            try
            {
                await client.ConnectAsync(new Uri(uriString), linkedCts.Token);

                var jsonId = new Dictionary<string, string>
                {
                    { "type", "connection" },
                    { "id", "geomloader" },
                    { "heartbeat", "5000" }
                };
                await SendTextAsync(client, JsonConvert.SerializeObject(jsonId), linkedCts.Token);
                Debug.Log("GAMAGeometryLoader: Connection opened");
                onStatusChanged?.Invoke("Connected. Add player 'geomloader' in middleware...");

                bool initDataRequested = false;

                while (client.State == WebSocketState.Open && !linkedCts.IsCancellationRequested)
                {
                    string message = await ReceiveTextMessageAsync(client, linkedCts.Token);
                    if (message == null) break;

                    HandleReceivedMessage(message, client, ref initDataRequested, linkedCts.Token, onStatusChanged);

                    if (infoWorld != null && parameters != null && converter != null && propertyMap != null)
                    {
                        onStatusChanged?.Invoke("Generating geometries in scene...");
                        GenerateGeometriesInScene();
                        onStatusChanged?.Invoke("Import completed successfully.");
                        return true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                string reason = externalToken.IsCancellationRequested
                    ? "Import cancelled by user."
                    : "Import timed out after " + DefaultTimeoutSeconds + " seconds.";
                Debug.LogWarning("GAMAGeometryLoader: " + reason);
                onStatusChanged?.Invoke(reason);
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogError("GAMAGeometryLoader: Error - " + ex.Message);
                onStatusChanged?.Invoke("Error: " + ex.Message);
                return false;
            }
            finally
            {
                await CloseClientSafelyAsync(client);
            }
        }

        return false;
    }

    private void HandleReceivedMessage(
        string rawMessage,
        ClientWebSocket client,
        ref bool initDataRequested,
        CancellationToken token,
        Action<string> onStatusChanged)
    {
        if (string.IsNullOrEmpty(rawMessage)) return;

        JObject jsonObj;
        try
        {
            jsonObj = JObject.Parse(rawMessage);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("GAMAGeometryLoader: Invalid JSON received - " + ex.Message);
            return;
        }

        string type = jsonObj.Value<string>("type");
        if (string.IsNullOrEmpty(type)) return;

        if (type.Equals("ping"))
        {
            _ = SendTextAsync(client, "{\"type\":\"pong\"}", token);
        }
        else if (type.Equals("json_output"))
        {
            JObject content = jsonObj["contents"] as JObject;
            if (content == null) return;
            string firstKey = content.Properties().Select(pp => pp.Name).FirstOrDefault();
            HandleServerMessageReceived(firstKey, content.ToString(Formatting.None));
        }
        else if (type.Equals("json_state"))
        {
            bool inGame = jsonObj.Value<bool>("in_game");
            if (inGame && !initDataRequested)
            {
                initDataRequested = true;
                onStatusChanged?.Invoke("Authenticated. Requesting geometries from GAMA...");
                var args = new Dictionary<string, string> { { "id", "geomloader" } };
                _ = SendExecutableAskAsync(client, "send_init_data", args, token);
            }
        }
    }

    private void HandleServerMessageReceived(string firstKey, string content)
    {
        if (string.IsNullOrEmpty(content) || content.Equals("{}")) return;

        switch (firstKey)
        {
            case "precision":
                parameters = ConnectionParameter.CreateFromJSON(content);
                converter = new CoordinateConverter(
                    parameters.precision,
                    GamaCRSCoefX,
                    GamaCRSCoefY,
                    GamaCRSCoefZ,
                    GamaCRSOffsetX,
                    GamaCRSOffsetY,
                    offsetYBackgroundGeom);
                break;

            case "properties":
                propertiesGAMA = AllProperties.CreateFromJSON(content);
                propertyMap = new Dictionary<string, PropertiesGAMA>();
                if (propertiesGAMA != null && propertiesGAMA.properties != null)
                {
                    foreach (PropertiesGAMA p in propertiesGAMA.properties)
                    {
                        propertyMap[p.id] = p;
                    }
                }
                break;

            case "pointsLoc":
                if (infoWorld == null)
                {
                    infoWorld = WorldJSONInfo.CreateFromJSON(content);
                }
                break;
        }
    }

    private GameObject InstantiatePrefab(string name, PropertiesGAMA prop)
    {
        if (prop.prefabObj == null)
        {
            prop.loadPrefab(parameters.precision);
        }
        if (prop.prefabObj == null)
        {
            Debug.LogWarning("GAMAGeometryLoader: Could not load prefab '" + prop.prefab + "' for " + name);
            return null;
        }

        GameObject obj = UnityEngine.Object.Instantiate(prop.prefabObj);
        float scale = ((float)prop.size) / parameters.precision;
        obj.transform.localScale = new Vector3(scale, scale, scale);
        obj.SetActive(true);

        if (prop.hasCollider)
        {
            if (obj.TryGetComponent<LODGroup>(out var lod))
            {
                foreach (LOD l in lod.GetLODs())
                {
                    if (l.renderers != null && l.renderers.Length > 0 && l.renderers[0] != null)
                    {
                        GameObject b = l.renderers[0].gameObject;
                        if (b.GetComponent<Collider>() == null)
                            b.AddComponent<BoxCollider>();
                    }
                }
            }
            else if (obj.GetComponent<Collider>() == null)
            {
                obj.AddComponent<BoxCollider>();
            }
        }

        ConfigureGameObject(obj, name, prop);
        return obj;
    }

    private void ConfigureGameObject(GameObject obj, string name, PropertiesGAMA prop)
    {
        obj.name = name;

        if (!string.IsNullOrEmpty(prop.tag))
            obj.tag = prop.tag;

        if (prop.isInteractable)
        {
            UnityEngine.XR.Interaction.Toolkit.Interactables.XRBaseInteractable interaction;
            if (prop.isGrabable)
            {
                interaction = obj.AddComponent<UnityEngine.XR.Interaction.Toolkit.Interactables.XRGrabInteractable>();
                Rigidbody rb = obj.GetComponent<Rigidbody>();
                if (rb != null && prop.constraints != null && prop.constraints.Count == 6)
                {
                    if (prop.constraints[0]) rb.constraints |= RigidbodyConstraints.FreezePositionX;
                    if (prop.constraints[1]) rb.constraints |= RigidbodyConstraints.FreezePositionY;
                    if (prop.constraints[2]) rb.constraints |= RigidbodyConstraints.FreezePositionZ;
                    if (prop.constraints[3]) rb.constraints |= RigidbodyConstraints.FreezeRotationX;
                    if (prop.constraints[4]) rb.constraints |= RigidbodyConstraints.FreezeRotationY;
                    if (prop.constraints[5]) rb.constraints |= RigidbodyConstraints.FreezeRotationZ;
                }
            }
            else
            {
                interaction = obj.AddComponent<UnityEngine.XR.Interaction.Toolkit.Interactables.XRSimpleInteractable>();
            }

            if (interaction.colliders.Count == 0)
            {
                Collider[] cs = obj.GetComponentsInChildren<Collider>();
                if (cs != null)
                {
                    foreach (Collider c in cs)
                    {
                        interaction.colliders.Add(c);
                    }
                }
            }
        }
    }

    private void GenerateGeometriesInScene()
    {
        Debug.Log("GAMAGeometryLoader: Generating geometries...");
        var mapObjects = new Dictionary<PropertiesGAMA, List<GameObject>>();
        int cptPrefab = 0;
        int cptGeom = 0;

        for (int i = 0; i < infoWorld.names.Count; i++)
        {
            string name = infoWorld.names[i];
            string propId = infoWorld.propertyID[i];
            if (!propertyMap.TryGetValue(propId, out PropertiesGAMA prop)) continue;

            GameObject obj = null;

            if (prop.hasPrefab)
            {
                obj = InstantiatePrefab(name, prop);
                if (obj != null)
                {
                    List<int> pt = infoWorld.pointsLoc[cptPrefab].c;
                    Vector3 pos = converter.fromGAMACRS(pt[0], pt[1], pt[2]);
                    pos.y += prop.yOffsetF;
                    float rot = prop.rotationCoeffF * ((0.0f + pt[3]) / parameters.precision) + prop.rotationOffsetF;
                    obj.transform.SetPositionAndRotation(pos, Quaternion.AngleAxis(rot, Vector3.up));
                }
                cptPrefab++;
            }
            else
            {
                if (polyGen == null)
                {
                    polyGen = PolygonGenerator.GetInstance();
                    polyGen.Init(converter);
                }

                List<int> pt = infoWorld.pointsGeom[cptGeom].c;
                float yOffset = (0.0f + infoWorld.offsetYGeom[cptGeom]) / (0.0f + parameters.precision);

                obj = polyGen.GeneratePolygons(true, name, pt.ToArray(), prop, parameters.precision);
                obj.transform.position = new Vector3(
                    obj.transform.position.x,
                    obj.transform.position.y + yOffset,
                    obj.transform.position.z);

                if (prop.hasCollider)
                {
                    MeshCollider mc = obj.AddComponent<MeshCollider>();
                    if (prop.isGrabable) mc.convex = true;
                    MeshFilter mf = obj.GetComponent<MeshFilter>();
                    mc.sharedMesh = mf != null && mf.sharedMesh != null ? mf.sharedMesh : polyGen.surroundMesh;
                }

                ConfigureGameObject(obj, name, prop);
                cptGeom++;
            }

            if (obj != null)
            {
                if (!mapObjects.TryGetValue(prop, out List<GameObject> list))
                {
                    list = new List<GameObject>();
                    mapObjects[prop] = list;
                }
                list.Add(obj);
            }
        }

        GameObject root = new GameObject("GENERATED");
        foreach (var kvp in mapObjects)
        {
            GameObject group = new GameObject(kvp.Key.id);
            group.transform.parent = root.transform;
            foreach (GameObject o in kvp.Value)
            {
                o.transform.parent = group.transform;
            }
        }

        infoWorld = null;
    }

    private static async Task SendExecutableAskAsync(
        ClientWebSocket client,
        string action,
        Dictionary<string, string> arguments,
        CancellationToken token)
    {
        var payload = new Dictionary<string, string>
        {
            { "type", "ask" },
            { "action", action },
            { "args", JsonConvert.SerializeObject(arguments) },
            { "agent", AgentToSendInfo }
        };
        await SendTextAsync(client, JsonConvert.SerializeObject(payload), token);
    }

    private static async Task SendTextAsync(ClientWebSocket client, string message, CancellationToken token)
    {
        if (client.State != WebSocketState.Open) return;
        byte[] bytes = Encoding.UTF8.GetBytes(message);
        await client.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token);
    }

    private static async Task<string> ReceiveTextMessageAsync(ClientWebSocket client, CancellationToken token)
    {
        byte[] buffer = new byte[8192];
        using (var ms = new MemoryStream())
        {
            WebSocketReceiveResult result;
            do
            {
                result = await client.ReceiveAsync(new ArraySegment<byte>(buffer), token);
                if (result.MessageType == WebSocketMessageType.Close)
                    return null;

                ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text)
                return string.Empty;

            return Encoding.UTF8.GetString(ms.ToArray());
        }
    }

    private static async Task CloseClientSafelyAsync(ClientWebSocket client)
    {
        try
        {
            if (client.State == WebSocketState.Open || client.State == WebSocketState.CloseReceived)
            {
                using (var closeCts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                {
                    await client.CloseAsync(WebSocketCloseStatus.NormalClosure, "Done", closeCts.Token);
                }
            }
        }
        catch
        {
            // Ignore close errors during cleanup
        }
    }
}
