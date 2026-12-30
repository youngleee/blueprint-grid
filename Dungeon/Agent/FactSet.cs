using Dungeon.Core;
using Dungeon.Entities;

namespace Dungeon.Agent;

public sealed record EntityFact(EntitySighting Sighting, bool InSight, int? Distance, bool Adjacent, Cell? Facing = null, Cell? LureTarget = null);

// Snapshot of everything the agent knows, at one moment. This is the LLM's only view of the world.
public sealed record FactSet(
    long Tick,
    Cell Position,
    Cell? Exit,
    bool ExitInSight,
    IReadOnlyList<EntitySighting> Inventory,
    IReadOnlyList<EntityFact> Entities,
    bool GuardAdjacent,
    bool GuardPursuing,
    int FrontierCells,
    int? NearestFrontierDistance,
    string? LastOutcome)
{
    public static FactSet From(AgentContext ctx)
    {
        var pos = ctx.Position;
        var inventory = ctx.Memory.Sightings.Values
            .Where(s => s.State == "held")
            .OrderBy(s => s.Id, StringComparer.Ordinal)
            .ToList();
        // Held items have no position and are listed as inventory. A guard without one has moved
        // since it was last seen (AgentMemory); it stays in the list with its distance unknown.
        var entities = ctx.Memory.Sightings.Values
            .Where(s => s.Position is not null || s.Kind == EntityKind.Guard)
            .Select(s => s.Position is { } p
                ? new EntityFact(s, InSight: s.LastSeenTick == ctx.Tick && ctx.World.IsVisible(p),
                    Distance: pos.Chebyshev(p), Adjacent: pos.Manhattan(p) == 1)
                : new EntityFact(s, InSight: false, Distance: null, Adjacent: false))
            .Select(e => e.InSight && e.Sighting.Kind == EntityKind.Guard
                ? ObserveGuard(ctx.World, e)
                : e)
            .OrderBy(e => e.InSight ? 0 : 1).ThenBy(e => e.Distance ?? int.MaxValue).ThenBy(e => e.Sighting.Id, StringComparer.Ordinal)
            .ToList();
        var frontier = Navigation.FrontierCells(ctx).ToList();
        int? nearest = frontier.Count == 0 ? null : Navigation.PathDistance(ctx, frontier);

        // Adjacency warns of a nearby guard. Only hostile guards can catch the agent.
        // `pursued` means a hostile guard can still reach the agent; a closed door between them
        // clears it even though the guard stays hostile until it gives up.
        // Both warnings come from what is in sight now, never from the world behind the fog.
        var guardAdjacent = entities.Any(e => e.InSight && e.Adjacent && e.Sighting.State is "idle" or "alert" or "hostile");
        var pursued = entities.Any(e => e.InSight && e.Sighting.Kind == EntityKind.Guard && e.Sighting.State == "hostile");
        return new FactSet(ctx.Tick, pos, ctx.Memory.ExitPosition,
            ctx.Memory.ExitPosition is { } exit && ctx.World.IsVisible(exit),
            inventory, entities, guardAdjacent, pursued, frontier.Count, nearest, ctx.Memory.LastOutcome);
    }

    private static EntityFact ObserveGuard(DungeonWorld world, EntityFact fact)
    {
        var guard = world.GuardAt(fact.Sighting.Position!.Value)!;
        // Only suggest a visible side tile that takes the guard off the approach.
        Cell? lure = null;
        if (guard.IsPersuadable && guard.AtPost)
        {
            foreach (var tile in world.Map.Neighbours(guard.Position))
            {
                if (!world.IsVisible(tile) || !world.IsPassableForGuard(tile, guard)
                    || world.AgentPosition.Chebyshev(tile) > DungeonWorld.ThrowRange)
                    continue;
                var dx = tile.X - guard.Position.X;
                var dy = tile.Y - guard.Position.Y;
                if (dx * guard.Facing.X + dy * guard.Facing.Y != 0)
                    continue;
                lure = tile;
                break;
            }
        }
        return fact with { Facing = guard.Facing, LureTarget = lure };
    }

    public string ToText()
    {
        var lines = new List<string>
        {
            $"tick {Tick}, position {Position}, exit {(Exit is null ? "not found yet" : $"at {Exit}, distance {Position.Chebyshev(Exit.Value)}{(ExitInSight ? ", in sight" : "")}")}",
            $"inventory: {(Inventory.Count == 0 ? "empty" : string.Join(", ", Inventory.Select(Describe)))}"
        };

        var inSight = Entities.Where(e => e.InSight).ToList();
        lines.Add("in sight:" + (inSight.Count == 0 ? " nothing" : ""));
        lines.AddRange(inSight.Select(e => "  " + Describe(e)));

        var remembered = Entities.Where(e => !e.InSight).ToList();
        if (remembered.Count > 0)
        {
            lines.Add("remembered (out of sight):");
            lines.AddRange(remembered.Select(e => $"  {Describe(e)}, last seen tick {e.Sighting.LastSeenTick}"));
        }

        if (GuardAdjacent)
            lines.Add("warning: a guard is next to you. A hostile guard can catch you on its next turn");
        else if (GuardPursuing)
            lines.Add("warning: a hostile guard is pursuing you; break line of sight and shut a door between you to lose it");
        lines.Add(FrontierCells == 0
            ? "unexplored frontier: none reachable"
            : $"unexplored frontier: {FrontierCells} cells, nearest reachable at distance {NearestFrontierDistance?.ToString() ?? "?"}");
        lines.Add($"last action: {(LastOutcome ?? "none")}");
        return string.Join('\n', lines);
    }

    private static string Describe(EntitySighting s) =>
        s.Opens is null ? $"{s.Id} ({s.Subtype})" : $"{s.Id} ({s.Subtype}, opens {s.Opens})";

    private static string Describe(EntityFact e)
    {
        var s = e.Sighting;
        if (s.Position is null)
            return $"{s.Id} guard, {s.State} when last seen, has moved: position unknown";
        var what = s.Kind switch
        {
            EntityKind.Guard => $"{s.Id} guard at {s.Position}, {s.State}" +
                (e.Facing is { } facing ? $", facing {facing}" : "") +
                (e.LureTarget is { } tile ? $", side tile {tile}" : ""),
            EntityKind.Door => $"{s.Id} {s.Subtype} door at {s.Position}, {s.State}",
            _ => $"{s.Id} {s.Subtype}{(s.Opens is null ? "" : $" (opens {s.Opens})")} on floor at {s.Position}"
        };
        return $"{what}, distance {e.Distance}{(e.Adjacent ? ", adjacent" : "")}";
    }
}
