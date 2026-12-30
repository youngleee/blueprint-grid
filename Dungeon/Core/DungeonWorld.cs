using Dungeon.Entities;

namespace Dungeon.Core;

public enum EpisodeStatus { Running, Succeeded, Failed }

// Mutable episode state. Turn-based: each valid action costs exactly one tick; entities
// react after the agent's action within the same tick. Invalid actions cost no tick.
//
// Guards take their turn after the agent's (PLAN §5.4). A hostile guard either steps one cell
// towards the agent or, if it already stands next to it, spends its turn catching it — so the agent
// always gets one action between a guard arriving and being caught. Guards cannot open doors or see
// through closed ones.
public sealed class DungeonWorld
{
    public const int DefaultSightRadius = 3;
    public const int ThrowRange = 3;
    public const int HearingRadius = 4;
    public const int TalkRange = 2;

    private readonly bool[,] _known;
    private readonly List<Door> _doors;
    private readonly List<Guard> _guards;
    private readonly List<Item> _items;

    public DungeonMap Map { get; }
    public int Seed { get; }
    public int SightRadius { get; }
    public Cell AgentPosition { get; private set; }
    public long Tick { get; private set; }
    public Rng OutcomeRng { get; }
    public IReadOnlySet<Cell> Visible { get; private set; }
    public EpisodeStatus Status { get; private set; }
    public string? FailureReason { get; private set; }

    public IReadOnlyList<Door> Doors => _doors;
    public IReadOnlyList<Guard> Guards => _guards;
    public IReadOnlyList<Item> Items => _items;
    public IEnumerable<Item> Inventory => _items.Where(i => i.IsHeld);

    public bool AtExit => AgentPosition == Map.Exit;

    public static DungeonWorld Create(int seed, GeneratorOptions? options = null, int sightRadius = DefaultSightRadius) =>
        new(Scenario.Empty(Generator.Generate(seed, options)), seed, sightRadius);

    public DungeonWorld(DungeonMap map, int seed, int sightRadius = DefaultSightRadius)
        : this(Scenario.Empty(map), seed, sightRadius)
    {
    }

    public DungeonWorld(Scenario scenario, int seed, int sightRadius = DefaultSightRadius)
    {
        Map = scenario.Map;
        Seed = seed;
        SightRadius = sightRadius;
        AgentPosition = Map.Start;
        OutcomeRng = Rng.ForStream(seed, "outcome");
        _known = new bool[Map.Width, Map.Height];
        _doors = scenario.Doors.Select(d => d.Clone()).ToList();
        _guards = scenario.Guards.Select(g => g.Clone()).ToList();
        _items = scenario.Items.Select(i => i.Clone()).ToList();
        Visible = new HashSet<Cell>();
        UpdateVisibility();
    }

    private DungeonWorld(DungeonWorld other)
    {
        Map = other.Map;
        Seed = other.Seed;
        SightRadius = other.SightRadius;
        AgentPosition = other.AgentPosition;
        Tick = other.Tick;
        OutcomeRng = other.OutcomeRng.Clone();
        Status = other.Status;
        FailureReason = other.FailureReason;
        _known = (bool[,])other._known.Clone();
        _doors = other._doors.Select(d => d.Clone()).ToList();
        _guards = other._guards.Select(g => g.Clone()).ToList();
        _items = other._items.Select(i => i.Clone()).ToList();
        Visible = new HashSet<Cell>(other.Visible);
    }

    // Deep copy of all mutable state; the map is immutable and shared.
    public DungeonWorld Clone() => new(this);

    #region Queries

    public bool IsKnown(Cell c) => Map.InBounds(c) && _known[c.X, c.Y];

    public IEnumerable<Cell> KnownCells()
    {
        for (var x = 0; x < Map.Width; x++)
            for (var y = 0; y < Map.Height; y++)
                if (_known[x, y])
                    yield return new Cell(x, y);
    }

    public Door? DoorAt(Cell c) => _doors.FirstOrDefault(d => d.Position == c);

