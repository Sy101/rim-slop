// Stands in for Claude Code in the self-test. The test puts numbered files in "answers"; each call uses up the first one.
// "sleep" never answers, "garbage" prints nonsense, "crash" fails, "login" reports an error the way Claude Code does.
// Anything else is the JSON answer. Without a file the answer is an empty plan.
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

Console.OutputEncoding = new UTF8Encoding(false);
Console.InputEncoding = new UTF8Encoding(false);
string home = AppContext.BaseDirectory;
string prompt = Console.In.ReadToEnd();
var requests = Directory.CreateDirectory(Path.Combine(home, "requests"));
int number = requests.GetFiles("*.txt").Length + 1;
File.WriteAllText(Path.Combine(requests.FullName, $"{number:000}.txt"), string.Join("\n", args.Select(arg => $"[arg] {arg}")) + "\n[stdin]\n" + prompt);

// The real one checks the schema too, so a broken schema must fail here.
string schema = args[Array.IndexOf(args, "--json-schema") + 1];
JsonNode.Parse(schema);

var next = Directory.CreateDirectory(Path.Combine(home, "answers")).GetFiles().OrderBy(file => file.Name).FirstOrDefault();
string answer = next == null ? """{"plan":{"happenings":[],"rolls":[],"chronicle":"","notes":""}}""" : File.ReadAllText(next.FullName).Trim();
next?.Delete();
switch (answer)
{
    case "sleep":
        Thread.Sleep(60000);
        return 1;
    case "garbage":
        Console.WriteLine("Segmentation fault {{{ not json");
        return 0;
    case "crash":
        Console.Error.WriteLine("something broke");
        return 3;
    case "login":
        Console.WriteLine("""{"type":"result","is_error":true,"result":"Not logged in. Please run /login"}""");
        return 1;
}
Console.WriteLine(new JsonObject { ["type"] = "result", ["is_error"] = false, ["result"] = "", ["structured_output"] = JsonNode.Parse(answer) }.ToJsonString());
return 0;
