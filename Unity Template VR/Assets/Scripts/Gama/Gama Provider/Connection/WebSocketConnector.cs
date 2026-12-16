using System;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using NativeWebSocket;
using UnityEngine;

public abstract class WebSocketConnector : MonoBehaviour
{
    protected string DefaultIP = "localhost";
    protected string DefaultPort = "8080";

    protected string host;
    protected string port;

    private WebSocket socket;
    private bool isConnecting = false;
    private bool isDisposing = false;

    protected int HeartbeatInMs = 5000; // only for middleware mode
    protected bool DesktopMode = false;

    [Tooltip("When enabled, always connects to localhost:8080 instead of the IP/Port configured in PlayerPrefs (Startup/IP Menu). Disable for standalone Meta Quest builds.")]
    public bool fixedProperties = true;

    protected bool UseMiddlewareDM = true;

    protected int numErrorsBeforeDeconnection = 10;
    protected int numErrors = 0;

    protected virtual void Start()
    {
        ResolveEndpoint();
        ConnectOnStart();
    }

    protected void ResolveEndpoint()
    {
        host = PlayerPrefs.GetString("IP");
        port = PlayerPrefs.GetString("PORT");

        if (DesktopMode)
        {
            host = "localhost";
            port = "8080";
        }
        else if (fixedProperties)
        {
            host = DefaultIP;
            port = DefaultPort;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(host))
            {
                host = DefaultIP;
            }
            if (string.IsNullOrWhiteSpace(port))
            {
                port = DefaultPort;
            }
        }

        Debug.Log("WebSocketConnector host: " + host + " PORT: " + port);
    }

    protected virtual void ConnectOnStart()
    {
        _ = ConnectSocketAsync();
    }

    protected WebSocket CreateAndBindSocket()
    {
        if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(port))
        {
            ResolveEndpoint();
        }

        WebSocket newSocket = new WebSocket("ws://" + host + ":" + port + "/");

        newSocket.OnOpen += () =>
        {
            if (socket != newSocket || isDisposing) return;
            numErrors = 0;
            Debug.Log("WS connected!");
            HandleConnectionOpen();
        };

        newSocket.OnMessage += (byte[] msg) =>
        {
            if (socket != newSocket || isDisposing) return;
            string mes = Encoding.UTF8.GetString(msg);
            ManageMessage(mes);
        };

        newSocket.OnError += (string errMsg) =>
        {
            if (socket != newSocket || isDisposing) return;
            Debug.LogWarning("WS error: " + errMsg);
        };

        newSocket.OnClose += (WebSocketCloseCode code) =>
        {
            if (socket != newSocket || isDisposing) return;
            Debug.Log("WS closed with code: " + code.ToString());
            HandleConnectionClosed();
        };

        socket = newSocket;
        return newSocket;
    }

    protected async Task ConnectSocketAsync()
    {
        if (isConnecting || isDisposing) return;

        isConnecting = true;
        try
        {
            if (socket != null)
            {
                await CloseSocketInternalAsync(socket);
            }

            WebSocket targetSocket = CreateAndBindSocket();
            await targetSocket.Connect();
        }
        catch (Exception ex)
        {
            if (!isDisposing)
            {
                Debug.LogWarning("WebSocketConnector: Connection failed - " + ex.Message);
                HandleConnectionClosed();
            }
        }
        finally
        {
            isConnecting = false;
        }
    }

    protected async Task CloseSocketAsync()
    {
        WebSocket current = socket;
        socket = null;
        await CloseSocketInternalAsync(current);
    }

    private async Task CloseSocketInternalAsync(WebSocket target)
    {
        if (target == null) return;

        try
        {
            if (target.State == WebSocketState.Open || target.State == WebSocketState.Connecting)
            {
                await target.Close();
            }
        }
        catch (Exception ex)
        {
            Debug.LogWarning("WebSocketConnector: Error closing socket - " + ex.Message);
        }
    }

    protected virtual void HandleConnectionClosed()
    {
    }

    protected virtual void ManageMessage(string message)
    {
    }

    protected virtual void HandleConnectionOpen()
    {
    }

    private async void OnApplicationQuit()
    {
        isDisposing = true;
        await CloseSocketAsync();
    }

    private async void OnDestroy()
    {
        isDisposing = true;
        await CloseSocketAsync();
    }

    void Update()
    {
#if !UNITY_WEBGL || UNITY_EDITOR
        socket?.DispatchMessageQueue();
#endif
    }

    protected async void SendMessageToServer(string message)
    {
        if (isDisposing || socket == null || socket.State != WebSocketState.Open)
        {
            return;
        }

        try
        {
            await socket.SendText(message);
            numErrors = 0;
        }
        catch (Exception ex)
        {
            numErrors++;
            Debug.LogWarning("WebSocketConnector: Failed to send message - " + ex.Message);
            if (numErrors > numErrorsBeforeDeconnection)
            {
                numErrors = 0;
                await CloseSocketAsync();
                HandleConnectionClosed();
            }
        }
    }

    protected WebSocket GetSocket()
    {
        return socket;
    }

    protected bool ValidIp(string ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return false;
        if (ip.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return IPAddress.TryParse(ip, out _);
    }
}
