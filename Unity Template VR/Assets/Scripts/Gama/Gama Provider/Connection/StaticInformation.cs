using System;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

public static class StaticInformation
{
    public static string endOfGame { get; set; }
    private static string connectionId;

    public static string getId()
    {
        if (string.IsNullOrEmpty(connectionId))
        {
            connectionId = ResolveDefaultConnectionId();
        }
        return connectionId;
    }

    public static void SetConnectionId(string customId)
    {
        if (!string.IsNullOrWhiteSpace(customId))
        {
            connectionId = customId.Trim();
        }
    }

    private static string ResolveDefaultConnectionId()
    {
        try
        {
            // Prefer an active, non-loopback, non-virtual LAN IPv4 address.
            foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback ||
                    ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;

                foreach (UnicastIPAddressInformation ip in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ip.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    if (IPAddress.IsLoopback(ip.Address)) continue;

                    byte[] bytes = ip.Address.GetAddressBytes();
                    // Skip link-local APIPA (169.254.x.x)
                    if (bytes[0] == 169 && bytes[1] == 254) continue;

                    return "Player_" + bytes[3];
                }
            }

            // Fallback to DNS host lookup
            string hostName = Dns.GetHostName();
            IPAddress[] addresses = Dns.GetHostEntry(hostName).AddressList;
            foreach (IPAddress a in addresses)
            {
                if (a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a))
                {
                    byte[] bytes = a.GetAddressBytes();
                    return "Player_" + bytes[3];
                }
            }

            return !string.IsNullOrEmpty(hostName) ? hostName : "Player_0";
        }
        catch
        {
            return "Player_" + UnityEngine.Random.Range(100, 999);
        }
    }
}
