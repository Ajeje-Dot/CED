using System.Xml.Serialization;
using Brutal.Numerics;
using Torpedia;
using Torpedia.App;
using Torpedia.ModSystem;
using Torpedia.Tasks;
using Torpedia.Ui;

namespace CED;

/// <summary>
/// A charging station with one place, for a drone. The game's own charging is all but off (see CED.xml): the bay charges
/// the drone itself, with the power of its own cable.
/// </summary>
public sealed class CedBayDef : ChargingStationDef
{
    [XmlAttribute("CableMetres")]
    public float CableMetres = 50f;

    [XmlElement("CableTexture")]
    public DataRef<TextureDef>? CableTexture;

    /// <summary>The light in the dome, white: the battery gives it its colour.</summary>
    [XmlElement("LampTexture")]
    public DataRef<TextureDef>? LampTexture;

    /// <summary>In open water, right under a block of the hull.</summary>
    public override BuildResult CanBuild(GridBase gridBase)
    {
        Span<Grid2> cells = stackalloc Grid2[CursorManager.CursorGridCount];
        int count = CursorManager.WriteCursorGrids(cells);
        for (int i = 0; i < count; i++)
        {
            if (gridBase.Exists<Hull>(cells[i]) || !gridBase.IsOutsideIgnoringLadder(cells[i]) || !gridBase.Exists<Hull>(cells[i] + Grid2.Up))
            {
                return BuildResult.Fail("Goes outside, under the hull");
            }
        }
        return base.CanBuild(gridBase);
    }

    public override Thing ToInstance() => new CedBay(this);
}

internal enum DroneState
{
    Docked,
    Out,

    /// <summary>No battery or no hull left, for a moment: then it is no longer the bay's, and sinks.</summary>
    Dead
}

/// <summary>
/// The bay under the hull. The drone is an item stored here; while it is out it is still this bay's, and the bay keeps
/// where it is, flies it and saves it.
/// </summary>
public sealed class CedBay : ChargingStation
{
    private const float DOCK_REACH = 4f;
    private const float CHARGE_KW = 5f;
    private const float SNAP_METRES = 10f;

    internal static readonly Fleet<CedBay> Fleet = new();

    internal readonly Cable Cable = new();

    /// <summary>What is seen of the cable. It is there a while longer than the cable: the bay reels it in.</summary>
    internal readonly SoftCable Soft = new();
    internal DroneState State;
    internal bool OnCable = true;
    internal float2 Position, Velocity;
    internal bool FacesLeft;

    /// <summary>How hard the engine pushes, from 0 to 1, and how far the screw has turned from one blade to the next.</summary>
    internal float Thrust, Turned;

    internal readonly DroneSonar Sonar = new();

    /// <summary>The drone of this bay, docked or out. Null when the bay is empty.</summary>
    internal CedDrone? Drone => StoredItems is { Count: > 0 } items ? items[0] as CedDrone : null;

    /// <summary>From 0 to 1.</summary>
    internal float Charge
    {
        get => Drone?.Charge?.Fraction ?? 0f;
        private set
        {
            if (Drone?.Charge is { } battery)
            {
                battery.Current = value * battery.Capacity;
            }
        }
    }

    /// <summary>What the bites have left of the drone, from 0 to 1.</summary>
    internal float Hull
    {
        get => Drone?.Hull ?? 1f;
        private set
        {
            if (Drone is { } drone)
            {
                drone.Hull = Math.Clamp(value, 0f, 1f);
            }
        }
    }

    /// <summary>Under this a drone does not leave the bay. In seconds, how long the bay takes to mend it from nothing.</summary>
    private const float SEAWORTHY = 0.1f, MENDS_IN = 90f;

    /// <summary>A line shown for a few seconds over the drone.</summary>
    internal string Notice = "";
    internal double NoticeUntil;

    private bool _wasDriven, _atLimit, _cut;
    private int _warned;
    private VoxelData[]? _zone;

    /// <summary>The width of the zone the drone was saved in, until the zone is there. Negative when there is nothing to wait for.</summary>
    private long _savedWidth = -1;

    public CedBay(CedBayDef def) : base(def)
    {
        CedDef = def;
    }

    internal CedBayDef CedDef { get; }

    internal CedConsole? Console => CedConsole.Fleet.At(Fleet.IndexOf(this));

