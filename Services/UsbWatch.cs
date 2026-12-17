using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace DynamicIsland.Services;

/// <summary>A USB device plugged in or taken out: what to call it, and a program that goes with it (null: none known).</summary>
public sealed record UsbEvent(bool Arrived, string Name, string VidPid, string[] Programs, string Port = "");

/// <summary>
/// Tells when a USB device comes or goes (Windows' device notifications, so nothing is polled). The name comes from
/// the device's own description in the registry, or from the short list of boards this island's owner works with
/// (flight controllers, ELRS receivers, STM32 in DFU…), which also say which program to offer.
/// </summary>
public static partial class UsbWatch
{
    public const int WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVICEARRIVAL = 0x8000, DBT_DEVICEREMOVECOMPLETE = 0x8004, DBT_DEVTYP_DEVICEINTERFACE = 5;
    private static readonly Guid GuidUsbDevice = new("A5DCBF10-6530-11D2-901F-00C04FB951ED");

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr RegisterDeviceNotification(IntPtr hwnd, IntPtr filter, uint flags);

    /// <summary>Raised on the UI thread.</summary>
    public static event Action<UsbEvent>? Changed;

    private static readonly DateTime StartedAt = DateTime.Now;
    private static readonly Dictionary<string, DateTime> Recent = [];

    /// <summary>Ask Windows to tell this window about USB devices.</summary>
    public static bool Register(IntPtr hwnd)
    {
        var filter = Marshal.AllocHGlobal(32);
        try
        {
            for (int i = 0; i < 32; i++) Marshal.WriteByte(filter, i, 0);
            Marshal.WriteInt32(filter, 0, 32);                          // dbcc_size
            Marshal.WriteInt32(filter, 4, DBT_DEVTYP_DEVICEINTERFACE);  // dbcc_devicetype
            Marshal.Copy(GuidUsbDevice.ToByteArray(), 0, filter + 12, 16);
            return RegisterDeviceNotification(hwnd, filter, 0) != IntPtr.Zero;
        }
        finally { Marshal.FreeHGlobal(filter); }
    }

    /// <summary>Call for every WM_DEVICECHANGE of the window.</summary>
    public static void OnMessage(IntPtr wParam, IntPtr lParam)
    {
        int what = wParam.ToInt32();
        if ((what != DBT_DEVICEARRIVAL && what != DBT_DEVICEREMOVECOMPLETE) || lParam == IntPtr.Zero) return;
        try
        {
            if (Marshal.ReadInt32(lParam, 4) != DBT_DEVTYP_DEVICEINTERFACE) return;
            var path = Marshal.PtrToStringUni(lParam + 28) ?? "";
            Handle(what == DBT_DEVICEARRIVAL, path, DateTime.Now);
        }
        catch (Exception ex) { Log.Write("usb: " + ex.GetType().Name + ": " + ex.Message); }
    }

    internal static void Handle(bool arrived, string path, DateTime now)
    {
        if (!ParsePath(path, out var vid, out var pid, out var instance)) return;
        var key = $"{arrived}{vid}{pid}";
        // right after the start every attached device is "new" to the notifications of some drivers; and a device with several
        // interfaces announces itself once for each
        if (now - StartedAt < TimeSpan.FromSeconds(5)) return;
        lock (Recent)
        {
            if (Recent.TryGetValue(key, out var last) && now - last < TimeSpan.FromSeconds(4)) return;
            Recent[key] = now;
        }
        var (name, programs) = Describe(vid, pid, instance);
        if (name.Length == 0) return;
        // a board that comes in gets its COM port a moment after: look then (it is gone at once when taken out, but the registry remembers it)
        void Raise() => Changed?.Invoke(new UsbEvent(arrived, name, $"{vid}:{pid}", programs, PortName(path)));
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (!arrived || dispatcher == null) { Raise(); return; }
        _ = Task.Delay(1500).ContinueWith(_ => dispatcher.BeginInvoke(Raise));
    }

