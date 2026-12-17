using System.Text.Json;
using Godot;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Modding;
using Logger = MegaCrit.Sts2.Core.Logging.Logger;

namespace SpireCoach;

[ModInitializer(nameof(Initialize))]
public static class MainFile
{
    public const string ModId = "SpireCoach";

    public static Logger Logger { get; } = new(ModId, LogType.Generic);

    public static void Initialize()
    {
        Knowledge.Load();
        CoachSettings.Load();
        SceneTree tree = (SceneTree)Engine.GetMainLoop();
        // The window isn't ready for new children while mods load, so wait for the first frame.
        Callable.From(() => CoachUi.Create(tree.Root)).CallDeferred();
        tree.ProcessFrame += () =>
        {
            CoachUi.HandleHotkey();
            Coach.Tick(tree.Root.GetProcessDeltaTime());
        };
        Logger.Info($"Spire Coach loaded, knows {Knowledge.CardCount} cards. {CoachSettings.Current.Hotkey} shows or hides it.");
    }
}

// Saved in the game's user folder (mod_configs/SpireCoach.json).
public sealed class CoachSettings
{
    public string Hotkey { get; set; } = "F8";
    public bool Visible { get; set; } = true;
    public bool Badges { get; set; } = true;
    public float X { get; set; } = 24;
    public float Y { get; set; } = 150;

    public static CoachSettings Current { get; private set; } = new();

    public Key HotkeyCode => Enum.TryParse(Hotkey, ignoreCase: true, out Key key) ? key : Key.F8;

    private static string FilePath => ProjectSettings.GlobalizePath("user://mod_configs/SpireCoach.json");

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                Current = JsonSerializer.Deserialize<CoachSettings>(File.ReadAllText(FilePath)) ?? new CoachSettings();
            }
        }
        catch (Exception e)
        {
            MainFile.Logger.Warn("Settings couldn't be read, using defaults: " + e.Message);
        }
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e)
        {
            MainFile.Logger.Warn("Settings couldn't be saved: " + e.Message);
        }
    }
}