    internal bool IsDriven => !IsDestroying && Console is { HasKeys: true };

    /// <summary>The bay feeds the drone: docked, or out on its cable.</summary>
    private bool HasPower => IsOnAndPowered;

    /// <summary>Why the drone gets nothing from the bay, for whoever flies it. Null when all is well.</summary>
    internal string? PowerTrouble => HasPower || Drone is null || !OnCable || State == DroneState.Dead ? null
        : IsDisabledByDamage ? "The bay is broken"
        : !IsOn ? "The bay is switched off"
        : ConnectedCableNetworks.Count == 0 ? "The bay is not wired" : "The bay has no power";

    /// <summary>
    /// The bay hangs in the water, where no cable goes. It takes its power from the hull right above it, as a light takes
    /// it from the block it is fixed to, and from the first cell on the other side of the hull.
    /// </summary>
    public override int WritePowerAdjacentCells(Span<Grid2> cells)
    {
        int count = 0;
        LocalGridCoord cell = LocalGridCoord + Grid2.Up;
        while (count < cells.Length)
        {
            cells[count++] = cell;
            if (Parent is not { } vessel || !vessel.IsBlockedHullGrid(cell))
            {
                break;
            }
            cell += Grid2.Up;
        }
        return count;
    }

    /// <summary>
    /// The game tells a device about a cable next to it, not about one behind the hull, so the bay looks by itself.
    /// </summary>
    private void LookForCables()
    {
        _wiresIn -= GameTime.UnscaledDeltaTime;
        if (_wiresIn > 0f || Parent is not { } vessel)
        {
            return;
        }
        _wiresIn = 0.5f;
        Span<Grid2> cells = stackalloc Grid2[4];
        int count = WritePowerAdjacentCells(cells), found = 0;
        bool changed = false;
        _wires.Clear();
        for (int i = 0; i < count; i++)
        {
            if (vessel.Find<Torpedia.Cable>(cells[i])?.BasicNetwork is CableNetwork network && _wires.Add(network))
            {
                found++;
                changed |= !ConnectedCableNetworks.Contains(network) || !network.StructureList.Contains(this);
            }
        }
        if (changed || found != ConnectedCableNetworks.Count)
        {
            RefreshConnectedNetworks();
            CedMod.Log(ConnectedCableNetworks.Count > 0 ? "the bay is wired." : "the bay is not wired any more.");
        }
    }

    private readonly HashSet<CableNetwork> _wires = [];
    private float _wiresIn;

    /// <summary>In front of the reel, where the back of the drone goes and the cable starts.</summary>
    internal float2 Socket => TransformPoint(new float2(0f, 0.109f));

    /// <summary>The drone is taking power for its battery.</summary>
    private bool IsCharging => HasPower && Drone is not null && (Charge < 1f || State == DroneState.Docked && Hull < 1f) && State != DroneState.Dead && OnCable;

    /// <summary>What the bay draws for the drone, in kW.</summary>
    internal float PowerWanted => Drone is null ? 0f : State switch
    {
        DroneState.Docked => Charge < 1f || Hull < 1f ? CHARGE_KW : 1f,
        DroneState.Out when OnCable => CHARGE_KW,
        _ => 0f
    };

    protected override float PeakDrawFromUse => CHARGE_KW;

    public override bool OnDeviceTick()
    {
        bool works = base.OnDeviceTick();
        // The game's charging has just written its own.
        PowerDueToDeviceBeingUsed = PowerWanted;
        return works;
    }

    /// <summary>The light in the dome tells the battery; the last number is how bright it is, 0 when it is off.</summary>
    internal float4 Lamp
    {
        get
        {
            if (Drone is null || State == DroneState.Dead)
            {
                return float4.Zero;
            }
            double now = GameTime.UnscaledElapsedTime;
            if (IsCharging)
            {
                return new float4(0.3f, 0.8f, 1f, 0.7f + 0.3f * (float)Math.Sin(now * 3.0));
            }
            return Charge > 0.5f ? new float4(0.3f, 0.95f, 0.4f, 1f)
                : Charge > 0.2f ? new float4(1f, 0.78f, 0.15f, 1f)
                : new float4(1f, 0.22f, 0.15f, now % 0.8 < 0.45 ? 1f : 0f);
        }
    }

