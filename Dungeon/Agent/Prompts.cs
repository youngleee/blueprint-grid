using System.Text;

namespace Dungeon.Agent;

// The choose_action prompt (PLAN §8.2). The system part is fixed per action set, so it only
// changes when the library grows; the user part is the current facts plus a short history.
public static class Prompts
{
    public const string ChooseActionType = "choose_action";
    public const int HistoryLength = 6;

    public static string ChooseActionSystem(ActionSpace space)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You control an agent in a grid dungeon. Goal: reach the exit cell.");
        sb.AppendLine("You only know what the agent has seen. Coordinates are (x,y); x grows east, y grows south.");
        sb.AppendLine("Guards see in a 60-degree cone facing the indicated (dx,dy) direction, within 2 cells or 3 while chasing. Throw food to a side tile to lure a guard away. Cross behind it while it investigates. A guard that sees you while investigating immediately chases you. A guard that notices you becomes alert; if it stays alert near you too long it turns hostile and chases you. It catches you (and you lose) only on its own turn while standing next to you, so you always get one action to react. Calm, bribed or distracted guards let you pass.");
        sb.AppendLine("Closed doors block movement and sight for you and for guards. You can close an open door again to shut a pursuing guard behind it; a guard that cannot see you for a few ticks gives up and walks back to its post.");
        sb.AppendLine("Outcomes of talk, give, throw, lockpicks and pushing doors are uncertain. Failed attempts cost time.");
        sb.AppendLine("Reach the exit in as few turns as possible. One decision can take multiple turns.");
        sb.AppendLine();
        sb.AppendLine("Available actions:");
        foreach (var a in space.Actions)
            sb.AppendLine($"- {a.Signature}: {a.Description}");
        sb.AppendLine();
        sb.AppendLine("Reply with one JSON object and nothing else:");
        sb.AppendLine("{\"action\": \"<name>\", \"args\": [<arguments as strings>], \"reason\": \"<one short sentence>\"}");
        sb.AppendLine("Examples: {\"action\":\"explore\",\"args\":[],\"reason\":\"nothing useful in sight\"}");
        sb.Append("{\"action\":\"give\",\"args\":[\"food_2\",\"guard_1\"],\"reason\":\"distract the guard to pass\"}");
        return sb.ToString();
    }

    // `usable` (optional): skill calls whose precondition holds now, e.g. "calm_guard(guard_1)". It is
    // the applicable-action hint of PLAN §6.1; the system prompt still lists every action.
    public static string ChooseActionUser(FactSet facts, IReadOnlyList<string> history, int? decisionsLeft,
        IReadOnlyList<string>? usable = null)
    {
        var sb = new StringBuilder();
        if (decisionsLeft.HasValue)
            sb.AppendLine($"Decisions left: {decisionsLeft}");
        sb.AppendLine();
        sb.AppendLine("Current situation:");
        sb.AppendLine(facts.ToText());
        if (usable is not null)
            sb.AppendLine($"skills usable now: {(usable.Count == 0 ? "none" : string.Join(", ", usable))}");
        if (history.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine($"Your last {Math.Min(history.Count, HistoryLength)} decisions (oldest first):");
            foreach (var h in history.TakeLast(HistoryLength))
                sb.AppendLine($"- {h}");
        }
        sb.AppendLine();
        sb.Append("Choose the next action.");
        return sb.ToString();
    }
}
