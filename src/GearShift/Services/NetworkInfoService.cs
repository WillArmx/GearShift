using System.Linq;
using System.Net.NetworkInformation;

namespace GearShift.Services;

public sealed record NetworkAdapterInfo(string Name, string Description, string Speed, string Status);

public static class NetworkInfoService
{
    public static NetworkAdapterInfo[] GetAdapters()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.NetworkInterfaceType != NetworkInterfaceType.Loopback &&
                            n.NetworkInterfaceType != NetworkInterfaceType.Tunnel)
                .Select(n => new NetworkAdapterInfo(
                    n.Name,
                    n.Description,
                    n.Speed > 0 ? $"{n.Speed / 1_000_000} Mbps" : "—",
                    n.OperationalStatus.ToString()))
                .OrderByDescending(n => n.Status == "Up")
                .ToArray();
        }
        catch
        {
            return System.Array.Empty<NetworkAdapterInfo>();
        }
    }
}
