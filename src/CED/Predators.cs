using Brutal.Numerics;
using HarmonyLib;
using Torpedia;

namespace CED;

/// <summary>
/// Sharks and giant squid go for a sailor in the water, never for a drone. With this one that sees it may go for it too: it
/// makes up its mind once for each meeting, by chance.
/// The ping of a sonar can be heard from farther away, also behind rock: those that are near enough come and look where it
/// came from. Only creatures that are in the sea already: nothing is ever made here. All with the swimming that the game
/// has given to each of them.
/// </summary>
internal static class Predators
{
    /// <summary>For a kind that has no range of its own for sailors, and the most for any kind, in metres.</summary>
    private const float SIGHT = 16f, SIGHT_MOST = 25f;

    /// <summary>A ping is heard this many times farther than the sonar feels.</summary>
    private const float HEARD = 1.5f;

    private const float TOO_FAR = 45f, HALF_DRONE = 0.6f;

    /// <summary>Seconds: between two looks, from seeing to charging, to lose it behind a rock, a whole chase, between two bites of anyone, between two calls.</summary>
    private const double LOOKS = 0.4, WARNING = 2.0, LOSES = 4.0, CHASE = 45.0, BETWEEN_BITES = 3.0, CALLS = 6.0, HURRY = 9.0;

    /// <summary>How fast one that has heard a ping comes to look, in metres a second, and how much of its sight a shark has behind its back.</summary>
    private const float CURIOUS = 3f, BEHIND = 0.5f;

    /// <summary>It is metal: after this many bites it is left alone for a while. In seconds, also after a chase that came to nothing.</summary>
    private const int ENOUGH = 3, AT_ONCE = 2;

    private const double FED_UP = 60.0, LOST_IT = 15.0;

    /// <summary>One that has seen the drone and does not care thinks again after this many seconds.</summary>
    private const double INDIFFERENT = 60.0;

    private sealed class Hunt(CedBay bay, double now)
    {
        internal readonly CedBay Bay = bay;
        internal readonly double ChargeAt = now + WARNING, Until = now + CHASE;
        internal double BackOffUntil, SeenAt = now;
        internal float2 LastSeen = bay.Position;
        internal int Bites;

        /// <summary>A shark that has shot past and is turning round.</summary>
        internal bool Turns;
    }

    private static readonly Dictionary<Creature, Hunt> Hunts = [];
    private static readonly Dictionary<Creature, double> Bored = [], Called = [];
    private static readonly Random Dice = new();
    private static bool _failed;

    /// <summary>Of 1.</summary>
    private static float Chance => (CedMod.HostilePercent?.Value ?? 40) / 100f;

    private static bool AreOn => !_failed && Chance > 0f;

    private static float2 PlaceOf(Creature creature) => creature.Transform.Position;

    private static bool IsGone(Creature creature) => creature is null || creature.IsDestroying || creature.IsDead;

    /// <summary>Those that would go for a sailor or a vessel, and have nothing better to do now.</summary>
    private static bool IsIdleHunter(Creature creature) => creature switch
    {
        Shark { AiSlot: >= 0 } shark => shark.SharkDef.Ai is { Strike: not null } ai && (ai.HuntSwimmer is not null || ai.HullVisit is not null || ai.School is not null)
            && shark.Brain.Prey == SharkPrey.None
            && shark.Brain.Core.Phase is SharkPhase.Cruise or SharkPhase.School or SharkPhase.Linger or SharkPhase.Guard,
        Squid { AiSlot: >= 0 } squid => squid.SquidDef.Ai.HuntSwimmer is not null && squid.Brain.Core.Phase == SquidPhase.Lurk,
        _ => false
    };

    private static float SightOf(Creature creature, float2 place)
    {
        float range = creature switch
        {
            Shark shark => shark.SharkDef.Ai.HuntSwimmer?.SenseRangeTiles ?? SIGHT,
            Squid squid => squid.SquidDef.Ai.HuntSwimmer.SenseRangeTiles,
            _ => SIGHT
        };
        range = float.IsFinite(range) ? MathF.Min(range, SIGHT_MOST) : SIGHT;
        // A squid sees all round. A shark that swims away does not see much of what is behind it.
        return creature is Shark && float2.Dot(creature.Heading.XY, place - PlaceOf(creature)) < 0f ? range * BEHIND : range;
    }

    /// <summary>What a bite takes from the hull, of 1. By how hard that creature bites a sailor.</summary>
    private static float BiteOf(Creature creature)
    {
        float hard = creature is Shark shark ? shark.SharkDef.Ai.HuntSwimmer?.BiteDamageFraction ?? 0f : 0f;
        return (hard >= 0.5f ? 0.35f : hard >= 0.25f ? 0.25f : 0.15f) * CedMod.Share(CedMod.BitePercent);
    }

