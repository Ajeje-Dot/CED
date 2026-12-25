using Brutal.Numerics;
using Torpedia;
using Torpedia.Rendering;
using Torpedia.Rendering.Tether;

namespace CED;

/// <summary>
/// How the cable looks: the game's own simulation of a tether hose, between the bay and the drone. It only follows
/// <see cref="Cable"/>, which decides length and corners. Let go, it is reeled in by the bay.
/// </summary>
internal sealed class SoftCable
{
    internal const float WIDTH = 0.09f;

    private const float REEL_SPEED = 12f;
    private const int MOST_POINTS = 256;

    private readonly TetherHoseSpec _spec = new()
    {
        Width = WIDTH, SlackFraction = 0.08f, MinSlack = 0.5f, WaterDrag = 2f, AirDrag = 0.1f, MaxBend = 50f, BendStiffness = 0.5f,
        // Heavier than water: it hangs.
        Buoyancy = 0.75f
    };

    private Hose _hose;
    private bool _held;
    private GridBase? _vessel;
    private float2 _vesselAt;

    /// <summary>The way it lies, from the bay to the drone.</summary>
    private readonly List<float2> _route = [];
    private readonly float2[] _before = new float2[MOST_POINTS], _curve = new float2[2 * MOST_POINTS - 1];
    private int _curvePoints;
    private float _routeLength;

    internal bool IsOut => _hose.Count >= 2;

    internal bool IsReeling => IsOut && !_held;

    /// <summary>Metres still out, slack included.</summary>
    internal float Out => IsOut ? _hose.RestLength : 0f;

    internal void Clear()
    {
        _hose.Count = 0;
        _hose.RestLength = 0f;
        _held = false;
        _curvePoints = 0;
        _route.Clear();
    }

    /// <summary>The drone lets go of it.</summary>
    internal void LetGo() => _held = false;

    internal void Hold(GridBase? vessel, float2 socket, List<float2> corners, float2 plug, float most, float speed, float dt)
    {
        _route.Clear();
        _route.Add(socket);
        _route.AddRange(corners);
        _route.Add(plug);
        float length = _routeLength = Length(_route);
        float tension = Math.Clamp(length / MathF.Max(1f, most), 0f, 1f);
        // Enough points for the longest cable, whatever the settings say.
        _spec.SegmentLength = MathF.Max(0.75f, most * 1.3f / (MOST_POINTS - 6));
        float wanted = HoseSim.RestLengthFor(length, tension, _spec);
        float2 moved = Moved(vessel);
        if (!_held || !IsOut || moved.Length() > 8f)
        {
            _held = true;
            float2[] path = [.. _route];
            Array.Reverse(path);
            HoseSim.Seed(ref _hose, path, _spec.SegmentLength, wanted);
            moved = float2.Zero;
        }
        float target = HoseSim.Approach(_hose.RestLength, wanted, MathF.Max(8f, speed * 1.3f) * dt);
        // Never shorter than the way it has to go.
        Step(new HoseInputs(socket, plug, true, MathF.Max(target, length), tension, moved, vessel, _spec), dt);
    }

    internal void Reel(GridBase? vessel, float2 socket, float dt)
    {
        if (!IsReeling)
        {
            return;
        }
        float2 moved = Moved(vessel);
        float left = HoseSim.Approach(_hose.RestLength, 0f, REEL_SPEED * dt);
        if (left <= 0.01f || moved.Length() > 8f)
        {
            Clear();
            return;
        }
        if (_route.Count > 0)
        {
            _route[0] = socket;
        }
        Step(new HoseInputs(socket, float2.Zero, false, left, 0f, moved, vessel, _spec), dt);
    }

    private float2 Moved(GridBase? vessel)
    {
        float2 at = vessel?.Transform.Position ?? float2.Zero;
        float2 moved = ReferenceEquals(vessel, _vessel) ? at - _vesselAt : float2.Zero;
        _vessel = vessel;
        _vesselAt = at;
        return moved;
    }

