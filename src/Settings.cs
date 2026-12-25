using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlop;

public enum Period { Hour, Day, Week }

public class Settings : ModSettings
{
    public static Settings Current = new();

    // More reasoning takes longer, so each level also has its own time limit for one answer.
    public static readonly (string id, string label, int seconds)[] Efforts =
        [("low", "Low", 90), ("medium", "Medium", 150), ("high", "High", 240), ("xhigh", "Extra high", 420), ("max", "Max", 600)];

    public const int MaxCallLimit = 1000;
    public static readonly Regex ModelName = new(@"^[A-Za-z0-9~][\w.:/@\[\]-]{0,99}$"); // Never starts with a dash, so it can't be read as an option.

    public bool welcomed; // Has seen Dialog_Welcome.
    public bool aiOn = true;
    public bool askFirst; // Every request waits for the player's click.
    public string service = "claude";
    public bool serviceChosen; // By the player, so it is never changed for them.
    public string model = "sonnet";
    public string address = Service.LocalAddress; // Only for a local model.
    internal Dictionary<string, string> keys = []; // One for each service, so a key is never sent to another one.
    public string effort = "low";
    public int callLimit = 40;
    public Period callPeriod = Period.Hour;
    public int timeoutSeconds = 90;
    public float planDays = 1;
    public string backup = "Cassandra"; // The last choice of a backup storyteller, for the next new colony. Each colony saves its own.
    public string personality = "", portrait = ""; // The same for the personality the player wrote and the picture they chose.
    public string program = "";
    public bool customEvents;
    public bool everyonePrays; // With Ideology: not only leaders and moral guides.
    public bool talk; // The player may write to the AI directly.
    public string customModel = "", customEffort = "medium"; // Without a model: chosen by CustomModel.
    public string correctionModel = "", correctionEffort = ""; // Empty: the same as for planning.
    public string repairModel = "", repairEffort = ""; // Empty: the same as for writing custom events.
    // The most the report to the AI lists.
    public int peopleListed = 24, factionsListed = 20, activeQuestsListed = 12, recentDays = 7, eventsListed = 150, questsListed = 60, settlementsListed = 10;
    public List<string> leftToGame = [];
    private List<long> callTimes = []; // UTC ticks. Kept in the settings, so restarting the game does not reset the limit.
    private Dictionary<string, Spent> spent = []; // One for each paid service.
    private readonly ConcurrentQueue<(string service, Used used)> arrived = []; // Not in there yet, because the connection test ends in the background.

    public Service Service => Service.Get(service);
    public string Model => ModelName.IsMatch(model) ? model : Service.DefaultModel; // The player may still be typing it.
    // Writing code is harder than planning. Of other services we don't know what the player can use, so there it is the model they already chose.
    public string CustomModel => Own(customModel) ?? (Service.Id == "claude" ? "opus" : Model);

    // Everything the AI is asked for, and how long one answer may take.
    public (string model, string effort, TimeSpan timeout) Planning => (Model, effort, Timeout);
    public (string model, string effort, TimeSpan timeout) Correcting =>
        (Own(correctionModel) ?? Model, correctionEffort == "" ? effort : correctionEffort, correctionEffort == "" ? Timeout : Limit(Seconds(correctionEffort)));
    public (string model, string effort, TimeSpan timeout) Writing => Coding(CustomModel, customEffort);
    public (string model, string effort, TimeSpan timeout) Repairing => Coding(Own(repairModel) ?? CustomModel, repairEffort == "" ? customEffort : repairEffort);

    private static string Own(string typed) => ModelName.IsMatch(typed) ? typed : null;
    private static int Seconds(string effort) => Efforts.First(each => each.id == effort).seconds;
    // Code takes longer than a plan, and is written days ahead.
    private static (string, string, TimeSpan) Coding(string model, string effort) => (model, effort, TimeSpan.FromSeconds(Math.Max(400, 2 * Seconds(effort))));

    // Without a path it is only the server, and the part we need is under /v1.
    public string Address => !Service.Local ? Service.Url : Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.AbsolutePath == "/" ? address.TrimEnd('/') + "/v1" : address;
    public string ProgramPath => Service.Program == null ? null : Programs.Find(Service.Program, program);
    // A local model may first have to load, and is slower.
    public TimeSpan Timeout => Limit(timeoutSeconds);
    private TimeSpan Limit(int seconds) => TimeSpan.FromSeconds(Service.Local ? Math.Max(seconds, 300) : seconds);

    public string Key
    {
        get => keys.GetValueOrDefault(Service.Id, "");
        set => keys[Service.Id] = value;
    }

    // Still as the mod came. Any of these is a choice that another service would undo.
    public bool Untouched => !serviceChosen && (service, model, program, address) == ("claude", "sonnet", "", Service.LocalAddress) && customModel + correctionModel + repairModel == ""
        && callTimes.Count == 0; // Whoever has used it chose it, also before we kept note of that.
    public bool NeedsLocal => Service.Local && model == "" && address == Service.LocalAddress;

