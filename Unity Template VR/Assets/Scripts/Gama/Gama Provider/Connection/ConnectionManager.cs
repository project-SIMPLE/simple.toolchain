using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

public class ConnectionManager : WebSocketConnector
{
    private ConnectionState currentState;
    private bool connectionRequested;

    // called when the connection state is manually changed
    public event Action<ConnectionState> OnConnectionStateChanged;

    // called when a "json_simulation" message is received
    public event Action<String, String> OnServerMessageReceived;

    // called when a "json_state" message is received 
    public event Action<JObject> OnConnectionStateReceived;

    // called when a connection request fails
    public event Action<bool> OnConnectionAttempted;

    public static ConnectionManager Instance = null;

    // use to separate messages in the case where the middleware is not used
    protected String MessageSeparator = "|||";

    private String AgentToSendInfo = "simulation[0].unity_linker[0]";

    // Reusable outbound payload dictionaries (main thread only) to reduce per-tick GC
    private readonly Dictionary<string, string> reusableAskPayload = new Dictionary<string, string>(4)
    {
        { "type", "ask" },
        { "action", string.Empty },
        { "args", string.Empty },
        { "agent", "simulation[0].unity_linker[0]" }
    };

    private readonly Dictionary<string, string> reusableExpressionPayload = new Dictionary<string, string>(2)
    {
        { "type", "expression" },
        { "expr", string.Empty }
    };

    // ############################################# UNITY FUNCTIONS #############################################
    void Awake()
    {
        Debug.Log("ConnectionManager Awake host: " + PlayerPrefs.GetString("IP") + " PORT: " + PlayerPrefs.GetString("PORT"));

        Instance = this;
        UpdateConnectionState(ConnectionState.DISCONNECTED);
    }

    protected override void ConnectOnStart()
    {
        TryConnectionToServer();
    }

    public string GetMessageSeparator()
    {
        return MessageSeparator;
    }

    // ############################################# CONNECTION HANDLER #############################################
    public void UpdateConnectionState(ConnectionState newState)
    {
        switch (newState)
        {
            case ConnectionState.PENDING:
                Debug.Log("ConnectionManager: UpdateConnectionState -> PENDING");
                break;
            case ConnectionState.CONNECTED:
                Debug.Log("ConnectionManager: UpdateConnectionState -> CONNECTED");
                break;
            case ConnectionState.AUTHENTICATED:
                Debug.Log("ConnectionManager: UpdateConnectionState -> AUTHENTICATED");
                break;
            case ConnectionState.DISCONNECTED:
                Debug.Log("ConnectionManager: UpdateConnectionState -> DISCONNECTED");
                break;
            default:
                break;
        }

        currentState = newState;
        OnConnectionStateChanged?.Invoke(newState);
    }

    // ############################################# HANDLERS #############################################
    protected override void HandleConnectionOpen()
    {
        var jsonId = new Dictionary<string, string>
        {
            { "type", "connection" },
            { "id", StaticInformation.getId() },
            { "heartbeat", HeartbeatInMs.ToString() }
        };
        string jsonStringId = JsonConvert.SerializeObject(jsonId);
        SendMessageToServer(jsonStringId);
        Debug.Log("ConnectionManager: Connection opened");
    }