    private void Step(in HoseInputs inputs, float dt)
    {
        Span<float2> points = _hose.Pos;
        points.CopyTo(_before);
        int had = _hose.Count;
        HoseSim.Advance(ref _hose, in inputs, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_route), dt);
        if (dt > 0f)
        {
            KeepOutOfRock(had);
        }
        _curvePoints = HoseGeometry.SampleCatmullRom(points[.._hose.Count], 2, _curve);
    }

    /// <summary>The game's hose knows hulls but not rock. A point that went into rock slides along it, or goes back to the way.</summary>
    private void KeepOutOfRock(int had)
    {
        Span<float2> points = _hose.Pos, last = _hose.Prev;
        for (int i = _held ? 1 : 0; i < _hose.Count - 1; i++)
        {
            float2 at = points[i];
            if (IsFree(at))
            {
                continue;
            }
            float2 was = i < had - 1 ? _before[i] : at;
            float2 next = points[i + 1];
            bool stretched = Cable.Distance(was, next) > 1.6f * _spec.SegmentLength;
            if (!stretched && IsFree(new float2(at.X, was.Y)))
            {
                at = new float2(at.X, was.Y);
            }
            else if (!stretched && IsFree(new float2(was.X, at.Y)))
            {
                at = new float2(was.X, at.Y);
            }
            else if (!stretched && IsFree(was))
            {
                at = was;
            }
            else
            {
                at = TowardsRoute(at, Goal(i));
            }
            points[i] = at;
            last[i] = at;
        }
        // Two points can be free with rock between them, or caught on both sides of a corner: the way goes round it.
        for (int i = 0; i < _hose.Count - 1; i++)
        {
            float2 a = points[i], b = points[i + 1];
            if (Cable.Distance(a, b) > 1.5f * _spec.SegmentLength || !IsFree(a + (b - a) * 0.33f) || !IsFree(a + (b - a) * 0.67f))
            {
                PullToRoute(points, last, i);
                PullToRoute(points, last, i + 1);
            }
        }
    }

    private void PullToRoute(Span<float2> points, Span<float2> last, int i)
    {
        if (i == _hose.Count - 1 || (_held && i == 0))
        {
            return;
        }
        float2 goal = Goal(i);
        float2 at = points[i] + (goal - points[i]) * 0.35f;
        points[i] = IsFree(at) ? at : goal;
        last[i] = points[i];
    }

    /// <summary>Where a point would be with the cable pulled tight.</summary>
    private float2 Goal(int i)
    {
        float share = _held && _hose.RestLength > 0f ? _routeLength / _hose.RestLength : 1f / (1f + _spec.SlackFraction);
        return Along((_hose.Count - 1 - i) * _spec.SegmentLength * share);
    }

    private static float2 TowardsRoute(float2 at, float2 goal)
    {
        for (int i = 1; i < 10; i++)
        {
            float2 between = at + (goal - at) * (i / 10f);
            if (IsFree(between))
            {
                return between;
            }
        }
        return goal;
    }

    private float2 Along(float distance)
    {
        for (int i = 1; i < _route.Count; i++)
        {
            float piece = Cable.Distance(_route[i - 1], _route[i]);
            if (piece >= distance && piece > 0f)
            {
                return _route[i - 1] + (_route[i] - _route[i - 1]) * (distance / piece);
            }
            distance -= piece;
        }
        return _route[^1];
    }

    private static bool IsFree(float2 at) => SwimGrid.IsClearOfTerrain(SwimGrid.CellOf(at));

    private static float Length(List<float2> way)
    {
        float length = 0f;
        for (int i = 1; i < way.Count; i++)
        {
            length += Cable.Distance(way[i - 1], way[i]);
        }
        return length;
    }

    /// <summary>The end at the bay is in front of its reel, the rest behind the vessel.</summary>
    internal void Draw(ushort frame, float2 socket, bool inFront)
    {
        ref readonly SpriteFrame picture = ref SpriteFrameTable.Get(frame);
        if (!IsOut || picture.TextureId == 0)
        {
            return;
        }
        for (int i = 0; i + 1 < _curvePoints; i++)
        {
            if (Cable.Distance(_curve[i], socket) < 0.55f != inFront)
            {
                continue;
            }
            SpriteDrawData piece = Hoses.BuildQuad(Drawn(_curve[i]), Drawn(_curve[i + 1]), in picture, WIDTH, float4.One, true);
            piece.Layer = LayerGroup.Water;
            SpriteDrawSystem.Submit(in piece);
        }
    }

    /// <summary>The vessel can lean: near it, the cable leans too.</summary>
    private float2 Drawn(float2 at) => _vessel is null ? at : VesselTilt.ToDrawnFaded(_vessel, at, 2f);
}
