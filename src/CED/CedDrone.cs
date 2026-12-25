using System.Xml.Serialization;
using Torpedia;
using Torpedia.Compat;
using Torpedia.ModSystem;

namespace CED;

/// <summary>A drone as an item: made at a bench, carried by a sailor, docked in a bay. Its charge stays with it.</summary>
public sealed class CedDroneDef : EquipmentDef
{
    /// <summary>How long it lasts off the cable, at normal game speed.</summary>
    [XmlAttribute("BatterySeconds")]
    public float BatterySeconds = 90f;

    /// <summary>In metres per second.</summary>
    [XmlAttribute("Speed")]
    public float Speed = 6f;

    /// <summary>How far it clears the fog to the sides and behind, in metres, from 2 to 10. A sailor sees 10.</summary>
    [XmlAttribute("Sight")]
    public float Sight = 4f;

    /// <summary>How far it clears the fog in front, where its headlight shines, in metres, up to 10.</summary>
    [XmlAttribute("SightAhead")]
    public float SightAhead = 8f;

    /// <summary>Brightness of its lights; 1 is the usual.</summary>
    [XmlAttribute("Light")]
    public float Light = 1f;

    /// <summary>How far its sonar finds minerals, in metres. 0 when it has none.</summary>
    [XmlAttribute("PingMetres")]
    public float PingMetres;

    [XmlElement("RightTexture")]
    public DataRef<TextureDef>? RightTexture;

    /// <summary>Looking left: a mirrored picture would mirror its name too.</summary>
    [XmlElement("LeftTexture")]
    public DataRef<TextureDef>? LeftTexture;

    /// <summary>The blades of the screw, turning: a strip of BLADE_PICTURES pictures, from one blade to the next. Not for a jet.</summary>
    [XmlElement("BladesTexture")]
    public DataRef<TextureDef>? BladesTexture;

    [XmlAttribute("Blades")]
    public int Blades = 3;

    [XmlAttribute("TurnsPerSecond")]
    public float TurnsPerSecond = 2f;

    /// <summary>The stream of a jet and the light in its slats, seen while it pushes.</summary>
    [XmlElement("JetTexture")]
    public DataRef<TextureDef>? JetTexture;

    /// <summary>The sonar in the hull lit up, seen at each ping.</summary>
    [XmlElement("PingTexture")]
    public DataRef<TextureDef>? PingTexture;

    public override Thing ToInstance() => new CedDrone(this);
}

public sealed class CedDrone(CedDroneDef def) : Equipment(def)
{
    private static readonly List<CedDrone> All = [];

    /// <summary>Those lying in the sea or in a wreck without battery or hull, for the text that tells where they are.</summary>
    internal static IEnumerable<CedDrone> Lost => All.Where(drone => drone is { IsDestroying: false, IsOutThere: true, OnPlayerVessel: false } && drone.IsSpent);

    /// <summary>On its own, not in a store, a hand or a bay.</summary>
    internal bool IsOutThere => StoredParent is null;

    private bool IsSpent => Hull <= 0f || Charge is { Current: <= 0f };

    public override void Initialise()
    {
        base.Initialise();
        All.Add(this);
    }

    public override void OnDestroy()
    {
        All.Remove(this);
        base.OnDestroy();
    }

    /// <summary>The game destroys what is loose in the sea when a hull hits it. A drone is only pushed away.</summary>
    public override void OnCollisionEnter2D(Collision2D collision)
    {
        if (Parent is not null || Find(collision.Collider) is not Torpedia.Hull)
        {
            base.OnCollisionEnter2D(collision);
        }
    }

    internal CedDroneDef CedDef { get; } = def;

    /// <summary>What the bites have left of it, from 0 to 1. The game's items have no health of their own.</summary>
    internal float Hull = 1f;

    /// <summary>
    /// A mod cannot add a number to what the game saves of an item. The damage, in thousandths, goes on top of the charge:
    /// no battery holds this much, and what an older version has saved reads as no damage.
    /// </summary>
    private const float PER_THOUSANDTH = 100f;

    internal static float Packed(float charge, float hull) => charge + MathF.Round((1f - Math.Clamp(hull, 0f, 1f)) * 1000f) * PER_THOUSANDTH;

    internal static (float Charge, float Hull) Unpacked(float saved)
    {
        float damage = MathF.Floor(MathF.Max(0f, saved) / PER_THOUSANDTH);
        return (saved - damage * PER_THOUSANDTH, 1f - Math.Clamp(damage / 1000f, 0f, 1f));
    }

    protected override void InitialiseSaveData(ref ThingData savedData)
    {
        base.InitialiseSaveData(ref savedData);
        if (savedData is EquipmentData { ItemChargeData: { } charge })
        {
            charge.Current = Packed(charge.Current, Hull);
        }
    }

    public override void DeserializeSave(ThingData saveData)
    {
        if (saveData is EquipmentData { ItemChargeData: { } charge })
        {
            (charge.Current, Hull) = Unpacked(charge.Current);
        }
        base.DeserializeSave(saveData);
    }

    public override InteractionResult OnInteraction(InteractionObject interaction, bool doInteraction = false) =>
        // Nobody wears a drone: a bench takes it only from the floor, a store or a hand.
        interaction.Interaction == Interaction.Equip ? InteractionResult.Hide : base.OnInteraction(interaction, doInteraction);
}
