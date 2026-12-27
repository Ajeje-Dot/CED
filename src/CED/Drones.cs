using Brutal.ImGuiApi;
using Brutal.Numerics;
using HarmonyLib;
using Torpedia;
using Torpedia.Compat;
using Torpedia.ModSystem;
using Torpedia.Rendering;
using Torpedia.Rendering.Lighting;
using Torpedia.Ui;

namespace CED;

/// <summary>What the rest of the game has to know about the drones: fog, light, picture, camera and the line of text.</summary>
internal static class Drones
{
    private static readonly HashSet<string> Failed = [];

    /// <summary>The bay whose drone has the keys, if any.</summary>
    internal static CedBay? Driven
    {
        get
        {
            if (ImGuiManager.Mode != ImguiMode.Game || WorldMapScreen.ShowWorldMap)
            {
                return null;
            }
            foreach (CedBay bay in CedBay.Fleet.Aboard)
            {
                if (bay.IsDriven)
                {
                    return bay;
                }
            }
            return null;
        }
    }

    /// <summary>A part that fails is switched off until the next start, and says so once.</summary>
    internal static void Safely(string part, Action action)
    {
        if ((CedBay.Fleet.IsEmpty && CedConsole.Fleet.IsEmpty) || Failed.Contains(part))
        {
            return;
        }
        try
        {
            action();
        }
        catch (Exception exception)
        {
            Failed.Add(part);
            CedMod.Log($"{part}: switched off until the next start: {exception}");
        }
    }
}

/// <summary>
/// The game clears the fog around burning flares (8 m). The drone is added to that list, and <see cref="DroneSight"/> gives
/// it its own distance.
/// </summary>
[HarmonyPatch(typeof(VisibilitySystem), "CacheInputs")]
internal static class DroneSees
{
    private static readonly AccessTools.FieldRef<int> Count = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(VisibilitySystem), "_cachedFlareCount"));
    private static readonly AccessTools.FieldRef<int[]> Xs = AccessTools.StaticFieldRefAccess<int[]>(AccessTools.Field(typeof(VisibilitySystem), "_cachedFlareWorldX"));
    private static readonly AccessTools.FieldRef<int[]> Ys = AccessTools.StaticFieldRefAccess<int[]>(AccessTools.Field(typeof(VisibilitySystem), "_cachedFlareWorldY"));

    private static void Postfix()
    {
        DroneSight.Eyes = [];
        Drones.Safely("fog", () =>
        {
            List<Eye> eyes = [];
            foreach (CedBay bay in CedBay.Fleet.Aboard)
            {
                if (bay.State == DroneState.Out)
                {
                    eyes.Add(Add(bay.Position, DronePicture.Aim(bay), bay.Drone?.CedDef.Sight ?? 4f, bay.Drone?.CedDef.SightAhead ?? 8f, Veins.Around(bay)));
                }
            }
            DroneSight.Eyes = [.. eyes];
        });
    }

    /// <summary>Where the drone is on the game's map of the fog, where it looks and how far it sees.</summary>
    private static Eye Add(float2 at, float2 aim, float around, float ahead, float2[] veins)
    {
        // The same rounding the game uses.
        int x = (int)MathF.Floor(at.X + 0.25f), y = (int)MathF.Floor(at.Y + 0.25f);
        if (Count() < Xs().Length)
        {
            Xs()[Count()] = x;
            Ys()[Count()] = y;
            Count()++;
        }
        (int mapX, int mapY) = VisibilitySystem.Map?.WorldToIndex(x, y) ?? (-1, -1);
        around = Math.Clamp(around, 2f, 10f);
        return new Eye(mapX, mapY, MathF.Atan2(aim.Y, aim.X), around, Math.Clamp(ahead, around, 10f), veins);
    }
}

