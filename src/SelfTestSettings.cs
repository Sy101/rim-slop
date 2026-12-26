#if DEBUG
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using UnityEngine.InputSystem;
using Verse;

namespace Unwritten;

public partial class SelfTest
{
    private static readonly Queue<Action> inputs = [];
    private static readonly List<(string text, Rect where)> drawn = [];

    private static void NextInput() { if (inputs.TryDequeue(out var input)) input(); }
    private static void NewDrawing() => drawn.Clear();
    private static void SeeButton(Rect rect, string label) => See("button " + label, rect);
    private static void SeeField(Rect rect, string text) => See("field " + text, rect);
    private static void See(string text, Rect rect)
    {
        if (Event.current.type == EventType.repaint) drawn.Add((text, new Rect(GUIUtility.GUIToScreenPoint(rect.position), rect.size)));
    }
    private static bool Shows(string text) => drawn.Any(each => each.text == text);

    private static IEnumerable<int> Entered()
    {
        while (inputs.Count > 0) yield return 0;
        foreach (int _ in Frames(5)) yield return 0;
    }

    private static IEnumerable<int> Click(string text)
    {
        if (!Shows(text)) { Check(false, $"\"{text}\" is there to click: {string.Join(" | ", drawn.Select(each => each.text))}"); yield break; }
        var spot = drawn.First(each => each.text == text).where.center;
        var place = new Vector2(spot.x, Screen.height - 1 - spot.y);
        inputs.Enqueue(() => InputSystem.QueueMouseMove(place));
        inputs.Enqueue(() => InputSystem.QueueMouseButton(0, true, place));
        inputs.Enqueue(() => InputSystem.QueueMouseButton(0, false, place));
        foreach (int _ in Entered()) yield return 0;
    }

    private static IEnumerable<int> Press(Key key, int times)
    {
        for (int i = 0; i < times; i++)
        {
            inputs.Enqueue(() => InputSystem.QueueKeyChange(key, true));
            inputs.Enqueue(() => InputSystem.QueueKeyChange(key, false));
        }
        foreach (int _ in Entered()) yield return 0;
    }

    private static IEnumerable<int> Type(string text)
    {
        foreach (char letter in text) inputs.Enqueue(() => InputSystem.QueueTextInput(letter));
        foreach (int _ in Entered()) yield return 0;
    }

    private static IEnumerable<int> OpenSettings(UnwrittenMod.Page page)
    {
        UnwrittenMod.Instance.page = page;
        Find.WindowStack.Add(new Dialog_ModSettings(UnwrittenMod.Instance));
        foreach (int _ in Frames(30)) yield return 0;
    }

    private static IEnumerable<int> CloseSettings()
    {
        Find.WindowStack.TryRemove(typeof(Dialog_ModSettings), false);
        foreach (int _ in Frames(5)) yield return 0;
    }

    private static IEnumerable<int> SettingsTest()
    {
        var harmony = new Harmony("Sy101.Unwritten.Input");
        var dispatch = AccessTools.TypeByName("RimWorldWaylith.Imgui.ImguiDispatch");
        harmony.Patch(AccessTools.Method(dispatch, "DispatchInput"), prefix: new HarmonyMethod(typeof(SelfTest), nameof(NextInput)));
        harmony.Patch(AccessTools.Method(dispatch, "Draw"), prefix: new HarmonyMethod(typeof(SelfTest), nameof(NewDrawing)));
        harmony.Patch(AccessTools.Method(typeof(Widgets), "ButtonTextWorker"), prefix: new HarmonyMethod(typeof(SelfTest), nameof(SeeButton)));
        harmony.Patch(AccessTools.Method(typeof(Widgets), nameof(Widgets.TextField), [typeof(Rect), typeof(string)]), prefix: new HarmonyMethod(typeof(SelfTest), nameof(SeeField)));
        foreach (int _ in RequestLimit()) yield return 0;
        foreach (int _ in ModelNames()) yield return 0;
        foreach (int _ in LateModels()) yield return 0;
        harmony.UnpatchAll(harmony.Id);
        foreach (int _ in SavingFails()) yield return 0;
        foreach (int _ in PrayButton()) yield return 0;
    }

