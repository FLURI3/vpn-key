using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace VpnKey
{
    public static class TaskbarNative
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct Rect { public int Left, Top, Right, Bottom; }
        public delegate bool EnumProc(IntPtr window, IntPtr data);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string name, string title);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string name, string title);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window, out Rect rect);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr window);
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc callback, IntPtr data);
        [DllImport("user32.dll")] public static extern bool EnumChildWindows(IntPtr window, EnumProc callback, IntPtr data);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll")] public static extern IntPtr SetParent(IntPtr child, IntPtr parent);
        [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr window, int index);
        [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr window, int index, int value);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window, int command);
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr window);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr window, IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr item);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [StructLayout(LayoutKind.Sequential)] public struct Size { public int Width, Height; }
        [StructLayout(LayoutKind.Sequential)] public struct Point { public int X, Y; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct Blend { public byte Operation, Flags, Alpha, Format; }
        [DllImport("user32.dll", SetLastError = true)] public static extern bool UpdateLayeredWindow(IntPtr window, IntPtr targetDC,
            IntPtr position, ref Size size, IntPtr sourceDC, ref Point source, uint key, ref Blend blend, uint flags);

        public static string Describe(IntPtr window)
        {
            Rect r; GetWindowRect(window, out r); uint pid; GetWindowThreadProcessId(window, out pid);
            var name = new StringBuilder(256); var title = new StringBuilder(256);
            GetClassName(window, name, name.Capacity); GetWindowText(window, title, title.Capacity);
            return window + " pid=" + pid + " class=" + name + " title=" + title + " visible=" + IsWindowVisible(window)
                + " rect=" + r.Left + "," + r.Top + "," + r.Right + "," + r.Bottom;
        }

        public static string Diagnose()
        {
            var text = new StringBuilder(); IntPtr taskbar = FindWindow("Shell_TrayWnd", null);
            text.AppendLine(Describe(taskbar));
            EnumChildWindows(taskbar, delegate(IntPtr window, IntPtr ignored) { text.AppendLine(Describe(window)); return true; }, IntPtr.Zero);
            var processes = new HashSet<uint>();
            foreach (var process in Process.GetProcessesByName("WirelessBattery")) { using (process) processes.Add((uint)process.Id); }
            EnumWindows(delegate(IntPtr window, IntPtr ignored) {
                uint pid; GetWindowThreadProcessId(window, out pid);
                if (processes.Contains(pid)) text.AppendLine("Battery " + Describe(window));
                return true;
            }, IntPtr.Zero);
            return text.ToString();
        }
    }

    // A real child of the taskbar, with per-pixel transparency. No Explorer hooks,
    // changes to other widgets or global always-on-top window are necessary.
    public sealed class TaskbarKey : NativeWindow, IDisposable
    {
        private readonly ContextMenuStrip menu;
        private readonly Action showStatus;
        private IntPtr parent;
        private Icon lastIcon;
        private int lastWidth, lastHeight;
        private readonly float scale;
        private bool disposed;
        private string lastError;

        public TaskbarKey(ContextMenuStrip menu, Action showStatus)
        {
            this.menu = menu; this.showStatus = showStatus;
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
        }

        public static Rectangle Place(Rectangle taskbar, Rectangle tray, IEnumerable<Rectangle> widgets, int width)
        {
            int left = tray.Left;
            foreach (Rectangle widget in widgets)
                if (widget.Width > 0 && widget.IntersectsWith(taskbar) && widget.Right <= tray.Left + 2)
                    left = Math.Min(left, widget.Left);
            return new Rectangle(left - width - 2, taskbar.Top, width, taskbar.Height);
        }

        public bool Update(Icon icon, bool visible)
        {
            if (disposed) return false;
            IntPtr taskbar = TaskbarNative.FindWindow("Shell_TrayWnd", null);
            IntPtr tray = TaskbarNative.FindWindowEx(taskbar, IntPtr.Zero, "TrayNotifyWnd", null);
            TaskbarNative.Rect barRect, trayRect;
            if (taskbar == IntPtr.Zero || tray == IntPtr.Zero || !TaskbarNative.GetWindowRect(taskbar, out barRect)
                || !TaskbarNative.GetWindowRect(tray, out trayRect)) { Hide(); return false; }
            var bar = Rectangle.FromLTRB(barRect.Left, barRect.Top, barRect.Right, barRect.Bottom);
            var notification = Rectangle.FromLTRB(trayRect.Left, trayRect.Top, trayRect.Right, trayRect.Bottom);
            if (bar.Height <= 0 || bar.Height > 200 || bar.Width < bar.Height) { Hide(); return false; }
            var widgets = new List<Rectangle>();
            TaskbarNative.EnumChildWindows(taskbar, delegate(IntPtr window, IntPtr ignored) {
                var name = new StringBuilder(128); TaskbarNative.GetClassName(window, name, name.Capacity);
                TaskbarNative.Rect r;
                if (name.ToString() == "WirelessBatteryWidget" && TaskbarNative.IsWindowVisible(window)
                    && TaskbarNative.GetWindowRect(window, out r)) widgets.Add(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom));
                return true;
            }, IntPtr.Zero);
            Rectangle bounds = Place(bar, notification, widgets, (int)Math.Round(26 * scale));
            if (bounds.Left < bar.Left || bounds.Right > bar.Right) { Hide(); return false; }
            try
            {
                if (parent != taskbar || Handle == IntPtr.Zero || !TaskbarNative.IsWindow(Handle))
                {
                    if (Handle != IntPtr.Zero) DestroyHandle();
                    CreateHandle(new CreateParams { Caption = "VPN Key",
                        Parent = taskbar, Style = 0x40000000, ExStyle = 0x08080080, ClassStyle = 8,
                        X = bounds.Left - bar.Left, Y = 0, Width = bounds.Width, Height = bounds.Height });
                    parent = taskbar; lastIcon = null;
                }
                if (!visible) { Hide(); return true; }
                TaskbarNative.SetWindowPos(Handle, IntPtr.Zero, bounds.Left - bar.Left, 0, bounds.Width, bounds.Height, 0x10);
                if (lastIcon != icon || lastWidth != bounds.Width || lastHeight != bounds.Height)
                {
                    Paint(icon, bounds.Width, bounds.Height);
                    lastIcon = icon; lastWidth = bounds.Width; lastHeight = bounds.Height;
                }
                TaskbarNative.ShowWindow(Handle, 4); // SW_SHOWNOACTIVATE
                return true;
            }
            catch (Exception error)
            {
                if (lastError != error.ToString())
                {
                    lastError = error.ToString();
                    try { System.IO.File.WriteAllText(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "VpnKey-placement-error.txt"), lastError); } catch { }
                }
                Hide(); return false;
            }
        }

        private void Paint(Icon icon, int width, int height)
        {
            using (var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bitmap))
                using (Bitmap source = icon.ToBitmap())
                {
                    g.Clear(Color.Transparent); g.CompositingMode = CompositingMode.SourceCopy;
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    int side = (int)Math.Round(16 * scale);
                    g.DrawImage(source, new Rectangle((width - side) / 2, (height - side) / 2, side, side));
                }
                IntPtr screen = TaskbarNative.GetDC(IntPtr.Zero), dc = IntPtr.Zero, image = IntPtr.Zero, old = IntPtr.Zero;
                try
                {
                    dc = TaskbarNative.CreateCompatibleDC(screen);
                    image = bitmap.GetHbitmap(Color.FromArgb(0)); old = TaskbarNative.SelectObject(dc, image);
                    var size = new TaskbarNative.Size { Width = width, Height = height };
                    var origin = new TaskbarNative.Point();
                    var blend = new TaskbarNative.Blend { Alpha = 255, Format = 1 };
                    if (!TaskbarNative.UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref size, dc, ref origin, 0, ref blend, 2))
                        throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                }
                finally
                {
                    if (old != IntPtr.Zero) TaskbarNative.SelectObject(dc, old);
                    if (image != IntPtr.Zero) TaskbarNative.DeleteObject(image);
                    if (dc != IntPtr.Zero) TaskbarNative.DeleteDC(dc);
                    if (screen != IntPtr.Zero) TaskbarNative.ReleaseDC(IntPtr.Zero, screen);
                }
            }
        }

        public void Hide() { if (Handle != IntPtr.Zero) TaskbarNative.ShowWindow(Handle, 0); }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x205 || message.Msg == 0x7B) // Right-click / keyboard context menu
            {
                menu.Show(Cursor.Position); return;
            }
            if (message.Msg == 0x203) { showStatus(); return; } // Double-click
            base.WndProc(ref message);
        }

        public void Dispose()
        {
            disposed = true;
            if (Handle != IntPtr.Zero) DestroyHandle();
        }
    }
}
