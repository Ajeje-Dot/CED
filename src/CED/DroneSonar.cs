using Brutal.ImGuiApi;
using Brutal.Numerics;
using Torpedia;
using Torpedia.Ui;

namespace CED;

/// <summary>
/// The sonar of the Mk II. Every ping travels until the first rock: it draws the walls it touches, so that a gap is a way
/// through, and marks the minerals it reaches, not which ones. It leaves the fog as it is.
/// </summary>
internal sealed class DroneSonar
{
    /// <summary>Seconds between pings, for the wave to get to the end of its reach, and for what it drew to fade.</summary>
    private const double EVERY = 2.0, RING = 1.0, FADE = 3.6;

    /// <summary>Rays in a turn. Two next to each other are joined when their rock is nearer than JOIN metres.</summary>
    private const int RAYS = 720;

    private const float JOIN = 1.6f, STRAIGHT = 0.08f;

    /// <summary>Veins sit on the rock: a wall this close to them does not hide them. The sonar of the game does the same.</summary>
    internal const float SLACK = 1.5f;

    private sealed class Echo
    {
        internal readonly float[] Walls = new float[RAYS];
        internal readonly List<ResourceSource> Found = [];
        internal double At = -100.0;
        internal float2 From;
        internal float Reach;
    }

    // The last ping and the one before, which is still fading.
    private Echo _echo = new(), _before = new();
    private bool _told;

    /// <summary>1 at a ping, then down to 0 in a second.</summary>
    internal float Flash
    {
        get
        {
            double age = GameTime.UnscaledElapsedTime - _echo.At;
            return age is < 0.0 or > 1.0 ? 0f : (float)((1.0 - age) * (1.0 - age));
        }
    }

    internal void Silence()
    {
        foreach (Echo echo in (Echo[])[_echo, _before])
        {
            echo.Found.Clear();
            echo.At = -100.0;
        }
        _told = false;
    }

    /// <summary>True when a ping has just left.</summary>
    internal bool Listen(float2 from, float reach)
    {
        double now = GameTime.UnscaledElapsedTime;
        if (now - _echo.At < EVERY)
        {
            return false;
        }
        (_echo, _before) = (_before, _echo);
        _echo.At = now;
        _echo.From = from;
        _echo.Reach = reach;
        SonarTerrain terrain = SonarTerrain.Of(TerrainManager.Instance);
        float surface = GameManager.SurfacePosition;
        int walls = 0;
        for (int i = 0; i < RAYS; i++)
        {
            float2 way = Way(i);
            float most = SonarSweep.UnderwaterReach(from, way, surface, reach);
            _echo.Walls[i] = SonarSweep.FirstSolid(in terrain, from, way, most);
            walls += float.IsFinite(_echo.Walls[i]) ? 1 : 0;
        }
        _echo.Found.Clear();
        int hidden = 0;
        foreach (ResourceSource source in TerrainManager.Features)
        {
            if (source is null || source.IsDestroying || source.MineableAnimation != MineableAnimation.Mine
                || Cable.Distance(from, source.Transform.Position) > reach)
            {
                continue;
            }
            if (Reaches(in terrain, from, source.Transform.Position))
            {
                _echo.Found.Add(source);
            }
            else
            {
                hidden++;
            }
        }
        if (!_told)
        {
            _told = true;
            CedMod.Log($"first ping: rock in {walls * 100 / RAYS}% of the directions, {_echo.Found.Count} veins heard and {hidden} hidden by rock within {reach:0} m.");
        }
        return true;
    }

    /// <summary>Nothing but water between the two places.</summary>
    internal static bool Reaches(in SonarTerrain terrain, float2 from, float2 to)
    {
        float far = Cable.Distance(from, to);
        return far <= SLACK || SonarSweep.FirstSolid(in terrain, from, (to - from) / far, far) >= far - SLACK;
    }

    private static float2 Way(int ray)
    {
        (float sin, float cos) = MathF.SinCos(ray * MathF.Tau / RAYS);
        return new float2(cos, sin);
    }

    internal void Draw()
    {
        ImDrawListPtr draw = ImGui.GetBackgroundDrawList();
        double now = GameTime.UnscaledElapsedTime;
        Draw(draw, _before, now - _before.At);
        Draw(draw, _echo, now - _echo.At);
    }

