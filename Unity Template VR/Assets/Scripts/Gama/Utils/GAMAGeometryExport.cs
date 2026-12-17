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

public class GAMAGeometryExport
{
    private const string AgentToSendInfo = "simulation[0].unity_linker[0]";
    private const int DefaultTimeoutSeconds = 60;

    protected ConnectionParameter parameters;

    public float GamaCRSCoefX = 1.0f;
    public float GamaCRSCoefY = 1.0f;
    public float GamaCRSOffsetX = 0.0f;
    public float GamaCRSOffsetY = 0.0f;

    public void ManageGeometries(GameObject objectToSend_, string ip_, string port_, float x, float y, float ox, float oy)
    {
        _ = ExportGeometriesAsync(objectToSend_, ip_, port_, x, y, ox, oy, CancellationToken.None);
    }

    public async Task<bool> ExportGeometriesAsync(
        GameObject objectToSend_,
        string ip_,
        string port_,
        float x,
        float y,
        float ox,
        float oy,
        CancellationToken externalToken,
        Action<string> onStatusChanged = null)
    {
        if (objectToSend_ == null)
        {
            Debug.LogWarning("GAMAGeometryExport: No GameObject selected to export.");
            onStatusChanged?.Invoke("No GameObject selected to export.");
            return false;
        }

        parameters = null;
        GamaCRSCoefX = x;
        GamaCRSCoefY = y;
        GamaCRSOffsetX = ox;
        GamaCRSOffsetY = oy;

        onStatusChanged?.Invoke("Serializing Unity geometries...");
        UnityGeometry ug = new UnityGeometry(objectToSend_, new CoordinateConverter(10000, x, y, ox, oy));
        string geomJson = ug.ToJSON();

        var argsToSend = new Dictionary<string, string>
        {
            { "geoms", geomJson }
        };

        string uriString = "ws://" + ip_ + ":" + port_ + "/";
        Debug.Log("GAMAGeometryExport: Connecting to " + uriString);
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
                    { "id", "geomexporter" },
                    { "heartbeat", "5000" }
                };
                await SendTextAsync(client, JsonConvert.SerializeObject(jsonId), linkedCts.Token);
                Debug.Log("GAMAGeometryExport: Connection opened");
                onStatusChanged?.Invoke("Connected. Add player 'geomexporter' in middleware...");

                bool initDataRequested = false;

                while (client.State == WebSocketState.Open && !linkedCts.IsCancellationRequested)
                {
                    string message = await ReceiveTextMessageAsync(client, linkedCts.Token);
                    if (message == null) break;

                    HandleReceivedMessage(message, client, ref initDataRequested, linkedCts.Token, onStatusChanged);

                    if (parameters != null)
                    {
                        onStatusChanged?.Invoke("Sending geometries to GAMA...");
                        await SendExecutableAskAsync(client, "receive_geometries", argsToSend, linkedCts.Token);
                        Debug.Log("GAMAGeometryExport: Geometries exported successfully.");
                        onStatusChanged?.Invoke("Export completed successfully.");
                        return true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                string reason = externalToken.IsCancellationRequested
                    ? "Export cancelled by user."
                    : "Export timed out after " + DefaultTimeoutSeconds + " seconds.";
                Debug.LogWarning("GAMAGeometryExport: " + reason);
                onStatusChanged?.Invoke(reason);
                return false;
            }
            catch (Exception ex)
            {
                Debug.LogError("GAMAGeometryExport: Error - " + ex.Message);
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
            Debug.LogWarning("GAMAGeometryExport: Invalid JSON received - " + ex.Message);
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
                onStatusChanged?.Invoke("Authenticated. Waiting for simulation parameters...");
                var args = new Dictionary<string, string> { { "id", "geomexporter" } };
                _ = SendExecutableAskAsync(client, "send_init_data", args, token);
            }
        }
    }

    private void HandleServerMessageReceived(string firstKey, string content)
    {
        if (string.IsNullOrEmpty(content) || content.Equals("{}")) return;
        if (firstKey == null && content.Contains("precision"))
            firstKey = "precision";

        if ("precision".Equals(firstKey))
        {
            parameters = ConnectionParameter.CreateFromJSON(content);
            Debug.Log("GAMAGeometryExport: Received parameter data");
        }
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
