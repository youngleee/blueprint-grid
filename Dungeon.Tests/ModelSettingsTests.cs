using System.Net;
using System.Text.Json;
using Dungeon.Agent;
using Dungeon.Llm;
using Dungeon.Skills;

namespace Dungeon.Tests;

// gpt-6-luna is a reasoning model: the reasoning effort must reach every request, and both
// optional parameters must be omittable for models that reject them.
public class ModelSettingsTests
{
    private static LlmSettings From(params (string Key, string Value)[] file) =>
        LlmSettings.From(file.ToDictionary(x => x.Key, x => x.Value));

    [Fact]
    public void Defaults_are_gpt_6_luna_temperature_0_reasoning_none()
    {
        var s = From();
        Assert.Equal("gpt-6-luna", s.Model);
        Assert.Equal(0.0, s.Temperature);
        Assert.Equal("none", s.ReasoningEffort);
    }

    [Theory]
    [InlineData("default")]
    [InlineData("")]
    public void Default_or_empty_means_do_not_send(string value)
    {
        var s = From(("OPENAI_TEMPERATURE", value), ("OPENAI_REASONING_EFFORT", value));
        Assert.Null(s.Temperature);
        Assert.Null(s.ReasoningEffort);
        Assert.Contains("temperature=default reasoning=default", s.Describe());
    }

    [Fact]
    public void Explicit_values_are_used_and_environment_wins_over_the_file()
    {
        var s = LlmSettings.From(
            new Dictionary<string, string> { ["OPENAI_TEMPERATURE"] = "0.7", ["OPENAI_REASONING_EFFORT"] = "LOW", ["OPENAI_MODEL"] = "from-file" },
            key => key == "OPENAI_MODEL" ? "from-env" : null);
        Assert.Equal(0.7, s.Temperature);
        Assert.Equal("low", s.ReasoningEffort);
        Assert.Equal("from-env", s.Model);
    }

    [Fact]
    public void Unreadable_temperature_is_an_error_not_a_silent_zero()
    {
        Assert.Throws<ArgumentException>(() => From(("OPENAI_TEMPERATURE", "cold")));
    }

    [Fact]
    public void Request_body_sends_reasoning_effort_and_temperature_when_set()
    {
        using var doc = JsonDocument.Parse(OpenAiClient.BuildBody(new LlmRequest("gpt-6-luna", 0, "t", "s", "u", 300, "none")));
        Assert.Equal("none", doc.RootElement.GetProperty("reasoning").GetProperty("effort").GetString());
        Assert.Equal(0, doc.RootElement.GetProperty("temperature").GetDouble());
    }

    [Fact]
    public void Request_body_omits_parameters_that_are_not_configured()
    {
        using var doc = JsonDocument.Parse(OpenAiClient.BuildBody(new LlmRequest("m", null, "t", "s", "u")));
        Assert.False(doc.RootElement.TryGetProperty("temperature", out _));
        Assert.False(doc.RootElement.TryGetProperty("reasoning", out _));
    }

    [Theory]
    [InlineData("Unsupported parameter: 'temperature' is not supported with this model.", "OPENAI_TEMPERATURE=default")]
    [InlineData("Unsupported value: 'reasoning.effort' does not support 'none'.", "OPENAI_REASONING_EFFORT=default")]
    public async Task Rejected_parameter_error_names_the_setting_to_change(string apiMessage, string hint)
    {
        var h = new StubHandler().Enqueue(HttpStatusCode.BadRequest, $"{{\"error\":{{\"message\":\"{apiMessage}\"}}}}");
        var client = new OpenAiClient(new HttpClient(h), "sk-test", backoff: _ => TimeSpan.Zero);
        var e = await Assert.ThrowsAsync<LlmException>(() => client.CompleteAsync(new LlmRequest("m", 0, "t", "s", "u", 300, "none")));
        Assert.Contains(hint, e.Message);
        Assert.Single(h.Seen);
    }

    [Fact]
    public async Task Decisions_and_induction_both_carry_the_reasoning_effort()
    {
        var client = new ScriptedLlmClient(["{\"action\":\"wait\"}", "not a skill"]);
        var ctx = new AgentContext(TestMaps.World(TestMaps.Corridor));
        await new LlmDecider(client, "gpt-6-luna", 0, "none").DecideAsync(FactSet.From(ctx), StandardActions.Create(), [], 5);
        var target = new EntitySighting("guard_1", EntityKind.Guard, "guard", null, "alert", 0);
        await new SkillInducer(client, "gpt-6-luna", 0, SkillForm.ClosedLoop, reasoningEffort: "none")
            .InduceAsync(new InductionRequest("t", target, FactSet.From(ctx), []), StandardActions.Create(), [], 1);

        Assert.Equal(2, client.Requests.Count);
        Assert.All(client.Requests, r => Assert.Equal("none", r.ReasoningEffort));
    }
}