    /// <summary>From the socket, on the back of the barrel, to the middle of the picture of a docked drone.</summary>
    internal static readonly float2 DockedPicture = new(0.0105f, -0.014f);

    internal float CableLength => Cable.Length(Socket, Position);

    /// <summary>A game loads paused, and nothing has its first frame until it runs: the drone has to be seen before that.</summary>
    public override void OnFinishedLoading()
    {
        base.OnFinishedLoading();
        Fleet.Join(this);
    }

    /// <summary>The same for its cable, which moves only while the game runs: laid out where it was, and still.</summary>
    internal void LayCable()
    {
        if (State == DroneState.Out && OnCable && !Soft.IsOut)
        {
            Drones.Safely("cable", () => MoveCable(0f));
        }
    }

    public override bool EachFrame()
    {
        if (!base.EachFrame())
        {
            return false;
        }
        Fleet.Join(this);
        PowerDueToDeviceBeingUsed = PowerWanted;
        Drones.Safely("wires", LookForCables);
        try
        {
            Tick(GameTime.DeltaTime);
        }
        catch (Exception exception)
        {
            CedMod.Log($"error, the drone goes back to its bay: {exception}");
            Dock("after an error");
        }
        return true;
    }

    private void Tick(float dt)
    {
        CheckZone();
        bool driven = IsDriven;
        if (driven != _wasDriven)
        {
            _wasDriven = driven;
            CedMod.Log(driven ? $"keys go to the drone ({Describe()})." : $"keys go back to the vessel ({Why()}); drone {Describe()}.");
        }
        DroneKeys keys = driven ? DroneKeys.Now : default;
        Act(dt, keys);
        // Only looks: if it fails the drone flies on.
        Drones.Safely("cable", () => MoveCable(dt));
    }

    private void MoveCable(float dt)
    {
        if (State == DroneState.Out && OnCable && Drone is { } drone)
        {
            Soft.Hold(Parent, Socket, Cable.Corners, Plug, CableMost, drone.CedDef.Speed * CedMod.Share(CedMod.SpeedPercent), dt);
            return;
        }
        bool was = Soft.IsReeling;
        Soft.Reel(Parent, Socket, dt);
        if (was && !Soft.IsReeling)
        {
            CedMod.Log("the bay has reeled in the cable.");
        }
    }

    /// <summary>The drone and its cable part: from now on it lives on its battery.</summary>
    private void LetGoOfCable()
    {
        OnCable = false;
        Cable.Corners.Clear();
        Soft.LetGo();
    }

    /// <summary>Where the cable goes in, on the back of the barrel.</summary>
    private float2 Plug => Position + new float2(FacesLeft ? 0.012f : -0.012f, 0.016f);

    private void Act(float dt, DroneKeys keys)
    {
        if (Drone is null)
        {
            if (State != DroneState.Docked)
            {
                Reset();
                CedMod.Log("there is no drone in this bay any more.");
            }
            if (keys.Bay)
            {
                Say("No drone: make one at a bench and have a sailor dock it");
            }
            return;
        }
        switch (State)
        {
            case DroneState.Docked:
                Recharge(dt);
                Mend(dt);
                if (keys.Bay)
                {
                    Launch();
                }
                break;
            case DroneState.Out:
                if (keys.Bay)
                {
                    TryDock();
                    if (State != DroneState.Out)
                    {
                        break;
                    }
                }
                if (keys.Cable && OnCable)
                {
                    Detach("by the player");
                }
                Fly(dt, keys);
                if (State == DroneState.Out)
                {
                    UseBattery(dt);
                    if (State == DroneState.Out && dt > 0f)
                    {
                        Predators.Look(this);
                        if (Drone?.CedDef.PingMetres is > 0f and var reach && Sonar.Listen(Position, reach))
                        {
                            Predators.Hear(this, reach);
                        }
                    }
                }
                break;
            case DroneState.Dead:
                Position = Hulls.PushedOut(Position);
                Sink();
                break;
        }
    }

    private string Why() => Console switch
    {
        null => "this bay has no console",
        { IsOperated: false } => "nobody at the console",
        { IsOnAndPowered: false } => "the console has no power, is off or broken",
        _ => "the sailor at the console is not selected"
    };

