using System.Net;
using System.Net.NetworkInformation;
using YFRemote.Server.Services;

namespace YFRemote.Server.Tests.Services;

[TestClass]
public sealed class NetworkAddressServiceTests
{
    [TestMethod]
    public void GetLocalAddress_ReturnsLocalhostWithPort()
    {
        Assert.AreEqual("http://localhost:5050", NetworkAddressService.GetLocalAddress(5050));
    }

    [TestMethod]
    public void GetDeviceAddress_ReturnsHttpUrlContainingPort()
    {
        var address = NetworkAddressService.GetDeviceAddress(5050);

        StringAssert.StartsWith(address, "http://");
        StringAssert.EndsWith(address, ":5050");
    }

    [TestMethod]
    [DataRow("192.168.1.10", true)]
    [DataRow("10.0.0.5", true)]
    [DataRow("127.0.0.1", false)]
    [DataRow("169.254.1.1", false)]
    public void IsUsableIpv4Address_Ipv4Address_ReturnsExpectedResult(string address, bool expected)
    {
        Assert.AreEqual(expected, NetworkAddressService.IsUsableIpv4Address(IPAddress.Parse(address)));
    }

    [TestMethod]
    public void FormatMacAddress_SixBytes_ReturnsColonSeparatedUpperHex()
    {
        Assert.AreEqual(
            "00:1A:2B:3C:4D:5E",
            NetworkAddressService.FormatMacAddress([0x00, 0x1A, 0x2B, 0x3C, 0x4D, 0x5E]));
    }

    [TestMethod]
    public void FormatMacAddress_EmptyOrAllZero_ReturnsNull()
    {
        Assert.IsNull(NetworkAddressService.FormatMacAddress([]));
        Assert.IsNull(NetworkAddressService.FormatMacAddress(new byte[6]));
    }

    [TestMethod]
    public void IsUsableIpv4Address_Ipv6Address_ReturnsFalse()
    {
        Assert.IsFalse(NetworkAddressService.IsUsableIpv4Address(IPAddress.Parse("::1")));
    }

    [TestMethod]
    public void GetCertificateUrl_UsesHttpAndTheGivenPort()
    {
        var url = NetworkAddressService.GetCertificateUrl(5050);

        StringAssert.StartsWith(url, "http://");
        StringAssert.EndsWith(url, ":5050/ca.crt");
    }

    [TestMethod]
    [DataRow("169.254.12.34", NetworkInterfaceType.Ethernet, true)]
    [DataRow("169.254.12.34", NetworkInterfaceType.GigabitEthernet, true)]
    [DataRow("169.254.12.34", NetworkInterfaceType.Wireless80211, false)]
    [DataRow("192.168.1.20", NetworkInterfaceType.Wireless80211, true)]
    [DataRow("127.0.0.1", NetworkInterfaceType.Ethernet, false)]
    public void IsUsableAdapterIpv4Address_AllowsLinkLocalOnlyOnWiredEthernet(
        string address,
        NetworkInterfaceType interfaceType,
        bool expected)
    {
        Assert.AreEqual(expected, NetworkAddressService.IsUsableAdapterIpv4Address(IPAddress.Parse(address), interfaceType));
    }

    [TestMethod]
    public void GetAdapterPriority_PrefersGatewayThenWiredEthernet()
    {
        var wiredGateway = NetworkAddressService.GetAdapterPriority(isWired: true, hasGateway: true, isLinkLocal: false);
        var wiredStatic = NetworkAddressService.GetAdapterPriority(isWired: true, hasGateway: false, isLinkLocal: false);
        var wirelessGateway = NetworkAddressService.GetAdapterPriority(isWired: false, hasGateway: true, isLinkLocal: false);
        var wiredLinkLocal = NetworkAddressService.GetAdapterPriority(isWired: true, hasGateway: false, isLinkLocal: true);

        Assert.IsTrue(wiredGateway > wirelessGateway);
        Assert.IsTrue(wirelessGateway > wiredStatic);
        Assert.IsTrue(wiredStatic > wiredLinkLocal);
        Assert.IsTrue(wiredLinkLocal > 0);
    }

    [TestMethod]
    [DataRow("0A0027000007", true)]
    [DataRow("005056C00001", true)]
    [DataRow("00155D012345", true)]
    [DataRow("001A2B3C4D5E", false)]
    [DataRow("", false)]
    public void IsVirtualMacAddress_DetectsHypervisorAdapters(string mac, bool expected)
    {
        Assert.AreEqual(expected, NetworkAddressService.IsVirtualMacAddress(Convert.FromHexString(mac)));
    }

    [TestMethod]
    [DataRow("169.254.99.5", "169.254.1.2", "255.255.0.0", true)]
    [DataRow("192.168.178.42", "192.168.178.10", "255.255.255.0", true)]
    [DataRow("192.168.179.42", "192.168.178.10", "255.255.255.0", false)]
    public void IsInSameSubnet_MatchesMaskedNetworkPrefix(string remote, string local, string mask, bool expected)
    {
        Assert.AreEqual(
            expected,
            NetworkAddressService.IsInSameSubnet(IPAddress.Parse(remote), IPAddress.Parse(local), IPAddress.Parse(mask)));
    }
}
