using Dungeon.Core;
using Dungeon.Agent;
using Dungeon.Entities;

namespace Dungeon.Tests;

public class GuardTests
{
    private static readonly DungeonMap Map = TestMaps.Corridor;

    // Guard at (4,1); detection radius 2 → agent becomes visible to it at x >= 2.
    private static Guard NewGuard(GuardTraits traits) => new("guard_1", new Cell(4, 1), traits);

    private static DungeonWorld WorldWith(GuardTraits traits, params Item[] items) =>
        TestMaps.World(Map, guards: [NewGuard(traits)], items: items);

    private static Guard G(DungeonWorld w) => w.Guards.Single();

    [Fact]
    public void Guard_is_idle_while_agent_is_out_of_detection_range()
    {
        var world = WorldWith(TestMaps.Traits());
        world.Wait();
        Assert.Equal(GuardState.Idle, G(world).State);
    }

    [Fact]
    public void Guard_becomes_alert_when_agent_enters_detection_range()
    {
        var world = WorldWith(TestMaps.Traits());
        world.Move(Direction.E);
        Assert.Equal(GuardState.Alert, G(world).State);
    }

    [Fact]
    public void Alert_guard_blocks_movement()
    {
        var world = WorldWith(TestMaps.Traits(patience: 10));
        world.Move(Direction.E);
        world.Move(Direction.E);
        var result = world.Move(Direction.E);
        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Contains("guard_1", result.Message);
    }

    [Fact]
    public void Ignored_alert_guard_turns_hostile_and_then_catches_on_its_turn()
    {
        var world = WorldWith(TestMaps.Traits(patience: 3));
        world.Move(Direction.E); // alert, patience 3
        world.Wait();            // 2
        world.Wait();            // 1
        Assert.Equal(EpisodeStatus.Running, world.Status);
        world.Wait();            // 0 → hostile; chasing, not caught yet
        Assert.Equal(GuardState.Hostile, G(world).State);
        Assert.Equal(EpisodeStatus.Running, world.Status);
        world.Wait();            // chase step
        Assert.Equal(EpisodeStatus.Running, world.Status);
        world.Wait();            // the catch is the guard's own turn
        Assert.Equal(EpisodeStatus.Failed, world.Status);
        Assert.Contains("guard_1", world.FailureReason);
    }

    [Fact]
    public void Retreating_out_of_range_resets_alert_guard()
    {
        var world = WorldWith(TestMaps.Traits(patience: 3));
        world.Move(Direction.E);
        world.Wait();
        world.Move(Direction.W);
        Assert.Equal(GuardState.Idle, G(world).State);
        Assert.Equal(3, G(world).Patience);
    }

    [Theory]
    [InlineData(1.0, GuardState.Calm)]
    [InlineData(0.0, GuardState.Alert)]
    public void Talk_calms_guard_with_calm_chance(double chance, GuardState expected)
    {
        var world = WorldWith(TestMaps.Traits(calm: chance, patience: 5));
        world.Move(Direction.E);
        world.Move(Direction.E);
        world.Talk("guard_1");
        Assert.Equal(expected, G(world).State);
    }

    [Fact]
    public void Calm_guard_lets_agent_pass_to_exit()
    {
        var world = WorldWith(TestMaps.Traits(calm: 1.0, patience: 5));
        world.Move(Direction.E);
        world.Move(Direction.E);
        world.Talk("guard_1");
        for (var i = 0; i < 6; i++)
            Assert.Equal(ActionStatus.Success, world.Move(Direction.E).Status);
        Assert.Equal(EpisodeStatus.Succeeded, world.Status);
    }

    [Fact]
    public void Talk_out_of_range_is_invalid_and_free()
    {
        var world = WorldWith(TestMaps.Traits(calm: 1.0));
        Assert.Equal(ActionStatus.Invalid, world.Talk("guard_1").Status);
        Assert.Equal(0, world.Tick);
    }

    [Fact]
    public void Give_food_distracts_for_configured_ticks_then_guard_realerts()
    {
        var world = WorldWith(TestMaps.Traits(food: 1.0, distractTicks: 3, patience: 5),
            new Item("food_1", ItemType.Food, new Cell(3, 1)));
        world.Move(Direction.E);
        world.Move(Direction.E);
        world.PickUp();
        Assert.Equal(ActionStatus.Success, world.Give("food_1", "guard_1").Status);
        Assert.Empty(world.Items);

        // EndTick of the give action already consumed one distracted tick.
        Assert.Equal(GuardState.Distracted, G(world).State);
        world.Wait();
        Assert.Equal(GuardState.Distracted, G(world).State);
        world.Wait();
        Assert.Equal(GuardState.Alert, G(world).State);
    }