    public void Take(Found found)
    {
        if (!Untouched && !(NeedsLocal && found.Service.Local)) return;
        (service, model) = (found.Service.Id, ModelName.IsMatch(found.Model) ? found.Model : "");
        if (found.Service.Local) address = found.Address;
    }

    // Why the chosen service can't be asked yet, or null.
    public string Missing => MissingWith(ProgramPath);
    public string MissingWith(string path) =>
        Service.Program != null ? path == null ? $"{Service.Name} was not found on this computer." : null
        : !Service.Local ? Key == "" ? $"There is no API key for {Service.Name} yet." : null
        : !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ? "The local model has no valid address yet."
        : Model == "" ? "No local model is chosen yet." : null;

    public bool AtLimit => CallsUsed >= callLimit;
    public string Usage => $"{CallsUsed} of {callLimit} requests used in the last {callPeriod.ToString().ToLowerInvariant()}." + (Spent is { } so ? " " + so.Text : "");
    public string UsageDetails => Spent?.Details(Service);
    private Spent Spent
    {
        get
        {
            AddUp();
            return Service.Paid ? spent.GetValueOrDefault(Service.Id) : null;
        }
    }

    // Calls in the last hour, day or week, counted back from now.
    public int CallsUsed
    {
        get
        {
            var now = DateTime.UtcNow;
            long from = (callPeriod switch { Period.Hour => now.AddHours(-1), Period.Day => now.AddDays(-1), _ => now.AddDays(-7) }).Ticks, soon = now.AddMinutes(5).Ticks;
            return callTimes.Count(ticks => ticks >= from && ticks <= soon);
        }
    }

    // Counts a call, or says no because the limit is reached.
    public bool TryUseCall()
    {
        if (AtLimit) return false;
        callTimes.Add(DateTime.UtcNow.Ticks);
        if (callTimes.Count > MaxCallLimit) callTimes.RemoveAt(0); // Older ones can't matter: the limit is never higher.
        Write();
        return true;
    }

    // Adds what a counted call cost, or takes it back if it was never sent.
    public void Answered(Service service, AiReply reply)
    {
        if (reply.Unsent && callTimes.Count > 0) callTimes.RemoveAt(callTimes.Count - 1);
        Arrived(service, reply.Used);
        if (reply.Unsent || service.Paid) Write();
    }

    public void Arrived(Service service, Used used)
    {
        if (used != null && service.Paid) arrived.Enqueue((service.Id, used));
    }

    private void AddUp()
    {
        while (arrived.TryDequeue(out var next))
        {
            if (!spent.TryGetValue(next.service, out var so)) spent[next.service] = so = new Spent();
            so.Add(next.used);
        }
    }

