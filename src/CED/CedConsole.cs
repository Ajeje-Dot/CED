using Torpedia;
using Torpedia.Ui;

namespace CED;

public sealed class CedConsoleDef : PoweredDeviceDef
{
    public override void Normalize()
    {
        base.Normalize();
        CheckSkill();
    }

    public override Thing ToInstance() => new CedConsole(this);
}

/// <summary>Where the sailor sits, dry, inside the vessel. It flies the drone of one bay.</summary>
public sealed class CedConsole(CedConsoleDef def) : PoweredDevice(def), IOperatorAssignable
{
    internal static readonly Fleet<CedConsole> Fleet = new();

    /// <summary>With more than one, the first console built has the first bay, and so on.</summary>
    internal CedBay? Bay => CedBay.Fleet.At(Fleet.IndexOf(this));

    public Human Operator { get; set; } = null!;

    public bool HasOperator => Operator is not null;

    public bool IsOperatorInPosition { get; set; }

    public bool IsOperated => HasOperator && IsOperatorInPosition;

    public Skill OperatorSkill => DefSkill;

    internal bool IsOperatorSelected => IsOperated && !IsDestroying
        && (ReferenceEquals(CursorManager.Instance?.SelectedHuman, Operator) || Pilot.Keeps(this));

    /// <summary>The sailor at the console is selected and there is power: the keys go to the drone.</summary>
    internal bool HasKeys => IsOperatorSelected && IsOnAndPowered;

    /// <summary>What stops this console, for the player and for the log.</summary>
    internal string? Trouble =>
        !IsOnAndPowered ? "No power: wire it to the batteries and switch it on" : Bay is null ? "No C.E.D. Bay on the hull" : null;

    public override bool EachFrame()
    {
        if (!base.EachFrame())
        {
            return false;
        }
        Fleet.Join(this);
        ShowLit();
        return true;
    }

    /// <summary>A game loads paused: the screen has to be right before the first frame.</summary>
    public override void OnFinishedLoading()
    {
        base.OnFinishedLoading();
        Fleet.Join(this);
        ShowLit();
    }

    private void ShowLit()
    {
        if (_lit >= 0 && Sprites is { } sprites)
        {
            // They shine by themselves, also in the dark.
            sprites[_lit].Enabled = IsOnAndPowered;
            sprites[_lit].ForceUnlit = true;
        }
    }

    /// <summary>The sign, the screen and the buttons.</summary>
    private int _lit = -1;

    public override void Initialise()
    {
        base.Initialise();
        _lit = FindHandleIndex("Lit");
    }

    public void OnOperateStart()
    {
        Operator?.FigureOutWhichWayToFace(this);
        CedMod.Log($"a sailor is at the console. {Trouble ?? "Keep them selected to fly the drone"}.");
    }

    public void OnOperateEnd() => CedMod.Log("nobody is at the console any more.");

    public override InteractionResult OnInteraction(InteractionObject interaction, bool doInteraction = false)
    {
        if (interaction.Interaction != Interaction.Operate)
        {
            return base.OnInteraction(interaction, doInteraction);
        }
        if (IsManned)
        {
            return InteractionResult.Hide;
        }
        if (IsDisabledByDamage)
        {
            return NeedsRepairToOperate;
        }
        if (IsFloodedOut)
        {
            return InteractionResult.Disabled(DisabledReasonKind.TargetInWater, this);
        }
        if (doInteraction)
        {
            StartOperating(CursorManager.Instance.SelectedHuman);
        }
        return FreeToOperate ? InteractionResult.Enabled : InteractionResult.Disabled(DisabledReasonKind.TargetBusy, this);
    }

    public override void DrawTooltip()
    {
        base.DrawTooltip();
        ValueWidgets.Row("Drone", Bay?.ShortState ?? "No C.E.D. Bay on the hull");
    }

    public override void OnDestroy()
    {
        Fleet.Leave(this);
        base.OnDestroy();
    }
}