    [Fact]
    public void Distracted_guard_does_not_block()
    {
        var world = WorldWith(TestMaps.Traits(food: 1.0, distractTicks: 6, patience: 5),
            new Item("food_1", ItemType.Food, new Cell(3, 1)));
        world.Move(Direction.E);
        world.Move(Direction.E);
        world.PickUp();
        world.Give("food_1", "guard_1");
        Assert.Equal(ActionStatus.Success, world.Move(Direction.E).Status);
        Assert.Equal(new Cell(4, 1), world.AgentPosition);
    }

    [Fact]
    public void Refused_food_is_kept()
    {
        var world = WorldWith(TestMaps.Traits(food: 0.0, patience: 5),
            new Item("food_1", ItemType.Food, new Cell(3, 1)));
        world.Move(Direction.E);
        world.Move(Direction.E);
        world.PickUp();
        Assert.Equal(ActionStatus.Failed, world.Give("food_1", "guard_1").Status);
        Assert.Single(world.Inventory);
    }

    [Fact]
    public void Coin_bribes_guard_permanently()
    {
        var world = WorldWith(TestMaps.Traits(coin: 1.0, patience: 5),
            new Item("coin_1", ItemType.Coin, new Cell(3, 1)));
        world.Move(Direction.E);
        world.Move(Direction.E);
        world.PickUp();
        world.Give("coin_1", "guard_1");
        for (var i = 0; i < 20; i++)
            world.Wait();
        Assert.Equal(GuardState.Bribed, G(world).State);
    }

    [Fact]
    public void Give_requires_adjacency()
    {
        var world = WorldWith(TestMaps.Traits(food: 1.0, patience: 5),
            TestMaps.AtStart(Map, "food_1", ItemType.Food));
        world.PickUp();
        world.Move(Direction.E);
        Assert.Equal(ActionStatus.Invalid, world.Give("food_1", "guard_1").Status);
    }

    [Fact]
    public void Guard_sees_only_its_forward_cone()
    {
        var map = TestMaps.Parse("########", "#......#", "#S....X#", "#......#", "########");
        var guard = new Guard("guard_1", new Cell(4, 2), TestMaps.Traits());
        var world = TestMaps.World(map, guards: [guard]);
        var g = G(world);
        Assert.True(world.GuardSees(g, new Cell(2, 1)));
        Assert.False(world.GuardSees(g, new Cell(3, 1)));
        Assert.False(world.GuardSees(g, new Cell(5, 2)));
        Assert.False(world.GuardSees(g, new Cell(1, 2)));
    }

    [Fact]
    public void Hearing_reaches_four_tiles_but_requires_a_walkable_route()
    {
        var guard = new Guard("guard_1", new Cell(8, 1), TestMaps.Traits(toss: 1));
        foreach (var (target, closed, expected) in new[]
        {
            (new Cell(4, 1), false, ActionStatus.Success),
            (new Cell(3, 1), false, ActionStatus.Failed),
            (new Cell(4, 1), true, ActionStatus.Failed)
        })
        {
            var door = new Door("door_1", new Cell(6, 1), DoorKind.Jammed, 0, 1, isOpen: !closed);
            var world = TestMaps.World(Map, doors: [door], guards: [guard],
                items: [TestMaps.AtStart(Map, "food_1", ItemType.Food)]);
            world.PickUp();
            Assert.Equal(expected, world.Throw("food_1", target).Status);
            Assert.Equal(expected == ActionStatus.Success ? new Cell(7, 1) : guard.Post, G(world).Position);
        }
    }

    [Fact]
    public void Throw_to_guard_is_invalid_without_spending_food_or_a_turn()
    {
        var world = WorldWith(TestMaps.Traits(toss: 1), TestMaps.AtStart(Map, "food_1", ItemType.Food));
        world.PickUp();
        Assert.Equal(ActionStatus.Invalid, world.Throw("food_1", G(world).Position).Status);
        Assert.Equal(1, world.Tick);
        Assert.NotNull(world.HeldItem("food_1"));
    }

    [Fact]
    public void Guard_hears_food_behind_it_and_vacates_the_corridor()
    {
        var map = TestMaps.Parse("########", "####.###", "#..S..X#", "########");
        var guard = new Guard("guard_1", new Cell(4, 2), TestMaps.Traits(toss: 1, distractTicks: 3));
        var world = TestMaps.World(map, guards: [guard], items: [TestMaps.AtStart(map, "food_1", ItemType.Food)]);
        world.PickUp();
        var target = new Cell(4, 1);
        Assert.False(world.GuardSees(G(world), target));
        Assert.Equal(ActionStatus.Success, world.Throw("food_1", target).Status);
        Assert.Equal(GuardState.Investigating, G(world).State);
        Assert.Equal(target, G(world).Position);
        Assert.False(world.IsPassable(target));
        world.Move(Direction.E);
        world.Move(Direction.E);
        Assert.Equal(GuardState.Investigating, G(world).State);
        world.Wait();
        world.Wait();
        Assert.Equal(guard.Post, G(world).Position);
        Assert.Equal(GuardState.Idle, G(world).State);
    }

