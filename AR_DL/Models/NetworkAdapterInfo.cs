using System.Net;
using System.Net.NetworkInformation;
using AR_DL.Localization;

namespace AR_DL.Models;

public sealed class NetworkAdapterInfo
{
    public string Id { get; set; } = string.Empty;
    public int InterfaceIndex { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public NetworkInterfaceType InterfaceType { get; set; }
    public string LocalIpAddress { get; set; } = string.Empty;
    public string GatewayAddress { get; set; } = string.Empty;
    public double LinkSpeedMbps { get; set; }
    public bool IsOperational { get; set; }
    public bool HasInternetGateway { get; set; }
    public bool IsSelected { get; set; } = true;

    // Live runtime telemetry
    public double LiveDownloadBytesPerSec { get; set; }
    public double RollingAvgBytesPerSec { get; set; }
    public int LatencyMs { get; set; } = -1;
    public int ActiveSegmentCount { get; set; }
    public int ConsecutiveErrors { get; set; }
    public long TotalSessionBytes { get; set; }
    public bool IsProbingInternet { get; set; }
    public bool? IsInternetVerified { get; set; } // null = not tested yet, true = verified online, false = offline/unreachable
    public bool IsDegraded => ConsecutiveErrors >= 3 || !IsOperational || IsInternetVerified == false;

    public IPAddress? ParsedIp => IPAddress.TryParse(LocalIpAddress, out var ip) ? ip : null;

    public string FriendlyType => ((int)InterfaceType) switch
    {
        53 => Loc.Get("Str_Nic_TypeVpnTun"),
        _ => InterfaceType switch
        {
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.GigabitEthernet => Loc.Get("Str_Nic_TypeLan"),
            NetworkInterfaceType.Wireless80211 => Loc.Get("Str_Nic_TypeWifi"),
            NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => Loc.Get("Str_Nic_TypeMobile"),
            NetworkInterfaceType.Ppp or NetworkInterfaceType.Tunnel => Loc.Get("Str_Nic_TypeVpn"),
            _ => Loc.Get("Str_Nic_TypeVirtual")
        }
    };

    public string AccentColorHex => ((int)InterfaceType) switch
    {
        53 => "#A78BFA",
        _ => InterfaceType switch
        {
            NetworkInterfaceType.Ethernet or NetworkInterfaceType.FastEthernetT or NetworkInterfaceType.GigabitEthernet => "#38BDF8",
            NetworkInterfaceType.Wireless80211 => "#10B981",
            NetworkInterfaceType.Wwanpp or NetworkInterfaceType.Wwanpp2 => "#F59E0B",
            _ => "#A78BFA"
        }
    };
}
