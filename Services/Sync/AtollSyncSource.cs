using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DynamicIsland.Services.Sync;

/// <summary>
/// What of Atoll is kept the same on two PCs: look and behaviour, notes, alarms and reminders, a few remembered things. A fixed list of
/// settings, never "everything but": nothing that belongs to this PC (monitors, places, folders, paths, hotkeys, the language) and
/// nothing secret (sign-ins, tokens, keys, the calendar link) is in it, and a PC can only ever write the listed ones.
/// </summary>
public sealed class AtollSyncSource : ISyncSource
{
    public const string Look = "look", Notes = "notes", Alarms = "alarms", Kept = "kept";

    public static readonly string[] LookKeys =
    [
        "PillExtra", "PillClock", "PillRight", "TabIcons", "Character", "Font", "ThemeId", "DarkTheme", "IslandColor", "AccentColor", "Scene",
        "IslandPhoto", "GlassOpacity", "LiquidWaves", "LiquidStrength", "Reactive", "MusicWaves", "ClaudeGlow", "HandDrawn", "Glass",
        "ShowCapsLock", "ShowLevels", "ShowProgress", "TabOrder", "HiddenTabs", "Roundness", "IdleOpacity", "ShowShadow", "MenuButton",
        "Clock12", "ClockSeconds", "HoverDelay", "CustomThemes", "ChatLarge", "SmartIsland", "ShowKeyboardLayout", "IslandScale",
        "GlassTint", "LiquidTint", "LiquidBevel", "LiquidBend", "LiquidRainbow", "LiquidFrost", "ClearTint", "MatteTint", "BottomFade",
        "Aura", "Bouncy", "Karaoke", "PomodoroFocus", "PomodoroWorkMin", "PomodoroBreakMin", "PomodoroLongMin", "ClockFace", "ClockTab",
        "ClockSweep", "HomeActions", "HomeMusic", "HomeNet", "HomeClaude", "HomeGit", "HomeApps", "Actions", "TileOrder", "WheelAction",
        "DoubleClickAction", "MiddleClickAction", "NotifyFlash", "NotifyRules", "ImportantWords", "Outfits", "OutfitOn", "MorningCard",
        "EveningAlarm", "SleepAction", "ClaudeSidePill", "DiscordSidePill", "ShowDiscordCall", "NetAlerts", "UsbAlerts", "ClipProtect",
        "GlassRefraction", "GlassBlur", "MusicViz",
    ];

    public static readonly string[] AlarmKeys = ["Alarms", "Reminders", "RemindersRingOnce"];

    public static readonly string[] KeptKeys =
        ["LikedTracks", "LikedFrom", "LikedLinks", "RadioLiked", "WorldCities", "WidgetTodos", "CountdownTitle", "CountdownDate", "NetHosts"];

    private static readonly JsonSerializerOptions Compact = new();

    private readonly Func<Settings> _settings;
    private readonly Func<Action, Task>? _onUi;
    private readonly Func<List<Note>> _notes;
    private readonly Action _saveNotes;
    private readonly Action<Settings> _save;

    public IReadOnlyList<string> Sections { get; } = [Look, Kept, Alarms, Notes];

    public AtollSyncSource(Func<Settings>? settings = null, Func<Action, Task>? onUi = null, Func<List<Note>>? notes = null, Action? saveNotes = null, Action<Settings>? save = null)
    {
        _save = save ?? (s => s.Save());
        _settings = settings ?? (() => Settings.Current);
        _onUi = onUi;
        _notes = notes ?? (() => NotesStore.Notes);
        _saveNotes = saveNotes ?? NotesStore.Save;
    }

    private static string[]? KeysOf(string section) => section switch { Look => LookKeys, Alarms => AlarmKeys, Kept => KeptKeys, _ => null };

    /// <summary>The settings and notes belong to the UI thread: they are read and written there.</summary>
    private T OnUi<T>(Func<T> f)
    {
        if (_onUi == null) return f();
        T result = default!;
        _onUi(() => result = f()).GetAwaiter().GetResult();
        return result;
    }

    public string Read(string section) => OnUi(() =>
    {
        var keys = KeysOf(section);
        if (keys == null) return JsonSerializer.Serialize(_notes().Select(n => new { n.Text, n.Created }), Compact);
        var all = JsonSerializer.SerializeToNode(_settings()) as JsonObject ?? [];
        var o = new JsonObject();
        foreach (var k in keys)
            if (all[k] != null) o[k] = all[k]!.DeepClone();
        return o.ToJsonString(Compact);
    });

    public void Write(string section, string json) => OnUi(() =>
    {
        var keys = KeysOf(section);
        if (keys == null)
        {
            var list = JsonSerializer.Deserialize<List<Note>>(json) ?? [];
            var notes = _notes();
            notes.Clear();
            notes.AddRange(list);
            _saveNotes();
            return 0;
        }
        var theirs = JsonNode.Parse(json) as JsonObject ?? throw new FormatException("a section is not an object");
        var s = _settings();
        foreach (var k in keys)                                   // only the listed ones, whatever else came
        {
            if (theirs[k] is not { } v) continue;
            var p = typeof(Settings).GetProperty(k, BindingFlags.Public | BindingFlags.Instance) ?? throw new MissingMemberException(nameof(Settings), k);
            p.SetValue(s, v.Deserialize(p.PropertyType));
        }
        _save(s);
        return 0;
    });
}