    protected override void ManageMessage(string message)
    {
        if (string.IsNullOrEmpty(message)) return;

        // Fast zero-DOM path for high-frequency "json_output" and "ping" messages.
        // Avoids parsing huge WorldJSONInfo payloads with JObject only to re-serialize for JsonUtility.
        if (TryInspectEnvelope(message, out string fastType, out string fastFirstKey, out string fastContentsSlice))
        {
            if (fastType == "ping")
            {
                SendMessageToServer("{\"type\":\"pong\"}");
                return;
            }

            if (fastType == "json_output")
            {
                if (fastContentsSlice != null)
                {
                    OnServerMessageReceived?.Invoke(fastFirstKey, fastContentsSlice);
                }
                return;
            }
        }

        // Fallback / infrequent small control messages ("json_state", etc.)
        JObject jsonObj;
        try
        {
            jsonObj = JObject.Parse(message);
        }
        catch (Exception ex)
        {
            Debug.LogWarning("ConnectionManager: Failed to parse incoming JSON - " + ex.Message);
            return;
        }

        string type = jsonObj.Value<string>("type");
        if (string.IsNullOrEmpty(type)) return;

        switch (type)
        {
            case "ping":
                SendMessageToServer("{\"type\":\"pong\"}");
                break;

            case "json_state":
                OnConnectionStateReceived?.Invoke(jsonObj);
                bool authenticated = jsonObj.Value<bool>("in_game");
                bool connected = jsonObj.Value<bool>("connected");

                if (authenticated && connected)
                {
                    if (!IsConnectionState(ConnectionState.AUTHENTICATED))
                    {
                        connectionRequested = false;
                        Debug.Log("ConnectionManager: Player successfully authenticated");
                        UpdateConnectionState(ConnectionState.AUTHENTICATED);
                    }
                }
                else if (connected && !authenticated)
                {
                    if (!IsConnectionState(ConnectionState.CONNECTED))
                    {
                        connectionRequested = false;
                        Debug.Log("ConnectionManager: Successfully connected, waiting for authentication...");
                        UpdateConnectionState(ConnectionState.CONNECTED);
                        OnConnectionAttempted?.Invoke(true);
                    }
                    else
                    {
                        Debug.LogWarning("ConnectionManager: Already connected, waiting for authentication...");
                    }
                }
                break;

            case "json_output":
                JObject content = jsonObj["contents"] as JObject;
                if (content != null)
                {
                    String firstKey = content.Properties().Select(pp => pp.Name).FirstOrDefault();
                    OnServerMessageReceived?.Invoke(firstKey, content.ToString(Formatting.None));
                }
                break;

            default:
                break;
        }
    }

    /// <summary>
    /// Scans top-level JSON object fields in a single pass to extract "type" and, for "json_output",
    /// the raw "contents" object substring and its first property name without allocating a JObject tree.
    /// </summary>
    private static bool TryInspectEnvelope(string json, out string typeValue, out string firstContentKey, out string contentsSlice)
    {
        typeValue = null;
        firstContentKey = null;
        contentsSlice = null;

        int len = json.Length;
        int i = SkipWhitespace(json, 0, len);
        if (i >= len || json[i] != '{') return false;
        i++;

        while (i < len)
        {
            i = SkipWhitespace(json, i, len);
            if (i >= len) return false;
            if (json[i] == '}') break;

            if (json[i] == ',')
            {
                i++;
                continue;
            }

            if (json[i] != '"') return false;
            if (!TryReadSimpleJsonString(json, ref i, out string key)) return false;

            i = SkipWhitespace(json, i, len);
            if (i >= len || json[i] != ':') return false;
            i++;
            i = SkipWhitespace(json, i, len);
            if (i >= len) return false;

            if (key == "type" && json[i] == '"')
            {
                if (!TryReadSimpleJsonString(json, ref i, out typeValue)) return false;
                if (typeValue == "ping") return true;
                if (typeValue != "json_output") return false;
            }
            else if (key == "contents" && json[i] == '{')
            {
                int objStart = i;
                if (!TrySkipJsonComposite(json, ref i)) return false;
                contentsSlice = json.Substring(objStart, i - objStart);

                // Read first key inside contents object (if any)
                int innerIdx = SkipWhitespace(json, objStart + 1, i - 1);
                if (innerIdx < i - 1 && json[innerIdx] == '"')
                {
                    TryReadSimpleJsonString(json, ref innerIdx, out firstContentKey);
                }

                if (typeValue == "json_output") return true;
            }
            else
            {
                if (!TrySkipJsonValue(json, ref i)) return false;
            }
        }

        return typeValue == "ping" || (typeValue == "json_output" && contentsSlice != null);
    }

    private static int SkipWhitespace(string s, int index, int end)
    {
        while (index < end)
        {
            char c = s[index];
            if (c != ' ' && c != '\t' && c != '\r' && c != '\n') break;
            index++;
        }
        return index;
    }

    private static bool TryReadSimpleJsonString(string s, ref int index, out string result)
    {
        result = null;
        int len = s.Length;
        if (index >= len || s[index] != '"') return false;

        int start = ++index;
        while (index < len)
        {
            char c = s[index];
            if (c == '\\')
            {
                // Escaped string: fall back to full parser
                return false;
            }
            if (c == '"')
            {
                result = s.Substring(start, index - start);
                index++;
                return true;
            }
            index++;
        }
        return false;
    }