    internal string ShortState => State switch
    {
        _ when Drone is null => "None",
        DroneState.Docked => "In its bay",
        DroneState.Dead => Hull <= 0f ? "Wrecked" : "Battery empty",
        _ => OnCable ? $"Out, {CableLength:0} m of cable" : "Out, on battery"
    };

    internal string Describe() => State switch
    {
        _ when Drone is null => "none in this bay",
        DroneState.Docked => $"in its bay, battery {Charge:P0}, hull {Hull:P0}",
        DroneState.Dead => $"{(Hull <= 0f ? "wrecked" : "without power")} at {Position.X:0},{Position.Y:0}",
        _ => $"{(OnCable ? $"on the cable, {CableLength:0} m out" : "off the cable")}, battery {Charge:P0}"
    };

    /// <summary>The vessel has sailed into another stretch of sea: whatever was out there has been left behind.</summary>
    private void CheckZone()
    {
        VoxelData[]? zone = TerrainManager.Instance?.WorldArray;
        if (_savedWidth >= 0)
        {
            if (zone is null && _savedWidth > 0)
            {
                return;
            }
            bool same = WidthOfZone == _savedWidth;
            _savedWidth = -1;
            if (same)
            {
                _zone = zone;
                return;
            }
        }
        if (ReferenceEquals(zone, _zone))
        {
            return;
        }
        _zone = zone;
        if (State == DroneState.Out && OnCable)
        {
            Dock("the vessel changed zone with the drone on the cable");
        }
        else if (State != DroneState.Docked)
        {
            Lose("the vessel left the zone");
        }
    }

    private void Launch()
    {
        if (IsDisabledByDamage)
        {
            Say("The bay is broken: repair it");
            return;
        }
        if (Hull < SEAWORTHY)
        {
            Say(HasPower ? "The hull is broken: the bay is mending it" : "The hull is broken, and the bay has no power to mend it");
            return;
        }
        if (Charge <= 0.02f)
        {
            Say(HasPower ? "Battery empty: wait for it to charge" : "Battery empty, and the bay has no power");
            return;
        }
        State = DroneState.Out;
        OnCable = true;
        _atLimit = false;
        Soft.Clear();
        _warned = Charge > 0.5f ? 0 : 1;
        Cable.Corners.Clear();
        // Where its picture was in the bay.
        Position = Socket + DockedPicture;
        Velocity = float2.Zero;
        FacesLeft = false;
        CedMod.Log($"launched at {Position.X:0},{Position.Y:0}, battery {Charge:P0}, cable {CableMost:0} m.");
    }

    internal float CableMost => CedDef.CableMetres * CedMod.Share(CedMod.CablePercent);

    /// <summary>In seconds, from full.</summary>
    internal float BatteryLife => (Drone?.CedDef.BatterySeconds ?? 90f) * CedMod.Share(CedMod.BatteryPercent);

    private void Fly(float dt, DroneKeys keys)
    {
        float2 socket = Socket;
        float speed = (Drone?.CedDef.Speed ?? 6f) * CedMod.Share(CedMod.SpeedPercent);
        float2 wanted = new(keys.X, keys.Y);
        if (keys.X != 0f && keys.Y != 0f)
        {
            wanted *= 0.7071f;
        }
        Velocity += (wanted * speed - Velocity) * (1f - MathF.Exp(-5f * dt));

        Thrust += ((keys.X != 0f || keys.Y != 0f ? 1f : 0f) - Thrust) * (1f - MathF.Exp(-6f * dt));
        if (Drone?.CedDef is { } engine)
        {
            Turned = (Turned + Thrust * engine.TurnsPerSecond * engine.Blades * dt) % 1f;
        }

        float roof = GameManager.SurfacePosition - 0.6f;
        // The vessel may have moved over it.
        Position = Hulls.PushedOut(Position);
        float2 to = Position + Velocity * dt;
        if (Position.Y > roof)
        {
            // The bay can be above the waterline: drop into the sea first.
            to.Y = MathF.Max(roof, Position.Y - 6f * dt);
        }
        else
        {
            to.Y = MathF.Min(to.Y, roof);
        }
        float2 before = Position;
        float2 landed = Hulls.Move(before, to);
        if (OnCable)
        {
            landed = HoldByCable(socket, before, landed, dt);
        }
        if (dt > 0f)
        {
            // Rock, hulls and cable stop the drone: it must not keep pushing.
            Velocity = (landed - before) / dt;
        }
        Position = landed;
        if (MathF.Abs(keys.X) > 0f)
        {
            FacesLeft = keys.X < 0f;
        }
    }

