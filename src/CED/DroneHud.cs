using System.Globalization;
using Brutal.ImGuiApi;
using Brutal.Numerics;
using Torpedia;
using Torpedia.InputSystem;
using Torpedia.Ui;

namespace CED;

/// <summary>
/// A short column of text beside the drone being flown, or beside its bay while it is docked. It grows and
/// shrinks with the zoom, down to a size that can still be read. It is there whenever the sailor at the console is selected,
/// keys included, until the player hides the keys with Alt: then only the readings are left.
/// </summary>
internal static class DroneHud
{
    /// <summary>With this many metres from the middle to the top of the screen the text has its own size.</summary>
    private const float NEAR = 10f;

    private const float LEAST = 0.55f, MOST = 1.15f;
    private const float BIG = 30f, MIDDLE = 21f, SMALL = 17f, SMALLEST = 12f;

    // Alpha, blue, green, red. Orange stands out on the water and is not mistaken for the blue of the sonar.
    private const uint ORANGE = 0xFF2B92FF, CREAM = 0xFFD6F0FF, DIM = 0xFFA8C4D6, RED = 0xFF3D4DFF, GREEN = 0xFF46FF5A, DARK = 0x000D0800;

    /// <summary>Below this charge the battery blinks in red.</summary>
    private const float LOW = 0.2f, WEAK = 0.3f;

    private readonly record struct Piece(string Text, float Size, uint Ink, bool Bold);

    private static readonly List<Piece[]> Rows = [];
    private static double _altSince = -1.0;

    private static bool ShowsKeys => CedMod.ShowKeys?.Value ?? true;

    private static string Name(Binding binding)
    {
        string name = binding.GetControlName();
        return name.Length == 1 ? name.ToUpperInvariant() : name;
    }

    /// <summary>A short press of Alt, so that it does not answer to Alt held for something else.</summary>
    private static void ReadAlt()
    {
        double now = GameTime.UnscaledElapsedTime;
        if (ImGui.GetIO().KeyAlt)
        {
            _altSince = _altSince < 0.0 ? now : _altSince;
            return;
        }
        if (_altSince >= 0.0 && GameHasFocus && now - _altSince < 0.5 && CedMod.ShowKeys is { } setting)
        {
            setting.Value = !setting.Value;
            CedMod.Log(setting.Value ? "Alt: the keys are shown." : "Alt: the keys are hidden, the readings stay.");
        }
        _altSince = -1.0;
    }

    // Where the text was a moment ago, on the screen. The sonar is drawn before it, and is faint there.
    private static float2 _coverMin, _coverMax;
    private static double _coverAt = -1.0;
    private const float SOFT = 14f, FAINT = 0.16f;

    private static bool Covers => Math.Abs(GameTime.UnscaledElapsedTime - _coverAt) < 0.25;

    internal static void Cover(float2 min, float2 max)
    {
        _coverMin = min;
        _coverMax = max;
        _coverAt = GameTime.UnscaledElapsedTime;
    }

    /// <summary>Whether a line between two places on the screen comes near the text.</summary>
    internal static bool MayCover(float2 a, float2 b) =>
        Covers && MathF.Max(a.X, b.X) > _coverMin.X - SOFT && MathF.Min(a.X, b.X) < _coverMax.X + SOFT
        && MathF.Max(a.Y, b.Y) > _coverMin.Y - SOFT && MathF.Min(a.Y, b.Y) < _coverMax.Y + SOFT;

    /// <summary>1 away from the text, down to FAINT behind it.</summary>
    internal static float Uncovered(float2 at)
    {
        float x = MathF.Max(MathF.Max(_coverMin.X - at.X, at.X - _coverMax.X), 0f), y = MathF.Max(MathF.Max(_coverMin.Y - at.Y, at.Y - _coverMax.Y), 0f);
        return FAINT + (1f - FAINT) * Math.Clamp(MathF.Sqrt(x * x + y * y) / SOFT, 0f, 1f);
    }

