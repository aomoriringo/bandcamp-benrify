using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace BandcampBenrify.Core.Sync;

/// <summary>家のネットワークの番地。</summary>
public static class SyncNetwork
{
    /// <summary>インターネットに出ない IPv4 の番地か。</summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        return address.GetAddressBytes() is [10, ..] or [172, >= 16 and <= 31, ..] or [192, 168, ..] or [169, 254, ..] or [127, ..];
    }

    /// <summary>QR に入れる、この PC のつなぐ先。「PC名.local」と、つながっている回線の番地。</summary>
    public static IReadOnlyList<string> LocalHosts()
    {
        var addresses = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .Select(n => n.GetIPProperties())
            .OrderByDescending(p => p.GatewayAddresses.Count > 0) // 仮想の回線より、ルーターにつながっているものを先に試す
            .SelectMany(p => p.UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => IsPrivate(a) && !IPAddress.IsLoopback(a))
            .Select(a => a.ToString())
            .Distinct();
        return [Dns.GetHostName().Split('.')[0] + ".local", .. addresses];
    }
}
