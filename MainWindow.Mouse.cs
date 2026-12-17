using DynamicIsland.Services;

namespace DynamicIsland;

/// <summary>The wireless mouse's battery: in the pill's status and as a notice when it runs low (see <see cref="MouseBattery"/>).</summary>
public partial class MainWindow
{
    private const int LowMouse = 15;
    private int _mouseToldAt = -1;

    private void InitMouse()
    {
        Action changed = () => Dispatcher.BeginInvoke(OnMouseChanged);
        MouseBattery.Changed += changed;
        Closed += (_, _) => MouseBattery.Changed -= changed;
        ApplyMouseSetting();
    }

    private void ApplyMouseSetting()
    {
        if (_settings.PillMouse != "off") MouseBattery.Start();
        else if (!IsSecond) MouseBattery.Stop();
        _pillStatusKey = "";
        UpdatePillRight();
    }

    private void OnMouseChanged()
    {
        if (_shutDown) return;
        _pillStatusKey = "";
        UpdatePillRight();
        // once as it crosses 15 %, on the first island; charging takes the notice back
        if (IsSecond || _settings.PillMouse == "off" || MouseBattery.Latest is not { Asleep: false } m) return;
        if (m.Charging || m.Percent > LowMouse) { _mouseToldAt = -1; return; }
        if (_mouseToldAt >= 0) return;
        _mouseToldAt = m.Percent;
        ShowToast("", L.T("Мышь садится"), L.F("Заряд {0}%", m.Percent), null, NetRed, ms: 5000, keep: true);
    }
}