    public override void ExposeData()
    {
        Scribe_Values.Look(ref welcomed, "welcomed");
        Scribe_Values.Look(ref aiOn, "aiOn", true);
        Scribe_Values.Look(ref askFirst, "askFirst");
        Scribe_Values.Look(ref service, "service", "claude");
        Scribe_Values.Look(ref serviceChosen, "serviceChosen");
        Scribe_Values.Look(ref model, "model", "sonnet");
        Scribe_Values.Look(ref address, "address", Service.LocalAddress);
        Scribe_Collections.Look(ref keys, "keys", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref effort, "effort", "low");
        Scribe_Values.Look(ref callLimit, "callLimit"); // Without a default, so that it is always written.
        Scribe_Values.Look(ref callPeriod, "callPeriod", Period.Hour);
        Scribe_Values.Look(ref timeoutSeconds, "timeoutSeconds", 90);
        Scribe_Values.Look(ref planDays, "planDays", 1);
        Scribe_Values.Look(ref backup, "standIn", "Cassandra"); // Its name from when this was a setting.
        Scribe_Values.Look(ref personality, "personality", "");
        Scribe_Values.Look(ref portrait, "portrait", "");
        Scribe_Values.Look(ref program, "program", "");
        Scribe_Values.Look(ref customEvents, "customEvents");
        Scribe_Values.Look(ref everyonePrays, "everyonePrays");
        Scribe_Values.Look(ref talk, "talk");
        Scribe_Values.Look(ref customModel, "customModel", "");
        Scribe_Values.Look(ref customEffort, "customEffort", "medium");
        Scribe_Values.Look(ref correctionModel, "correctionModel", "");
        Scribe_Values.Look(ref correctionEffort, "correctionEffort", "");
        Scribe_Values.Look(ref repairModel, "repairModel", "");
        Scribe_Values.Look(ref repairEffort, "repairEffort", "");
        Scribe_Values.Look(ref peopleListed, "peopleListed", 24);
        Scribe_Values.Look(ref factionsListed, "factionsListed", 20);
        Scribe_Values.Look(ref activeQuestsListed, "activeQuestsListed", 12);
        Scribe_Values.Look(ref recentDays, "recentDays", 7);
        Scribe_Values.Look(ref eventsListed, "eventsListed", 150);
        Scribe_Values.Look(ref questsListed, "questsListed", 60);
        Scribe_Values.Look(ref settlementsListed, "settlementsListed", 10);
        Scribe_Collections.Look(ref leftToGame, "leftToGame", LookMode.Value);
        AddUp();
        Scribe_Collections.Look(ref spent, "spent", LookMode.Value, LookMode.Deep);
        var times = callTimes.ConvertAll(ticks => ticks.ToString()); // As text: the game can take 8 ms to write this many numbers.
        Scribe_Collections.Look(ref times, "callTimes", LookMode.Value);
        if (Scribe.mode != LoadSaveMode.LoadingVars) return;
        leftToGame ??= [];
        callTimes = (times ?? []).Where(time => long.TryParse(time, out _)).Select(long.Parse).ToList();
        keys ??= [];
        spent ??= [];
        address ??= "";
        service = Service.Id;
        program = program.Replace("\n", "\\n"); // The game turns the \n in a path like C:\npm into a line break.
        // Before the default was 40 it was 20, and not written down. Whoever chose a day or a week meant those 20.
        if (callLimit == 0) callLimit = callPeriod == Period.Hour ? 40 : 20;
        // The file can be edited by hand, so don't trust the numbers.
        callLimit = Mathf.Clamp(callLimit, 1, MaxCallLimit);
        timeoutSeconds = Mathf.Clamp(timeoutSeconds, 5, 600);
        planDays = Mathf.Clamp(planDays, 0.5f, 3);
        peopleListed = Mathf.Clamp(peopleListed, 5, 100);
        factionsListed = Mathf.Clamp(factionsListed, 5, 60);
        activeQuestsListed = Mathf.Clamp(activeQuestsListed, 3, 40);
        recentDays = Mathf.Clamp(recentDays, 3, 20);
        eventsListed = Mathf.Clamp(eventsListed, 50, 400);
        questsListed = Mathf.Clamp(questsListed, 10, 200);
        settlementsListed = Mathf.Clamp(settlementsListed, 3, 40);
        model = Model;
        if (!Efforts.Any(each => each.id == effort)) effort = "low";
        if (!Efforts.Any(each => each.id == customEffort)) customEffort = "medium";
        if (!Efforts.Any(each => each.id == correctionEffort)) correctionEffort = "";
        if (!Efforts.Any(each => each.id == repairEffort)) repairEffort = "";
    }
}

public class RimSlopMod : Mod
{
    public static RimSlopMod Instance { get; private set; }
    internal enum Page { AI, Story, Advanced }

    internal Page page;
    internal float height; // Of the page's content.
    private readonly List<TabRecord> tabs = [];
    private Vector2 scroll;
    private string limitText;
    private Task<List<string>> installed; // Being asked from the local server.
    private Action<List<string>> showInstalled;
    private string looking; // The setting whose models are being asked for.
    internal string typing; // The one whose model is typed in.
    private static (Service service, string typed, string path, float until) found;
    internal Task<string> test; // Of the connection. Ends with what is wrong, or null.
    private (Service, string, string, string, string) tested; // What it was about.
    internal Task<List<PlanLimit>> plan; // How much of it is used. Asked once each time the settings are opened.
    private (Service, string) planOf;
    private Task<Found> looked; // For an AI on this computer.
    private float lookAgain;
    private bool lookedOnce;

    public RimSlopMod(ModContentPack content) : base(content)
    {
        Instance = this;
        foreach (var each in Enum.GetValues<Page>())
            tabs.Add(new TabRecord(each.ToString(), () => { page = each; scroll = Vector2.zero; }, () => page == each));
        Settings.Current = GetSettings<Settings>();
        Rolls.PatchAll("Sy101.RimSlop");
        if (Rehearsal.On) Rehearsal.Watchdog();
        else System.Threading.Tasks.Task.Run(RehearsalRun.DeleteOld);
    }

    public override string SettingsCategory() => "Rim Slop";

    // The game calls this when the window closes.
    public override void WriteSettings()
    {
        base.WriteSettings();
        plan = null; // Later it may no longer be true.
        if (!Find.WindowStack.IsOpen<Dialog_Welcome>()) test = null; // That window shows it, and clears it when it closes.
        typing = null;
        GameMaster.Current?.TryAgain();
    }