    /// <summary>The name of a vein, centred on a place, above or below it, in the letters of the readings, green if it will be mined. From 0 to 1: how strong.</summary>
    internal static void Name(ImDrawListPtr draw, float2 place, bool below, float metre, string name, bool marked, float strength)
    {
        float half = ImGui.GetIO().DisplaySize.Y / (2f * MathF.Max(metre, 0.1f));
        float size = MathF.Max(MIDDLE * ScaleAt(half), 14f) * UiMetrics.UiScale;
        ImFontPtr font = TextStyles.Font(TextStyle.OverPicture);
        ImGui.PushFont(font, size);
        float width = ImGui.CalcTextSize(name).X;
        ImGui.PopFont();
        uint ink = ((marked ? GREEN : CREAM) & 0x00FFFFFFu) | ((uint)(Math.Clamp(strength, 0f, 1f) * 255f) << 24);
        Write(draw, font, size, new float2(MathF.Round(place.X - width * 0.5f), MathF.Round(below ? place.Y : place.Y - size)), new Piece(name, MIDDLE, ink, true));
    }

    /// <summary>The size of the text for a zoom, as half the height of the screen in metres.</summary>
    internal static float ScaleAt(float halfHeight) => Math.Clamp(NEAR / MathF.Max(halfHeight, 0.1f), LEAST, MOST);

    /// <summary>The nearest place well inside the screen, for a bay that is out of sight.</summary>
    internal static float2 Inside(float2 at, float2 screen) =>
        new(Math.Clamp(at.X, screen.X * 0.2f, screen.X * 0.7f), Math.Clamp(at.Y, screen.Y * 0.35f, screen.Y * 0.75f));

    /// <summary>Alt+Tab lets go of Alt too, and must not hide the keys.</summary>
    private static bool GameHasFocus => Torpedia.App.Game.Instance?.Window.Context?.Window?.IsFocused ?? true;

    internal static void Draw(CedBay bay)
    {
        ReadAlt();
        bool docked = bay.State == DroneState.Docked;
        if (!docked && bay.State != DroneState.Out || docked && bay.Console is null)
        {
            return;
        }
        float2 middle = docked ? bay.Transform.Position : bay.Position;
        float2 at = WorldDraw.WorldToScreen(middle);
        float metre = Cable.Distance(at, WorldDraw.WorldToScreen(middle + new float2(1f, 0f)));
        float half = ImGui.GetIO().DisplaySize.Y / (2f * MathF.Max(metre, 0.1f));

        if (!WorldDraw.IsOnScreen(at))
        {
            if (!docked)
            {
                return;
            }
            at = Inside(at, ImGui.GetIO().DisplaySize);
        }

        uint level = ORANGE;
        if (bay.Drone is not null && bay.Charge <= LOW)
        {
            level = Alarm();
        }

        Rows.Clear();
        if (GameTime.UnscaledElapsedTime < bay.NoticeUntil)
        {
            Rows.Add([new Piece(bay.Notice, SMALL, ORANGE, false)]);
        }
        else if (bay.PowerTrouble is { } trouble)
        {
            Rows.Add([new Piece(trouble, SMALL, ORANGE, false)]);
        }
        if (!docked && Predators.Threat(bay) is { } threat)
        {
            Rows.Add([new Piece(threat, SMALL, RED, true)]);
        }
        if (docked && bay.Drone is null)
        {
            Rows.Add([new Piece("No drone in the bay", SMALL, ORANGE, false)]);
        }
        else if (docked || bay.OnCable)
        {
            Rows.Add([new Piece(Whole(bay.Charge * 100f), BIG, level, true), new Piece(" %", SMALL, level, false)]);
        }
        else
        {
            int left = (int)(bay.Charge * bay.BatteryLife);
            Rows.Add([new Piece($"{left / 60}:{left % 60:00}", BIG, level, true)]);
        }
        if (!docked && bay.OnCable)
        {
            Rows.Add([new Piece(Whole(bay.CableLength), MIDDLE, CREAM, true), new Piece($" / {bay.CableMost:0} m", SMALL, DIM, false)]);
        }

        if (bay.Drone is not null)
        {
            uint hull = bay.Hull <= WEAK ? Alarm() : GREEN;
            Rows.Add([new Piece($"Hull {Whole(bay.Hull * 100f)}", MIDDLE, hull, true), new Piece(" %", SMALL, hull, false)]);
        }

        int readings = Rows.Count;
        if (ShowsKeys)
        {
            void Hint(string key, string does) => Rows.Add([new Piece(key, SMALL, ORANGE, true), new Piece("  " + does, SMALL, CREAM, false)]);
            if (docked && bay.Drone is not null)
            {
                Hint(Name(KeysAreRead.BayKey), "leave the bay");
            }
            else if (!docked && bay.CanDock)
            {
                Hint(Name(KeysAreRead.BayKey), "dock");
            }
            if (!docked && bay.OnCable)
            {
                Hint(Name(KeysAreRead.CableKey), "detach the cable");
            }
            Hint("Alt", "hide the keys");
        }
        // Beside the bay it hangs down from the hull, where there is only water behind it.
        Column(new float2(at.X + metre * 0.75f, at.Y - metre * (docked ? 0.4f : 0.35f)), docked, UiMetrics.UiScale, ScaleAt(half), readings, level);
    }

