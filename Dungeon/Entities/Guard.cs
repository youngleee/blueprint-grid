using Dungeon.Core;

namespace Dungeon.Entities;

public enum GuardState { Idle, Alert, Calm, Distracted, Bribed, Hostile }

public sealed record GuardTraits(
    double CalmChance,
    double FoodChance,
    double CoinChance,
    double ThrowChance,
    int DistractMinTicks,
    int DistractMaxTicks,
    int MaxPatience,
    int DetectionRadius = 2,
    // How far a hostile guard sees the agent it is chasing (same as the agent's own sight).
    int ChaseSight = 3,
    // Ticks without seeing the agent after which a hostile guard gives up and walks back.
    int GiveUpTicks = 4);

// Guard posted on a chokepoint. Blocks passage unless calmed, bribed or distracted. Once its
// patience runs out it turns hostile and leaves its post to chase the agent (PLAN §5.4).
public sealed class Guard
{
    public string Id { get; }

    // Where the guard stands guard; it walks back here after giving up a chase.
    public Cell Post { get; }
    public Cell Position { get; set; }
    public GuardTraits Traits { get; }
    public GuardState State { get; set; }

    // Ticks the guard tolerates an un-handled agent within detection range before turning hostile.
    public int Patience { get; set; }

    public int DistractedRemaining { get; set; }

    // Chase memory: where the agent was last seen, and for how many ticks it has not been seen.
    public Cell? LastSeenAgent { get; set; }
    public int LostTicks { get; set; }

    public bool BlocksMovement => State is GuardState.Idle or GuardState.Alert or GuardState.Hostile;

    // States in which talk/give can still change the guard's mind.
    public bool IsPersuadable => State is GuardState.Idle or GuardState.Alert;

    // A thrown item can also draw off a guard that is already chasing.
    public bool IsDistractable => IsPersuadable || State == GuardState.Hostile;

    public bool AtPost => Position == Post;

    public Guard(string id, Cell post, GuardTraits traits)
    {
        Id = id;
        Post = post;
        Position = post;
        Traits = traits;
        State = GuardState.Idle;
        Patience = traits.MaxPatience;
    }

    public Guard Clone() => new(Id, Post, Traits)
    {
        Position = Position,
        State = State,
        Patience = Patience,
        DistractedRemaining = DistractedRemaining,
        LastSeenAgent = LastSeenAgent,
        LostTicks = LostTicks
    };

    public override string ToString() => Id;
}
