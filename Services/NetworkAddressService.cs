using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace YFRemote.Server.Services;

internal static class NetworkAddressService
{
    public static string GetLocalAddress(int port, string scheme = "http")
    {
        return $"{scheme}://localhost:{port}";
    }

    public static string GetDeviceAddress(int port, string scheme = "http")
    {
        try
        {
            var address = GetActiveAdaptersWithIpv4()
                .OrderByDescending(entry => GetAdapterPriority(entry.IsWired, entry.HasGateway, entry.IsLinkLocal))
                .Select(entry => entry.Address)
                .FirstOrDefault();

            return address is null
                ? GetLocalAddress(port, scheme)
                : $"{scheme}://{address}:{port}";
        }
        catch (NetworkInformationException)
        {
            return GetLocalAddress(port, scheme);
        }
    }

    // MAC-Adresse der Netzwerkkarte hinter GetDeviceAddress, fuer Wake-on-LAN von einem anderen
    // Geraet aus, und ob sie WLAN ist - darueber wecken die meisten PCs nicht auf. Ohne brauchbare
    // IPv4-Adresse oder MAC (z. B. nur Loopback) ist MacAddress null.
    public static (string? MacAddress, bool Wireless) GetDeviceAdapter()
    {
        try
        {
            var best = GetActiveAdaptersWithIpv4()
                .OrderByDescending(entry => GetAdapterPriority(entry.IsWired, entry.HasGateway, entry.IsLinkLocal))
                .FirstOrDefault();

            return best.Interface is null
                ? (null, false)
                : (FormatMacAddress(best.Interface.GetPhysicalAddress().GetAddressBytes()),
                    best.Interface.NetworkInterfaceType == NetworkInterfaceType.Wireless80211);
        }
        catch (NetworkInformationException)
        {
            return (null, false);
        }
    }