    [Fact]
    public void Investigation_stops_when_agent_enters_the_cone()
    {
        var map = TestMaps.Parse("########", "#......#", "#......#", "#..S..X#", "########");
        var guard = new Guard("guard_1", new Cell(4, 3), TestMaps.Traits(toss: 1));
        var world = TestMaps.World(map, guards: [guard], items: [TestMaps.AtStart(map, "food_1", ItemType.Food)]);
        world.PickUp();
        world.Throw("food_1", new Cell(4, 2));
        world.Move(Direction.N);
        world.Move(Direction.N);
        Assert.Equal(GuardState.Investigating, G(world).State);
        world.Move(Direction.E);
        Assert.Equal(GuardState.Hostile, G(world).State);
        Assert.Equal(world.AgentPosition, G(world).LastSeenAgent);
        Assert.Null(G(world).InvestigationTarget);
    }

    [Fact]
    public void Throw_with_zero_chance_does_not_distract()
    {
        var world = WorldWith(TestMaps.Traits(toss: 0.0, patience: 5),
            new Item("food_1", ItemType.Food, new Cell(2, 1)));
        world.Move(Direction.E);
        world.PickUp();
        Assert.Equal(ActionStatus.Failed, world.Throw("food_1", new Cell(3, 1)).Status);
        Assert.Equal(GuardState.Alert, G(world).State);
    }

    [Fact]
    public void Bribed_guard_cannot_be_persuaded_again()
    {
        var world = WorldWith(TestMaps.Traits(calm: 1.0, coin: 1.0, patience: 5),
            new Item("coin_1", ItemType.Coin, new Cell(3, 1)));
        world.Move(Direction.E);
        world.Move(Direction.E);
        world.PickUp();
        world.Give("coin_1", "guard_1");
        Assert.Equal(ActionStatus.Failed, world.Talk("guard_1").Status);
        Assert.Equal(GuardState.Bribed, G(world).State);
    }
}

public class PursuitTests
{
    private static readonly DungeonMap Map = TestMaps.Corridor;
    private static Guard G(DungeonWorld w) => w.Guards.Single();

    private static DungeonWorld Chase(int patience = 3, int giveUp = 4, int toss = 0, params Item[] items) =>
        TestMaps.World(Map,
            guards: [new Guard("guard_1", new Cell(4, 1), TestMaps.Traits(patience: patience, toss: toss) with { GiveUpTicks = giveUp })],
            items: items);

    [Fact]
    public void Hostile_guard_does_not_catch_on_the_turn_it_turns_hostile()
    {
        var world = Chase(patience: 1);
        world.Move(Direction.E);
        Assert.Equal(GuardState.Alert, G(world).State);
        world.Wait();
        Assert.Equal(GuardState.Hostile, G(world).State);
        Assert.Equal(EpisodeStatus.Running, world.Status);
    }

    [Fact]
    public void Hostile_guard_steps_one_cell_per_turn_and_catches_on_a_separate_turn()
    {
        var world = Chase(patience: 1);
        world.Move(Direction.E);
        world.Wait(); // hostile at (4,1)
        var before = G(world).Position;
        world.Wait(); // step west to (3,1); not adjacent yet
        Assert.Equal(new Cell(before.X - 1, before.Y), G(world).Position);
        Assert.Equal(EpisodeStatus.Running, world.Status);
        world.Wait(); // now next to the agent: catching is its whole turn
        Assert.Equal(EpisodeStatus.Failed, world.Status);
        Assert.Equal("caught by guard_1", world.FailureReason);
    }

    [Fact]
    public void Moving_away_from_a_hostile_guard_can_save_the_agent()
    {
        var world = Chase(patience: 1);
        world.Move(Direction.E);
        world.Wait(); // hostile
        world.Move(Direction.W); // back to start; guard steps to (3,1)
        Assert.Equal(EpisodeStatus.Running, world.Status);
        Assert.Equal(new Cell(3, 1), G(world).Position);
    }

    [Fact]
    public void Visible_agent_cannot_distract_a_hostile_guard()
    {
        var world = Chase(patience: 1, toss: 1,
            items: [new Item("food_1", ItemType.Food, new Cell(1, 1))]);
        world.PickUp();
        world.Move(Direction.E);
        world.Wait(); // hostile
        var result = world.Throw("food_1", new Cell(3, 1));
        Assert.Equal(ActionStatus.Failed, result.Status);
        Assert.Equal(GuardState.Hostile, G(world).State);
        Assert.Equal(new Cell(3, 1), G(world).Position);
    }