    [GeneratedRegex(@"(VID_[0-9A-F]{4}&PID_[0-9A-F]{4}(?:&MI_[0-9A-F]{2})?)#([^#]*)#", RegexOptions.IgnoreCase)]
    private static partial Regex KeyRx();

    /// <summary>The COM port of a serial board ("COM7"), from the device's own key in the registry; "" for a device without one.</summary>
    internal static string PortName(string path)
    {
        var m = KeyRx().Match(path);
        if (!m.Success) return "";
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\USB\{m.Groups[1].Value.ToUpperInvariant()}\{m.Groups[2].Value}\Device Parameters");
            var port = k?.GetValue("PortName") as string ?? "";
            return port.StartsWith("COM", StringComparison.OrdinalIgnoreCase) ? port : "";
        }
        catch { return ""; }
    }

    [GeneratedRegex(@"VID_([0-9A-F]{4})&PID_([0-9A-F]{4})(?:&MI_[0-9A-F]{2})?#([^#]*)#", RegexOptions.IgnoreCase)]
    private static partial Regex PathRx();

    /// <summary>"\\?\USB#VID_0483&amp;PID_5740#8D9C4E5D5231#{guid}" → 0483, 5740, 8D9C4E5D5231.</summary>
    internal static bool ParsePath(string path, out string vid, out string pid, out string instance)
    {
        var m = PathRx().Match(path);
        vid = pid = instance = "";
        if (!m.Success) return false;
        vid = m.Groups[1].Value.ToUpperInvariant();
        pid = m.Groups[2].Value.ToUpperInvariant();
        instance = m.Groups[3].Value;
        return true;
    }

    /// <summary>Boards we know: name and the programs (by words of their names) that go with them, the first found is offered.</summary>
    private static readonly Dictionary<string, (string Name, string[] Programs)> Known = new()
    {
        ["0483:5740"] = ("STM32 Virtual COM (польотний контролер)", ["Configurator", "QGroundControl"]),
        ["0483:DF11"] = ("STM32 в режимі DFU", ["STM32CubeProgrammer", "DfuSe"]),
        ["303A:1001"] = ("ESP32-S3 (ELRS)", ["ExpressLRS"]),
        ["10C4:EA60"] = ("CP210x UART (ELRS / плата)", ["ExpressLRS", "Configurator"]),
        ["1A86:7523"] = ("CH340 UART (ELRS / плата)", ["ExpressLRS", "Configurator"]),
        ["0403:6001"] = ("FTDI UART", ["Configurator"]),
    };

    internal static (string Name, string[] Programs) Describe(string vid, string pid, string instance)
    {
        Known.TryGetValue($"{vid}:{pid}", out var known);
        string fromRegistry = RegistryName(vid, pid, instance);
        if (fromRegistry.Contains("hub", StringComparison.OrdinalIgnoreCase)) return ("", []);   // a hub is not what the owner plugged in
        string name = known.Name ?? (fromRegistry.Length > 0 ? fromRegistry : $"USB {vid}:{pid}");
        return (name, known.Programs ?? []);
    }

    private static string RegistryName(string vid, string pid, string instance)
    {
        try
        {
            using var dev = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Enum\USB\VID_{vid}&PID_{pid}");
            if (dev == null) return "";
            using var inst = dev.OpenSubKey(instance) ?? (dev.GetSubKeyNames().Length > 0 ? dev.OpenSubKey(dev.GetSubKeyNames()[0]) : null);
            if (inst == null) return "";
            var text = (inst.GetValue("FriendlyName") ?? inst.GetValue("DeviceDesc")) as string ?? "";
            int semi = text.LastIndexOf(';');   // "@usbvideo.inf,%usbvideo.devicedesc%;USB Video Device"
            return (semi >= 0 ? text[(semi + 1)..] : text).Trim();
        }
        catch { return ""; }
    }
}