    public Guard? GuardAt(Cell c) => _guards.FirstOrDefault(g => g.Position == c);

    public bool IsOpaque(Cell c) => !Map.IsFloor(c) || DoorAt(c) is { IsOpen: false };

    public bool IsPassable(Cell c) =>
        Map.IsFloor(c) && DoorAt(c) is not { IsOpen: false } && GuardAt(c) is not { BlocksMovement: true };

    // Guards walk on floor, never through closed doors, and never onto the agent or another guard.
    public bool IsPassableForGuard(Cell c, Guard self) =>
        IsOpenForGuard(c, self) && c != AgentPosition;

    private bool IsOpenForGuard(Cell c, Guard self) =>
        Map.IsFloor(c) && DoorAt(c) is not { IsOpen: false } && !_guards.Any(g => g != self && g.Position == c);

    public bool IsVisible(Cell c) => Visible.Contains(c);

    public Item? HeldItem(string id) => _items.FirstOrDefault(i => i.Id == id && i.IsHeld);

    #endregion

    #region Primitives

    public ActionResult Move(Direction direction)
    {
        var name = $"move({direction})";
        if (Status != EpisodeStatus.Running)
            return Invalid(name, "episode is over");

        var target = AgentPosition.Step(direction);
        ActionResult result;
        if (IsPassable(target))
        {
            AgentPosition = target;
            result = new ActionResult(name, ActionStatus.Success, $"moved to {target}");
        }
        else
        {
            var reason = DoorAt(target) is { IsOpen: false } door ? $"{door} is closed"
                : GuardAt(target) is { } guard ? $"{guard} blocks the way"
                : "wall";
            result = new ActionResult(name, ActionStatus.Failed, reason);
        }
        EndTick();
        return result;
    }

    public ActionResult Wait()
    {
        if (Status != EpisodeStatus.Running)
            return Invalid("wait", "episode is over");
        EndTick();
        return new ActionResult("wait", ActionStatus.Success, "waited");
    }

    // Spends a tick observing. Traps (planned) can only be revealed this way.
    public ActionResult Look()
    {
        if (Status != EpisodeStatus.Running)
            return Invalid("look", "episode is over");
        EndTick();
        return new ActionResult("look", ActionStatus.Success, "looked around");
    }

    public ActionResult PickUp()
    {
        if (Status != EpisodeStatus.Running)
            return Invalid("pick_up", "episode is over");
        var item = _items.FirstOrDefault(i => i.Position == AgentPosition);
        if (item is null)
            return Invalid("pick_up", "nothing here");
        item.Position = null;
        EndTick();
        return new ActionResult($"pick_up", ActionStatus.Success, $"picked up {item}");
    }

    public ActionResult Talk(string guardId)
    {
        var name = $"talk({guardId})";
        if (!TryGetInteractableGuard(name, guardId, TalkRange, out var guard, out var invalid))
            return invalid;

        var hostile = guard.State == GuardState.Hostile;
        var calmed = guard.IsPersuadable && OutcomeRng.Chance(guard.Traits.CalmChance);
        if (calmed)
            guard.State = GuardState.Calm;
        EndTick();
        return calmed
            ? new ActionResult(name, ActionStatus.Success, $"{guard} calmed down")
            : new ActionResult(name, ActionStatus.Failed, hostile ? $"{guard} is hostile and does not listen" : $"{guard} is not convinced");
    }

