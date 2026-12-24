using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimSlop;

public enum Harshness { Gentle, Fair, Harsh }
public enum Period { Hour, Day, Week }

public class Settings : ModSettings
{
    public static Settings Current = new();

    // More reasoning takes longer, so each level also has its own time limit for one answer.
    public static readonly (string id, string label, int seconds)[] Efforts =
        [("low", "Low", 90), ("medium", "Medium", 150), ("high", "High", 240), ("xhigh", "Extra high", 420), ("max", "Max", 600)];

    public const int MaxCallLimit = 1000;
    public static readonly Regex ModelName = new(@"^[A-Za-z0-9~][\w.:/@\[\]-]{0,99}$"); // Never starts with a dash, so it can't be read as an option.

    public bool aiOn = true;
    public string service = "claude";
    public string model = "sonnet";
    public string address = Service.LocalAddress; // Only for a local model.
    private Dictionary<string, string> keys = []; // One for each service, so a key is never sent to another one.
    public string effort = "low";
    public int callLimit = 20;
    public Period callPeriod = Period.Hour;
    public int timeoutSeconds = 90;
    public float planDays = 1;
    public Harshness harshness = Harshness.Fair;
    public string standIn = "Cassandra";
    public string program = "";
    public bool customEvents;
    public string customModel = ""; // Empty: chosen by CustomModel.
    // The most the report to the AI lists.
    public int peopleListed = 24, factionsListed = 20, activeQuestsListed = 12, recentDays = 7, eventsListed = 150, questsListed = 60, settlementsListed = 10;
    public List<string> leftToGame = [];
    private List<string> callTimes = []; // UTC ticks. Kept in the settings, so restarting the game does not reset the limit.

    public float MaxStrength => harshness switch { Harshness.Gentle => 0.9f, Harshness.Fair => 1.3f, _ => 1.8f };
    public float DaysBetweenBigThreats => harshness switch { Harshness.Gentle => 5, Harshness.Fair => 2.5f, _ => 1 };
    public float FirstBigThreatDay => harshness switch { Harshness.Gentle => 9, Harshness.Fair => 5, _ => 3 };

    public StorytellerDef StandIn => DefDatabase<StorytellerDef>.GetNamedSilentFail(standIn) ?? StorytellerDefOf.Cassandra;

    public Service Service => Service.Get(service);
    public string Model => ModelName.IsMatch(model) ? model : Service.DefaultModel; // The player may still be typing it.
    // Writing code is harder than planning. Of other services we don't know what the player can use, so there it is the model they already chose.
    public string CustomModel => !Service.Local && customModel != "" && ModelName.IsMatch(customModel) ? customModel : Service.Id == "claude" ? "opus" : Model;
    // Without a path it is only the server, and the part we need is under /v1.
    public string Address => !Service.Local ? Service.Url : Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.AbsolutePath == "/" ? address.TrimEnd('/') + "/v1" : address;
    public string ProgramPath => Service.Program == null ? null : Programs.Find(Service.Program, program);
    // A local model may first have to load, and is slower.
    public TimeSpan Timeout => TimeSpan.FromSeconds(Service.Local ? Math.Max(timeoutSeconds, 300) : timeoutSeconds);

    public string Key
    {
        get => keys.GetValueOrDefault(Service.Id, "");
        set => keys[Service.Id] = value;
    }

    // Why the chosen service can't be asked yet, or null.
    public string Missing =>
        Service.Program != null ? ProgramPath == null ? $"{Service.Name} was not found. See the settings." : null
        : !Service.Local ? Key == "" ? $"There is no API key for {Service.Name} yet. See the settings." : null
        : !Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ? "The local model has no valid address yet. See the settings."
        : Model == "" ? "No local model is chosen yet. See the settings." : null;

    public bool AtLimit => CallsUsed >= callLimit;

    // Calls in the last hour, day or week, counted back from now.
    public int CallsUsed
    {
        get
        {
            var now = DateTime.UtcNow;
            long from = (callPeriod switch { Period.Hour => now.AddHours(-1), Period.Day => now.AddDays(-1), _ => now.AddDays(-7) }).Ticks, soon = now.AddMinutes(5).Ticks;
            return callTimes.Count(time => long.TryParse(time, out long ticks) && ticks >= from && ticks <= soon);
        }
    }

    // Counts a call, or says no because the limit is reached.
    public bool TryUseCall()
    {
        if (AtLimit) return false;
        callTimes.Add(DateTime.UtcNow.Ticks.ToString());
        if (callTimes.Count > MaxCallLimit) callTimes.RemoveAt(0); // Older ones can't matter: the limit is never higher.
        Write();
        return true;
    }