/// <summary>A drone's eye: far along its headlight, near to the sides and behind. The angle is in radians. And the veins it recognises.</summary>
internal readonly record struct Eye(int X, int Y, float Aim, float Around, float Ahead, float2[] Veins)
{
    // The headlight goes out 30 degrees from its middle: all the way up to there, then less and less.
    private const float FULL = 28f, NONE = 44f;

    internal float Reach(float x, float y)
    {
        float off = MathF.Abs(MathF.IEEERemainder(MathF.Atan2(y, x) - Aim, MathF.Tau)) * 180f / MathF.PI;
        float share = Math.Clamp((NONE - off) / (NONE - FULL), 0f, 1f);
        return Around + (Ahead - Around) * share * share * (3f - 2f * share);
    }
}

/// <summary>The game looks around on a thread of its own: it reads a list that is never changed, only replaced.</summary>
[HarmonyPatch(typeof(VisibilitySystem), "CastLOSFromSource")]
internal static class DroneSight
{
    internal static volatile Eye[] Eyes = [];

    private static readonly Func<int, int, int, int, bool> Sees = AccessTools.MethodDelegate<Func<int, int, int, int, bool>>(AccessTools.Method(typeof(VisibilitySystem), "HasLineOfSight"));
    private static readonly Func<int, int, bool> Blocked = AccessTools.MethodDelegate<Func<int, int, bool>>(AccessTools.Method(typeof(VisibilitySystem), "IsCellBlocked", [typeof(int), typeof(int)]));
    private static readonly Action<int, int, float, float, float> Show = AccessTools.MethodDelegate<Action<int, int, float, float, float>>(AccessTools.Method(typeof(VisibilitySystem), "SetWorldCellVisibleWithFalloff"));
    private static bool _failed;

    private static bool Prefix(int sourceMapX, int sourceMapY, ref int range, ref float rangeSq)
    {
        // 8 is a flare: a sailor in the same place keeps his own eyes.
        if (range != 8)
        {
            return true;
        }
        foreach (Eye eye in Eyes)
        {
            if (eye.X != sourceMapX || eye.Y != sourceMapY)
            {
                continue;
            }
            if (!_failed)
            {
                try
                {
                    Look(eye);
                    return false;
                }
                catch (Exception exception)
                {
                    _failed = true;
                    CedMod.Log($"sight: no farther ahead than around until the next start: {exception}");
                }
            }
            range = (int)eye.Around;
            rangeSq = eye.Around * eye.Around;
            return true;
        }
        return true;
    }

    /// <summary>What the game does for a flare, but with a reach that depends on the direction.</summary>
    private static void Look(Eye eye)
    {
        (int x, int y) = VisibilitySystem.Map.MapToWorld(eye.X, eye.Y);
        int range = (int)MathF.Ceiling(eye.Ahead);
        for (int i = -range; i <= range; i++)
        {
            for (int j = -range; j <= range; j++)
            {
                float reach = i == 0 && j == 0 ? eye.Around : eye.Reach(i, j);
                // Half a cell's diagonal more: the cell at the edge is shown in part.
                if (MathF.Sqrt(i * i + j * j) > reach + 0.8f)
                {
                    continue;
                }
                (int mapX, int mapY) = VisibilitySystem.Map.WorldToIndex(x + i, y + j);
                if (!VisibilitySystem.Map.InBounds(mapX, mapY))
                {
                    continue;
                }
                bool near = Math.Abs(i) <= 1 && Math.Abs(j) <= 1;
                if (near ? !Blocked(x + i, y + j) : Sees(x, y, x + i, y + j))
                {
                    Show(x + i, y + j, x + 0.5f, y + 0.5f, reach * reach);
                }
            }
        }
        foreach (float2 vein in eye.Veins)
        {
            Uncover(vein);
        }
    }