    private static IEnumerable<int> RequestLimit()
    {
        Set.callLimit = 40;
        foreach (int _ in OpenSettings(UnwrittenMod.Page.AI)) yield return 0;
        foreach (int _ in Click("field 40")) yield return 0;
        foreach (int _ in Press(Key.Backspace, 1)) yield return 0;
        Check(Shows("field 4") && Set.callLimit == 40, $"a half-typed request limit doesn't count yet: {Set.callLimit}");
        foreach (int _ in Press(Key.Backspace, 1)) yield return 0;
        Check(Shows("field ") && Set.callLimit == 40, $"nor does an empty box: {Set.callLimit}");
        foreach (int _ in CloseSettings()) yield return 0;
        foreach (int _ in OpenSettings(UnwrittenMod.Page.AI)) yield return 0;
        Check(Shows("field 40") && Set.callLimit == 40, $"opened again, the box shows the limit that applies: {Set.callLimit}");
        ScreenshotTaker.TakeNonSteamShot("settings-limit");
        foreach (int _ in Frames(20)) yield return 0;

        foreach (int _ in Click("field 40")) yield return 0;
        foreach (int _ in Press(Key.Backspace, 2)) yield return 0;
        foreach (int _ in Type("25")) yield return 0;
        foreach (int _ in Click("field 25")) yield return 0;
        int whileTyping = Set.callLimit;
        UnwrittenMod.Instance.page = UnwrittenMod.Page.Advanced;
        foreach (int _ in Frames(5)) yield return 0;
        foreach (int _ in CloseSettings()) yield return 0;
        Check(whileTyping == 40 && Set.callLimit == 25, $"a typed limit counts once the settings are closed: {whileTyping}, then {Set.callLimit}");
        Set.callLimit = 1000;
    }

    private static IEnumerable<int> ModelNames()
    {
        foreach (string typed in (string[])["", "model(1)"])
        {
            Set.model = typed;
            foreach (int _ in OpenSettings(UnwrittenMod.Page.AI)) yield return 0;
            Check(Shows("button Newest Sonnet") && Set.Model == "sonnet", $"instead of the model name \"{typed}\" the AI page shows the one that is used: {string.Join(" | ", drawn.Select(each => each.text))}");
            ScreenshotTaker.TakeNonSteamShot("settings-model-" + (typed == "" ? "empty" : "invalid"));
            foreach (int _ in Frames(20)) yield return 0;
            foreach (int _ in CloseSettings()) yield return 0;
        }
        Set.model = "sonnet";
    }