    public ActionResult Give(string itemId, string guardId)
    {
        var name = $"give({itemId},{guardId})";
        if (!TryGetInteractableGuard(name, guardId, 1, out var guard, out var invalid))
            return invalid;
        var item = HeldItem(itemId);
        if (item is null)
            return Invalid(name, $"not holding {itemId}");

        var (accepted, newState, chance) = item.Type switch
        {
            ItemType.Food => (true, GuardState.Distracted, guard.Traits.FoodChance),
            ItemType.Coin => (true, GuardState.Bribed, guard.Traits.CoinChance),
            _ => (false, guard.State, 0.0)
        };

        var hostile = guard.State == GuardState.Hostile;
        var success = accepted && guard.IsPersuadable && OutcomeRng.Chance(chance);
        if (success)
        {
            _items.Remove(item);
            guard.State = newState;
            if (newState == GuardState.Distracted)
                guard.DistractedRemaining = RollDistraction(guard);
        }
        EndTick();
        return success
            ? new ActionResult(name, ActionStatus.Success, $"{guard} took {item} and is now {newState.ToString().ToLowerInvariant()}")
            : new ActionResult(name, ActionStatus.Failed, hostile ? $"{guard} is hostile and does not take {item}" : $"{guard} refused {item}");
    }

    public ActionResult Throw(string itemId, Cell target)
    {
        var name = $"throw({itemId},{target})";
        if (Status != EpisodeStatus.Running)
            return Invalid(name, "episode is over");
        var item = HeldItem(itemId);
        if (item is null)
            return Invalid(name, $"not holding {itemId}");
        if (!Map.IsFloor(target) || IsOpaque(target) || GuardAt(target) is not null || target == AgentPosition
            || AgentPosition.Chebyshev(target) > ThrowRange
            || !Visibility.HasLineOfSight(AgentPosition, target, IsOpaque))
            return Invalid(name, $"cannot throw to {target}");

        item.Position = target;
        var investigating = new List<Guard>();
        foreach (var guard in _guards)
        {
            if (!guard.IsDistractable || guard.Position.Chebyshev(target) > HearingRadius)
                continue;
            if (guard.State == GuardState.Hostile && GuardSees(guard, AgentPosition))
                continue;
            if (GuardStep(guard, target) is null || !OutcomeRng.Chance(guard.Traits.ThrowChance))
                continue;

            guard.State = GuardState.Investigating;
            guard.InvestigationTarget = target;
            guard.InvestigationRemaining = RollDistraction(guard);
            guard.LastSeenAgent = null;
            guard.LostTicks = 0;
            guard.Face(target);
            investigating.Add(guard);
        }
        EndTick();
        return investigating.Count > 0
            ? new ActionResult(name, ActionStatus.Success, $"investigating {target}: {string.Join(", ", investigating)}")
            : new ActionResult(name, ActionStatus.Failed, "nobody reacted");
    }

    // Use an item (or bare hands when itemId is null) on an adjacent closed door.
    public ActionResult Use(string? itemId, string targetId)
    {
        var name = $"use({itemId ?? "none"},{targetId})";
        if (Status != EpisodeStatus.Running)
            return Invalid(name, "episode is over");
        var door = _doors.FirstOrDefault(d => d.Id == targetId);
        if (door is null)
            return Invalid(name, $"no door {targetId}");
        if (door.Position.Manhattan(AgentPosition) != 1)
            return Invalid(name, AgentPosition == door.Position ? $"standing in {door}; step out first" : $"{door} is not adjacent");
        if (door.IsOpen)
            return Invalid(name, $"{door} is already open");
        Item? item = null;
        if (itemId is not null && (item = HeldItem(itemId)) is null)
            return Invalid(name, $"not holding {itemId}");

        var (opened, message) = (door.Kind, item?.Type) switch
        {
            (DoorKind.Locked, ItemType.Key) when item!.Opens == door.Id => (true, "unlocked"),
            (DoorKind.Locked, ItemType.Key) => (false, "key does not fit"),
            (DoorKind.Locked, ItemType.Lockpick) => OutcomeRng.Chance(door.PickChance)
                ? (true, "lock picked")
                : (false, "lockpick slipped"),
            (DoorKind.Locked, _) => (false, "door is locked"),
            (DoorKind.Jammed, null) => OutcomeRng.Chance(door.PushChance)
                ? (true, "pushed open")
                : (false, "door is stuck"),
            (DoorKind.Jammed, _) => (false, "item does not help, door is stuck"),
            _ => (false, "nothing happened")
        };

        if (opened)
            door.IsOpen = true;
        EndTick();
        return new ActionResult(name, opened ? ActionStatus.Success : ActionStatus.Failed, $"{door}: {message}");
    }

