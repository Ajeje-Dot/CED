using Brutal.ImGuiApi;
using Brutal.Numerics;
using Torpedia;
using Torpedia.Rendering;
using Torpedia.Ui;

namespace CED;

internal enum VeinState
{
    /// <summary>Nobody has ever seen it.</summary>
    Unseen,

    /// <summary>Seen, now or before, and nobody has been told to mine it.</summary>
    Seen,

    /// <summary>It has the harvest order.</summary>
    Marked
}

/// <summary>
/// A vein that a drone passes by comes out of the fog, alone, and its name is written beside it: the crew can choose what
/// to mine. The sonar only tells that there is something.
/// </summary>
internal static class Veins
{
    /// <summary>What is cleared around the middle of a vein, whose picture is 2 metres wide.</summary>
    internal const float SHOWN = 1.5f;

    /// <summary>For how long the name stays after the drone is gone, and for how long it fades.</summary>
    private const double STAYS = 1.5, FADES = 1.0;

    /// <summary>One name is enough for the veins of a kind that are this close, in metres and on the screen.</summary>
    private const float SAME = 8f, SAME_PIXELS = 80f;

    private sealed class Meeting
    {
        internal double At;
        internal bool Below;
    }

    private static readonly Dictionary<ResourceSource, Meeting> Met = [];
    private static readonly List<Label> Labels = [];

    /// <summary>The veins that had a name written on them in the last picture.</summary>
    private static readonly List<ResourceSource> Carriers = [];

    /// <summary>A name for all the veins of a kind that are close together.</summary>
    private sealed class Label
    {
        internal required ResourceSource Source;
        internal string Name = "";
        internal float2 At, Spot;
        internal float Metre, Strength;
        internal bool Below, Marked;
    }
    private static bool _told;

    internal static bool IsVein(ResourceSource? source) => source is { IsDestroying: false, MineableAnimation: MineableAnimation.Mine };

    /// <summary>The order comes first: a vein can only be marked once it is seen.</summary>
    internal static VeinState StateOf(ResourceSource source) =>
        source.Task is not null ? VeinState.Marked : WasSeen(source) ? VeinState.Seen : VeinState.Unseen;

    /// <summary>The fog comes back when the drone leaves, but the game remembers which places have been seen, also in a save.</summary>
    private static bool WasSeen(ResourceSource source) => !source.IsInFogOfWar() || !VisibilitySystem.IsUnseen(source.WorldPosition);

    /// <summary>Those near this drone with only water in between. It is asked each time the game looks around.</summary>
    internal static float2[] Around(CedBay bay)
    {
        float reach = (bay.Drone?.CedDef.SightAhead ?? 0f) * CedMod.Share(CedMod.VeinPercent);
        if (reach <= 0f || TerrainManager.Instance is not { WorldArray: not null } world)
        {
            return [];
        }
        SonarTerrain terrain = SonarTerrain.Of(world);
        double now = GameTime.UnscaledElapsedTime;
        List<float2> near = [];
        foreach (ResourceSource source in TerrainManager.Features)
        {
            if (!IsVein(source))
            {
                continue;
            }
            float2 at = source.Transform.Position;
            if (Cable.Distance(bay.Position, at) > reach || !DroneSonar.Reaches(in terrain, bay.Position, at))
            {
                continue;
            }
            near.Add(at);
            if (!Met.TryGetValue(source, out Meeting? meeting))
            {
                // The name goes on the side of the water: the drone is there.
                meeting = Met[source] = new Meeting { Below = bay.Position.Y < at.Y };
            }
            meeting.At = now;
            if (!_told)
            {
                _told = true;
                CedMod.Log($"first vein recognised: {NameOf(source)}, {Cable.Distance(bay.Position, at):0.0} m away (up to {reach:0.0} m).");
            }
        }
        return [.. near];
    }

    /// <summary>Those that a drone has near now, for a little light of their own.</summary>
    internal static IEnumerable<float2> Lit(double now)
    {
        foreach ((ResourceSource source, Meeting meeting) in Met)
        {
            if (IsVein(source) && now - meeting.At is >= 0.0 and < 0.5)
            {
                yield return source.Transform.Position;
            }
        }
    }