    public override void DoSettingsWindowContents(Rect inRect)
    {
        if (installed is { IsCompleted: true })
        {
            var names = installed.Result.Where(name => Settings.ModelName.IsMatch(name)).ToList();
            installed = null;
            if (names.Count == 0) Messages.Message("No models were found at this address. Start Ollama or LM Studio and download a model there first. If it needs an API key, enter that under Advanced.", MessageTypeDefOf.RejectInput, historical: false);
            showInstalled(names);
        }
        inRect.yMin += TabDrawer.TabHeight;
        Widgets.DrawMenuSection(inRect);
        TabDrawer.DrawTabs(inRect, tabs);
        inRect = inRect.ContractedBy(12);
        var view = new Rect(0, 0, inRect.width - 20, height);
        Widgets.BeginScrollView(inRect, ref scroll, view);
        var list = new Listing_Standard { ColumnWidth = view.width, maxOneColumn = true }; // Otherwise it starts a second column, out of sight, whenever the content grows.
        if (page != Page.Advanced) list.verticalSpacing = 6; // That page needs the room.
        list.Begin(view);
        switch (page)
        {
            case Page.AI: AiPage(list, Settings.Current); break;
            case Page.Story: StoryPage(list, Settings.Current); break;
            case Page.Advanced: AdvancedPage(list, Settings.Current); break;
        }
        height = list.CurHeight;
        list.End();
        Widgets.EndScrollView();
    }

    // Where the program is, only to show it. This window is drawn many times a second and looking reads the disk, so it looks once a second,
    // and at once after a change. Planning always looks for itself.
    internal static string ShownPath(Settings settings)
    {
        float now = Time.realtimeSinceStartup;
        if (found.service != settings.Service || found.typed != settings.program || now >= found.until) found = (settings.Service, settings.program, settings.ProgramPath, now + 1);
        return found.path;
    }

    // Until the player chooses, it is what they already have. Looks every few seconds, because they may be installing or starting it right now.
    internal void LookAround(Settings settings)
    {
        if (!settings.Untouched && !settings.NeedsLocal) return;
        if (looked == null)
        {
            if (Time.realtimeSinceStartup < lookAgain) return;
            bool onlyLocal = !settings.Untouched;
            looked = Task.Run(() => Service.OnThisComputer(onlyLocal, name => Programs.Find(name, ""), Service.LocalAddress, Service.LmStudioAddress));
        }
        if (!looked.IsCompleted) return;
        if (looked is { IsCompletedSuccessfully: true, Result: { } found }) settings.Take(found);
        (looked, lookAgain, lookedOnce) = (null, Time.realtimeSinceStartup + 5, true);
    }

    // Only the first time, or the text would change every few seconds.
    internal bool Looking => looked != null && !lookedOnce && Settings.Current.Untouched && ShownPath(Settings.Current) == null;

    // The last test found nothing wrong, and nothing has changed since.
    internal bool Works => test is { IsCompletedSuccessfully: true, Result: null } && tested == Tested(Settings.Current);
    internal bool Failed => test is { IsCompletedSuccessfully: true, Result: not null } && tested == Tested(Settings.Current);
    internal static string Worked(Service service) => service.Program != null ? $"{service.Name} is signed in with your {service.Uses}." : $"It works: {service.Name} answered.";

    // Which AI, and how often it may be asked.
    private void AiPage(Listing_Standard list, Settings settings)
    {
        LookAround(settings);
        list.CheckboxLabeled("Let the AI tell the story", ref settings.aiOn, "When off, your backup storyteller runs the game and no AI is asked. What is already planned still happens. You choose the backup on the game's storyteller screen.");
        list.GapLine();

        Choose(list, "AI service", settings.Service.Label, Service.All, each => each.Label, each =>
            {
                (settings.serviceChosen, looked, lookAgain) = (true, null, 0); // What is being looked for was for the old choice.
                if (each == settings.Service) return;
                (settings.service, settings.model, settings.correctionModel, settings.customModel, settings.repairModel, settings.program) = (each.Id, each.DefaultModel, "", "", "", "");
                installed = null;
            },
            "With a plan, the mod starts that company's own program on your computer, signed in as you. A local model is free, and nothing leaves your computer. With an API key, you pay the service for each request.");
        var service = settings.Service;
        if (service.OnPlan) Warn(list, "Use at your own risk: " + (service.Id == "antigravity" ? "Google may ban you from Antigravity for using it through another app, like this mod."
            : "using your plan through a mod is probably fine, but you never know, and a ban is possible.") + " An API key or a local model is safer. You can also choose to send each request yourself, under Advanced.");

        if (service.Local)
        {
            settings.address = Field(list, "Address", settings.address, $"Ollama: {Service.LocalAddress}\nLM Studio: {Service.LmStudioAddress}").Trim();
            if (list.ButtonTextLabeledPct("Model", installed != null ? "Looking..." : settings.model == "" ? "Choose" : settings.model, 0.6f, TextAnchor.MiddleLeft, null, "Bigger models tell better stories, small ones make more mistakes.")) ModelMenu(settings, "Model", name => settings.model = name);
            if (settings.Model == "")
            {
                Todo(list, "No local model is chosen yet.", null, ("Get Ollama", () => Application.OpenURL(service.Page)), ("Get LM Studio", () => Application.OpenURL(Service.LmStudioPage)));
                Hint(list, "Install one of the two and download a model there. In LM Studio, also start the server, on its Developer page.");
            }
            else if (settings.Missing is { } missing) Warn(list, missing);
            Hint(list, "In Ollama or LM Studio, set the context length to 32,000 tokens or more, or the AI misses part of the report.");
        }
        else if (service.Program == null) ApiKey(list, settings);
        Connection(list, settings);
        list.GapLine();

        if (!service.Local)
        {
            Choose(list, "Model", ModelLabel(settings.model), service.Models.Select(each => each.id), ModelLabel, value => settings.model = value,
                service.Id == "claude" ? "Haiku is fastest and uses the least of your plan, then Sonnet, then Opus. Fable is the most capable and uses the most. \"Newest\" moves on by itself when a new version comes out."
                : "From small to large. Small models are faster and use less, large ones tell better stories. You can enter any other model under Advanced.");
            if (service.Program != null) PlanUsage(list, settings);
            list.GapLine();
        }

        var limit = Row(list, "Request limit", "A plan usually takes one or two requests. When the limit is reached, your backup storyteller takes over until requests are free again.");
        var (number, period) = Halves(limit);
        Widgets.TextFieldNumeric(number, ref settings.callLimit, ref limitText, 1, Settings.MaxCallLimit);
        if (Widgets.ButtonText(period, PeriodLabel(settings.callPeriod)))
            Find.WindowStack.Add(new FloatMenu(Enum.GetValues<Period>().Select(each => new FloatMenuOption(PeriodLabel(each), () => settings.callPeriod = each)).ToList()));
        Hint(list, settings.Usage, settings.UsageDetails);
    }

