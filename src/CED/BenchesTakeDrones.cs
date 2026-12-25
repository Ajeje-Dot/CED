using HarmonyLib;
using Torpedia;
using Torpedia.ModSystem;

namespace CED;

/// <summary>
/// A drone is made from the one before, a single item. Benches can use one, but at start the game refuses such a recipe
/// unless a bench says so (as the Alchemy Table does), and switches the whole mod off. So the benches say so.
/// </summary>
[HarmonyPatch(typeof(ManufacturingDeviceDef), nameof(ManufacturingDeviceDef.ValidateRecipes))]
internal static class BenchesTakeDrones
{
    private static void Prefix(DefDatabase defs)
    {
        int benches = 0;
        foreach (ThingDef def in defs.All<ThingDef>())
        {
            if (def is ManufacturingDeviceDef { SingleItemIngredients: false } bench && string.Equals(bench.Process, "Crafting", StringComparison.OrdinalIgnoreCase))
            {
                bench.SingleItemIngredients = true;
                benches++;
            }
        }
        CedMod.Log($"{benches} benches take a drone as an ingredient.");
    }
}