    // Alle aktiven verkabelten Ethernet-IPv4-Adressen (inkl. 169.254.x.x bei direktem LAN-Kabel
    // zwischen zwei PCs ohne Router/DHCP), bevorzugt geroutete vor Link-Local.
    public static IReadOnlyList<IPAddress> GetWiredLanIpv4Addresses()
    {
        try
        {
            return GetActiveAdaptersWithIpv4()
                .Where(entry => entry.IsWired)
                .OrderByDescending(entry => GetAdapterPriority(entry.IsWired, entry.HasGateway, entry.IsLinkLocal))
                .Select(entry => entry.Address)
                .Distinct()
                .ToArray();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    public static string? GetWiredLanAddress(int port, string scheme = "http")
    {
        var address = GetWiredLanIpv4Addresses().FirstOrDefault();
        return address is null ? null : $"{scheme}://{address}:{port}";
    }

    public static bool IsReachableOverWiredLan(IPAddress remoteAddress)
    {
        if (remoteAddress.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        try
        {
            return GetActiveAdaptersWithIpv4()
                .Where(entry => entry.IsWired && entry.Mask is not null)
                .Any(entry => IsInSameSubnet(remoteAddress, entry.Address, entry.Mask!));
        }
        catch (NetworkInformationException)
        {
            return false;
        }
    }

    internal static string? FormatMacAddress(byte[] bytes)
    {
        return bytes.Length == 6 && bytes.Any(value => value != 0)
            ? string.Join(':', bytes.Select(value => value.ToString("X2")))
            : null;
    }

    // Immer ueber HTTP: das Zertifikat muss geladen werden koennen, bevor das Geraet der
    // HTTPS-Adresse ueberhaupt vertraut.
    public static string GetCertificateUrl(int httpPort)
    {
        return new Uri(new Uri(GetDeviceAddress(httpPort)), "/ca.crt").AbsoluteUri;
    }

    // Alle LAN-Adressen, nicht nur die bevorzugte: das Serverzertifikat muss jede abdecken, ueber
    // die ein Geraet den Server erreichen kann (inkl. direkter Ethernet-Link-Local-Verbindungen).
    public static IReadOnlyCollection<IPAddress> GetLocalIpv4Addresses()
    {
        try
        {
            return GetActiveAdaptersWithIpv4()
                .Select(entry => entry.Address)
                .Distinct()
                .ToArray();
        }
        catch (NetworkInformationException)
        {
            return [];
        }
    }

    // 255.255.255.255 plus die Broadcast-Adresse jedes Netzes: Windows schickt den allgemeinen
    // Broadcast nur ueber eine Karte, bei VPN oder zweitem Adapter oft ueber die falsche.
    public static IReadOnlyCollection<IPAddress> GetBroadcastAddresses()
    {
        try
        {
            return GetActiveAdaptersWithIpv4()
                .Where(entry => entry.Mask is not null)
                .Select(entry => GetBroadcastAddress(entry.Address, entry.Mask!))
                .Prepend(IPAddress.Broadcast)
                .Distinct()
                .ToArray();
        }
        catch (NetworkInformationException)
        {
            return [IPAddress.Broadcast];
        }
    }

    internal static IPAddress GetBroadcastAddress(IPAddress address, IPAddress mask)
    {
        var bytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        for (var index = 0; index < bytes.Length; index++)
        {
            bytes[index] |= (byte)~maskBytes[index];
        }

        return new IPAddress(bytes);
    }

    private static bool HasDefaultGateway(NetworkInterface networkInterface)
    {
        return networkInterface.GetIPProperties().GatewayAddresses.Any(gateway =>
            !gateway.Address.Equals(IPAddress.Any) &&
            !gateway.Address.Equals(IPAddress.IPv6Any));
    }

    internal static bool IsUsableIpv4Address(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(address))
        {
            return false;
        }

        return !IsLinkLocalIpv4Address(address);
    }

    internal static bool IsLinkLocalIpv4Address(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 169 && bytes[1] == 254;
    }

    internal static bool IsWiredEthernet(NetworkInterfaceType interfaceType) =>
        interfaceType is NetworkInterfaceType.Ethernet
            or NetworkInterfaceType.FastEthernetT
            or NetworkInterfaceType.FastEthernetFx
            or NetworkInterfaceType.GigabitEthernet
            or NetworkInterfaceType.Ethernet3Megabit;

    // Direkte PC-zu-PC-LAN-Kabel ohne Router bekommen unter Windows 169.254.x.x (APIPA). Auf einer
    // aktiven verkabelten Ethernet-Karte ist diese Adresse genau die gewuenschte LAN-Verbindung.
    internal static bool IsUsableAdapterIpv4Address(IPAddress address, NetworkInterfaceType interfaceType) =>
        IsUsableIpv4Address(address) || (IsWiredEthernet(interfaceType) && IsLinkLocalIpv4Address(address));

    // Netzwerkkarten von VirtualBox (Host-Only), VMware und Hyper-V melden sich als Ethernet, haengen
    // aber an keinem Kabel. Ein externer Hyper-V-Switch behaelt die MAC der echten Karte und zaehlt weiter.
    // ponytail: feste MAC-Praefixe, weitere Hypervisoren bei Bedarf ergaenzen.
    internal static bool IsVirtualMacAddress(byte[] bytes) =>
        bytes is [0x0A, 0x00, 0x27, ..] or [0x00, 0x50, 0x56, ..] or [0x00, 0x15, 0x5D, ..];

    // Ethernet mit Gateway > WLAN/sonstige mit Gateway > Ethernet ohne Gateway > sonstige ohne Gateway >
    // Ethernet Link-Local. Ohne Gateway ist es ein Direktkabel oder ein virtuelles Netz: ueber LAN-Suche
    // und Zusatzadresse nutzbar, aber fuer Handys im WLAN (QR-Code) nicht erreichbar.
    internal static int GetAdapterPriority(bool isWired, bool hasGateway, bool isLinkLocal) =>
        (isWired, hasGateway, isLinkLocal) switch
        {
            (true, true, false) => 40,
            (false, true, false) => 30,
            (true, false, false) => 25,
            (_, _, false) => 20,
            (true, _, true) => 10,
            _ => 0
        };

    internal static bool IsInSameSubnet(IPAddress remoteAddress, IPAddress localAddress, IPAddress mask)
    {
        if (remoteAddress.AddressFamily != AddressFamily.InterNetwork
            || localAddress.AddressFamily != AddressFamily.InterNetwork
            || mask.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var remote = remoteAddress.GetAddressBytes();
        var local = localAddress.GetAddressBytes();
        var subnet = mask.GetAddressBytes();
        for (var i = 0; i < 4; i++)
        {
            if ((remote[i] & subnet[i]) != (local[i] & subnet[i]))
            {
                return false;
            }
        }

        return true;
    }

    private readonly record struct AdapterAddress(
        NetworkInterface Interface,
        IPAddress Address,
        IPAddress? Mask,
        bool IsWired,
        bool HasGateway,
        bool IsLinkLocal);

    private static IEnumerable<AdapterAddress> GetActiveAdaptersWithIpv4()
    {
        foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (networkInterface.OperationalStatus != OperationalStatus.Up
                || networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
            {
                continue;
            }

            var isWired = IsWiredEthernet(networkInterface.NetworkInterfaceType)
                && !IsVirtualMacAddress(networkInterface.GetPhysicalAddress().GetAddressBytes());
            var hasGateway = HasDefaultGateway(networkInterface);
            foreach (var unicast in networkInterface.GetIPProperties().UnicastAddresses)
            {
                var address = unicast.Address;
                if (!IsUsableAdapterIpv4Address(address, networkInterface.NetworkInterfaceType))
                {
                    continue;
                }

                yield return new AdapterAddress(
                    networkInterface,
                    address,
                    unicast.IPv4Mask,
                    isWired,
                    hasGateway,
                    IsLinkLocalIpv4Address(address));
            }
        }
    }
}