    private void PlanUsage(Listing_Standard list, Settings settings)
    {
        var (service, program) = (settings.Service, ShownPath(settings));
        if (program == null) return;
        if (service.Id == "antigravity") { Hint(list, "To see how much of your plan is used, run \"agy usage\" in a terminal."); return; }
        if (!service.OnPlan) return;
        if (plan == null || planOf != (service, program)) (planOf, plan) = ((service, program), Task.Run(() => Programs.PlanLimits(service, program, default)));
        if (!plan.IsCompleted)
        {
            // As high as the usual answer, so nothing moves under the mouse.
            foreach (string name in (string[])[Programs.FiveHours, Programs.Weekly]) Bar(Row(list, name, null), 0, "Looking...");
            return;
        }
        if (plan.Result == null) { if (!Failed) Hint(list, $"{service.Name} did not say how much of your {service.Uses} is used."); return; }
        string[] used = [settings.Model, settings.Correcting.model, .. settings.customEvents ? (string[])[settings.Writing.model, settings.Repairing.model] : []];
        foreach (var limit in plan.Result.Where(each => each.Model == null || used.Any(model => model.Contains(each.Model, StringComparison.OrdinalIgnoreCase))))
            Bar(Row(list, limit.Name, $"Everything you do with your {service.Uses} counts, not only this mod."), limit.Percent / 100f,
                $"{limit.Percent}% used" + (limit.Resets is { } resets ? $", resets {resets.ToLocalTime():d MMM, HH:mm}" : ""));
    }

    private static void Bar(Rect rect, float part, string text)
    {
        Widgets.DrawBoxSolid(rect, new Color(0.1f, 0.1f, 0.1f));
        Widgets.DrawBoxSolid(rect.LeftPart(Mathf.Clamp01(part)), new Color(0.2f, 0.4f, 0.5f));
        Verse.Text.Anchor = TextAnchor.MiddleCenter;
        Widgets.Label(rect, text);
        Verse.Text.Anchor = TextAnchor.UpperLeft;
    }

    private void Connection(Listing_Standard list, Settings settings)
    {
        if (test != null && tested != Tested(settings)) test = null;
        var service = settings.Service;
        string program = ShownPath(settings);
        if (settings.MissingWith(program) is { } missing)
        {
            if (service.Program == null) return; // Shown where the player enters it.
            Todo(list, missing, null, ("Open install page", () => Application.OpenURL(service.Page)));
            Hint(list, "Install it, then come back here: the mod notices by itself. If you already have it, enter where it is under Advanced.");
            return;
        }
        if (list.ButtonTextLabeledPct("Connection", test is { IsCompleted: false } ? "Testing..." : "Test the connection", 0.6f, TextAnchor.MiddleLeft, null,
            service.Program != null ? $"Checks that {service.Name} is signed in with your {service.Uses}. Uses no request." : "Sends one very short request. It counts towards your request limit.")) TestConnection(settings);
        if (test is not { IsCompleted: true })
            Hint(list, service.Program != null ? $"{service.Name} was found. Test the connection to see if you are signed in." : "Test the connection to see if it works.", program);
        else if (test.Result == null) Line(list, Worked(service), ColorLibrary.LightGreen, null);
        else if (service.Program == null || test.Result != Programs.NotSignedIn(service)) Warn(list, test.Result);
        else
        {
            string command = Programs.SignInCommand(service, program);
            Todo(list, test.Result, command + (service.Id is "claude" or "codex" ? "\n\nAn API key or cloud service set up on this computer is not used, because it would cost extra. To pay with a key, choose a service with an API key." : ""),
                ("Copy command", () =>
                {
                    GUIUtility.systemCopyBuffer = command;
                    Messages.Message("The command is copied.", MessageTypeDefOf.NeutralEvent, historical: false);
                }));
            Hint(list, OperatingSystem.IsWindows() ? "Press the Windows key, type \"PowerShell\", press Enter. Paste with Ctrl+V, press Enter, sign in, then test again."
                : "Copy the command, paste it into a terminal, press Enter and sign in. Then test again.");
            if (service.Id == "claude-key") Warn(list, $"This can switch all of your Claude Code to paid use. To use your plan, choose \"{Service.Get("claude").Label}\" above.");
        }
    }