    /// <summary>Only what is around the middle of a vein, rock or not.</summary>
    private static void Uncover(float2 vein)
    {
        int x = (int)MathF.Floor(vein.X), y = (int)MathF.Floor(vein.Y);
        for (int i = -2; i <= 2; i++)
        {
            for (int j = -2; j <= 2; j++)
            {
                (int mapX, int mapY) = VisibilitySystem.Map.WorldToIndex(x + i, y + j);
                if (VisibilitySystem.Map.InBounds(mapX, mapY) && VisibilitySystem.Map.InBounds(mapX + 1, mapY + 1))
                {
                    Show(x + i, y + j, vein.X, vein.Y, Veins.SHOWN * Veins.SHOWN);
                }
            }
        }
    }
}

/// <summary>A headlight in front and a soft glow around, added where the game adds the light of its flares.</summary>
[HarmonyPatch(typeof(FlareLightStager), nameof(FlareLightStager.StageInto))]
internal static class DroneShines
{
    private const uint BEAM = 0xFFE0F4FF;

    /// <summary>A colour as the lights want it: alpha, blue, green, red.</summary>
    private static uint Packed(float4 colour) =>
        0xFF000000u | (uint)(colour.Z * 255f) << 16 | (uint)(colour.Y * 255f) << 8 | (uint)(colour.X * 255f);

    private static void Postfix(Light2DSystem lightSystem, int frame, floatRect cameraBounds, int tileCountX, int tileCountY, ref int __result)
    {
        float bright = (CedMod.Light?.Value ?? 50) / 100f;
        if (!RenderOptions.Lighting || bright <= 0f)
        {
            return;
        }
        int added = 0;
        Drones.Safely("light", () =>
        {
            foreach (CedBay bay in CedBay.Fleet.Aboard)
            {
                float own = bright * (bay.Drone?.CedDef.Light ?? 1f);
                float4 dome = bay.Lamp;
                if (dome.W > 0f)
                {
                    float2 over = (bay.State == DroneState.Docked ? bay.Socket : bay.Position) + new float2(0f, 0.28f);
                    Light2DInstance shine = LightStaging.BuildInstance(over, 1.3f, 0.27f * dome.W * bright, Packed(dome), 0.07f, 0f, 0f, 360f, cameraBounds, tileCountX, tileCountY);
                    added += lightSystem.TryAppendVisible(frame, in shine) ? 1 : 0;
                }
                if (bay.State != DroneState.Out)
                {
                    continue;
                }
                float2 lamp = bay.Position + new float2(bay.FacesLeft ? -0.484f : 0.484f, 0.03f);
                float2 aim = DronePicture.Aim(bay);
                float direction = MathF.Atan2(aim.Y, aim.X) * 180f / MathF.PI;
                // A light is out at the end of its range, so both fade before the fog begins.
                float around = bay.Drone?.CedDef.Sight ?? 4f, ahead = bay.Drone?.CedDef.SightAhead ?? 8f;
                Light2DInstance glow = LightStaging.BuildInstance(bay.Position, around + 2f, 2f * own, BEAM, 0.07f, 0f, 0f, 360f, cameraBounds, tileCountX, tileCountY);
                Light2DInstance beam = LightStaging.BuildInstance(lamp, ahead, 3f * own, BEAM, 0.02f, direction, 14f, 30f, cameraBounds, tileCountX, tileCountY, 0.3f, 0.15f);
                added += lightSystem.TryAppendVisible(frame, in glow) ? 1 : 0;
                added += lightSystem.TryAppendVisible(frame, in beam) ? 1 : 0;
            }
            // Without some light a vein out of the headlight would be a black spot out of the fog.
            foreach (float2 vein in Veins.Lit(GameTime.UnscaledElapsedTime))
            {
                Light2DInstance shine = LightStaging.BuildInstance(vein, 2.6f, 1.2f * bright, BEAM, 0.07f, 0f, 0f, 360f, cameraBounds, tileCountX, tileCountY);
                added += lightSystem.TryAppendVisible(frame, in shine) ? 1 : 0;
            }
        });
        __result += added;
    }
}

