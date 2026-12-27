using System.Text.RegularExpressions;
using HarmonyLib;
using Torpedia;
using TorpediaML;

namespace CED;

/// <summary>A cave explorer drone, flown from a console inside and kept in a bay on the hull.</summary>
public sealed class CedMod : ITorpediaMod
{
    internal static Action<string> Log = _ => { };
    /// <summary>Whether the text beside the drone lists the keys. Alt changes it.</summary>
    internal static ModSetting<bool>? ShowKeys;

    internal static ModSetting<int>? CablePercent, BatteryPercent, SpeedPercent, Light, HostilePercent, BitePercent, VeinPercent;

    internal static float Share(ModSetting<int>? percent) => (percent?.Value ?? 100) / 100f;

    public void OnLoad(ModContext context)
    {
        Log = line => context.Log("[ced] " + line);
        // A choice with one option: the loader has no plain text for its settings.
        string version = Version(context.ModDirectory);
        context.Settings.Choice("version", "C.E.D. version", version, version);
        CablePercent = context.Settings.Slider("cable-percent", "Cable length, in percent of what the bay has", 100, 50, 300);
        BatteryPercent = context.Settings.Slider("battery-percent", "Battery life off the cable, in percent of what the drone has", 100, 50, 300);
        SpeedPercent = context.Settings.Slider("speed-percent", "Drone speed, in percent of what the drone has", 100, 50, 200);
        Light = context.Settings.Slider("light", "Brightness of the drone's lights, in percent", 50, 0, 150);
        HostilePercent = context.Settings.Slider("hostile-percent", "Chance that a shark or a giant squid that sees the drone attacks it, in percent (0: never)", 40, 0, 100);
        BitePercent = context.Settings.Slider("bite-strength", "Strength of the bites, in percent", 100, 25, 300);
        VeinPercent = context.Settings.Slider("vein-percent", "Distance at which the drone recognises a vein it passes by, in percent of how far it sees ahead (0: off)", 100, 0, 200);
        ShowKeys = context.Settings.Toggle("keys-in-hud", "Show the keys beside the drone (Alt does the same while you fly it)", true);
        context.RegisterDefTag("CedConsole", typeof(CedConsoleDef));
        context.RegisterDefTag("CedBay", typeof(CedBayDef));
        context.RegisterDefTag("CedDrone", typeof(CedDroneDef));
        context.Harmony.PatchAll(typeof(CedMod).Assembly);
        Log($"C.E.D. {version} ready: cable {CablePercent.Value}%, battery {BatteryPercent.Value}%, speed {SpeedPercent.Value}%, light {Light.Value}%, attacked {HostilePercent.Value}% of the times, bites at {BitePercent.Value}%, veins from {VeinPercent.Value}%.");

        // Last. It only warns: a save may hold a console, a bay and drones, so C.E.D. never switches itself off.
        // These are the methods it takes the place of, now and then. To all the others it only adds.
        Guard.Start(context, "C.E.D.", version, staysOn: true, friends: ["divedeep", "bad", "digitalhud"],
            AccessTools.Method(typeof(VisibilitySystem), "CastLOSFromSource"),
            AccessTools.Method(typeof(CursorManager), nameof(CursorManager.ClearSelectedHuman)),
            AccessTools.Method(typeof(Shark), nameof(Shark.Apply)),
            AccessTools.Method(typeof(Squid), nameof(Squid.Apply)));

        // As mod.toml has it, so that the two can never differ.
        static string Version(string directory) =>
            Regex.Match(File.ReadAllText(Path.Combine(directory, "mod.toml")), "(?m)^version\\s*=\\s*\"([^\"]+)\"") is { Success: true } match ? match.Groups[1].Value : "unknown";
    }
}
