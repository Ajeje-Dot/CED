using Brutal.Numerics;
using Torpedia;

namespace CED;

/// <summary>
/// The hulls the drone cannot swim through: the vessel, wrecks, ports. A hole or an open door lets it in, except in the
/// vessel itself, where the rooms are full of air.
/// </summary>
internal static class Hulls
{
    private const float HALF_WIDTH = 0.38f, HALF_HEIGHT = 0.25f, STEP = 0.25f;

    private static readonly List<GridBase> Near = [];

    /// <summary>One step of the drone. It slides along rock and hulls as the creatures of the game do along rock.</summary>
    internal static float2 Move(float2 from, float2 to)
    {
        if (!IsClearOfRock(from))
        {
            return to;
        }
        float2 way = to - from;
        int steps = Math.Max(1, (int)MathF.Ceiling(Cable.Distance(from, to) / STEP));
        float2 step = way / steps;
        float2 at = from;
        for (int i = 0; i < steps; i++)
        {
            float2 next = at + step;
            if (!Fits(next) && !Slides(at, step, out next) && !Centres(at, step, out next))
            {
                return at;
            }
            at = next;
        }
        return at;
    }

    private static bool Slides(float2 at, float2 step, out float2 next)
    {
        next = new float2(at.X + step.X, at.Y);
        if (step.X != 0f && MathF.Abs(step.X) > 0.3f * MathF.Abs(step.Y) && Fits(next))
        {
            return true;
        }
        next = new float2(at.X, at.Y + step.Y);
        return step.Y != 0f && MathF.Abs(step.Y) > 0.3f * MathF.Abs(step.X) && Fits(next);
    }

    /// <summary>Almost in line with a hole of one block: it shifts sideways until it is.</summary>
    private static bool Centres(float2 at, float2 step, out float2 next)
    {
        bool level = MathF.Abs(step.X) >= MathF.Abs(step.Y);
        float most = level ? MathF.Abs(step.X) : MathF.Abs(step.Y);
        for (float aside = 0.05f; aside < 0.5f && most > 0f; aside += 0.05f)
        {
            for (int side = -1; side <= 1; side += 2)
            {
                float2 there = at + (level ? new float2(step.X, side * aside) : new float2(side * aside, step.Y));
                float shift = side * MathF.Min(aside, most);
                next = at + (level ? new float2(0f, shift) : new float2(shift, 0f));
                if (Fits(there) && Fits(next))
                {
                    return true;
                }
            }
        }
        next = at;
        return false;
    }

    /// <summary>A hull has moved over the drone: the nearest place out of it. Where it was, when there is none.</summary>
    internal static float2 PushedOut(float2 at)
    {
        if (!Touches(at))
        {
            return at;
        }
        for (float away = 0.1f; away < 8f; away += 0.1f)
        {
            for (int i = 0; i < 16; i++)
            {
                (float sin, float cos) = MathF.SinCos(i * MathF.PI / 8f);
                float2 there = at + new float2(cos, sin) * away;
                if (Fits(there))
                {
                    return there;
                }
            }
        }
        return at;
    }

    /// <summary>No wreck or port on the line. The vessel does not count: it moves, and the cable passes in front of it.</summary>
    internal static bool AreClear(float2 from, float2 to)
    {
        Near.Clear();
        foreach (GridBase grid in GridBaseHandler.AllGridBases)
        {
            if (!grid.IsDestroying && !IsVessel(grid) && MayCross(grid, from, to))
            {
                Near.Add(grid);
            }
        }
        if (Near.Count == 0)
        {
            return true;
        }
        int steps = Math.Max(1, (int)MathF.Ceiling(Cable.Distance(from, to) / STEP));
        float2 step = (to - from) / steps;
        for (int i = 1; i <= steps; i++)
        {
            foreach (GridBase grid in Near)
            {
                if (IsSolid(grid, from + step * i))
                {
                    return false;
                }
            }
        }
        return true;
    }

    /// <summary>The vessel itself is not in between.</summary>
    internal static bool VesselIsClear(float2 from, float2 to)
    {
        if (GameManager.PlayerSubmarine is not { } vessel)
        {
            return true;
        }
        int steps = Math.Max(1, (int)MathF.Ceiling(Cable.Distance(from, to) / STEP));
        for (int i = 0; i <= steps; i++)
        {
            if (IsSolid(vessel, from + (to - from) * ((float)i / steps)))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsClearOfRock(float2 at) => SwimGrid.IsClearOfTerrain(SwimGrid.CellOf(at));

    private static bool Fits(float2 at) => IsClearOfRock(at) && !Touches(at);

    private static bool Touches(float2 at)
    {
        foreach (GridBase grid in GridBaseHandler.AllGridBases)
        {
            if (grid.IsDestroying || !MayCross(grid, at, at))
            {
                continue;
            }
            if (IsSolid(grid, at)
                || IsSolid(grid, new float2(at.X - HALF_WIDTH, at.Y - HALF_HEIGHT)) || IsSolid(grid, new float2(at.X + HALF_WIDTH, at.Y - HALF_HEIGHT))
                || IsSolid(grid, new float2(at.X - HALF_WIDTH, at.Y + HALF_HEIGHT)) || IsSolid(grid, new float2(at.X + HALF_WIDTH, at.Y + HALF_HEIGHT)))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsVessel(GridBase grid) => ReferenceEquals(grid, GameManager.PlayerSubmarine);

    private static bool MayCross(GridBase grid, float2 from, float2 to)
    {
        float2 corner = grid.Transform.Position;
        float2 size = grid.GridSize;
        return MathF.Max(from.X, to.X) > corner.X - 1f && MathF.Min(from.X, to.X) < corner.X + size.X + 1f
            && MathF.Max(from.Y, to.Y) > corner.Y - 1f && MathF.Min(from.Y, to.Y) < corner.Y + size.Y + 1f;
    }

    private static bool IsSolid(GridBase grid, float2 at)
    {
        LocalGridCoord cell = grid.AsLocalPosition(new WorldPosition(at.X, at.Y));
        if (grid.IsOutOfBounds(cell))
        {
            return false;
        }
        if (IsVessel(grid) && grid.IsWithin(cell))
        {
            return true;
        }
        return grid.Exists(cell, out Hull hull) && !hull.IsHollow && hull is not Door { IsOpen: true };
    }
}