    /// <summary>A red that blinks, never fully off, so that the number can always be read.</summary>
    private static uint Alarm()
    {
        float share = 0.7f + 0.3f * MathF.Cos((float)(GameTime.UnscaledElapsedTime % 1.0) * MathF.Tau);
        return (RED & 0x00FFFFFFu) | ((uint)(share * 255f) << 24);
    }

    /// <summary>The rows, one above the other, the last one ending at the given place or the first one starting there, with a line along them.</summary>
    private static void Column(float2 place, bool hangs, float scale, float zoom, int readings, uint line)
    {
        float Size(float design) => MathF.Max(design * zoom, SMALLEST) * scale;
        float gap = 7f * zoom * scale;

        float high = 0f;
        for (int i = 0; i < Rows.Count; i++)
        {
            high += Size(Rows[i][0].Size) + (i == readings ? gap : 0f);
        }
        float x = MathF.Round(place.X + 9f * zoom * scale), top = MathF.Round(hangs ? place.Y : place.Y - high), y = top, end = top + high;
        ImDrawListPtr draw = ImGui.GetBackgroundDrawList();
        ImFontPtr font = TextStyles.Font(TextStyle.OverPicture);

        float thick = MathF.Max(1.5f, 2.5f * zoom * scale);
        Bar(draw, new float2(place.X - thick, top - thick * 0.5f), new float2(place.X + thick, end + thick * 0.5f), Shade(0.5f), thick);
        Bar(draw, new float2(place.X - thick * 0.5f, top), new float2(place.X + thick * 0.5f, end), line, thick * 0.5f);

        float right = x;
        for (int i = 0; i < Rows.Count; i++)
        {
            y += i == readings ? gap : 0f;
            float row = Size(Rows[i][0].Size), left = x;
            foreach (Piece piece in Rows[i])
            {
                // Letters of any size stand on the same line.
                float size = Size(piece.Size);
                left += Write(draw, font, size, new float2(left, y + (row - size) * 0.8f), piece);
            }
            right = MathF.Max(right, left);
            y += row;
        }
        Cover(new float2(place.X, top), new float2(right, end));
    }

    /// <summary>Writes with a soft dark edge, so that it can be read over water, rock and light. Returns the width.</summary>
    private static float Write(ImDrawListPtr draw, ImFontPtr font, float size, float2 at, Piece piece)
    {
        ImGui.PushFont(font, size);
        float width = ImGui.CalcTextSize(piece.Text).X;
        ImGui.PopFont();
        float edge = MathF.Max(1.2f, size * 0.08f);
        for (int i = 0; i < 8; i++)
        {
            (float sin, float cos) = MathF.SinCos(i * MathF.PI / 4f);
            Put(new float2(cos, sin) * edge, Shade(0.55f * (piece.Ink >> 24) / 255f));
        }
        Put(float2.Zero, piece.Ink);
        if (piece.Bold)
        {
            Put(new float2(size * 0.035f, 0f), piece.Ink);
        }
        return width + (piece.Bold ? size * 0.035f : 0f);

        void Put(float2 off, uint ink)
        {
            float2 place = at + off;
            draw.AddText(font, size, in place, ink, piece.Text, 0f, (float4?)null);
        }
    }

    private static void Bar(ImDrawListPtr draw, float2 min, float2 max, uint ink, float rounding)
    {
        ImColor8 colour = ink;
        draw.AddRectFilled(in min, in max, colour, rounding);
    }

    private static string Whole(float value) => ((int)MathF.Round(value)).ToString(CultureInfo.InvariantCulture);

    private static uint Shade(float alpha) => DARK | ((uint)(alpha * 255f) << 24);
}