    private static bool TrySkipJsonString(string s, ref int index)
    {
        int len = s.Length;
        if (index >= len || s[index] != '"') return false;
        index++;
        while (index < len)
        {
            char c = s[index++];
            if (c == '\\')
            {
                if (index >= len) return false;
                index++;
            }
            else if (c == '"')
            {
                return true;
            }
        }
        return false;
    }

    private static bool TrySkipJsonComposite(string s, ref int index)
    {
        int len = s.Length;
        if (index >= len) return false;
        char open = s[index];
        if (open != '{' && open != '[') return false;

        int depth = 0;
        while (index < len)
        {
            char c = s[index];
            if (c == '"')
            {
                if (!TrySkipJsonString(s, ref index)) return false;
                continue;
            }
            if (c == '{' || c == '[') depth++;
            else if (c == '}' || c == ']')
            {
                depth--;
                index++;
                if (depth == 0) return true;
                continue;
            }
            index++;
        }
        return false;
    }

    private static bool TrySkipJsonValue(string s, ref int index)
    {
        int len = s.Length;
        if (index >= len) return false;
        char c = s[index];
        if (c == '"') return TrySkipJsonString(s, ref index);
        if (c == '{' || c == '[') return TrySkipJsonComposite(s, ref index);

        while (index < len)
        {
            c = s[index];
            if (c == ',' || c == '}' || c == ']' || c == ' ' || c == '\t' || c == '\r' || c == '\n')
                return true;
            index++;
        }
        return true;
    }

    protected override void HandleConnectionClosed()
    {
        Debug.Log("ConnectionManager: HandleConnectionClosed");
        if (connectionRequested)
        {
            connectionRequested = false;
            OnConnectionAttempted?.Invoke(false);
            Debug.Log("ConnectionManager: Failed to connect to server");
        }
        if (!IsConnectionState(ConnectionState.DISCONNECTED))
        {
            UpdateConnectionState(ConnectionState.DISCONNECTED);
        }
    }

    // ############################################# UTILITY FUNCTIONS #############################################
    public void TryConnectionToServer()
    {
        if (IsConnectionState(ConnectionState.DISCONNECTED))
        {
            ResolveEndpoint();
            Debug.Log("ConnectionManager: Attempting to connect to middleware - ws://" + host + ":" + port + "/");
            connectionRequested = true;
            UpdateConnectionState(ConnectionState.PENDING);

            _ = ConnectSocketAsync();
        }
        else
        {
            Debug.LogWarning("ConnectionManager: Already connected to middleware: " + this.currentState);
        }
    }

    public void DisconnectFromServer()
    {
        if (!IsConnectionState(ConnectionState.DISCONNECTED))
        {
            Debug.Log("ConnectionManager: Disconnecting from middleware...");
            connectionRequested = false;
            _ = CloseSocketAsync();
            UpdateConnectionState(ConnectionState.DISCONNECTED);
        }
        else
        {
            Debug.LogWarning("ConnectionManager: Already disconnected from middleware");
        }
    }

    public bool IsConnectionState(ConnectionState currentState)
    {
        return this.currentState == currentState;
    }

    public void SendExecutableExpression(string expression)
    {
        reusableExpressionPayload["expr"] = expression;
        string jsonStringExpression = JsonConvert.SerializeObject(reusableExpressionPayload);
        SendMessageToServer(jsonStringExpression);
    }

    public void SendExecutableAsk(string action, Dictionary<string, string> arguments)
    {
        reusableAskPayload["action"] = action;
        reusableAskPayload["args"] = arguments != null ? JsonConvert.SerializeObject(arguments) : "{}";
        reusableAskPayload["agent"] = AgentToSendInfo;

        string jsonStringExpression = JsonConvert.SerializeObject(reusableAskPayload);
        SendMessageToServer(jsonStringExpression);
    }

    public void DisconnectProperly()
    {
        SendMessageToServer("{\"type\":\"disconnect_properly\"}");
        DisconnectFromServer();
    }

    public string GetConnectionId()
    {
        return StaticInformation.getId();
    }

    public async void Reconnect()
    {
        Debug.Log("ConnectionManager: Reconnecting...");
        connectionRequested = false;
        await CloseSocketAsync();
        currentState = ConnectionState.DISCONNECTED;
        TryConnectionToServer();
    }
}

public enum ConnectionState
{
    DISCONNECTED,
    // waiting for connection to be established
    PENDING,
    // connection established, waiting for authentication
    CONNECTED,
    // connection established and authenticated
    AUTHENTICATED
}
