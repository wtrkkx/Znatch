using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;

namespace Znatch.Agents;

// One conversation with Claude on the user's own key. The chosen model does the steps; for planning it may
// consult the planner (Opus) through the advisor tool, when it decides to. Loop: page state → tool call → result.
// This file is the only one that touches the Anthropic SDK: with the assistant off it is never loaded.
public sealed class AgentLoop(string apiKey, string system, IReadOnlyList<ToolDef> tools, string model = AgentLoop.StepModel, string planner = AgentLoop.PlanModel)
{
    public const string StepModel = "claude-haiku-5-5", PlanModel = "claude-opus-5-5";
    public string Model => model;

    readonly AnthropicClient _client = new() { ApiKey = apiKey };
    readonly List<BetaMessageParam> _messages = [];

    // tokens this conversation used, for the step and token limits
    public long TokensUsed { get; private set; }

    // previous turns of a saved conversation (plain text) to continue from
    public void Seed(IEnumerable<(bool User, string Text)> turns)
    {
        foreach (var (user, text) in turns.Where(t => t.Text.Length > 0))
            _messages.Add(user ? new BetaUserMessageParam { Content = text } : new BetaAssistantMessageParam { Content = text });
    }

    // runs until the model answers without a tool call, a limit is hit or the run is stopped
    public async Task<string> Send(string userText, AgentRun run, IReadOnlyList<Picture>? pictures = null)
    {
        _messages.Add(UserMessage(userText, pictures ?? []));
        TokensUsed = 0; // the limit is per request (every step resends the conversation)
        var toolUnions = new List<BetaToolUnion>();
        foreach (var t in tools) toolUnions.Add(ToTool(t));
        if (run.AllowAdvisor && planner.Length > 0) toolUnions.Add(new BetaAdvisorTool20260301 { Model = planner, MaxUses = 3 });

        for (int step = 0; ; step++)
        {
            run.Token.ThrowIfCancellationRequested();
            if (step >= run.MaxSteps) return $"(zatrzymano: limit {run.MaxSteps} kroków)";
            if (!run.CanSpend()) return "(zatrzymano: wykorzystane kredyty API wpisane w Ustawieniach; po doładowaniu wpisz nową kwotę)";

            var resp = await _client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = model,
                MaxTokens = 8192, // thinking counts too, on the models that think
                Betas = ["advisor-tool-2026-03-01"],
                // Haiku 5.5's simple steps: no thinking, cheaper and faster. Opus 5.5 can't turn it off and Sonnet 5.5
                // rejects "disabled"; the older models think only when asked: leave it out for all of them
                Thinking = model == StepModel ? new BetaThinkingConfigDisabled() : (BetaThinkingConfigParam?)null, // null = not sent (no implicit conversion of null)
                System = system,
                Tools = toolUnions,
                Messages = _messages,
            }, run.Token);

            long input = resp.Usage.InputTokens + (resp.Usage.CacheReadInputTokens ?? 0) + (resp.Usage.CacheCreationInputTokens ?? 0);
            TokensUsed += input + resp.Usage.OutputTokens;
            run.Spend(input, resp.Usage.OutputTokens, model);
            if (resp.Usage.Iterations is { } its)
                foreach (var it in its)
                    if (it.TryPickBetaAdvisorMessageIterationUsage(out var adv))
                    {
                        TokensUsed += adv.InputTokens + adv.OutputTokens;
                        run.Spend(adv.InputTokens, adv.OutputTokens, planner);
                    }

            // nothing came back, or the model declined: say so, and keep the turns in order for the next request
            if (resp.Content.Count == 0 || resp.StopReason == "refusal")
            {
                _messages.Add(new BetaAssistantMessageParam { Content = "(brak odpowiedzi)" });
                return resp.StopReason == "refusal" ? "(model odmówił wykonania tego zadania)" : "(brak odpowiedzi)";
            }
            // the reply goes back as it came, advisor and tool blocks included (the API checks them)
            var echo = new List<BetaContentBlockParam>();
            foreach (var b in resp.Content) echo.Add(JsonSerializer.Deserialize<BetaContentBlockParam>(JsonSerializer.Serialize(b))!); // same JSON, param type
            _messages.Add(new BetaAssistantMessageParam { Content = echo });

            var text = string.Join("\n", resp.Content.Select(b => b.TryPickText(out var t) ? t.Text : null).OfType<string>()).Trim();
            if (text.Length > 0) run.Say(text);
            if (resp.StopReason == "pause_turn") continue; // the advisor is still thinking: carry on
            var uses = resp.Content.Select(b => b.TryPickToolUse(out var u) ? u : null).OfType<BetaToolUseBlock>().ToList();
            bool cut = resp.StopReason == "max_tokens";
            if (uses.Count == 0)
            {
                if (!cut) return text;
                const string note = "(odpowiedź urwana, bo za długa; napisz „dalej”, a dokończę)";
                if (text.Length == 0) return note;
                run.Say(note);
                return text + "\n" + note;
            }