    public override void ExposeData()
    {
        Scribe_Values.Look(ref aiOn, "aiOn", true);
        Scribe_Values.Look(ref service, "service", "claude");
        Scribe_Values.Look(ref model, "model", "sonnet");
        Scribe_Values.Look(ref address, "address", Service.LocalAddress);
        Scribe_Collections.Look(ref keys, "keys", LookMode.Value, LookMode.Value);
        Scribe_Values.Look(ref effort, "effort", "low");
        Scribe_Values.Look(ref callLimit, "callLimit", 20);
        Scribe_Values.Look(ref callPeriod, "callPeriod", Period.Hour);
        Scribe_Values.Look(ref timeoutSeconds, "timeoutSeconds", 90);
        Scribe_Values.Look(ref planDays, "planDays", 1);
        Scribe_Values.Look(ref harshness, "harshness", Harshness.Fair);
        Scribe_Values.Look(ref standIn, "standIn", "Cassandra");
        Scribe_Values.Look(ref program, "program", "");
        Scribe_Values.Look(ref customEvents, "customEvents");
        Scribe_Values.Look(ref customModel, "customModel", "");
        Scribe_Values.Look(ref peopleListed, "peopleListed", 24);
        Scribe_Values.Look(ref factionsListed, "factionsListed", 20);
        Scribe_Values.Look(ref activeQuestsListed, "activeQuestsListed", 12);
        Scribe_Values.Look(ref recentDays, "recentDays", 7);
        Scribe_Values.Look(ref eventsListed, "eventsListed", 150);
        Scribe_Values.Look(ref questsListed, "questsListed", 60);
        Scribe_Values.Look(ref settlementsListed, "settlementsListed", 10);
        Scribe_Collections.Look(ref leftToGame, "leftToGame", LookMode.Value);
        Scribe_Collections.Look(ref callTimes, "callTimes", LookMode.Value);
        if (Scribe.mode != LoadSaveMode.LoadingVars) return;
        leftToGame ??= [];
        callTimes ??= [];
        keys ??= [];
        address ??= "";
        service = Service.Id;
        program = program.Replace("\n", "\\n"); // The game turns the \n in a path like C:\npm into a line break.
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
    }
}

public class RimSlopMod : Mod
{
    public static RimSlopMod Instance { get; private set; }
    private Vector2 scroll;
    private float height = 760;
    private bool advanced;
    private string limitText;
    private Task<List<string>> installed; // Being asked from the local server.

    public RimSlopMod(ModContentPack content) : base(content)
    {
        Instance = this;
        Settings.Current = GetSettings<Settings>();
        Rolls.PatchAll("Sy101.RimSlop");
        if (Rehearsal.On) Rehearsal.Watchdog();
        else System.Threading.Tasks.Task.Run(RehearsalRun.DeleteOld);
    }

    public override string SettingsCategory() => "Rim Slop";

