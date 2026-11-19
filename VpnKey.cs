using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace VpnKey
{
    public sealed class Adapter
    {
        public string Name, Description;
        public int Index;
        public bool Up, HasIPv4;
        public NetworkInterfaceType Type;
        public List<Subnet> Subnets = new List<Subnet>();
    }

    public sealed class Subnet
    {
        public uint Address, Mask;
        public Subnet(uint address, uint mask) { Address = address; Mask = mask; }
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Route
    {
        public uint Destination, Mask, Policy, NextHop, InterfaceIndex, Type, Protocol,
            Age, NextHopAS, Metric1, Metric2, Metric3, Metric4, Metric5;
    }

    public static class Detector
    {
        [DllImport("iphlpapi.dll")]
        private static extern uint GetIpForwardTable(IntPtr table, ref int size, bool order);

        public static bool IsVpn(Adapter adapter)
        {
            string text = (adapter.Name + " " + adapter.Description).ToLowerInvariant();
            // These virtual adapters do not represent an Internet VPN tunnel.
            string[] excluded = { "hyper-v", "vethernet", "virtualbox", "vmware", "bluetooth", "radmin", "tailscale", "zerotier" };
            if (excluded.Any(text.Contains)) return false;
            string[] known = { "wireguard", "wintun", "tap-windows", "openvpn", "amnezia", "sockstunnel",
                "happ-default-tun", "sing-box", "singbox", "hiddify", "outline", "clash", "protonvpn",
                "nordlynx", "nordvpn", "mullvad", "surfshark", "expressvpn", "vpn", "tun0" };
            return adapter.Type == NetworkInterfaceType.Ppp || known.Any(text.Contains);
        }

        // An address alone is insufficient: a persistent TAP device may remain Up.
        public static bool IsConnected(Adapter adapter, IEnumerable<Route> routes)
        {
            return IsVpn(adapter) && adapter.Up && adapter.HasIPv4 && routes.Any(r =>
                r.InterfaceIndex == adapter.Index && IsRemoteRoute(r, adapter.Subnets));
        }

        public static bool IsRemoteRoute(Route route, IEnumerable<Subnet> local)
        {
            // Invalid routes, multicast, loopback and individual local/broadcast addresses.
            byte first = (byte)(route.Destination & 255);
            if (route.Type == 2 || route.Mask == uint.MaxValue || first >= 224 || first == 127) return false;
            if (route.Mask == 0) return true;
            return !local.Any(s => (route.Destination & s.Mask) == (s.Address & s.Mask)
                && (route.Mask & s.Mask) == s.Mask);
        }

        public static uint IPv4(IPAddress address) { return BitConverter.ToUInt32(address.GetAddressBytes(), 0); }

        public static List<Route> ReadRoutes()
        {
            int size = 0;
            uint result = GetIpForwardTable(IntPtr.Zero, ref size, false);
            if (result != 122 && result != 0) throw new NetworkInformationException((int)result);
            for (int attempt = 0; attempt < 3; attempt++)
            {
                if (size < 4 || size > 16 * 1024 * 1024) throw new InvalidDataException("Invalid route table size.");
                IntPtr memory = Marshal.AllocHGlobal(size);
                try
                {
                    int allocated = size;
                    result = GetIpForwardTable(memory, ref size, false);
                    if (result == 122) continue;
                    if (result != 0) throw new NetworkInformationException((int)result);
                    int count = Marshal.ReadInt32(memory), stride = Marshal.SizeOf(typeof(Route));
                    if (count < 0 || count > (allocated - 4) / stride) throw new InvalidDataException("Invalid route count.");
                    var routes = new List<Route>();
                    for (int i = 0; i < count; i++)
                        routes.Add((Route)Marshal.PtrToStructure(IntPtr.Add(memory, 4 + i * stride), typeof(Route)));
                    return routes;
                }
                finally { Marshal.FreeHGlobal(memory); }
            }
            throw new IOException("Сетевая конфигурация меняется. Повторите проверку.");
        }

        public static List<Adapter> ReadAdapters()
        {
            var result = new List<Adapter>();
            foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
            {
                var adapter = new Adapter { Name = network.Name, Description = network.Description,
                    Up = network.OperationalStatus == OperationalStatus.Up, Type = network.NetworkInterfaceType };
                if (!IsVpn(adapter)) continue;
                IPInterfaceProperties properties = network.GetIPProperties();
                IPv4InterfaceProperties ipv4 = properties.GetIPv4Properties();
                if (ipv4 != null) adapter.Index = ipv4.Index;
                foreach (UnicastIPAddressInformation address in properties.UnicastAddresses)
                {
                    if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    byte[] bytes = address.Address.GetAddressBytes();
                    if (bytes[0] == 0 || bytes[0] == 127 || (bytes[0] == 169 && bytes[1] == 254)) continue;
                    adapter.HasIPv4 = true;
                    adapter.Subnets.Add(new Subnet(IPv4(address.Address), IPv4(address.IPv4Mask)));
                }
                result.Add(adapter);
            }
            return result;
        }

        public static Snapshot Scan()
        {
            try
            {
                var adapters = ReadAdapters(); var routes = ReadRoutes();
                var active = adapters.Where(a => IsConnected(a, routes)).Select(a => a.Name).ToArray();
                return new Snapshot { Active = active, Details = string.Join(Environment.NewLine, adapters.Select(a =>
                    a.Name + " — " + (IsConnected(a, routes) ? "туннель активен" : a.Up ? "нет подходящего IPv4-маршрута" : "отключён"))) };
            }
            catch (Exception error)
            {
                return new Snapshot { Error = error.Message, Active = new string[0], Details = "Ошибка определения состояния сети." };
            }
        }
    }

    [DataContract]
    public sealed class Snapshot
    {
        [DataMember] public string[] Active;
        [DataMember] public string Details;
        [DataMember] public string Error;
    }

    [DataContract]
    public sealed class Settings
    {
        [DataMember] public bool ShowOffline;
        [DataMember] public bool UseSystemTray;
        private static string FilePath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VpnKey", "settings.json"); } }
        public static Settings Load()
        {
            try { using (var file = File.OpenRead(FilePath)) return (Settings)new DataContractJsonSerializer(typeof(Settings)).ReadObject(file); }
            catch { return new Settings(); }
        }
        public void Save()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            using (var file = File.Create(FilePath)) new DataContractJsonSerializer(typeof(Settings)).WriteObject(file, this);
        }
    }

    public sealed class Tray : ApplicationContext
    {
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
        private readonly NotifyIcon tray = new NotifyIcon();
        private readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        private readonly Icon on, off, unknown;
        private readonly Settings settings = Settings.Load();
        private readonly EventWaitHandle showEvent, exitEvent;
        private readonly ToolStripMenuItem state, offlineMenu, startupMenu;
        private readonly TaskbarKey taskbarKey;
        private Snapshot snapshot;
        private bool disposed;
        private int tick;

        private static Icon KeyIcon(Color color, bool slash)
        {
            using (var bitmap = new Bitmap(32, 32))
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (var pen = new Pen(color, 2.25f))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.Clear(Color.Transparent);
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                graphics.DrawEllipse(pen, 2.5f, 10, 12, 12);
                graphics.DrawLine(pen, 14.5f, 16, 29, 16);
                graphics.DrawLine(pen, 23, 16, 23, 21);
                graphics.DrawLine(pen, 29, 16, 29, 21);
                if (slash) using (var line = new Pen(color, 2)) graphics.DrawLine(line, 4, 27, 27, 4);
                IntPtr handle = bitmap.GetHicon();
                try { using (Icon original = Icon.FromHandle(handle)) return (Icon)original.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }

        public Tray(EventWaitHandle show, EventWaitHandle exit)
        {
            showEvent = show; exitEvent = exit;
            on = KeyIcon(Color.FromArgb(245, 245, 245), false);
            off = KeyIcon(Color.FromArgb(170, 178, 190), true);
            unknown = KeyIcon(Color.FromArgb(255, 192, 75), false);
            var menu = new ContextMenuStrip();
            state = new ToolStripMenuItem("Проверка…", null, delegate { ShowStatus(); }); menu.Items.Add(state);
            menu.Items.Add("Состояние подключения…", null, delegate { ShowStatus(); });
            menu.Items.Add(new ToolStripSeparator());
            offlineMenu = new ToolStripMenuItem("Показывать значок без VPN");
            offlineMenu.Checked = settings.ShowOffline;
            offlineMenu.Click += delegate {
                try { settings.ShowOffline = !settings.ShowOffline; settings.Save(); offlineMenu.Checked = settings.ShowOffline; RefreshStatus(); }
                catch (Exception e) { MessageBox.Show(e.Message, "Не удалось сохранить настройку"); }
            };
            menu.Items.Add(offlineMenu);
            var positionMenu = new ToolStripMenuItem("Слева от стрелки ˄") { Checked = !settings.UseSystemTray };
            positionMenu.Click += delegate {
                try { settings.UseSystemTray = !settings.UseSystemTray; settings.Save(); positionMenu.Checked = !settings.UseSystemTray; RefreshStatus(); }
                catch (Exception e) { MessageBox.Show(e.Message, "Не удалось сохранить настройку"); }
            };
            menu.Items.Add(positionMenu);
            startupMenu = new ToolStripMenuItem("Запускать вместе с Windows");
            startupMenu.Checked = IsStartup();
            startupMenu.Click += delegate { ToggleStartup(); };
            menu.Items.Add(startupMenu);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Выход", null, delegate { ExitThread(); });
            tray.ContextMenuStrip = menu;
            tray.DoubleClick += delegate { ShowStatus(); };
            taskbarKey = new TaskbarKey(menu, ShowStatus);
            RefreshStatus();
            timer.Interval = 500;
            timer.Tick += delegate {
                if (exitEvent.WaitOne(0)) { ExitThread(); return; }
                if (showEvent.WaitOne(0)) ShowStatus();
                if (++tick >= 4) { tick = 0; RefreshStatus(); }
                else UpdatePlacement();
            };
            timer.Start();
        }

        private void RefreshStatus()
        {
            snapshot = Detector.Scan();
            bool active = snapshot.Active.Length > 0;
            string label = snapshot.Error != null ? "Не удалось определить VPN" : active ? "VPN: " + string.Join(", ", snapshot.Active) : "VPN не обнаружен";
            state.Text = label;
            tray.Icon = snapshot.Error != null ? unknown : active ? on : off;
            tray.Text = label.Length > 63 ? label.Substring(0, 60) + "…" : label;
            UpdatePlacement();
        }

        private void UpdatePlacement()
        {
            if (snapshot == null) return;
            bool visible = snapshot.Error != null || snapshot.Active.Length > 0 || settings.ShowOffline;
            if (settings.UseSystemTray) { taskbarKey.Hide(); tray.Visible = visible; }
            else { bool placed = taskbarKey.Update(tray.Icon, visible); tray.Visible = visible && !placed; }
        }

        private void ShowStatus()
        {
            RefreshStatus();
            MessageBox.Show((snapshot.Error == null ? snapshot.Active.Length > 0 ? "Обнаружен активный VPN-туннель." : "Активный VPN-туннель не обнаружен." : "Ошибка: " + snapshot.Error)
                + "\n\n" + (string.IsNullOrEmpty(snapshot.Details) ? "Известных VPN-адаптеров нет." : snapshot.Details)
                + "\n\nИндикатор проверяет адаптер и IPv4-маршруты. Он не проверяет доступность VPN-сервера и не гарантирует, что весь трафик идёт через VPN."
                + "\n\nПрокси без TUN и туннели только IPv6 не определяются.\nПовторный запуск программы открывает это окно.",
                "VPN Key — состояние", MessageBoxButtons.OK, snapshot.Error == null ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }

        private static bool IsStartup()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                return key != null && string.Equals(key.GetValue("VpnKey") as string, "\"" + Application.ExecutablePath + "\"", StringComparison.OrdinalIgnoreCase);
        }

        private void ToggleStartup()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (IsStartup()) key.DeleteValue("VpnKey", false);
                    else key.SetValue("VpnKey", "\"" + Application.ExecutablePath + "\"");
                }
                startupMenu.Checked = IsStartup();
            }
            catch (Exception e) { MessageBox.Show(e.Message, "Не удалось изменить автозапуск"); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !disposed)
            {
                disposed = true; timer.Stop(); timer.Dispose(); taskbarKey.Dispose(); tray.Visible = false;
                ContextMenuStrip menu = tray.ContextMenuStrip; tray.Dispose(); if (menu != null) menu.Dispose();
                on.Dispose(); off.Dispose(); unknown.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            TaskbarNative.SetProcessDPIAware();
            if (args.Length == 2 && args[0] == "--taskbar-diagnose")
            {
                File.WriteAllText(args[1], TaskbarNative.Diagnose()); return;
            }
            if (args.Length == 2 && args[0] == "--diagnose")
            {
                using (var file = File.Create(args[1])) new DataContractJsonSerializer(typeof(Snapshot)).WriteObject(file, Detector.Scan());
                return;
            }
            string id = @"Local\VpnKey_" + WindowsIdentity.GetCurrent().User.Value;
            bool created;
            using (var mutex = new Mutex(true, id, out created))
            using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, id + "_show"))
            using (var exit = new EventWaitHandle(false, EventResetMode.AutoReset, id + "_exit"))
            {
                if (args.Contains("--exit")) { if (!created) exit.Set(); if (created) mutex.ReleaseMutex(); return; }
                if (!created) { show.Set(); return; }
                try
                {
                    Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
                    using (var context = new Tray(show, exit)) Application.Run(context);
                }
                finally { mutex.ReleaseMutex(); }
            }
        }
    }
}