    [Fact]
    public void Guard_returns_to_its_post_after_giving_up()
    {
        var world = Chase(patience: 1, giveUp: 1);
        var guard = G(world);
        guard.Position = new Cell(6, 1); // away from its post after a chase, and it lost the agent
        guard.State = GuardState.Idle;
        world.Wait();
        Assert.Equal(new Cell(5, 1), guard.Position);
        world.Wait();
        Assert.True(guard.AtPost);
    }
}

public class CloseDoorTests
{
    private static readonly DungeonMap Map = TestMaps.Corridor;
    private static Door Jammed(Cell at) => new("door_1", at, DoorKind.Jammed, 0, 1.0);

    // Open door at (4,1), guard post (7,1). The agent can shut the door from (3,1) while the
    // guard is still on the far side.
    private static DungeonWorld PursuitAtDoor(int giveUp = 4) => TestMaps.World(Map,
        doors: [new Door("door_1", new Cell(4, 1), DoorKind.Jammed, 0, 1.0, isOpen: true)],
        guards: [new Guard("guard_1", new Cell(8, 1), TestMaps.Traits(patience: 1) with { GiveUpTicks = giveUp })]);

    [Fact]
    public void Close_shuts_an_open_door_and_reopen_works()
    {
        var door = Jammed(new Cell(2, 1));
        var world = TestMaps.World(Map, doors: [door]);
        Assert.Equal(ActionStatus.Success, world.Use(null, "door_1").Status);
        Assert.True(world.Doors.Single().IsOpen);
        var closed = world.Close("door_1");
        Assert.Equal(ActionStatus.Success, closed.Status);
        Assert.False(world.Doors.Single().IsOpen);
        Assert.Equal(ActionStatus.Failed, world.Move(Direction.E).Status);
        Assert.Equal(ActionStatus.Success, world.Use(null, "door_1").Status);
        Assert.True(world.Doors.Single().IsOpen);
    }

    [Fact]
    public void Close_is_invalid_without_a_tick_when_far_or_already_shut()
    {
        var far = TestMaps.World(Map, doors: [Jammed(new Cell(4, 1))]);
        Assert.Equal(ActionStatus.Invalid, far.Close("door_1").Status);
        Assert.Equal(0, far.Tick);

        var near = TestMaps.World(Map, doors: [Jammed(new Cell(2, 1))]);
        near.Use(null, "door_1"); // open
        near.Close("door_1");     // shut
        var tick = near.Tick;
        Assert.Equal(ActionStatus.Invalid, near.Close("door_1").Status);
        Assert.Equal(tick, near.Tick);
    }

    [Fact]
    public void Guard_cannot_pass_a_door_the_agent_closes_behind_it()
    {
        var world = PursuitAtDoor();
        var guard = world.Guards.Single();
        world.Move(Direction.E); // (2,1)
        world.Move(Direction.E); // (3,1)
        guard.State = GuardState.Hostile;
        guard.Position = new Cell(6, 1); // in sight through the open door
        Assert.Equal(ActionStatus.Success, world.Close("door_1").Status);
        Assert.False(world.Doors.Single().IsOpen);
        world.Move(Direction.W); // (2,1)
        Assert.Equal(new Cell(6, 1), guard.Position);
        Assert.Equal(EpisodeStatus.Running, world.Status);
    }

    [Fact]
    public void Closed_door_blocks_guard_sight_and_pursuit_facts()
    {
        var world = PursuitAtDoor(giveUp: 2);
        var guard = world.Guards.Single();
        world.Move(Direction.E); // (2,1)
        world.Move(Direction.E); // (3,1)
        guard.State = GuardState.Hostile;
        guard.Position = new Cell(6, 1); // the agent sees the pursuer through the open door
        var ctx = new AgentContext(world);
        Assert.True(FactSet.From(ctx).GuardPursuing);
        ctx.Do(w => w.Close("door_1"));
        Assert.False(FactSet.From(ctx).GuardPursuing);
        // Out of sight does not erase what was seen: the last-known cell and state stay. The world's
        // give-up is invisible to the agent until it looks again.
        Assert.Contains("guard_1 guard at (6,1), hostile", FactSet.From(ctx).ToText());
        ctx.Do(w => w.Wait());
        Assert.Equal(GuardState.Idle, guard.State);
        Assert.Contains("guard_1 guard at (6,1), hostile", FactSet.From(ctx).ToText());
    }

    [Fact]
    public void Closed_door_is_remembered_as_closed()
    {
        var world = PursuitAtDoor();
        world.Move(Direction.E);
        world.Move(Direction.E); // (3,1), next to the open door
        var ctx = new AgentContext(world);
        ctx.Do(w => w.Close("door_1"));
        world.Move(Direction.W);
        var memory = new AgentContext(world).Memory.Get("door_1");
        Assert.NotNull(memory);
        Assert.Equal("closed", memory!.State);
    }
}