    private static (Service, string, string, string, string) Tested(Settings settings) => (settings.Service, ShownPath(settings), settings.Address, settings.Key, settings.Model);

    internal void TestConnection(Settings settings)
    {
        if (test is { IsCompleted: false }) return;
        tested = Tested(settings);
        plan = null; // The player may just have signed in.
        var (service, program, address, key, model) = tested;
        var timeout = settings.Timeout;
        // Only an answer proves that a web service works. A program tells whether it is signed in, which costs nothing.
        test = service.Program != null ? Task.Run(() => Programs.SignInProblem(service, program, default))
            : !settings.TryUseCall() ? Task.FromResult(GameMaster.LimitText)
            : Task.Run(async () =>
            {
                var reply = await WebAi.Ask(service.Name, address, key, model, "low", "This only tests the connection.", """{"type":"object","properties":{"ok":{"type":"boolean"}}}""", "Answer with {\"ok\":true}", timeout, default);
                settings.Arrived(service, reply.Used);
                return reply.Error;
            });
    }

    // How the story feels.
    private static void StoryPage(Listing_Standard list, Settings settings)
    {
        settings.planDays = Mathf.Round(list.SliderLabeled($"In-game days between plans: {settings.planDays:0.#}", settings.planDays, 0.5f, 3, 0.6f, "Shorter means a story that reacts faster, and more requests.") * 2) / 2;
        list.GapLine();

        list.Label("The AI also decides");
        Hint(list, "What you untick is left to the game's own dice. A mental break can be held back for two days at most.");
        const int Columns = 3;
        Rect row = default;
        for (int i = 0; i < Rolls.Kinds.Length; i++)
        {
            if (i % Columns == 0) row = list.GetRect(28);
            var (kind, label) = Rolls.Kinds[i];
            bool on = !settings.leftToGame.Contains(kind), before = on;
            float width = row.width / Columns;
            Widgets.CheckboxLabeled(new Rect(row.x + i % Columns * width, row.y, width - 24, row.height), label, ref on);
            if (on == before) continue;
            if (on) settings.leftToGame.Remove(kind);
            else settings.leftToGame.Add(kind);
        }
        list.GapLine();

        if (ModsConfig.IdeologyActive) list.CheckboxLabeled("Everyone can pray to the storyteller", ref settings.everyonePrays, "Otherwise only the leader and the moral guides of your ideoligions can. Either way, one prayer a day is heard.");
        list.CheckboxLabeled("Write to the storyteller directly", ref settings.talk, "Adds a page to the Story tab where you can talk to the AI as yourself. That breaks the immersion a bit: inside the story, your people can pray to the storyteller instead. Each message is a request of its own, with the whole report on your colony.");
        list.CheckboxLabeled("Custom events (experimental)", ref settings.customEvents, "The last resort: when neither the game's events nor the AI's own mix of them can do what the story needs, it invents a new event, days ahead. It is written as program code, may only use an approved part of the game, and is rehearsed in a hidden copy of your colony first. Only what passes ever happens.");
        if (!settings.customEvents) return;
        var service = settings.Service;
        if (!service.Local) Choose(list, "Model that writes them", ModelLabel(settings.CustomModel), service.Models.Select(each => each.id), ModelLabel, value => settings.customModel = value,
            "Writing code is harder than planning, so a stronger model gets there with fewer tries.");
        Hint(list, "Each one takes several requests, and is only written while less than half of the limit is used. A second copy of the game tests it in the background. That needs memory and may slow your game for a few minutes. Your game stops for a moment before each test, as when it saves.\n"
            + "Just before the event, the game is saved as \"Before a custom event\", except in commitment mode. Load that if you don't like what happened: the event won't come again. Switching this off also ends one that is going on.");
    }

