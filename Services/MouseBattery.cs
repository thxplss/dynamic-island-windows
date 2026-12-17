using System.IO;

namespace DynamicIsland.Services;

/// <summary>
/// The wireless mouse's battery, looked at once a minute: HATOR dongles (the "Sarepo" protocol of their RongYuan chip,
/// as in HATOR's own web configurator; tested with the Quasar 3 Ultima 8K, VID 379A PID 3319), then Logitech HID++.
/// Read-only queries: two short questions to the dongle, nothing is set.
/// </summary>
public static class MouseBattery
{
    /// <param name="Asleep">The dongle answers but the mouse is off or asleep; <see cref="Percent"/> is then the last known level, or -1.</param>
    public sealed record Reading(string Device, int Percent, bool Charging, bool Asleep);

    public static Reading? Latest { get; private set; }
    /// <summary>Raised on a background thread when the level, charging or sleep changes.</summary>
    public static event Action? Changed;

    private const ushort HatorVid = 0x379A;
    private const byte HatorReport = 8;
    private static CancellationTokenSource? _cts;
    private static readonly SemaphoreSlim Wake = new(0);

    public static void Start()
    {
        if (_cts != null) return;
        var cts = _cts = new CancellationTokenSource();
        _ = Task.Run(() => Loop(cts.Token));
    }

    public static void Stop()
    {
        _cts?.Cancel();
        _cts = null;
        Latest = null;
    }

    public static void Poke() { if (Wake.CurrentCount == 0) Wake.Release(); }

    private static async Task Loop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var now = Read();
                if (now is { Asleep: true } && Latest is { Percent: >= 0 } last) now = now with { Percent = last.Percent };
                if (now != Latest) { Latest = now; Changed?.Invoke(); }
            }
            catch (Exception ex) { Log.Error("mouse battery", ex); }
            try { await Wake.WaitAsync(TimeSpan.FromSeconds(60), ct); }
            catch (OperationCanceledException) { return; }
        }
    }

    /// <summary>One look: a HATOR dongle first, then a Logitech receiver; null when neither is plugged in.</summary>
    public static Reading? Read()
    {
        var hator = ReadHator();
        if (hator != null) return hator;
        var logi = HeadsetBattery.Read("Logitech");
        return logi == null ? null : new Reading(logi.Device, logi.Percent, logi.Charging, false);
    }

    private static Reading? ReadHator()
    {
        foreach (var path in HeadsetBattery.HidPaths(HatorVid))
        {
            try
            {
                using var h = HeadsetBattery.Open(path, out var caps);
                // the vendor collection: usage page FF02, 17-byte reports (report id 8 + 16 bytes)
                if (h == null || caps.UsagePage != 0xFF02 || caps.InputReportByteLength != 17 || caps.OutputReportByteLength != 17) continue;
                using var fs = new FileStream(h, FileAccess.ReadWrite, 17, isAsync: true);
                var online = Command(fs, 3);
                if (online == null) continue;
                if (online[5] != 1) return new Reading("HATOR", -1, false, true);
                var b = Command(fs, 4);
                if (b == null) continue;
                return new Reading("HATOR", Math.Clamp((int)b[5], 0, 100), b[6] == 1, false);
            }
            catch { /* the dongle is busy or gone */ }
        }
        return null;
    }

    /// <summary>A command packet: report id 8, the command, zeros, and a check byte so that the bytes after the id add up to 85 − 8.</summary>
    internal static byte[] Packet(byte cmd)
    {
        var o = new byte[17];
        o[0] = HatorReport; o[1] = cmd;
        int sum = 0; for (int i = 1; i < 16; i++) sum += o[i];
        o[16] = (byte)(85 - (sum & 255) - HatorReport);
        return o;
    }

    /// <summary>Sends a command and waits for the answer with the same command byte; the 16 bytes after the report id.</summary>
    private static byte[]? Command(FileStream fs, byte cmd)
    {
        var o = Packet(cmd);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            fs.Write(o, 0, 17); fs.Flush();
            var deadline = DateTime.UtcNow.AddMilliseconds(300);
            while (DateTime.UtcNow < deadline)
            {
                var inb = new byte[17];
                var t = fs.ReadAsync(inb, 0, 17);
                if (!t.Wait(300)) break;
                if (t.Result < 4) continue;
                if (inb[1] == cmd) return inb[1..];
            }
            Thread.Sleep(10);
        }
        return null;
    }
}