/// <summary>
/// The game draws from back to front: chains, then the vessel with its devices. With the chains the drone and its cable
/// would be behind the bay, so what is in the bay is drawn again later: see <see cref="DronePictureInBay"/>.
/// </summary>
[HarmonyPatch(typeof(Winch), nameof(Winch.SubmitAllChainSegments))]
internal static class DronePicture
{
    // The pictures are drawn at this many metres a pixel; the drone's own is 432 by 320.
    private const float PIXEL = 1.05f / 384f;
    private const float WIDTH = 432f * PIXEL, HEIGHT = 320f * PIXEL, DOCKED = 0.9f / 1.05f;
    private const int BLADE_PICTURES = 8;

    // From the middle of the drone's picture, looking right.
    private static readonly float2 Screw = new(-178f * PIXEL, 8f * PIXEL), Jet = new(-205f * PIXEL, 8f * PIXEL), Ping = new(-4f * PIXEL, -40f * PIXEL);

    private static ushort _lampFrame, _cableFrame;
    private static readonly Dictionary<string, Pictures> Known = [];

    /// <summary>From back to front: blades, drone, light in the dome, jet, sonar.</summary>
    private static readonly SpriteVisual[] Drone = [Blank(7), Blank(8), Blank(9), Blank(10), Blank(11)];

    /// <summary>Where the headlight points: ahead, and up or down with the movement, also when the drone itself stays level.</summary>
    internal static float2 Aim(CedBay bay)
    {
        float slope = Math.Clamp(bay.Velocity.Y / 5f, -0.8f, 0.8f);
        return new float2(bay.FacesLeft ? -1f : 1f, slope);
    }

    /// <summary>What a tier is drawn with. 0 for a part it does not have.</summary>
    private sealed record Pictures(ushort Right, ushort Left, ushort[] Blades, ushort Jet, ushort Ping);

    private static SpriteVisual Blank(int order)
    {
        SpriteVisual sprite = new() { Color = float4.One, CachedTransform = new Transform(), Enabled = true, RotateWithTransform = true };
        sprite.SetSorting(LayerGroup.Water, order);
        return sprite;
    }

    private static bool Ready(CedBayDef def)
    {
        if (_lampFrame != 0)
        {
            return true;
        }
        if (def.LampTexture?.Def is not { IsResident: true } lamp || def.CableTexture?.Def is not { IsResident: true } cable)
        {
            return false;
        }
        _cableFrame = SpriteFrameTable.Register("CedCable", cable.TextureId, new float2(8f, 1f) * SoftCable.WIDTH, uvRect: cable.PageRect, uvClip: cable.PageClip);
        _lampFrame = SpriteFrameTable.Register("CedLamp", lamp.TextureId, new float2(WIDTH, HEIGHT), uvRect: lamp.PageRect, uvClip: lamp.PageClip);
        return true;
    }

    private static bool Ready(CedDroneDef def, out Pictures pictures)
    {
        if (Known.TryGetValue(def.Id, out pictures!))
        {
            return true;
        }
        foreach (DataRef<TextureDef>? texture in new[] { def.RightTexture, def.LeftTexture, def.BladesTexture, def.JetTexture, def.PingTexture })
        {
            if (texture?.Def is { IsResident: false })
            {
                return false;
            }
        }
        if (def.RightTexture?.Def is null || def.LeftTexture?.Def is null)
        {
            return false;
        }
        ushort[] blades = def.BladesTexture?.Def is null ? [] : new ushort[BLADE_PICTURES];
        for (int i = 0; i < blades.Length; i++)
        {
            blades[i] = Frame($"{def.Id}Blades{i}", def.BladesTexture, 104f, 144f, new float4((float)i / BLADE_PICTURES, 0f, 1f / BLADE_PICTURES, 1f));
        }
        float4 whole = TextureAtlas.IdentityRect;
        pictures = new Pictures(Frame(def.Id + "Right", def.RightTexture, 432f, 320f, whole), Frame(def.Id + "Left", def.LeftTexture, 432f, 320f, whole),
            blades, Frame(def.Id + "Jet", def.JetTexture, 256f, 160f, whole), Frame(def.Id + "Ping", def.PingTexture, 256f, 128f, whole));
        Known[def.Id] = pictures;
        return true;
    }