    /// <summary>It is on its way to a ping.</summary>
    internal static float Hurried(Creature creature, float speed) =>
        AreOn && Called.TryGetValue(creature, out double until) && GameTime.ElapsedTime < until ? MathF.Max(speed, CURIOUS) : speed;

    /// <summary>The big ones, that ambush vessels, have no distance of their own.</summary>
    private static float Recoil(StrikeParams strike) => float.IsFinite(strike.RecoilDistanceTiles) ? MathF.Max(4f, strike.RecoilDistanceTiles)
        : MathF.Max(4f, strike.RecoilSpeedTilesPerSecond * strike.RecoilSeconds);

    private static bool Sees(Creature creature, float2 place) => SwimGrid.HasClearLine(PlaceOf(creature), place);

    /// <summary>A drone is out: does anyone see it?</summary>
    internal static void Look(CedBay bay) => Safely(() =>
    {
        double now = GameTime.ElapsedTime;
        // The clock starts again with another game.
        if (now < bay.LookedForAt && bay.LookedForAt - now <= LOOKS)
        {
            return;
        }
        bay.LookedForAt = now + LOOKS;
        Prune(now);
        foreach (Creature creature in GameManager.AllCreatures)
        {
            if (IsGone(creature) || Hunts.ContainsKey(creature) || Bored.ContainsKey(creature) || !IsIdleHunter(creature)
                || Cable.Distance(PlaceOf(creature), bay.Position) > SightOf(creature, bay.Position) || !Sees(creature, bay.Position))
            {
                continue;
            }
            bool attacks = Dice.NextSingle() < Chance;
            // A school makes up its mind together, and sends no more than two.
            int sent = 1;
            foreach (Creature other in creature is Shark { SharkDef.Ai.School: not null, ParentGroup: { } group } ? group.GroupsMembers : [])
            {
                if (IsGone(other) || ReferenceEquals(other, creature) || Hunts.ContainsKey(other) || Bored.ContainsKey(other) || !IsIdleHunter(other))
                {
                    continue;
                }
                if (attacks && sent < AT_ONCE)
                {
                    sent++;
                    Hunts[other] = new Hunt(bay, now);
                }
                else
                {
                    Bored[other] = now + INDIFFERENT;
                }
            }
            if (!attacks)
            {
                Bored[creature] = now + INDIFFERENT;
                CedMod.Log($"{creature.DisplayName} looks at the drone and does not care.");
                continue;
            }
            Hunts[creature] = new Hunt(bay, now);
            CedMod.Log($"{creature.DisplayName} has seen the drone, {Cable.Distance(PlaceOf(creature), bay.Position):0} m away.");
        }
    });

    /// <summary>A ping has left the drone.</summary>
    internal static void Hear(CedBay bay, float reach) => Safely(() =>
    {
        double now = GameTime.ElapsedTime;
        foreach (Creature creature in GameManager.AllCreatures)
        {
            if (IsGone(creature) || Hunts.ContainsKey(creature) || Bored.ContainsKey(creature)
                || !IsIdleHunter(creature) || creature is Shark shark && (shark.Brain.Guard.Assigned || shark.Brain.Core.Phase != SharkPhase.Cruise))
            {
                continue;
            }
            float far = Cable.Distance(PlaceOf(creature), bay.Position);
            // Nearer than that it is about there already.
            if (far > reach * HEARD || far < 4f)
            {
                continue;
            }
            bool known = Called.TryGetValue(creature, out double until);
            if (known && until - now > HURRY - CALLS)
            {
                continue;
            }
            Called[creature] = now + HURRY;
            creature.OrderGoto(bay.Position);
            if (known)
            {
                continue;
            }
            bay.Say("Something heard the ping");
            CedMod.Log($"{creature.DisplayName} has heard the ping, {far:0} m away, and comes to look.");
        }
    });

    private static void Prune(double now)
    {
        foreach (Creature gone in Hunts.Keys.Where(IsGone).ToList())
        {
            Hunts.Remove(gone);
        }
        foreach (Dictionary<Creature, double> list in (Dictionary<Creature, double>[])[Bored, Called])
        {
            foreach (Creature over in list.Where(pair => now > pair.Value || IsGone(pair.Key)).Select(pair => pair.Key).ToList())
            {
                list.Remove(over);
            }
        }
    }

    /// <summary>What to tell whoever flies the drone, or null.</summary>
    internal static string? Threat(CedBay bay)
    {
        string? seen = null;
        foreach ((Creature creature, Hunt hunt) in Hunts)
        {
            if (!ReferenceEquals(hunt.Bay, bay) || IsGone(creature))
            {
                continue;
            }
            if (GameTime.ElapsedTime >= hunt.ChargeAt)
            {
                return $"{creature.DisplayName} is after it";
            }
            seen = $"{creature.DisplayName} has seen it";
        }
        return seen;
    }

