using Brutal.Numerics;
using Torpedia;

namespace CED;

/// <summary>
/// The cable as a taut line that bends round rock and wrecks: a corner is added when the straight line to the drone is cut by
/// terrain, and taken away when it is free again. Its length is the length of that line.
/// </summary>
internal sealed class Cable
{
    private const int MOST_CORNERS = 400;

    internal readonly List<float2> Corners = [];

    internal float2 LastPoint(float2 socket) => Corners.Count > 0 ? Corners[^1] : socket;

    internal void Follow(float2 socket, float2 before, float2 now)
    {
        if (!IsClear(LastPoint(socket), now) && Corners.Count < MOST_CORNERS && Distance(LastPoint(socket), before) > 0.05f)
        {
            Corners.Add(before);
        }
        while (Corners.Count > 0 && IsClear(Corners.Count > 1 ? Corners[^2] : socket, now))
        {
            Corners.RemoveAt(Corners.Count - 1);
        }
    }

    /// <summary>From the socket to the last corner, without the free end.</summary>
    internal float FixedLength(float2 socket)
    {
        float length = 0f;
        float2 at = socket;
        foreach (float2 corner in Corners)
        {
            length += Distance(at, corner);
            at = corner;
        }
        return length;
    }

    internal float Length(float2 socket, float2 drone) => FixedLength(socket) + Distance(LastPoint(socket), drone);

    internal static float Distance(float2 a, float2 b)
    {
        float x = b.X - a.X, y = b.Y - a.Y;
        return MathF.Sqrt(x * x + y * y);
    }

    internal static bool IsClear(float2 from, float2 to)
    {
        int steps = Math.Max(1, (int)MathF.Ceiling(Distance(from, to) / 0.25f));
        float2 step = (to - from) / steps;
        for (int i = 1; i <= steps; i++)
        {
            if (!SwimGrid.IsClearOfTerrain(SwimGrid.CellOf(from + step * i)))
            {
                return false;
            }
        }
        return Hulls.AreClear(from, to);
    }
}