    private static void Draw(ImDrawListPtr draw, Echo echo, double age)
    {
        if (age is < 0.0 or > RING + FADE)
        {
            return;
        }
        float2 centre = WorldDraw.WorldToScreen(echo.From);
        float metre = Cable.Distance(centre, WorldDraw.WorldToScreen(echo.From + new float2(1f, 0f)));
        float grown = (float)(age / RING);
        for (int i = 0; i < 3 && grown < 1f; i++)
        {
            float part = grown - i * 0.12f;
            if (part > 0f)
            {
                draw.AddCircle(centre, part * echo.Reach * metre, Blue(0.4f * (1f - part)), 72, 2f);
            }
        }
        DrawWalls(draw, echo, age, metre);
        foreach (ResourceSource source in echo.Found)
        {
            if (source.IsDestroying)
            {
                continue;
            }
            float2 at = source.Transform.Position;
            float strength = Strength(echo, age, Cable.Distance(echo.From, at));
            float2 spot = WorldDraw.WorldToScreen(at);
            if (strength > 0f && WorldDraw.IsOnScreen(spot))
            {
                // Green: it will be mined. A yellow ring: seen, and left there. A yellow dot: never seen.
                VeinState state = Veins.StateOf(source);
                float around = 8f + 4f * (1f - strength);
                if (state == VeinState.Seen)
                {
                    draw.AddCircle(spot, around, Yellow(strength), 24, 2f);
                    continue;
                }
                bool marked = state == VeinState.Marked;
                draw.AddCircleFilled(spot, 4f, marked ? Green(strength) : Yellow(strength), 16);
                draw.AddCircle(spot, around, marked ? Green(strength * 0.6f) : Yellow(strength * 0.6f), 24, 2f);
            }
        }
    }

    private static void DrawWalls(ImDrawListPtr draw, Echo echo, double age, float metre)
    {
        float thick = Math.Clamp(metre * 0.12f, 1.5f, 4f);
        float2 Rock(int ray) => echo.From + Way(ray) * echo.Walls[ray];
        float2 last = float.IsFinite(echo.Walls[RAYS - 1]) ? Rock(RAYS - 1) : default;
        for (int i = 0; i < RAYS; i++)
        {
            float far = echo.Walls[i];
            if (!float.IsFinite(far))
            {
                continue;
            }
            float2 here = Rock(i);
            bool joined = float.IsFinite(echo.Walls[(i + RAYS - 1) % RAYS]) && Cable.Distance(last, here) < JOIN;
            float strength = Strength(echo, age, far) * (1f - 0.35f * far / echo.Reach);
            if (joined && strength > 0.02f)
            {
                float2 a = WorldDraw.WorldToScreen(last), b = WorldDraw.WorldToScreen(here);
                if (WorldDraw.IsOnScreen(a) || WorldDraw.IsOnScreen(b))
                {
                    if (MathF.Min(MathF.Abs(last.X - here.X), MathF.Abs(last.Y - here.Y)) > STRAIGHT)
                    {
                        float2 corner = WorldDraw.WorldToScreen(Corner(echo.From, last, here));
                        DrawLine(draw, a, corner, strength, thick);
                        DrawLine(draw, corner, b, strength, thick);
                    }
                    else
                    {
                        DrawLine(draw, a, b, strength, thick);
                    }
                }
            }
            last = here;
        }
    }

    /// <summary>
    /// The rock is made of square blocks, a metre each. Between two places on it that are not on the same face there is a
    /// corner, and this is where.
    /// </summary>
    internal static float2 Corner(float2 from, float2 a, float2 b)
    {
        bool aUpright = Off(a.X) < Off(a.Y), bUpright = Off(b.X) < Off(b.Y);
        if (aUpright != bUpright)
        {
            // An upright face and a level one meet here.
            return aUpright ? new float2(a.X, b.Y) : new float2(b.X, a.Y);
        }
        // Two faces side by side: the nearer one ends at an edge, and hides how the rock goes on to the farther one.
        (float2 near, float2 far) = Cable.Distance(from, a) < Cable.Distance(from, b) ? (a, b) : (b, a);
        return aUpright ? new float2(far.X, near.Y) : new float2(near.X, far.Y);

        static float Off(float value) => MathF.Abs(value - MathF.Round(value));
    }

    /// <summary>A piece of wall, faint where the text beside the drone is.</summary>
    private static void DrawLine(ImDrawListPtr draw, float2 a, float2 b, float strength, float thick)
    {
        int parts = DroneHud.MayCover(a, b) ? Math.Clamp((int)(Cable.Distance(a, b) / 6f), 1, 40) : 1;
        float2 last = a;
        for (int i = 1; i <= parts; i++)
        {
            float2 next = a + (b - a) * (i / (float)parts);
            float seen = strength * (parts == 1 && !DroneHud.MayCover(a, b) ? 1f : DroneHud.Uncovered((last + next) * 0.5f));
            draw.AddLine(in last, in next, Blue(seen * 0.14f), thick * 3f);
            draw.AddLine(in last, in next, Blue(seen * 0.85f), thick);
            last = next;
        }
    }

    /// <summary>Nothing before the wave gets there, then all of it, then less and less.</summary>
    private static float Strength(Echo echo, double age, float far)
    {
        double since = age - far / echo.Reach * RING;
        return since < 0.0 ? 0f : Math.Clamp(1f - (float)(since / FADE), 0f, 1f);
    }

    private static ImColor8 Blue(float strength) => new(51, 217, 255, Alpha(strength));

    private static ImColor8 Yellow(float strength) => new(255, 219, 89, Alpha(strength));

    private static ImColor8 Green(float strength) => new(70, 255, 90, Alpha(strength));

    private static byte Alpha(float strength) => (byte)(Math.Clamp(strength, 0f, 1f) * 255f);
}