    // Shut an open door next to the agent. A closed door stops guards as well as the agent, and
    // opening it again works as it did the first time (key, lockpick or pushing).
    public ActionResult Close(string doorId)
    {
        var name = $"close({doorId})";
        if (Status != EpisodeStatus.Running)
            return Invalid(name, "episode is over");
        var door = _doors.FirstOrDefault(d => d.Id == doorId);
        if (door is null)
            return Invalid(name, $"no door {doorId}");
        if (door.Position.Manhattan(AgentPosition) != 1)
            return Invalid(name, AgentPosition == door.Position ? $"standing in {door}; step out first" : $"{door} is not adjacent");
        if (!door.IsOpen)
            return Invalid(name, $"{door} is already closed");
        if (GuardAt(door.Position) is { } inDoorway)
            return Invalid(name, $"{inDoorway} is standing in {door}");

        door.IsOpen = false;
        EndTick();
        return new ActionResult(name, ActionStatus.Success, $"{door}: closed");
    }

    #endregion

    private bool TryGetInteractableGuard(string name, string guardId, int range, out Guard guard, out ActionResult invalid)
    {
        guard = _guards.FirstOrDefault(g => g.Id == guardId)!;
        invalid = null!;
        if (Status != EpisodeStatus.Running)
            invalid = Invalid(name, "episode is over");
        else if (guard is null)
            invalid = Invalid(name, $"no guard {guardId}");
        else if (guard.Position.Chebyshev(AgentPosition) > range)
            invalid = Invalid(name, $"{guard} is out of range {range}");
        else if (!Visibility.HasLineOfSight(AgentPosition, guard.Position, IsOpaque))
            invalid = Invalid(name, $"{guard} is not in sight");
        return invalid is null;
    }

    private int RollDistraction(Guard guard) =>
        OutcomeRng.Next(guard.Traits.DistractMinTicks, guard.Traits.DistractMaxTicks + 1);

    private static ActionResult Invalid(string name, string message) => new(name, ActionStatus.Invalid, message);

    private void EndTick()
    {
        Tick++;
        UpdateVisibility();

        if (AtExit)
        {
            Status = EpisodeStatus.Succeeded;
            return;
        }

        foreach (var guard in _guards)
        {
            if (UpdateGuard(guard))
            {
                Status = EpisodeStatus.Failed;
                FailureReason = $"caught by {guard}";
                return;
            }
        }
    }

    // A 60° cone: the target must be ahead and within 30° of the facing vector.
    public bool GuardSees(Guard guard, Cell target)
    {
        if (!guard.BlocksMovement || target == guard.Position)
            return false;
        var radius = guard.State == GuardState.Hostile ? guard.Traits.ChaseSight : guard.Traits.DetectionRadius;
        if (guard.Position.Chebyshev(target) > radius)
            return false;
        var dx = target.X - guard.Position.X;
        var dy = target.Y - guard.Position.Y;
        var forward = guard.Facing.X * dx + guard.Facing.Y * dy;
        var sideways = guard.Facing.X * dy - guard.Facing.Y * dx;
        return forward > 0 && forward * forward >= 3 * sideways * sideways
            && Visibility.HasLineOfSight(guard.Position, target, IsOpaque);
    }

    private void StartChase(Guard guard)
    {
        guard.State = GuardState.Hostile;
        guard.InvestigationTarget = null;
        guard.InvestigationRemaining = 0;
        guard.LastSeenAgent = AgentPosition;
        guard.LostTicks = 0;
        guard.Face(AgentPosition);
    }

    private void Investigate(Guard guard)
    {
        var target = guard.InvestigationTarget!.Value;
        if (guard.Position == target)
        {
            if (--guard.InvestigationRemaining > 0)
                return;
        }
        else if (GuardStep(guard, target) is { } next && next != AgentPosition)
        {
            guard.Face(next);
            guard.Position = next;
            return;
        }

        guard.InvestigationTarget = null;
        guard.InvestigationRemaining = 0;
        guard.State = GuardState.Idle;
        guard.Patience = guard.Traits.MaxPatience;
        guard.Face(guard.AtPost ? guard.Post.Step(guard.PostFacing) : guard.Post);
    }

