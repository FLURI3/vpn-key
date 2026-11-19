using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Drawing;
using VpnKey;

internal static class Tests
{
    private static int count;
    private static uint Ip(string value) { return Detector.IPv4(IPAddress.Parse(value)); }
    private static void Check(bool value, string name)
    {
        if (!value) throw new Exception("FAIL: " + name);
        count++; Console.WriteLine("PASS: " + name);
    }
    private static void Main()
    {
        var adapter = new Adapter { Name = "happ-default-tun", Description = "SocksTunnel Tunnel", Up = true, HasIPv4 = true, Index = 45 };
        adapter.Subnets.Add(new Subnet(Ip("10.6.7.1"), Ip("255.255.255.252")));
        var route = new Route { InterfaceIndex = 45, Destination = 0, Mask = 0, Type = 3 };
        Check(Detector.IsConnected(adapter, new[] { route }), "Happ default route");
        route.Mask = Ip("128.0.0.0");
        Check(Detector.IsConnected(adapter, new[] { route }), "split default 0/1");
        route.Destination = Ip("128.0.0.0");
        Check(Detector.IsConnected(adapter, new[] { route }), "split default 128/1");
        route.Destination = Ip("192.168.90.0"); route.Mask = Ip("255.255.255.0");
        Check(Detector.IsConnected(adapter, new[] { route }), "remote private subnet VPN");
        route.Destination = Ip("10.6.7.0"); route.Mask = Ip("255.255.255.252");
        Check(!Detector.IsConnected(adapter, new[] { route }), "local subnet alone does not count");
        route.Destination = Ip("224.0.0.0"); route.Mask = Ip("240.0.0.0");
        Check(!Detector.IsConnected(adapter, new[] { route }), "multicast does not count");
        route.Destination = Ip("127.0.0.0"); route.Mask = Ip("255.0.0.0");
        Check(!Detector.IsConnected(adapter, new[] { route }), "loopback does not count");
        route.Destination = 0; route.Mask = 0; route.InterfaceIndex = 2;
        Check(!Detector.IsConnected(adapter, new[] { route }), "Ethernet route does not count");
        route.InterfaceIndex = 45; adapter.Up = false;
        Check(!Detector.IsConnected(adapter, new[] { route }), "disconnected adapter");
        adapter.Up = true; adapter.HasIPv4 = false;
        Check(!Detector.IsConnected(adapter, new[] { route }), "no IPv4 address");
        adapter.HasIPv4 = true; route.Type = 2;
        Check(!Detector.IsConnected(adapter, new[] { route }), "invalid route");
        Check(!Detector.IsConnected(adapter, new Route[0]), "no routes");
        Check(!Detector.IsVpn(new Adapter { Name = "vEthernet (Default Switch)", Description = "Hyper-V Virtual Ethernet Adapter" }), "Hyper-V excluded");
        Check(!Detector.IsVpn(new Adapter { Name = "Radmin VPN", Description = "Famatech Radmin VPN Ethernet Adapter" }), "Radmin excluded");
        Check(!Detector.IsVpn(new Adapter { Name = "Ethernet", Description = "Realtek PCIe GbE" }), "physical adapter excluded");
        Check(Detector.IsVpn(new Adapter { Name = "wg0", Description = "WireGuard Tunnel" }), "WireGuard recognized");
        Check(Detector.IsVpn(new Adapter { Name = "Work", Description = "WAN Miniport", Type = NetworkInterfaceType.Ppp }), "Windows PPP VPN recognized");
        var bar = new Rectangle(0, 1037, 1920, 43);
        var tray = new Rectangle(1668, 1037, 252, 43);
        var batteries = new Rectangle(1553, 1037, 113, 43);
        var bounds = TaskbarKey.Place(bar, tray, new[] { batteries }, 26);
        Check(bounds.Right < batteries.Left && bounds.Right < tray.Left, "key is left of batteries and chevron, without overlap");
        Check(bounds.Top == batteries.Top && bounds.Height == batteries.Height, "key follows battery baseline");
        bounds = TaskbarKey.Place(bar, tray, new Rectangle[0], 26);
        Check(bounds.Right == tray.Left - 2, "key left of chevron without Wireless Battery");
        bounds = TaskbarKey.Place(new Rectangle(-1920, 1037, 1920, 43), new Rectangle(-252, 1037, 252, 43), new Rectangle[0], 26);
        Check(bounds.Left == -280, "negative screen coordinates");
        Console.WriteLine(count + " tests passed.");
        var actual = Detector.Scan();
        Console.WriteLine("Live detection: " + string.Join(", ", actual.Active));
        if (actual.Error != null) throw new Exception(actual.Error);
    }
}
