using System.Globalization;

namespace Dungeon.Llm;

// Settings come from process environment first, then a local .env file (never committed).
// Temperature and ReasoningEffort are null when the parameter must not be sent at all.
public sealed record LlmSettings(string Provider, string? ApiKey, string Model, double? Temperature, string CacheDir,
    string? ReasoningEffort = null)
{
    public const string DefaultModel = "gpt-6-luna";

    // gpt-6-luna reasons at "medium" unless told otherwise. Hidden reasoning tokens are billed as
    // output and count against max_output_tokens, which would cut off our short replies.
    public const string DefaultReasoningEffort = "none";

    public static LlmSettings Load(string? envFile = null) =>
        From(envFile is not null && File.Exists(envFile) ? ParseEnvFile(File.ReadAllLines(envFile)) : new(),
            Environment.GetEnvironmentVariable);

    public static LlmSettings From(IReadOnlyDictionary<string, string> file, Func<string, string?>? env = null)
    {
        // A non-empty environment variable wins, then the file value (which may be empty); null = set nowhere.
        string? Get(string key) => env?.Invoke(key) is { Length: > 0 } v ? v : file.GetValueOrDefault(key);

        // Empty or "default" means: leave the parameter out and let the API use its own default.
        static bool Omit(string v) => v.Length == 0 || v.Equals("default", StringComparison.OrdinalIgnoreCase);

        var temp = Get("OPENAI_TEMPERATURE");
        double? temperature = temp is null ? 0.0
            : Omit(temp) ? null
            : double.TryParse(temp, NumberStyles.Float, CultureInfo.InvariantCulture, out var t) ? t
            : throw new ArgumentException($"OPENAI_TEMPERATURE must be a number or 'default', not '{temp}'");

        var effort = Get("OPENAI_REASONING_EFFORT");
        var reasoning = effort is null ? DefaultReasoningEffort : Omit(effort) ? null : effort.ToLowerInvariant();

        return new LlmSettings(
            Provider: Get("DUNGEON_LLM_PROVIDER") ?? "openai",
            ApiKey: Get("OPENAI_API_KEY"),
            Model: Get("OPENAI_MODEL") is { Length: > 0 } m ? m : DefaultModel,
            Temperature: temperature,
            CacheDir: Get("DUNGEON_LLM_CACHE") is { Length: > 0 } c ? c : "cache/llm",
            ReasoningEffort: reasoning);
    }

    // KEY=VALUE lines; '#' comment lines; for unquoted values, " #" starts an inline comment (as in
    // .env.example); optional surrounding quotes keep '#' literal.
    public static Dictionary<string, string> ParseEnvFile(IEnumerable<string> lines)
    {
        var result = new Dictionary<string, string>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            var eq = line.IndexOf('=');
            if (eq <= 0)
                continue;
            var value = line[(eq + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value.IndexOf(value[0], 1) is var close and > 0)
            {
                value = value[1..close];
            }
            else
            {
                var hash = value.IndexOf(" #", StringComparison.Ordinal);
                if (hash >= 0)
                    value = value[..hash].TrimEnd();
                if (value.StartsWith('#'))
                    value = "";
            }
            result[line[..eq].Trim()] = value;
        }
        return result;
    }

    // For logs and run.json: never includes the key itself.
    public string Describe() =>
        $"provider={Provider} model={Model} temperature={Temperature?.ToString(CultureInfo.InvariantCulture) ?? "default"} " +
        $"reasoning={ReasoningEffort ?? "default"} key={(ApiKey is null ? "missing" : "set")}";
}
