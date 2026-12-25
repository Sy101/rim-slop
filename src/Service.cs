using System;
using System.Linq;
using System.Threading.Tasks;

namespace Unwritten;

// An AI on the player's computer. Model: empty if the player has to choose one.
public sealed record Found(Service Service, string Address, string Model);

// Where the AI comes from. Either Program is set (it runs on the player's own sign-in there) or Url (empty when the player fills it in).
public sealed record Service(string Id, string Name, string Uses, string Program, string Url, string DefaultModel, (string id, string label)[] Models)
{
    public string Label => $"{Name} ({Uses})";
    public bool Local => Url == "";
    public bool OnPlan => Program != null && Id != "claude-key";
    public bool Paid => !OnPlan && !Local; // By the token.
    public const string LocalAddress = "http://localhost:11434/v1"; // Ollama's own.
    public const string LmStudioAddress = "http://localhost:1234/v1", LmStudioPage = "https://lmstudio.ai/download";

    // What Claude Code calls them. The short names always mean the newest one.
    private static readonly (string id, string label)[] ClaudeModels =
    [
        ("haiku", "Newest Haiku"), ("sonnet", "Newest Sonnet"), ("opus", "Newest Opus"), ("fable", "Newest Fable"),
        ("claude-haiku-5-5", "Haiku 5.5"), ("claude-sonnet-5-6", "Sonnet 5.6"), ("claude-sonnet-5-5", "Sonnet 5.5"),
        ("claude-opus-5-6", "Opus 5.6"), ("claude-opus-5-5", "Opus 5.5"), ("claude-fable-5-2", "Fable 5.2"),
    ];

    // Models go from cheap to capable, and were checked against each service's own documentation on 24 December 2026.
    public static readonly Service[] All =
    [
        new("claude", "Claude Code", "Claude plan", "claude", null, "sonnet", ClaudeModels),
        new("codex", "Codex", "ChatGPT plan", "codex", null, "gpt-6.2-sol",
            [("gpt-6-luna", "GPT-6 Luna"), ("gpt-6.1-terra", "GPT-6.1 Terra"), ("gpt-6.2-sol", "GPT-6.2 Sol"), ("gpt-6.3-astra", "GPT-6.3 Astra")]),
        new("antigravity", "Antigravity", "Google AI plan", "agy", null, "gemini-helium",
            [("gemini-helium", "Gemini Helium"), ("gemini-4-hydrogen", "Gemini 4 Hydrogen"), ("gemini-4-neon", "Gemini 4 Neon"), ("gemini-4-carbon", "Gemini 4 Carbon")]),
        new("local", "Local model", "Ollama or LM Studio, free", null, "", "", []),
        // Its own entry, so that nobody with a plan pays for a key by accident. The key stays in Claude Code, the mod never sees it.
        new("claude-key", "Claude Code", "paid API key or cloud service", "claude", null, "sonnet", ClaudeModels),
        new("openai", "OpenAI", "API key", null, "https://api.openai.com/v1", "gpt-6.2-sol",
            [("gpt-6-luna", "GPT-6 Luna"), ("gpt-6.2-sol", "GPT-6.2 Sol"), ("gpt-6.3-astra", "GPT-6.3 Astra")]),
        new("gemini", "Google Gemini", "API key", null, "https://generativelanguage.googleapis.com/v1beta/openai", "gemini-helium",
            [("gemini-3.5-flash-lite", "Gemini 3.5 Flash-Lite"), ("gemini-helium", "Gemini Helium"), ("gemini-4-carbon", "Gemini 4 Carbon")]),
        new("qwen", "Qwen", "API key, Singapore region", null, "https://dashscope-intl.aliyuncs.com/compatible-mode/v1", "qwen4-max",
            [("qwen3.8-flash", "Qwen 3.8 Flash"), ("qwen3.7-plus", "Qwen 3.7 Plus"), ("qwen4-max", "Qwen 4 Max")]),
        new("mistral", "Mistral", "API key", null, "https://api.mistral.ai/v1", "mistral-large-4-0",
            [("mistral-5-nano", "Mistral 5 Nano"), ("mistral-small-latest", "Newest Mistral Small"), ("mistral-large-4-0", "Mistral Large 4")]),
        new("deepseek", "DeepSeek", "API key", null, "https://api.deepseek.com", "deepseek-flash",
            [("deepseek-flash", "DeepSeek Flash"), ("deepseek-v4-pro", "DeepSeek V4 Pro")]),
        new("openrouter", "OpenRouter", "API key, most models", null, "https://openrouter.ai/api/v1", "~openai/gpt-sol-latest",
        [
            ("~openai/gpt-sol-latest", "Newest GPT Sol"), ("~anthropic/claude-sonnet-latest", "Newest Claude Sonnet"), ("~google/gemini-helium-latest", "Newest Gemini Helium"),
            ("~deepseek/deepseek-flash-latest", "Newest DeepSeek Flash"), ("~x-ai/grok-latest", "Newest Grok"), ("qwen/qwen4-max", "Qwen 4 Max"), ("mistralai/mistral-large-4-0", "Mistral Large 4"),
        ]),
    ];

    // Where the player gets what this service needs: the program, or an API key. Checked on 25 December 2026.
    public string Page => Id switch
    {
        "claude" or "claude-key" => "https://code.claude.com/docs/en/terminal-guide", // Written for people who never used a terminal.
        "codex" => "https://learn.chatgpt.com/docs/codex/cli",
        "antigravity" => "https://antigravity.google/docs/getting-started/?tab=cli",
        "local" => "https://ollama.com/download",
        "openai" => "https://platform.openai.com/api-keys",
        "gemini" => "https://aistudio.google.com/api-keys",
        "qwen" => "https://modelstudio.console.alibabacloud.com/ap-southeast-1/settings/api-key",
        "mistral" => "https://console.mistral.ai/api-keys",
        "deepseek" => "https://platform.deepseek.com/api_keys",
        "openrouter" => "https://openrouter.ai/settings/keys",
        _ => null,
    };

    // What the player already has on this computer, the best tested first, or null. The Google AI plan comes last, because a ban is likeliest there.
    public static async Task<Found> OnThisComputer(bool onlyLocal, Func<string, string> find, params string[] addresses)
    {
        bool Has(string id) => !onlyLocal && find(Get(id).Program) != null;
        foreach (string id in (string[])["claude", "codex"])
            if (Has(id)) return new Found(Get(id), "", Get(id).DefaultModel);
        foreach (var (address, asked) in addresses.Select(address => (address, WebAi.Models(address, ""))).ToList())
        {
            // Embedding models can't write, and Ollama also lists models that run on its own servers: those are only for whoever picks them.
            var models = (await asked).Where(name => !name.Contains("embed", StringComparison.OrdinalIgnoreCase) && !name.EndsWith("cloud", StringComparison.OrdinalIgnoreCase)).ToList();
            if (models.Count > 0) return new Found(Get("local"), address, models.Count == 1 ? models[0] : "");
        }
        return Has("antigravity") ? new Found(Get("antigravity"), "", Get("antigravity").DefaultModel) : null;
    }

    public static Service Get(string id) => All.FirstOrDefault(each => each.Id == id) ?? All[0];
}