    public override void DoSettingsWindowContents(Rect inRect)
    {
        var settings = Settings.Current;
        var view = new Rect(0, 0, inRect.width - 20, height);
        Widgets.BeginScrollView(inRect, ref scroll, view);
        var list = new Listing_Standard { ColumnWidth = view.width, maxOneColumn = true }; // Otherwise it starts a second column, out of sight, whenever the content grows.
        list.Begin(view);

        list.CheckboxLabeled("Let the AI tell the story", ref settings.aiOn, "When off, the stand-in storyteller runs the game and no AI is asked. What is already planned still happens.");
        Choose(list, "AI service", settings.Service.Label, Service.All, each => each.Label, each =>
            {
                if (each == settings.Service) return;
                (settings.service, settings.model, settings.customModel, settings.program) = (each.Id, each.DefaultModel, "", "");
                installed = null;
            },
            "With a plan, the mod starts that company's own program on your computer, signed in as you. A local model is free, and nothing leaves your computer. With an API key, you pay the service for each request.");
        var service = settings.Service;
        if (service.Program != null)
        {
            string program = settings.ProgramPath;
            list.Label(program != null ? $"{service.Name} found: {program}" : $"{service.Name} was not found on this computer. Install it and sign in, or enter where it is under \"Show advanced settings\".");
        }
        else
        {
            if (service.Local)
            {
                settings.address = list.TextEntryLabeled("Address", settings.address).Trim();
                list.Label("Ollama uses http://localhost:11434/v1, LM Studio http://localhost:1234/v1. Set the context length there to 32,000 tokens or more. Bigger models tell better stories, small ones make more mistakes.");
            }
            ApiKey(list, settings);
        }
        list.GapLine();

        if (service.Local)
        {
            if (list.ButtonTextLabeledPct("Model", installed != null ? "Looking..." : settings.model == "" ? "Choose" : settings.model, 0.6f, TextAnchor.MiddleLeft)) installed ??= WebAi.Models(settings.Address, settings.Key);
            if (installed is { IsCompleted: true })
            {
                var names = installed.Result.Where(name => Settings.ModelName.IsMatch(name)).ToList();
                installed = null;
                if (names.Count > 0) Find.WindowStack.Add(new FloatMenu(names.Select(name => new FloatMenuOption(name, () => settings.model = name)).ToList()));
                else Messages.Message("No models were found at this address. Start Ollama or LM Studio and download a model there first.", MessageTypeDefOf.RejectInput, historical: false);
            }
        }
        else Choose(list, "Model", ModelLabel(settings.model), service.Models.Select(each => each.id), ModelLabel, value => settings.model = value,
            service.Id == "claude" ? "Haiku is fastest and uses the least of your plan, then Sonnet, then Opus. Fable is the most capable and uses the most. \"Newest\" moves on by itself when a new version comes out."
            : "From small to large. Small models are faster and use less, large ones tell better stories. You can enter any other model under \"Show advanced settings\".");
        CallLimit(list.GetRect(30), settings);
        list.Gap(list.verticalSpacing);
        settings.planDays = Mathf.Round(list.SliderLabeled($"In-game days between plans: {settings.planDays:0.#}", settings.planDays, 0.5f, 3, 0.6f, "Shorter means a story that reacts faster, and more calls.") * 2) / 2;
        list.GapLine();

        Choose(list, "How harsh the story may be", settings.harshness.ToString(), Enum.GetValues<Harshness>(), value => value.ToString(), value => settings.harshness = value,
            "Limits how strong events may be and how often big threats may come. Your difficulty setting still counts too.");
        list.Label($"Now: events up to {settings.MaxStrength:P0} of normal strength, big threats from day {settings.FirstBigThreatDay:0} and at least {settings.DaysBetweenBigThreats:0.#} days apart.");
        Choose(list, "Stand-in storyteller", settings.StandIn.LabelCap, DefDatabase<StorytellerDef>.AllDefs.Where(def => def.listVisible && def != Catalog.Ours).OrderBy(def => def.listOrder),
            def => def.LabelCap, def => settings.standIn = def.defName, "Takes over whenever the AI is not available.");
        list.GapLine();

        list.CheckboxLabeled("Custom events (experimental)", ref settings.customEvents, "The last resort: when neither the game's events nor the AI's own mix of them can do what the story needs, it invents a new event, days ahead. It is written as program code, may only use an approved part of the game, and is rehearsed in a hidden copy of your colony first. Only what passes ever happens.");
        if (settings.customEvents)
        {
            if (!service.Local) Choose(list, "Model that writes them", ModelLabel(settings.CustomModel), service.Models.Select(each => each.id), ModelLabel, value => settings.customModel = value,
                "Writing code is harder than planning, so a stronger model gets there with fewer tries.");
            list.Label("Each one takes several requests. During a rehearsal a second copy of the game runs in the background without a window: it needs memory, and your game may be a bit slower for a few minutes. Your game stops for a moment before each one, as when it saves. They are only written while less than half of the request limit is used.\n"
                + "Just before such an event starts, the game is saved as \"Before a custom event\", except in commitment mode. Load that if you don't like what happened: the event won't come again. Switching this off also ends one that is going on.");
        }
        list.GapLine();

        list.Label("The AI also decides these. Unticked ones are left to the game's own dice.");
        foreach (var (kind, label) in Rolls.Kinds)
        {
            bool on = !settings.leftToGame.Contains(kind);
            bool before = on;
            list.CheckboxLabeled(label, ref on, 12);
            if (on == before) continue;
            if (on) settings.leftToGame.Remove(kind);
            else settings.leftToGame.Add(kind);
        }
        list.GapLine();

        list.CheckboxLabeled("Show advanced settings", ref advanced);
        if (advanced)
        {
            Choose(list, "Reasoning level", Settings.Efforts.First(each => each.id == settings.effort).label, Settings.Efforts, each => each.label,
                each => (settings.effort, settings.timeoutSeconds) = (each.id, each.seconds),
                "How long the AI thinks before it answers. Higher can give better thought-out stories, but every plan takes longer and costs more. A model that doesn't know the level uses the nearest one or its own. The colony lives on without new events meanwhile.");
            list.Label($"Now: an answer may take up to {settings.Timeout.TotalSeconds:0} seconds.");
            settings.model = list.TextEntryLabeled("Exact model name, for one that is not in the list above", settings.model).Trim();
            if (!service.Local && !Settings.ModelName.IsMatch(settings.model)) list.Label($"That can't be a model name, so {ModelLabel(service.DefaultModel)} is used.");
            if (service.Program != null) settings.program = list.TextEntryLabeled($"{service.Name} location (empty = find it for me)", settings.program);
            list.Gap();
            list.Label("The most the AI is told about your colony. More detail gives it a better picture, but every plan costs more, and a local model needs a longer context length.");
            settings.peopleListed = Slide(list, "People", settings.peopleListed, 5, 100, tooltip: "Colonists come first, then prisoners. The AI can still look up someone who is left out.");
            settings.factionsListed = Slide(list, "Factions", settings.factionsListed, 5, 60);
            settings.settlementsListed = Slide(list, "Settlements nearby", settings.settlementsListed, 3, 40, tooltip: "The nearest ones of other factions come first.");
            settings.activeQuestsListed = Slide(list, "Active quests", settings.activeQuestsListed, 3, 40);
            settings.recentDays = Slide(list, "Days of recent events", settings.recentDays, 3, 20, tooltip: "The AI keeps only a short summary of what is older.");
            settings.eventsListed = Slide(list, "Events to choose from", settings.eventsListed, 50, 400, 10, "Mostly matters with many event mods. When not all fit, every plan gets a different mix.");
            settings.questsListed = Slide(list, "New quests to choose from", settings.questsListed, 10, 200, 10);
        }
        height = list.CurHeight + 10;
        list.End();
        Widgets.EndScrollView();
    }