    // Only for players who want to tune it.
    private void AdvancedPage(Listing_Standard list, Settings settings)
    {
        var service = settings.Service;
        string off = settings.customEvents ? "" : " (switched off)";
        list.Label("Which model does what");
        Hint(list, $"Next to each model is its reasoning level: how long it thinks before it answers. A plan may take up to {settings.Timeout.TotalSeconds:0} seconds.",
            "Higher can give better results, but takes longer and costs more. A model that doesn't know the level uses the nearest one or its own. The colony lives on without new events meanwhile.");
        Job(list, settings, "Plan the story", settings.model, settings.Planning.model, value => settings.model = value,
            settings.effort, value => (settings.effort, settings.timeoutSeconds) = (value, Settings.Efforts.First(each => each.id == value).seconds), null,
            "Decides what happens in your colony, and writes a chapter when you ask for one. This is the model from the AI page.");
        Job(list, settings, "Correct a plan", settings.correctionModel, settings.Correcting.model, value => settings.correctionModel = value,
            settings.correctionEffort, value => settings.correctionEffort = value, "Same as planning",
            "When something in a plan is not possible, it goes back once, with the reasons. This model then writes the whole plan again.");
        Job(list, settings, "Write custom events" + off, settings.customModel, settings.Writing.model, value => settings.customModel = value,
            settings.customEffort, value => settings.customEffort = value, null,
            "Writing code is harder than planning, so a stronger model gets there with fewer tries. You switch custom events on under Story.");
        Job(list, settings, "Fix custom events" + off, settings.repairModel, settings.Repairing.model, value => settings.repairModel = value,
            settings.repairEffort, value => settings.repairEffort = value, "Same as writing",
            "A custom event that has mistakes or fails its test goes back up to six times. This model then corrects the code.");
        list.GapLine();

        if (service.Program != null) settings.program = Field(list, $"{service.Name} location", settings.program, "Leave this empty to let the mod find it.");
        if (service.Program != null && settings.MissingWith(ShownPath(settings)) is { } missing) Warn(list, missing);
        if (service.Local) ApiKey(list, settings);
        list.CheckboxLabeled("Ask me before each request", ref settings.askFirst, "Nothing is sent to the AI until you click \"Send\" in the letter that comes up or in the Story tab, or the alert on the right of the screen. A plan usually takes one or two clicks. A chapter needs no second click. If you don't click, your backup storyteller takes over once the last plan has run out.");
        list.GapLine();

        list.Label("The most the AI is told about your colony", -1, new TipSignal("More detail gives it a better picture, but every plan costs more" + (service.Local ? " and needs a longer context length." : ".")));
        settings.peopleListed = Slide(list, "People", settings.peopleListed, 5, 100, tooltip: "Colonists come first, then prisoners. The AI can still look up someone who is left out.");
        settings.factionsListed = Slide(list, "Factions", settings.factionsListed, 5, 60);
        settings.settlementsListed = Slide(list, "Settlements nearby", settings.settlementsListed, 3, 40, tooltip: "The nearest ones of other factions come first.");
        settings.activeQuestsListed = Slide(list, "Active quests", settings.activeQuestsListed, 3, 40);
        settings.recentDays = Slide(list, "Days of recent events", settings.recentDays, 3, 20, tooltip: "The AI keeps only a short summary of what is older.");
        settings.eventsListed = Slide(list, "Events to choose from", settings.eventsListed, 50, 400, 10, "Mostly matters with many event mods. When not all fit, every plan gets a different mix.");
        settings.questsListed = Slide(list, "New quests to choose from", settings.questsListed, 10, 200, 10);
    }

    // One thing the AI does, with its model and reasoning level. Same: what an empty choice means, or null if there is none.
    private void Job(Listing_Standard list, Settings settings, string label, string model, string used, Action<string> setModel, string effort, Action<string> setEffort, string same, string tooltip)
    {
        var row = Row(list, label, tooltip);
        if (typing == label)
        {
            setModel(Widgets.TextField(row.LeftPart(0.8f), model).Trim());
            if (!Widgets.ButtonText(row.RightPart(0.18f), "OK")) return;
            if (model == "" || Settings.ModelName.IsMatch(model)) typing = null;
            else Messages.Message("That can't be a model name.", MessageTypeDefOf.RejectInput, historical: false);
            return;
        }
        var (left, right) = Halves(row);
        string shown = installed != null && looking == label ? "Looking..." : model == "" && same != null ? same : used == "" ? "Choose" : ModelLabel(used);
        if (Widgets.ButtonText(left, shown.Truncate(left.width - 20)))
            ModelMenu(settings, label, setModel, [.. same == null ? (FloatMenuOption[])[] : [new(same, () => setModel(""))], new("Type a name...", () => typing = label)]);
        if (Widgets.ButtonText(right, effort == "" ? "Same" : EffortLabel(effort)))
            Find.WindowStack.Add(new FloatMenu([.. same == null ? (FloatMenuOption[])[] : [new(same, () => setEffort(""))], .. Settings.Efforts.Select(each => new FloatMenuOption(each.label, () => setEffort(each.id)))]));
    }

    // The models of the service. A local server is asked first, and the menu opens when it answers.
    private void ModelMenu(Settings settings, string label, Action<string> pick, params FloatMenuOption[] more)
    {
        if (!settings.Service.Local) Show(settings.Service.Models.Select(each => each.id));
        else if (installed == null) (installed, looking, showInstalled) = (WebAi.Models(settings.Address, settings.Key), label, Show);

        void Show(IEnumerable<string> names)
        {
            List<FloatMenuOption> options = [.. names.Select(name => new FloatMenuOption(ModelLabel(name), () => pick(name))), .. more];
            if (options.Count > 0) Find.WindowStack.Add(new FloatMenu(options));
        }
    }

