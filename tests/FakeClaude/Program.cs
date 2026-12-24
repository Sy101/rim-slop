// Stands in for Claude Code, so process handling can be tested without using anyone's plan.
// The "model" picks the behaviour.
using System.Text.Json;

string prompt = Console.In.ReadToEnd();
string Arg(string name) => args[Array.IndexOf(args, name) + 1];
switch (Arg("--model"))
{
    case "hang":
        Thread.Sleep(Timeout.Infinite);
        break;
    case "garbage":
        Console.Write("this is not JSON {");
        break;
    case "limit":
        Console.Write("""{"type":"result","is_error":true,"result":"You've hit your session limit"}""");
        return 1;
    case "crash":
        Console.Error.Write("something broke");
        return 3;
    default:
        bool safe = Arg("--tools") == "" && args.Contains("--safe-mode") && args.Contains("--strict-mcp-config") && args.Contains("--no-session-persistence");
        JsonDocument.Parse(Arg("--json-schema"));
        string comment = $"tools off: {safe}, colony: {prompt.Contains("Colonists (")}";
        Console.Write(JsonSerializer.Serialize(new { structured_output = new { schedule = Array.Empty<object>(), chronicle = "", notes = "", comment } }));
        break;
}
return 0;