    /// <summary>Home, out of power or gone: nobody is after it any more. The game's own minds let go by themselves.</summary>
    internal static void Forget(CedBay bay)
    {
        foreach (Creature creature in Hunts.Where(pair => ReferenceEquals(pair.Value.Bay, bay)).Select(pair => pair.Key).ToList())
        {
            Hunts.Remove(creature);
        }
    }

    /// <summary>Why the hunt is over, or null while it goes on.</summary>
    private static string? Over(Hunt hunt, float2 self, double now)
    {
        if (!AreOn || hunt.Bay.IsDestroying || hunt.Bay.State != DroneState.Out)
        {
            return "has nothing to bite any more";
        }
        if (hunt.Bites >= ENOUGH)
        {
            return "does not like the taste of metal";
        }
        if (SwimGrid.HasClearLine(self, hunt.Bay.Position))
        {
            hunt.SeenAt = now;
            hunt.LastSeen = hunt.Bay.Position;
        }
        return now - hunt.SeenAt > LOSES ? "has lost sight of the drone"
            : now > hunt.Until || Cable.Distance(self, hunt.Bay.Position) > TOO_FAR ? "gives up" : null;
    }

    private static void End(Creature creature, Hunt hunt, double now, string why)
    {
        Hunts.Remove(creature);
        Bored[creature] = now + (hunt.Bites >= ENOUGH ? FED_UP : LOST_IT);
        CedMod.Log($"{creature.DisplayName} {why}.");
    }

    /// <summary>Near enough, and nobody has bitten the drone a moment ago.</summary>
    private static bool Bites(Creature creature, Hunt hunt, float2 self, float reach, double now)
    {
        if (now < hunt.Bay.BittenAt + BETWEEN_BITES && now >= hunt.Bay.BittenAt || Cable.Distance(self, hunt.Bay.Position) > reach + HALF_DRONE)
        {
            return false;
        }
        hunt.Bites++;
        hunt.Bay.IsBitten(creature, self, BiteOf(creature));
        return true;
    }

    /// <summary>True when the shark has been told what to do, and its own mind is not asked.</summary>
    internal static bool Drives(Shark shark, in SharkDecision decision, in SharkSense sense)
    {
        double now = sense.Now;
        if (!Hunts.TryGetValue(shark, out Hunt? hunt) || now < hunt.ChargeAt || shark.Brain.Core.Phase == SharkPhase.Breach || sense.Airborne)
        {
            return false;
        }
        switch (decision.Kind)
        {
            case SharkDecisionKind.Enrage:
                return false;
            case SharkDecisionKind.StartFlee or SharkDecisionKind.StartBreakOff or SharkDecisionKind.StartStalk or SharkDecisionKind.EngageDiver
                or SharkDecisionKind.StartEncircle or SharkDecisionKind.ReturnToPost:
                // Hurt, or it has found a sailor: that comes first.
                End(shark, hunt, now, "has something else on its mind");
                return false;
        }
        SharkAiSpec ai = shark.SharkDef.Ai;
        if (Over(hunt, sense.Self, now) is { } why)
        {
            End(shark, hunt, now, why);
            shark.Apply(new SharkDecision(SharkDecisionKind.GiveUp), in sense);
            return true;
        }
        ref SharkBrain brain = ref shark.Brain;
        brain.Core.LastHealth = sense.Health;
        if (now >= hunt.BackOffUntil)
        {
            // A shark cannot turn round while it charges. When it has shot past, it slows down, turns and comes again.
            float2 way = hunt.LastSeen - sense.Self;
            float side = shark.Heading.X >= 0f ? 1f : -1f;
            bool past = way.LengthSquared() > 1f && way.X * side < -0.25f * way.Length();
            if (past && brain.Prey == SharkPrey.None && brain.Core.Phase is SharkPhase.Charge or SharkPhase.Recoil)
            {
                brain.Core.Enter(SharkPhase.Cruise, now, 10f);
                hunt.Turns = true;
            }
            else if (!past)
            {
                hunt.Turns = false;
            }
            if (!hunt.Turns && (brain.Core.Phase != SharkPhase.Charge || brain.Prey != SharkPrey.None))
            {
                // The game's own end of what it was doing, with the hunt put aside for that moment.
                Hunts.Remove(shark);
                shark.Apply(new SharkDecision(SharkDecisionKind.GiveUp), in sense);
                Hunts[shark] = hunt;
                brain.Prey = SharkPrey.None;
                brain.Core.EndPursuit();
                brain.Core.Enter(SharkPhase.Charge, now, ai.Strike.ChargeTimeoutSeconds);
            }
            brain.Core.Point = CreatureLegs.UnderCeiling(hunt.LastSeen, ai.Waypoints.CeilingMarginTiles);
            if (Bites(shark, hunt, sense.Self, ai.Strike.ReachTiles, now))
            {
                hunt.BackOffUntil = now + ai.Strike.RecoilSeconds;
                brain.Core.Enter(SharkPhase.Recoil, now, ai.Strike.RecoilSeconds);
                brain.Core.Point = CreatureLegs.UnderCeiling(sense.Self + float2.NormalizeOrZero(shark.Heading.XY) * Recoil(ai.Strike), ai.Waypoints.CeilingMarginTiles);
            }
        }
        brain.Core.Restamp(now, true, ai.Senses);
        return true;
    }