    private float2 HoldByCable(float2 socket, float2 before, float2 landed, float dt)
    {
        Cable.Follow(socket, before, landed);
        float most = CableMost;
        float length = Cable.Length(socket, landed);
        bool taut = length > most;
        if (taut != _atLimit)
        {
            _atLimit = taut;
            if (taut)
            {
                Say("End of the cable");
                CedMod.Log($"end of the cable: {length:0} m of {most:0}.");
            }
        }
        if (!taut)
        {
            return landed;
        }
        if (length > most + SNAP_METRES)
        {
            Detach("the cable was pulled off");
            return landed;
        }
        float2 last = Cable.LastPoint(socket);
        float end = Cable.Distance(last, landed);
        float free = MathF.Max(0f, most - Cable.FixedLength(socket));
        // The line from the last corner is clear, so the drone can slide back along it.
        float hold = MathF.Max(free, end - 15f * dt);
        return end > 0.01f ? last + (landed - last) * (hold / end) : landed;
    }

    private void Detach(string why)
    {
        LetGoOfCable();
        Say("Cable detached");
        CedMod.Log($"cable detached ({why}), {Soft.Out:0} m to reel in, at {Position.X:0},{Position.Y:0}, battery {Charge:P0}, {Cable.Distance(Position, Socket):0} m from the bay.");
    }

    /// <summary>Near the bay, with nothing in between.</summary>
    internal bool CanDock => State == DroneState.Out && !IsDisabledByDamage
        && Cable.Distance(Position, Socket) <= DOCK_REACH && Cable.IsClear(Socket, Position) && Hulls.VesselIsClear(Socket, Position);

    private void TryDock()
    {
        if (CanDock)
        {
            Dock("docked by the player");
            return;
        }
        float away = Cable.Distance(Position, Socket);
        Say(IsDisabledByDamage ? "The bay is broken: repair it"
            : away > DOCK_REACH ? $"Too far from the bay: {MathF.Ceiling(away):0} m, {DOCK_REACH:0} needed" : "Something is between the drone and the bay");
        CedMod.Log($"not docked: {Notice}.");
    }

    private void Recharge(float dt)
    {
        if (HasPower)
        {
            Drone?.Charge?.Add(ItemCharge.KwhFor(CHARGE_KW, dt));
        }
    }

    private void Mend(float dt)
    {
        if (!HasPower || Drone is null || Hull >= 1f)
        {
            return;
        }
        Hull += dt / MENDS_IN;
        if (Hull >= 1f)
        {
            CedMod.Log("the bay has mended the drone.");
        }
    }

    private void UseBattery(float dt)
    {
        if (OnCable && HasPower)
        {
            Recharge(dt);
            _warned = Charge > 0.5f ? 0 : _warned;
            _cut = false;
            return;
        }
        if (OnCable && !_cut)
        {
            _cut = true;
            CedMod.Log($"on the cable without power ({PowerTrouble}): the drone uses its battery, {Charge:P0}.");
        }
        Charge = MathF.Max(0f, Charge - dt / BatteryLife);
        int level = Charge <= 0.2f ? 2 : Charge <= 0.5f ? 1 : 0;
        if (level > _warned)
        {
            _warned = level;
            Say(level == 2 ? "Battery almost empty" : "Battery at half: time to turn back");
            CedMod.Log($"battery {Charge:P0}, {Cable.Distance(Position, Socket):0} m from the bay.");
        }
        if (Charge <= 0f)
        {
            GoDark();
        }
    }

    private void GoDark()
    {
        State = DroneState.Dead;
        LetGoOfCable();
        Thrust = 0f;
        Predators.Forget(this);
    }

    /// <summary>When it was last bitten, and until when it is drawn red.</summary>
    internal double BittenAt = -100.0, FlashUntil;

    /// <summary>When the predators look for its drone again.</summary>
    internal double LookedForAt;