    // Pasted instead of typed, so the key is never on screen, for example in a stream.
    private static void ApiKey(Listing_Standard list, Settings settings)
    {
        string key = settings.Key;
        string now = key == "" ? settings.Service.Local ? "none (usually not needed)" : "none yet" : key.Length > 12 ? "saved, ends in " + key[^4..] : "saved";
        if (!list.ButtonTextLabeledPct($"API key: {now}", "Change", 0.6f, TextAnchor.MiddleLeft, null, "Kept as plain text in this mod's settings file on your computer, and only sent to this service. Don't share that file.")) return;
        Find.WindowStack.Add(new FloatMenu(
        [
            new FloatMenuOption("Paste from the clipboard", () =>
            {
                string pasted = (GUIUtility.systemCopyBuffer ?? "").Trim();
                if (pasted.Length is > 0 and <= 500 && pasted.All(c => c is > ' ' and <= '~')) settings.Key = pasted;
                else Messages.Message("There is no API key on the clipboard. Copy it first.", MessageTypeDefOf.RejectInput, historical: false);
            }),
            new FloatMenuOption("Remove", () => settings.Key = ""),
        ]));
    }

    private void CallLimit(Rect row, Settings settings)
    {
        TooltipHandler.TipRegion(row, "A plan usually takes one or two requests. When the limit is reached, the stand-in storyteller takes over until requests are free again.");
        Verse.Text.Anchor = TextAnchor.MiddleLeft;
        Widgets.Label(row.LeftPart(0.6f), $"Most requests to the AI (used in the last {settings.callPeriod.ToString().ToLowerInvariant()}: {settings.CallsUsed})");
        Verse.Text.Anchor = TextAnchor.UpperLeft;
        var right = row.RightPart(0.4f);
        Widgets.TextFieldNumeric(right.LeftPart(0.35f), ref settings.callLimit, ref limitText, 1, Settings.MaxCallLimit);
        if (Widgets.ButtonText(right.RightPart(0.6f), PeriodLabel(settings.callPeriod)))
            Find.WindowStack.Add(new FloatMenu(Enum.GetValues<Period>().Select(each => new FloatMenuOption(PeriodLabel(each), () => settings.callPeriod = each)).ToList()));
    }

    private static string PeriodLabel(Period period) => $"per real {period.ToString().ToLowerInvariant()}";

    private static string ModelLabel(string id) => Settings.Current.Service.Models.FirstOrDefault(each => each.id == id).label ?? id;

    private static int Slide(Listing_Standard list, string label, int now, int min, int max, int step = 1, string tooltip = null) =>
        Mathf.RoundToInt(list.SliderLabeled($"{label}: {now}", now, min, max, 0.6f, tooltip) / step) * step;

    private static void Choose<T>(Listing_Standard list, string label, string now, IEnumerable<T> options, Func<T, string> name, Action<T> pick, string tooltip)
    {
        if (list.ButtonTextLabeledPct(label, now, 0.6f, TextAnchor.MiddleLeft, null, tooltip))
            Find.WindowStack.Add(new FloatMenu(options.Select(option => new FloatMenuOption(name(option), () => pick(option))).ToList()));
    }
}