    internal static bool Drives(Squid squid, in SquidDecision decision, in SquidSense sense)
    {
        double now = sense.Now;
        if (!Hunts.TryGetValue(squid, out Hunt? hunt) || now < hunt.ChargeAt)
        {
            return false;
        }
        ref SquidBrain brain = ref squid.Brain;
        if (brain.Core.Phase is SquidPhase.Hold or SquidPhase.HoldSwimmer
            || decision.Kind is SquidDecisionKind.StartFlee or SquidDecisionKind.StartHuntSwimmer)
        {
            End(squid, hunt, now, "has something else on its mind");
            return false;
        }
        SquidAiSpec ai = squid.SquidDef.Ai;
        if (Over(hunt, sense.Self, now) is { } why)
        {
            End(squid, hunt, now, why);
            squid.Apply(new SquidDecision(SquidDecisionKind.GiveUp), in sense);
            return true;
        }
        brain.Core.LastHealth = sense.Health;
        brain.LastThinkAt = now;
        if (now >= hunt.BackOffUntil)
        {
            if (brain.Core.Phase != SquidPhase.HuntSwimmer || brain.Core.Target is not null)
            {
                brain.Core.EndPursuit();
                brain.Vessel = null!;
                brain.Core.Enter(SquidPhase.HuntSwimmer, now, ai.HuntSwimmer.HuntSeconds);
            }
            brain.Core.Point = CreatureLegs.UnderCeiling(hunt.LastSeen, ai.Waypoints.CeilingMarginTiles);
            if (Bites(squid, hunt, sense.Self, ai.HuntSwimmer.SeizeReachTiles, now))
            {
                hunt.BackOffUntil = now + 1.2;
                float2 away = float2.NormalizeOrZero(sense.Self - hunt.LastSeen);
                brain.Core.Point = CreatureLegs.UnderCeiling(sense.Self + away * 6f, ai.Waypoints.CeilingMarginTiles);
            }
        }
        brain.Core.Restamp(now, true, ai.Senses);
        return true;
    }

    /// <summary>If the game has changed under the mod, the creatures ignore the drone as they always did.</summary>
    internal static void Failed(Exception exception)
    {
        _failed = true;
        Hunts.Clear();
        CedMod.Log($"predators: they ignore the drone until the next start: {exception}");
    }

    private static void Safely(Action action)
    {
        if (!AreOn)
        {
            return;
        }
        try
        {
            action();
        }
        catch (Exception exception)
        {
            Failed(exception);
        }
    }
}

[HarmonyPatch(typeof(Shark), nameof(Shark.Apply))]
internal static class SharkHuntsDrone
{
    private static bool Prefix(Shark __instance, ref SharkDecision decision, ref SharkSense sense)
    {
        try
        {
            return !Predators.Drives(__instance, in decision, in sense);
        }
        catch (Exception exception)
        {
            Predators.Failed(exception);
            return true;
        }
    }
}

[HarmonyPatch(typeof(Squid), nameof(Squid.Apply))]
internal static class SquidHuntsDrone
{
    private static bool Prefix(Squid __instance, ref SquidDecision decision, ref SquidSense sense)
    {
        try
        {
            return !Predators.Drives(__instance, in decision, in sense);
        }
        catch (Exception exception)
        {
            Predators.Failed(exception);
            return true;
        }
    }
}

/// <summary>A shark on its rounds does little more than a metre a second. One that comes to a ping is quicker.</summary>
[HarmonyPatch(typeof(Shark), "SpeedFor")]
internal static class SharkComesToPing
{
    private static void Postfix(Shark __instance, SharkPhase phase, ref float __result)
    {
        if (phase == SharkPhase.Cruise)
        {
            __result = Predators.Hurried(__instance, __result);
        }
    }
}

[HarmonyPatch(typeof(Squid), "SpeedFor")]
internal static class SquidComesToPing
{
    private static void Postfix(Squid __instance, SquidPhase phase, ref float __result)
    {
        if (phase == SquidPhase.Lurk)
        {
            __result = Predators.Hurried(__instance, __result);
        }
    }
}