            // delegations run side by side (sub-agents queue for 3 slots); everything else one after another
            async Task<ToolResult> Exec(BetaToolUseBlock u)
            {
                if (cut && u == uses[^1]) return new ToolResult("Wywołanie urwane w połowie (za długie). Zrób to w mniejszych częściach.", Error: true);
                try { return await run.Execute(u.Name, JsonSerializer.SerializeToElement(u.Input)); }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { return new ToolResult("Błąd: " + ex.Message, Error: true); }
            }
            var pending = new List<(string Id, Task<ToolResult> Task)>();
            foreach (var u in uses)
            {
                var task = Exec(u);
                if (u.Name != "delegate") await task;
                pending.Add((u.ID, task));
            }
            var results = new List<BetaContentBlockParam>();
            foreach (var (id, task) in pending) results.Add(ToResult(id, await task));
            _messages.Add(new BetaUserMessageParam { Content = results });
        }
    }

    // a reply with text, an advisor consultation and a tool call goes back as the same blocks (smoke test)
    public static bool EchoCheck()
    {
        const string json = """
            {"id":"msg_1","type":"message","role":"assistant","model":"claude-haiku-5-5","stop_reason":"tool_use","stop_sequence":null,
             "content":[{"type":"text","text":"Sprawdzę."},
                        {"type":"server_tool_use","id":"srvtoolu_1","name":"advisor","input":{}},
                        {"type":"advisor_tool_result","tool_use_id":"srvtoolu_1","content":{"type":"advisor_redacted_result","encrypted_content":"abc"}},
                        {"type":"tool_use","id":"toolu_1","name":"read_page","input":{"tab":"x"}}],
             "usage":{"input_tokens":10,"output_tokens":5}}
            """;
        var m = JsonSerializer.Deserialize<BetaMessage>(json)!;
        var echo = m.Content.Select(b => JsonSerializer.Deserialize<BetaContentBlockParam>(JsonSerializer.Serialize(b))!).ToList();
        var back = JsonSerializer.Serialize(new BetaAssistantMessageParam { Content = echo });
        return echo.Count == 4 && echo[3].TryPickToolUse(out var u) && u.ID == "toolu_1" && back.Contains("encrypted_content") && back.Contains("advisor_tool_result");
    }

    // what goes over the wire: Haiku 5.5 says thinking "disabled", the others don't mention it (smoke test)
    public static bool ThinkingCheck()
    {
        static string Body(string model) => JsonSerializer.Serialize(new MessageCreateParams
        {
            Model = model, MaxTokens = 10, Messages = [new BetaUserMessageParam { Content = "x" }],
            Thinking = model == StepModel ? new BetaThinkingConfigDisabled() : (BetaThinkingConfigParam?)null,
        });
        string haiku = Body(StepModel), opus = Body("claude-opus-5-5");
        return haiku.Contains("disabled") && !opus.Contains("thinking");
    }

    // your words, with your pictures in front of them (image blocks, base64: no upload needed)
    public static BetaUserMessageParam UserMessage(string text, IReadOnlyList<Picture> pictures)
    {
        if (pictures.Count == 0) return new BetaUserMessageParam { Content = text };
        var blocks = new List<BetaContentBlockParam>();
        foreach (var p in pictures)
            blocks.Add(new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(p.Data), MediaType = p.Mime == "image/png" ? MediaType.ImagePng : MediaType.ImageJpeg } });
        blocks.Add(new BetaTextBlockParam { Text = text });
        return new BetaUserMessageParam { Content = blocks };
    }

    // a request with a picture carries an image block (smoke test, no API call)
    public static bool PictureCheck(Picture p)
    {
        var json = JsonSerializer.Serialize(UserMessage("co to?", [p]));
        return json.Contains("\"image\"") && json.Contains("\"base64\"") && json.Contains(p.Mime) && json.Contains("co to?");
    }

    static BetaToolUnion ToTool(ToolDef t)
    {
        using var doc = JsonDocument.Parse(t.Schema);
        var props = new Dictionary<string, JsonElement>();
        if (doc.RootElement.TryGetProperty("properties", out var p))
            foreach (var x in p.EnumerateObject()) props[x.Name] = x.Value.Clone();
        var req = doc.RootElement.TryGetProperty("required", out var r) ? r.EnumerateArray().Select(x => x.GetString()!).ToList() : [];
        return new BetaTool
        {
            Name = t.Name,
            Description = t.Description,
            InputSchema = new() { Properties = props, Required = req },
        };
    }

    static BetaContentBlockParam ToResult(string id, ToolResult r)
    {
        if (r.Jpeg is not { } jpg)
            return new BetaToolResultBlockParam { ToolUseID = id, Content = r.Text, IsError = r.Error };
        return new BetaToolResultBlockParam
        {
            ToolUseID = id,
            Content = new List<Block>
            {
                new BetaTextBlockParam { Text = r.Text },
                new BetaImageBlockParam { Source = new BetaBase64ImageSource { Data = Convert.ToBase64String(jpg), MediaType = MediaType.ImageJpeg } },
            },
        };
    }
}