    /// <summary>A part of a picture, of this many pixels, as the game draws it. 0 without a picture.</summary>
    private static ushort Frame(string name, DataRef<TextureDef>? texture, float wide, float high, float4 part) =>
        texture?.Def is not { } def ? (ushort)0
            : SpriteFrameTable.Register(name, def.TextureId, new float2(wide, high) * PIXEL, uvRect: TextureAtlas.Compose(in def.PageRect, in part), uvClip: def.PageClip);

    private static void Postfix() => Draw(false);

    /// <summary>Docked, or on its way in or out: in front of the bay.</summary>
    private static bool IsInFront(CedBay bay) => bay.State == DroneState.Docked || Cable.Distance(bay.Position, bay.Socket) < 1.3f;

    internal static void Draw(bool inFront) => Drones.Safely("picture", () =>
    {
        foreach (CedBay bay in CedBay.Fleet.Aboard)
        {
            if (!Ready(bay.CedDef))
            {
                continue;
            }
            bay.LayCable();
            // First, so that it is behind the drone.
            bay.Soft.Draw(_cableFrame, bay.Socket, inFront);
            if (IsInFront(bay) != inFront || bay.Drone is not { } drone || !Ready(drone.CedDef, out Pictures pictures))
            {
                continue;
            }
            bool docked = bay.State == DroneState.Docked;
            bool left = bay.FacesLeft && !docked;
            float shade = bay.State == DroneState.Dead ? 0.55f : 1f;
            float4 plain = GameTime.UnscaledElapsedTime < bay.FlashUntil ? new(1f, 0.35f, 0.3f, 1f) : new(shade, shade, shade, 1f);
            // The vessel can lean: a docked drone is where the bay is drawn.
            float2 middle = docked ? VesselTilt.For(bay.Transform).ToDrawn(bay.Socket + CedBay.DockedPicture) : bay.Position;
            float scale = docked ? DOCKED : 1f;
            // A little unsteady, as a stream is.
            float flicker = 0.85f + 0.15f * (float)Math.Sin(GameTime.UnscaledElapsedTime * 37.0);
            ushort blade = pictures.Blades.Length == 0 ? (ushort)0 : pictures.Blades[Math.Clamp((int)(bay.Turned * BLADE_PICTURES), 0, BLADE_PICTURES - 1)];

            Put(ref Drone[0], blade, plain, Screw);
            Put(ref Drone[1], left ? pictures.Left : pictures.Right, plain, float2.Zero);
            // The picture that looks left is a picture of its own.
            Drone[1].FlipX = false;
            Put(ref Drone[2], _lampFrame, bay.Lamp, float2.Zero);
            Put(ref Drone[3], pictures.Jet, new float4(1f, 1f, 1f, bay.Thrust * flicker), Jet);
            Put(ref Drone[4], pictures.Ping, new float4(1f, 1f, 1f, bay.Sonar.Flash), Ping);
            SpriteSubmitter.SubmitSprites(Drone, OutlineTint.None, 0, false, in Tilt.Identity);

            void Put(ref SpriteVisual sprite, ushort frame, float4 colour, float2 offset)
            {
                sprite.Enabled = frame != 0 && colour.W > 0.01f;
                sprite.FrameId = frame;
                sprite.FlipX = left;
                sprite.Color = colour;
                // Always level: only the headlight turns.
                sprite.CachedTransform.LocalPosition = middle + new float2(left ? -offset.X : offset.X, offset.Y) * scale;
                sprite.CachedTransform.LocalScale = new float2(scale, scale);
            }
        }
    });
}

/// <summary>The lamps of the vessel's devices are drawn right after the devices, the bay among them.</summary>
[HarmonyPatch(typeof(PowerLampGlow), nameof(PowerLampGlow.Submit))]
internal static class DronePictureInBay
{
    private const byte PLAYER_VESSEL = 2;

