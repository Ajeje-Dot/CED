using Brutal.GlfwApi;
using HarmonyLib;
using Torpedia;
using Torpedia.App;
using Torpedia.InputSystem;

namespace CED;

/// <summary>
/// The game's own movement keys, read for the drone and then hidden from the vessel, so that W and S do not touch the
/// ballast and A and D do not start the engines while the drone is flown.
/// </summary>
internal struct DroneKeys
{
    internal static DroneKeys Now;

    internal float X, Y;

    /// <summary>Leaves the bay, or docks again when near it.</summary>
    internal bool Bay;

    /// <summary>Lets go of the cable; with the drone lost, builds another.</summary>
    internal bool Cable;
}

[HarmonyPatch(typeof(Controls), nameof(Controls.Update))]
internal static class KeysAreRead
{
    internal static readonly Binding BayKey = Binding.Key("CedBay", GlfwKey.R);
    internal static readonly Binding CableKey = Binding.Key("CedCable", GlfwKey.Q);

    private static bool _failed;

    private static void Postfix(InputController inputController)
    {
        DroneKeys.Now = default;
        if (_failed)
        {
            return;
        }
        try
        {
            BayKey.Update(inputController);
            CableKey.Update(inputController);
            Pilot.Update();
            if (Drones.Driven is not { } bay)
            {
                return;
            }
            DroneKeys.Now = new DroneKeys { Bay = BayKey.WasPressedThisFrame, Cable = CableKey.WasPressedThisFrame };
            if (bay.State != DroneState.Out)
            {
                // Nothing to steer: W, A, S and D stay with the vessel.
                return;
            }
            DroneKeys.Now = DroneKeys.Now with
            {
                X = (Controls.MoveRight.IsDown ? 1f : 0f) - (Controls.MoveLeft.IsDown ? 1f : 0f),
                Y = (Controls.MoveUp.IsDown ? 1f : 0f) - (Controls.MoveDown.IsDown ? 1f : 0f)
            };
            Hide(Controls.AddBallast);
            Hide(Controls.RemoveBallast);
            Hide(Controls.CameraMoveUp);
            Hide(Controls.CameraMoveDown);
            Hide(Controls.CameraMoveLeft);
            Hide(Controls.CameraMoveRight);
            Release(Controls.MoveUp);
            Release(Controls.MoveDown);
            Release(Controls.MoveLeft);
            Release(Controls.MoveRight);
        }
        catch (Exception exception)
        {
            _failed = true;
            CedMod.Log($"keys: switched off until the next start: {exception}");
        }
    }

    /// <summary>Only when it is on the same key as a movement: a player can have moved the ballast elsewhere.</summary>
    private static void Hide(Binding binding)
    {
        if (binding.UsesSameControl(Controls.MoveUp) || binding.UsesSameControl(Controls.MoveDown)
            || binding.UsesSameControl(Controls.MoveLeft) || binding.UsesSameControl(Controls.MoveRight))
        {
            Release(binding);
        }
    }

    private static void Release(Binding binding)
    {
        binding.IsDown = false;
        binding.WasPressedThisFrame = false;
        binding.WasReleasedThisFrame = false;
    }
}