    private const string KeyTooltip = "Kept as plain text in this mod's settings file on your computer, and only sent to this service. Don't share that file.";

    // Pasted instead of typed, so the key is never on screen, for example in a stream.
    private static void ApiKey(Listing_Standard list, Settings settings)
    {
        string key = settings.Key;
        if (key == "" && !settings.Service.Local)
        {
            Todo(list, $"There is no API key for {settings.Service.Name} yet.", KeyTooltip, ("Get a key", () => Application.OpenURL(settings.Service.Page)), ("Paste", Paste));
            Hint(list, "Create a key on that page and copy it. Then come back and click \"Paste\".");
            return;
        }
        string label = key == "" ? "API key (usually not needed)" : key.Length > 12 ? $"API key: saved, ends in {key[^4..]}" : "API key: saved";
        if (!list.ButtonTextLabeledPct(label, key == "" ? "Paste from the clipboard" : "Change", 0.6f, TextAnchor.MiddleLeft, null, KeyTooltip)) return;
        if (key == "") { Paste(); return; }
        Find.WindowStack.Add(new FloatMenu([new FloatMenuOption("Paste from the clipboard", Paste), new FloatMenuOption("Remove", () => settings.Key = "")]));

        void Paste()
        {
            string pasted = (GUIUtility.systemCopyBuffer ?? "").Trim();
            if (pasted.Length is > 0 and <= 500 && pasted.All(c => c is > ' ' and <= '~')) settings.Key = pasted;
            else Messages.Message("There is no API key on the clipboard. Copy it first.", MessageTypeDefOf.RejectInput, historical: false);
        }
    }

    // A quiet line that belongs to the setting above it.
    private static void Hint(Listing_Standard list, string text, string tooltip = null) => Line(list, text, ColoredText.SubtleGrayColor, tooltip);

    // Something the player has to do first.
    private static void Warn(Listing_Standard list, string text) => Line(list, text, ColorLibrary.Yellow, null);

    // The same, with one or two buttons that help.
    private static void Todo(Listing_Standard list, string text, string tooltip, params (string label, Action click)[] buttons)
    {
        GUI.color = ColorLibrary.Yellow;
        var row = Row(list, text, tooltip);
        GUI.color = Color.white;
        var (left, right) = Halves(row);
        Rect[] places = buttons.Length == 1 ? [row] : [left, right];
        for (int i = 0; i < buttons.Length; i++) if (Widgets.ButtonText(places[i], buttons[i].label)) buttons[i].click();
    }

    private static void Line(Listing_Standard list, string text, Color color, string tooltip)
    {
        GUI.color = color;
        list.Label(text, -1, tooltip == null ? (TipSignal?)null : tooltip); // Not as a TaggedString: the game would colour the times in it.
        GUI.color = Color.white;
        list.Gap(4);
    }

    // A label with room for something on the right, in line with the buttons of the other settings.
    private static Rect Row(Listing_Standard list, string label, string tooltip)
    {
        var row = list.GetRect(30);
        list.Gap(list.verticalSpacing);
        if (tooltip != null) TooltipHandler.TipRegion(row, tooltip);
        Verse.Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(row.LeftPart(0.6f), label);
        Verse.Text.Anchor = TextAnchor.UpperLeft;
        return row.RightPart(0.4f);
    }

    // Every row with two boxes is divided the same way.
    private static (Rect left, Rect right) Halves(Rect row)
    {
        float width = (row.width - 6) / 2;
        return (row.LeftPartPixels(width), row.RightPartPixels(width));
    }

    private static string Field(Listing_Standard list, string label, string now, string tooltip = null) => Widgets.TextField(Row(list, label, tooltip), now);

    private static string PeriodLabel(Period period) => $"per real {period.ToString().ToLowerInvariant()}";

    private static string ModelLabel(string id) => Settings.Current.Service.Models.FirstOrDefault(each => each.id == id).label ?? id;

    private static string EffortLabel(string id) => Settings.Efforts.First(each => each.id == id).label;

    private static int Slide(Listing_Standard list, string label, int now, int min, int max, int step = 1, string tooltip = null) =>
        Mathf.RoundToInt(list.SliderLabeled($"{label}: {now}", now, min, max, 0.6f, tooltip) / step) * step;

    private static void Choose<T>(Listing_Standard list, string label, string now, IEnumerable<T> options, Func<T, string> name, Action<T> pick, string tooltip)
    {
        if (list.ButtonTextLabeledPct(label, now, 0.6f, TextAnchor.MiddleLeft, null, tooltip))
            Find.WindowStack.Add(new FloatMenu(options.Select(option => new FloatMenuOption(name(option), () => pick(option))).ToList()));
    }
}