    private static IEnumerable<int> LateModels()
    {
        int port;
        using (var any = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)) { any.Start(); port = ((System.Net.IPEndPoint)any.LocalEndpoint).Port; }
        using var server = new System.Net.HttpListener();
        server.Prefixes.Add($"http://localhost:{port}/");
        server.Start();
        string address = $"http://localhost:{port}";
        (Set.service, Set.model, Set.address) = ("local", "qwen3:8b", address);
        foreach (string meanwhile in (string[])["nothing", "closed", "another address"])
        {
            foreach (int _ in OpenSettings(UnwrittenMod.Page.AI)) yield return 0;
            var asked = server.GetContextAsync();
            foreach (int _ in Click("button qwen3:8b")) yield return 0;
            while (!asked.IsCompleted) yield return 0;
            if (meanwhile == "closed") foreach (int _ in CloseSettings()) yield return 0;
            if (meanwhile == "another address") Set.address = "http://localhost:1";
            foreach (int _ in Frames(5)) yield return 0;
            asked.Result.Response.Close(System.Text.Encoding.UTF8.GetBytes("""{"object":"list","data":[{"id":"qwen3:8b"},{"id":"gemma3:12b"}]}"""), false);
            for (var clock = Stopwatch.StartNew(); clock.Elapsed.TotalSeconds < 1;) yield return 0;
            if (meanwhile == "closed") foreach (int _ in OpenSettings(UnwrittenMod.Page.Story)) yield return 0;
            Check(Find.WindowStack.IsOpen<FloatMenu>() == (meanwhile == "nothing"), $"a late list of models only comes up where it was asked for. Meanwhile: {meanwhile}");
            Find.WindowStack.TryRemove(typeof(FloatMenu), false);
            foreach (int _ in CloseSettings()) yield return 0;
            Set.address = address;
        }
        server.Stop();
        (Set.service, Set.model, Set.address) = ("claude", "sonnet", Service.LocalAddress);
        UnwrittenMod.Instance.page = UnwrittenMod.Page.AI;
    }

    private static string settingsFile, unsaved;
    private static void SeeUnsaved()
    {
        try { unsaved = File.ReadAllText(settingsFile); }
        catch (IOException e) { unsaved = e.Message; }
    }

    private static IEnumerable<int> SavingFails()
    {
        string file = (string)AccessTools.Method(typeof(LoadedModManager), "GetSettingsFilename").Invoke(null, [UnwrittenMod.Instance.Content.FolderName, nameof(UnwrittenMod)]);
        string[] Files() => Directory.GetFiles(GenFilePaths.ConfigFolderPath, "Mod_*UnwrittenMod*");
        Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", "api_key");
        (Set.service, Set.model) = ("claude-key", "sonnet");
        Set.keys["openai"] = "sk-test-0123456789wxyz";
        Set.Write();
        string before = File.ReadAllText(file);
        int asked = Asked, used = Set.CallsUsed;
        Say(Answer("""[{"title":"Paid plan","in_hours":5,"steps":[{"do":"letter","title":"x","text":"y"}]}]"""));
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) foreach (int _ in PlanRound()) yield return 0;
        Check(Asked == asked + 1 && Set.CallsUsed == used + 1 && Master.Problem == "" && Master.Plans.Any(item => item.title == "Paid plan"), $"while the settings file is in use, the request is sent and its paid answer used: {Asked - asked} sent, {Set.CallsUsed - used} counted, {Master.Problem}");
        Check(File.ReadAllText(file) == before, "and the file stays as it was");
        Check(Log.Messages.Any(message => message.text.Contains("could not be saved")) && !Log.Messages.Any(message => message.text.Contains("sk-test-0123456789wxyz") && message.text.Contains("saved")), "the log says so, without what is in the file");
        Set.Write();
        var loaded = LoadedModManager.ReadModSettings<Settings>(UnwrittenMod.Instance.Content.FolderName, nameof(UnwrittenMod));
        Check(loaded.CallsUsed == Set.CallsUsed && loaded.Usage == Set.Usage && loaded.keys.Count == Set.keys.Count && Files().Length == 1, $"the next time it is saved whole, with nothing left beside it: {string.Join(", ", Files().Select(Path.GetFileName))}");

        var harmony = new Harmony("Sy101.Unwritten.Saving");
        harmony.Patch(AccessTools.Method(typeof(ScribeSaver), nameof(ScribeSaver.FinalizeSaving)), prefix: new HarmonyMethod(typeof(SelfTest), nameof(SeeUnsaved)));
        (settingsFile, unsaved, before) = (file, null, File.ReadAllText(file));
        Set.Write();
        harmony.UnpatchAll(harmony.Id);
        Check(unsaved == before, "until the new file is whole, the old one stays, so a crash can't lose the keys");
        Environment.SetEnvironmentVariable("UNWRITTEN_LOGIN", null);
        (Set.service, Set.model) = ("claude", "sonnet");
    }

    private static IEnumerable<int> PrayButton()
    {
        var one = Map.mapPawns.FreeColonistsSpawned.First();
        bool all = Set.everyonePrays;
        Set.everyonePrays = true;
        string folder = Path.Combine(GenFilePaths.SaveDataFolderPath, "UnwrittenPortraits"), chosen = Path.Combine(GenFilePaths.SaveDataFolderPath, "pray-test.png");
        var picture = new Texture2D(58, 62, TextureFormat.RGBA32, false);
        picture.SetPixels32(Enumerable.Repeat(new Color32(200, 40, 40, 255), 58 * 62).ToArray());
        File.WriteAllBytes(chosen, picture.EncodeToPNG());
        Find.Selector.ClearSelection();
        Find.Selector.Select(one);
        Texture Icon() => one.GetGizmos().OfType<Command_Action>().Single(button => button.defaultLabel == "Pray").icon;

        Master.Portrait = "";
        var normal = Icon();
        Master.Portrait = Portrait.Add(chosen);
        var own = Icon();
        Check(own != normal && own == Catalog.Ours.portraitTinyTex, "the Pray button shows the colony's own portrait");
        foreach (int _ in Shot("pray-own-portrait")) yield return 0;
        Master.Portrait = "";
        Check(Icon() == normal, "and the normal one in a colony without");

        Master.Portrait = Portrait.Add(chosen);
        File.Delete(Path.Combine(folder, Master.Portrait));
        Portrait.Show("", false);
        bool missing = Icon() == normal;
        Portrait.Add(chosen);
        Check(missing && Icon() != normal, "a missing portrait is back once the same picture is chosen again");

        var harmony = new Harmony("Sy101.Unwritten.Picture");
        harmony.Patch(AccessTools.Method(typeof(Portrait), nameof(Portrait.Show), [typeof(string), typeof(bool)]), prefix: new HarmonyMethod(typeof(SelfTest), nameof(Break)));
        Check(Icon() != null, "a picture that can't be read doesn't cost a colonist their buttons");
        harmony.UnpatchAll(harmony.Id);
        Master.Portrait = "";
        Portrait.Show();
        Set.everyonePrays = all;
    }
}
#endif