    /// <summary>A bite takes a part of the hull, and pushes. With no hull left the drone goes dark, and can still be fetched.</summary>
    internal void IsBitten(Creature by, float2 from, float loss)
    {
        if (State != DroneState.Out)
        {
            return;
        }
        BittenAt = GameTime.ElapsedTime;
        FlashUntil = GameTime.UnscaledElapsedTime + 0.25;
        Hull -= loss;
        float2 push = Position - from;
        Velocity += push.LengthSquared() > 0.01f ? push / push.Length() * 5f : float2.Zero;
        Say($"{by.DisplayName} bites: hull -{loss * 100f:0}%");
        CedMod.Log($"{by.DisplayName} bites the drone: hull {Hull:P0}, battery {Charge:P0}.");
        if (Hull <= 0.001f)
        {
            Hull = 0f;
            GoDark();
        }
    }

    /// <summary>
    /// Without power it is a thing like any other: it leaves the bay for good, sinks, and lies there until a sailor picks
    /// it up and docks it. The game moves it, draws it and saves it.
    /// </summary>
    private void Sink()
    {
        if (Drone is not { } drone)
        {
            Reset();
            return;
        }
        float2 at = Position, moving = Velocity;
        string what = Hull <= 0f ? "wrecked" : "battery empty";
        DropFromStorage(drone);
        // The game puts what leaves a store beside it, throws it up a little, and shows it flying there.
        drone.SetAndCacheWorldPosition(at);
        drone.SetCurrentParent();
        drone.AllowAutomaticStow = false;
        drone.Arrival.Active = false;
        if (drone.Rigidbody is { } body)
        {
            body.Velocity = moving * 0.4f;
        }
        Reset();
        Sinking = drone;
        SinkingUntil = GameTime.UnscaledElapsedTime + 6.0;
        Say("He is sinking: send a sailor to pick him up");
        CedMod.Log($"{drone.DisplayName} sinks ({what}) from {at.X:0},{at.Y:0}. A sailor can pick it up and dock it.");
    }

    /// <summary>The camera stays on it for a few seconds, to see where it goes.</summary>
    internal CedDrone? Sinking;
    internal double SinkingUntil;

    private void Lose(string why)
    {
        CedMod.Log($"drone lost: {why}.");
        Say("The drone is lost: make another");
        if (Drone is { } drone)
        {
            StoredItems.Remove(drone);
            drone.OnDestroy();
        }
        Reset();
    }

    /// <summary>Nothing is out any more.</summary>
    private void Reset()
    {
        State = DroneState.Docked;
        if (OnCable)
        {
            // Docked on its cable: there is nothing left to reel in.
            Soft.Clear();
        }
        OnCable = true;
        Cable.Corners.Clear();
        Velocity = float2.Zero;
        Thrust = 0f;
        Sonar.Silence();
        Predators.Forget(this);
    }

    private void Dock(string why)
    {
        Reset();
        CedMod.Log($"in the bay: {why}. Battery {Charge:P0}.");
    }

    public override bool CanTakeItem(Item item) => item is CedDrone && base.CanTakeItem(item);

    public override InteractionResult OnInteraction(InteractionObject interaction, bool doInteraction = false)
    {
        if (interaction.Interaction == Interaction.TakeItem)
        {
            // The menu asks for this row twice: once plain (-1) and once for each place. Only the place answers.
            if (Drone is null || State != DroneState.Docked || interaction.InteractionChoice != 0)
            {
                return InteractionResult.Hide;
            }
            if (CursorManager.Instance.SelectedHuman is not { } human)
            {
                return InteractionResult.Disabled(DisabledReasonKind.NoCrewSelected);
            }
            if (doInteraction)
            {
                InteractTask.Create(this, human, TakeDrone);
            }
            return InteractionResult.Enabled;
        }
        return base.OnInteraction(interaction, doInteraction);
    }

    /// <summary>In the hand, not worn as the game does with a scooter: benches take what is in a hand.</summary>
    private static readonly Action<Structure, Human> TakeDrone = (structure, human) =>
    {
        if (structure is CedBay { State: DroneState.Docked, Drone: { } drone } bay)
        {
            bay.DropFromStorage(drone);
            human.HoldOrDrop(drone);
            CedMod.Log($"{human.DisplayName} took {drone.DisplayName} from the bay.");
        }
    };

    public override bool SetInStorage(Item item)
    {
        bool had = Drone is not null;
        bool stored = base.SetInStorage(item);
        if (stored && !had && Drone is { } drone)
        {
            CedMod.Log($"{drone.DisplayName} is docked, battery {Charge:P0}.");
        }
        return stored;
    }

