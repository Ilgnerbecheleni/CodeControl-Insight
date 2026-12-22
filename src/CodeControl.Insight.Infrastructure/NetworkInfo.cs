using System.Net.NetworkInformation;
using System.Net.Sockets;
using CodeControl.Insight.Application.Abstractions;

namespace CodeControl.Insight.Infrastructure;

public sealed class NetworkInfo : INetworkInfo
{
    public IReadOnlyList<NetworkAddress> LocalAddresses()
    {
        try
        {
            return [.. NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
                // Adaptadores com gateway estão em uma rede de verdade; os demais costumam ser virtuais.
                .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                .SelectMany(n => n.GetIPProperties().UnicastAddresses
                    .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                    .Select(a => new NetworkAddress(a.Address.ToString(), n.Name)))];
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }
}