    // One guard's turn. Returns true if it caught the agent. Every branch does at most one thing:
    // change its mind, take one step, or catch.
    private bool UpdateGuard(Guard guard)
    {
        var inRange = GuardSees(guard, AgentPosition);

        switch (guard.State)
        {
            case GuardState.Investigating:
                if (inRange)
                    StartChase(guard);
                else
                    Investigate(guard);
                break;
            case GuardState.Distracted:
                if (--guard.DistractedRemaining <= 0)
                {
                    guard.State = GuardState.Idle;
                    if (GuardSees(guard, AgentPosition))
                        guard.State = GuardState.Alert;
                    guard.Patience = guard.Traits.MaxPatience;
                }
                break;
            case GuardState.Idle when inRange:
                guard.State = GuardState.Alert;
                guard.Patience = guard.Traits.MaxPatience;
                break;
            case GuardState.Idle when !guard.AtPost:
                // Walking back after a chase; stays put if a closed door now lies in between.
                if (GuardStep(guard, guard.Post) is { } home && home != AgentPosition)
                {
                    guard.Face(home);
                    guard.Position = home;
                    if (guard.AtPost)
                        guard.Face(guard.Post.Step(guard.PostFacing));
                }
                break;
            case GuardState.Alert when !inRange:
                guard.State = GuardState.Idle;
                guard.Patience = guard.Traits.MaxPatience;
                break;
            case GuardState.Alert:
                if (--guard.Patience <= 0)
                    StartChase(guard);
                break;
            case GuardState.Hostile:
                if (inRange)
                {
                    guard.Face(AgentPosition);
                    guard.LastSeenAgent = AgentPosition;
                    guard.LostTicks = 0;
                    // Catching is the guard's whole turn: it must already be standing next to the agent.
                    if (guard.Position.Manhattan(AgentPosition) <= 1)
                        return true;
                }
                else if (++guard.LostTicks >= guard.Traits.GiveUpTicks)
                {
                    guard.State = GuardState.Idle;
                    guard.Patience = guard.Traits.MaxPatience;
                    guard.LastSeenAgent = null;
                    guard.Face(guard.AtPost ? guard.Post.Step(guard.PostFacing) : guard.Post);
                    break;
                }
                if (guard.LastSeenAgent is { } target && GuardStep(guard, target) is { } next && next != AgentPosition)
                {
                    if (!inRange)
                        guard.Face(next);
                    guard.Position = next;
                }
                break;
        }
        return false;
    }

    // First cell of a shortest guard-walkable path to `target`, or null if there is none (or the
    // guard is already there). Breadth-first with a fixed neighbour order, so it needs no randomness.
    private Cell? GuardStep(Guard guard, Cell target)
    {
        var start = guard.Position;
        if (start == target)
            return null;
        var first = new Dictionary<Cell, Cell>();
        var queue = new Queue<Cell>();
        queue.Enqueue(start);
        first[start] = start;
        while (queue.Count > 0)
        {
            var c = queue.Dequeue();
            foreach (var d in Enum.GetValues<Direction>())
            {
                var n = c.Step(d);
                // The target may be the agent's own cell (the path leads up to it); a closed door never is.
                if (first.ContainsKey(n) || !(n == target ? IsOpenForGuard(n, guard) : IsPassableForGuard(n, guard)))
                    continue;
                var step = c == start ? n : first[c];
                if (n == target)
                    return step;
                first[n] = step;
                queue.Enqueue(n);
            }
        }
        return null;
    }

    private void UpdateVisibility()
    {
        Visible = Visibility.VisibleFrom(Map, AgentPosition, SightRadius, IsOpaque);
        foreach (var c in Visible)
            _known[c.X, c.Y] = true;
    }
}
