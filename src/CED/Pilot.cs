using HarmonyLib;
using Torpedia;
using Torpedia.InputSystem;

namespace CED;

/// <summary>
/// The game deselects everybody while an order is in use (harvest, stow, attack and so on), from its key or from the top
/// bar. Marking what the drone finds is what it is for, so the sailor who flies it stays selected: see
/// <see cref="StaysSelected"/>. Should the game deselect them all the same, they keep the keys and are selected again
/// when the order is put away.
/// </summary>
internal static class Pilot
{
    private static CedConsole? _console;
    private static bool _orderWasOn;

    private static bool OrderIsOn => ShipEditor.Instance?.EditorMode is EditorMode.Harvest or EditorMode.Stow or EditorMode.Salvage
        or EditorMode.Attack or EditorMode.Demolish or EditorMode.Firefight or EditorMode.Bailout or EditorMode.CancelOrders;

    /// <summary>The game is starting or ending an order, or looks after the cursor: the only times it is stopped.</summary>
    internal static bool Ordering, Looking;

    private static bool _told;

    /// <summary>The selected sailor flies a drone, and the game is about to deselect them for an order.</summary>
    internal static bool Holds(CursorManager cursor)
    {
        if (!Ordering && !(Looking && OrderIsOn) || cursor.SelectedHuman is not { IsDead: false, IsDestroying: false } selected)
        {
            return false;
        }
        foreach (CedConsole console in CedConsole.Fleet.Aboard)
        {
            if (console is { IsOperated: true, IsDestroying: false } && ReferenceEquals(console.Operator, selected))
            {
                if (!_told)
                {
                    _told = true;
                    CedMod.Log("an order is in use: the sailor at the console stays selected (written only the first time).");
                }
                return true;
            }
        }
        return false;
    }

    /// <summary>The sailor of this console lost the selection only to an order.</summary>
    internal static bool Keeps(CedConsole console) =>
        ReferenceEquals(_console, console) && (_orderWasOn || OrderIsOn) && CursorManager.Instance?.SelectedHuman is null;

    /// <summary>Once a frame, before the keys are given to anybody.</summary>
    internal static void Update()
    {
        if (CursorManager.Instance is not { } cursor)
        {
            _console = null;
            return;
        }
        if (cursor.SelectedHuman is { } selected)
        {
            _orderWasOn = false;
            _console = null;
            foreach (CedConsole console in CedConsole.Fleet.Aboard)
            {
                if (console.IsOperated && ReferenceEquals(console.Operator, selected))
                {
                    _console = console;
                }
            }
            return;
        }
        if (_console is not { IsOperated: true, IsDestroying: false })
        {
            _console = null;
            _orderWasOn = false;
            return;
        }
        if (OrderIsOn)
        {
            if (!_orderWasOn)
            {
                CedMod.Log("an order of the top bar is in use: the sailor keeps the drone.");
            }
            _orderWasOn = true;
            return;
        }
        if (!_orderWasOn)
        {
            _console = null;
            return;
        }
        if (Controls.MousePrimary.IsDown || Controls.MousePrimary.WasPressedThisFrame)
        {
            // The same click would deselect them again.
            return;
        }
        _orderWasOn = false;
        cursor.SelectedHuman = _console.Operator;
        CedMod.Log("the order is put away: the sailor is selected again.");
    }
}

[HarmonyPatch(typeof(CursorManager), nameof(CursorManager.ClearSelectedHuman))]
internal static class StaysSelected
{
    private static bool _failed;

    private static bool Prefix(CursorManager __instance)
    {
        if (_failed)
        {
            return true;
        }
        try
        {
            return !Pilot.Holds(__instance);
        }
        catch (Exception exception)
        {
            _failed = true;
            CedMod.Log($"selection: switched off until the next start: {exception}");
            return true;
        }
    }
}

/// <summary>The keys and the buttons of the orders all come through here.</summary>
[HarmonyPatch(typeof(ShipEditor), "ToggleDragMode")]
internal static class OrderIsToggled
{
    private static void Prefix() => Pilot.Ordering = true;

    private static void Finalizer() => Pilot.Ordering = false;
}

[HarmonyPatch(typeof(CursorManager), nameof(CursorManager.Update))]
internal static class CursorIsLookedAfter
{
    private static void Prefix() => Pilot.Looking = true;

    private static void Finalizer() => Pilot.Looking = false;
}

/// <summary>A right click on nothing puts the order away, as it does with nobody selected: no menu to walk there.</summary>
[HarmonyPatch(typeof(CursorManager), nameof(CursorManager.OpenInteractionMenu))]
internal static class RightClickEndsTheOrder
{
    private static void Prefix(CursorManager __instance, Thing target, ref Human? __state)
    {
        __state = null;
        if (!target && Pilot.Holds(__instance))
        {
            __state = __instance.SelectedHuman;
            __instance.SelectedHuman = null!;
        }
    }

    private static void Finalizer(CursorManager __instance, Human? __state)
    {
        if (__state is not null)
        {
            __instance.SelectedHuman = __state;
        }
    }
}