    private static long WidthOfZone => TerrainManager.Instance is { WorldArray: not null } terrain ? terrain.WorldWidth : 0;

    /// <summary>
    /// A mod cannot add a kind of save data, so the bay uses one of the game that holds a list of numbers. Without the
    /// mod the game skips the bay, and its data with it.
    /// </summary>
    public override ThingData SerializeSave(bool onlyMakeDataObject = false)
    {
        DoorControlData data = new();
        if (!onlyMakeDataObject)
        {
            ThingData saved = data;
            InitialiseSaveData(ref saved);
            data.DoorIds = Saved();
        }
        return data;
    }

    public override void DeserializeSave(ThingData saveData)
    {
        base.DeserializeSave(saveData);
        // Only for a saved game: a vessel copied from a design has its drone in the bay.
        if (saveData is DoorControlData { DoorIds: { Count: > 0 } numbers } && (Parent?.SetReferenceId ?? false))
        {
            Restore(numbers);
        }
    }

    private const long SAVE_KIND = 0xCED1;
    private const int BEFORE_CORNERS = 8;

    /// <summary>Written since 0.9, when the bay got its own power. Until 0.5 the charge was here, in thousandths at most.</summary>
    private const long HAS_SWITCH = 0xCED9;

    private static long Hundredths(float metres) => (long)MathF.Round(metres * 100f);

    private List<long> Saved()
    {
        List<long> numbers =
        [
            SAVE_KIND, (long)State, OnCable ? 1 : 0, HAS_SWITCH, _savedWidth >= 0 ? _savedWidth : WidthOfZone,
            Hundredths(Position.X), Hundredths(Position.Y), FacesLeft ? 1 : 0
        ];
        foreach (float2 corner in Cable.Corners)
        {
            numbers.Add(Hundredths(corner.X));
            numbers.Add(Hundredths(corner.Y));
        }
        return numbers;
    }

    private void Restore(List<long> numbers)
    {
        if (numbers.Count < BEFORE_CORNERS || numbers[0] != SAVE_KIND || numbers[1] is < 0 or > (long)DroneState.Dead)
        {
            CedMod.Log("the saved drone cannot be read: it is in its bay.");
            return;
        }
        State = (DroneState)numbers[1];
        OnCable = numbers[2] != 0;
        if (numbers[3] != HAS_SWITCH)
        {
            // Saved when the bay had nothing to switch on.
            IsOn = true;
            CedMod.Log("this bay is from before 0.9: it is on, and needs a cable in the hull above it.");
        }
        _savedWidth = numbers[4];
        Position = new float2(numbers[5] / 100f, numbers[6] / 100f);
        FacesLeft = numbers[7] != 0;
        Velocity = float2.Zero;
        _warned = 0;
        Cable.Corners.Clear();
        for (int i = BEFORE_CORNERS; i + 1 < numbers.Count; i += 2)
        {
            Cable.Corners.Add(new float2(numbers[i] / 100f, numbers[i + 1] / 100f));
        }
        CedMod.Log($"from the save: {State} at {Position.X:0},{Position.Y:0}, cable {(OnCable ? "on" : "off")}.");
    }

    internal void Say(string notice)
    {
        Notice = notice;
        NoticeUntil = GameTime.UnscaledElapsedTime + 4.0;
    }

    public override void DrawTooltip()
    {
        base.DrawTooltip();
        ValueWidgets.Row("Drone", Drone is { } drone ? $"{drone.DisplayName}, {ShortState.ToLowerInvariant()}" : ShortState);
        ValueWidgets.Row("Cable", $"{CableMost:0} m");
        ValueWidgets.Row("Drone battery", $"{Charge * 100f:0}%");
        ValueWidgets.Row("Drone hull", $"{Hull * 100f:0}%");
        if (ConnectedCableNetworks.Count == 0)
        {
            ValueWidgets.Row("Power", "Not wired: bring a cable to the hull above");
        }
        if (Console is null)
        {
            ValueWidgets.Row("Console", "None: build a C.E.D. Console aboard");
        }
    }

    public override void OnDestroy()
    {
        Fleet.Leave(this);
        Predators.Forget(this);
        base.OnDestroy();
    }
}