    private static void Postfix(byte band)
    {
        if (band == PLAYER_VESSEL)
        {
            DronePicture.Draw(true);
        }
    }
}

/// <summary>While the drone is flown the camera stays on it; afterwards it goes back to the vessel.</summary>
[HarmonyPatch(typeof(CameraController), nameof(CameraController.FollowLock))]
internal static class CameraFollowsDrone
{
    private static bool _following, _wasOnVessel;

    private static void Postfix(Camera2D camera, float deltaTime) => Drones.Safely("camera", () =>
    {
        CedBay? bay = Drones.Driven;
        CedDrone? sinking = bay is { Sinking: { IsDestroying: false, IsOutThere: true } lost } && GameTime.UnscaledElapsedTime < bay.SinkingUntil ? lost : null;
        if (camera is null || bay is null || bay.State != DroneState.Out && sinking is null)
        {
            if (_following)
            {
                _following = false;
                if (_wasOnVessel)
                {
                    CameraController.FlyToVesselAndLock();
                }
                else if (CedBay.Fleet.Aboard.FirstOrDefault() is { } back)
                {
                    CameraController.PanTo(back);
                }
            }
            return;
        }
        if (!_following)
        {
            _following = true;
            _wasOnVessel = CameraController.IsLockedToVessel;
        }
        CameraController.ReleaseLock();
        float3 at = camera.Position;
        float2 target = bay.State != DroneState.Out && sinking is not null ? sinking.Transform.Position : bay.Position;
        float3 goal = CameraController.ClampToWorldBounds(new float3(target.X, target.Y, at.Z));
        float share = 1f - MathF.Exp(-6f * deltaTime);
        camera.Position = new float3(at.X + (goal.X - at.X) * share, at.Y + (goal.Y - at.Y) * share, at.Z);
    });
}

/// <summary>The text beside the drone being flown, what stops a console, and where a drone without power lies.</summary>
[HarmonyPatch(typeof(CrewPanelUi), nameof(CrewPanelUi.Draw))]
internal static class DroneText
{
    private static void Postfix() => Drones.Safely("text", () =>
    {
        CedBay? driven = Drones.Driven;
        foreach (CedConsole console in CedConsole.Fleet.Aboard)
        {
            if (console.IsOperatorSelected && console.Trouble is { } trouble)
            {
                float2 over = WorldDraw.WorldToScreen(console.Transform.Position + new float2(0f, 2f));
                Lines(over, trouble, TextColourId.Warning, "");
            }
        }
        foreach (CedBay bay in CedBay.Fleet.Aboard)
        {
            if (bay.State != DroneState.Docked)
            {
                bay.Sonar.Draw();
            }
        }
        Drones.Safely("names of the veins", Veins.Draw);
        foreach (CedDrone drone in CedDrone.Lost)
        {
            float2 at = WorldDraw.WorldToScreen(drone.Transform.Position + new float2(0f, 0.8f));
            if (WorldDraw.IsOnScreen(at))
            {
                Lines(at, drone.Hull <= 0f ? "C.E.D. wrecked" : "C.E.D. battery empty", TextColourId.Bad, "Send a sailor to pick him up");
            }
        }
        if (driven is not null)
        {
            DroneHud.Draw(driven);
        }
    });

    private static void Lines(float2 at, string status, TextColourId colour, string help)
    {
        ImDrawListPtr draw = ImGui.GetBackgroundDrawList();
        float line = TextStyles.Size(TextStyle.Label) * 1.3f;
        float2 top = new(at.X, at.Y - (help.Length > 0 ? 2f : 1f) * line);
        TextStyles.PaintCentred(draw, TextStyle.OverPicture, top, in Ink(colour), status);
        if (help.Length > 0)
        {
            TextStyles.PaintCentred(draw, TextStyle.OverPicture, new float2(at.X, top.Y + line), in Ink(TextColourId.Dim), help);
        }
    }

    private static ref readonly TextColours Ink(TextColourId colour) => ref ColourSets.Outlined(colour);
}