    /// <summary>"Iron Vein" is Iron.</summary>
    internal static string NameOf(ResourceSource source)
    {
        string name = source.DisplayName;
        foreach (string end in (string[])[" Vein", " Deposit", " Seep"])
        {
            if (name.Length > end.Length && name.EndsWith(end, StringComparison.OrdinalIgnoreCase))
            {
                return name[..^end.Length];
            }
        }
        return name;
    }

    /// <summary>Beside the drone for as long as it is there. While the harvest order is in use, on every vein already seen.</summary>
    internal static void Draw()
    {
        bool isOut = false;
        foreach (CedBay bay in CedBay.Fleet.Aboard)
        {
            isOut |= bay.State == DroneState.Out;
        }
        if (!isOut && Drones.Driven is null)
        {
            Met.Clear();
            Labels.Clear();
            return;
        }
        bool choosing = ShipEditor.Instance?.EditorMode == EditorMode.Harvest;
        double now = GameTime.UnscaledElapsedTime;
        Carriers.Clear();
        foreach (Label label in Labels)
        {
            Carriers.Add(label.Source);
        }
        Labels.Clear();
        // Those first, so that a name stays on its vein when the drone finds another one beside it.
        foreach (ResourceSource source in Carriers)
        {
            Add(source, choosing, now);
        }
        foreach (ResourceSource source in TerrainManager.Features)
        {
            if (!Carriers.Contains(source))
            {
                Add(source, choosing, now);
            }
        }
        foreach (Label label in Labels)
        {
            Write(label);
        }
    }

    /// <summary>Gives a vein its name, or lets it share the one of a vein nearby.</summary>
    private static void Add(ResourceSource source, bool choosing, double now)
    {
        if (!IsVein(source))
        {
            return;
        }
        Met.TryGetValue(source, out Meeting? meeting);
        float strength = choosing ? 1f : meeting is null ? 0f : (float)Math.Clamp(1.0 - (now - meeting.At - STAYS) / FADES, 0.0, 1.0);
        if (strength <= 0.02f)
        {
            return;
        }
        float2 at = source.Transform.Position;
        float2 spot = WorldDraw.WorldToScreen(at);
        if (!WorldDraw.IsOnScreen(spot) || source.IsInFogOfWar())
        {
            return;
        }
        string name = NameOf(source);
        float metre = Cable.Distance(spot, WorldDraw.WorldToScreen(at + new float2(1f, 0f)));
        bool marked = StateOf(source) == VeinState.Marked;
        if (LabelNear(name, spot, metre) is { } label)
        {
            // Green only when none of them is left out.
            label.Marked &= marked;
            label.Strength = MathF.Max(label.Strength, strength);
            return;
        }
        Labels.Add(new Label { Source = source, Name = name, At = at, Spot = spot, Metre = metre, Strength = strength, Below = meeting?.Below ?? false, Marked = marked });
    }

    private static Label? LabelNear(string name, float2 spot, float metre)
    {
        foreach (Label label in Labels)
        {
            if (label.Name == name && Cable.Distance(spot, label.Spot) < MathF.Max(SAME * metre, SAME_PIXELS))
            {
                return label;
            }
        }
        return null;
    }

    private static void Write(Label label)
    {
        ImDrawListPtr draw = ImGui.GetBackgroundDrawList();
        float2 from = WorldDraw.WorldToScreen(label.At + new float2(0f, label.Below ? -0.9f : 0.9f));
        float2 to = new(from.X, from.Y + (label.Below ? 10f : -10f));
        draw.AddLine(in from, in to, new ImColor8(255, 146, 43, (byte)(label.Strength * 220f)), 2f);
        DroneHud.Name(draw, new float2(to.X, to.Y + (label.Below ? 2f : -2f)), label.Below, label.Metre, label.Name, label.Marked, label.Strength);
    }
}
