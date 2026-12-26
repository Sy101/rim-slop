# Unwritten: AI Storyteller, handoff

**Goal:** a RimWorld 1.7 mod where an LLM is the storyteller (game master), running on the player's own AI subscription, or on an open model on their own computer.

**Status (24 December 2026):** The AI runs the whole story in the game (build order steps 1 to 6), and the player chooses which AI. Three separate attempts were built and compared (pull requests 4, 5 and 6). This is the combined version: attempt A with the best parts of B and C. Not proven yet: long games and balance.

## What we found

### RimWorld 1.7
- It replaced Unity with Ludeon's own engine, Waylith, on .NET 10. Many older modding guides are out of date.
- Mods target `net10.0` and reference `Assembly-CSharp.dll`, `UnityStubs.dll` and `Waylith.dll`. Building needs the .NET 10 **SDK**, not just the runtime.
- Harmony 3 is needed to catch the game's own dice rolls. Without it the whole mod stays off (`LoadFolders.xml`).
- A storyteller is a `StorytellerDef` (XML) with a list of components. A custom `StorytellerComp` overrides `MakeIntervalIncidents` and returns `FiringIncident`s. Check `incident.Worker.CanFireNow(parms)` first.

### RimAgent, for inspiration only
[Source](https://github.com/RedstonePanda00/RimAgentOrca), MIT licence, read at commit `f380162`. We read the main parts, not all 35,000 lines, and did not run it.

- Every 4.8 in-game days, starting on day 5, the AI plans a batch of events. The mod validates and schedules them.
- Built-in AI needs an API key (DeepSeek, OpenAI, Gemini or OpenAI-compatible).
- Claude Code or Codex can connect over MCP and plan events without an API key.

Gaps our mod should avoid:
1. **The agent must stay open.** The mod can't wake it, so it has to keep polling, which could use a lot of the player's plan.
2. **The AI isn't fully in charge.** The storyteller XML also runs the normal raid, disease, trader and quest generators.
3. **Limited choices.** It uses existing events only, with strength limited to 0.75-1.25x.

### Running on a Claude plan
One small test decision each on Haiku and Sonnet took about 3 seconds through headless Claude Code. A real colony summary will be larger. Flags used:

```
claude -p --model haiku --effort low --safe-mode --tools "" --strict-mcp-config --no-session-persistence --system-prompt "<storyteller rules>" --input-format stream-json --output-format stream-json --verbose --json-schema "<schema>"
```

The report goes in as one JSON line on the input. The answer is in the `structured_output` field of the line with `"type":"result"`.

### Other AI services
Checked on 24 December 2026. The list is in `Service.cs`.

| Route | How | Tested |
|---|---|---|
| Claude plan | Claude Code | Real plans in the game |
| Claude Code with a key or cloud service | Claude Code | Only the sign-in check. No real plan yet, because that needs a key |
| ChatGPT plan | Codex (`codex exec`), 0.180 | Real plans from a real report, outside the game: 6 to 10 s |
| Google AI plan | Antigravity (`agy`), 1.6.4 | Only until the sign-in. No real plan yet |
| Open model on this computer | Ollama or LM Studio, over their OpenAI-style web API | Real plans with Ollama and `qwen3:8b`, outside the game: 16 s on an RTX 5070 Ti. LM Studio not tested |
| API key: OpenAI, Qwen, Mistral, DeepSeek, OpenRouter | The same web API | Addresses and error messages only. No real plan yet, because that needs keys |

- **Only the plan:** a key in the environment comes before the plan's login, without a word. For Claude Code that is everything named `ANTHROPIC_...` or `CLAUDE_CODE_USE_...`, for Codex `CODEX_API_KEY` and the `OPENAI_...` workload identity (0.180 ignores `OPENAI_API_KEY` and `OPENAI_BASE_URL`). `Programs.Run` removes them. `CLAUDE_CODE_OAUTH_TOKEN` and `CODEX_ACCESS_TOKEN` are plan logins and stay.
- **Claude Code with a key** (`claude-key`) is a service of its own. Anthropic doesn't want products that run Claude Code to restrict its sign-in methods, and nobody with a plan should pay for a key by accident. There nothing is removed, the settings files count, and a plan login is refused.
- **Risk warning:** every plan has one (`Service.Risk`), based on the company's terms on 26 December 2026. The player reads it before the plan is chosen (`UnwrittenMod.PickService`), and it stays in the settings. How sending works comes first, and the text says no more than what we found, without the age limits (decided on 26 December 2026). No warning for keys and local models.
- **Ask me before each request** (`askFirst`): on with a plan, otherwise off, until the player decides (`Settings.AskFirst`). The player sends each request with a click, so that it is not automated. That this makes it allowed is hearsay, not something a company wrote, so the texts don't claim it. The click for a new plan comes before the report is written, so the report is fresh. Lookups, corrections and custom events need one each. A lookup or correction waits half a day of the game at most, and what waits is dropped when the player chooses another service, so a click never reaches the old one. A talk that waits for a click doesn't count as the AI being in charge.
  Its letter is only among the game's letters while they are drawn (`SendLetterHook`), never in the archive or the save. Other mods read both for what happened in the colony, and RimTalk's colonists would talk about it.
- **Who is asking:** `CLAUDE_CODE_ENTRYPOINT` and `CODEX_INTERNAL_ORIGINATOR_OVERRIDE` name the mod, as T3 Code does with its own name. Both are undocumented.
- **Claude Code's settings files** can hold a key or another address too, and `claude auth status` doesn't show the address, so on the plan both calls get `--setting-sources ""`. A proxy that is set only in those files is then ignored as well. An administrator's settings still count.
- **Sign-in check:** before each request and for the connection test, `claude auth status` (JSON), `codex login status` (on the error output) or `agy login --status`. It costs no request. `codex login status` never mentions `CODEX_API_KEY`.
- **Setting up:** the welcome window and the **AI** page lead there. Until the player chooses something (`Settings.Untouched`), no AI is asked. Only a local model at the usual address of Ollama or LM Studio is chosen for them (`Service.OnThisComputer`), never a plan or a key (decided on 26 December 2026).
- **Signing in** is a command the player pastes into a terminal (`Programs.SignInCommand`), never a button of ours, because Anthropic doesn't let others offer Claude login. It has the whole path, because Claude Code's installer doesn't always put its folder on the PATH.
- **Pages to get a program or a key** are in `Service.Page`, checked on 25 December 2026. The key pages are behind a login, so we only know them from each service's documentation.
- **Trying again:** what cost no request (no program, no key, signed out) is tried again every 4 hours of the game, real failures wait longer each time. Closing the settings tries at once, because the game then calls `Mod.WriteSettings`.
- **Codex** has no single switch for "no tools", so we turn off each one. It stops at a switch it doesn't know, so a very old Codex has to be updated.
- **Antigravity** has no place for rules, so they go in front of the report. The reasoning level is part of the model name. Signed out, it opens the browser at every try, so the sign-in check matters most there. Whether a key can replace its plan is not known. Google's [terms](https://antigravity.google/terms/) allow headless use of the unmodified program, but not as a "raw model proxy", and what we do is close to that. Users [report suspensions](https://discuss.ai.google.dev/t/212134) after similar use, but it stays, with a warning (decided on 25 December 2026). Google says a suspension is for Antigravity only, not the whole account. T3 Code uses `agy acp` instead, which Google's forum support [called permitted](https://discuss.ai.google.dev/t/192027). The older Gemini CLI is left out: its terms call this a violation.
- **Local models:** Ollama lets a model read only 4,000 tokens on graphics cards under 24 GB, and silently drops the rest, rules included. The mod notices and says so. `qwen3:8b` makes more mistakes than the big models, such as an event without a name.
- **Web API:** models differ in which reasoning levels they accept. If one refuses, the mod asks again without the extras.
- **No Gemini key** (removed on 26 December 2026): Google's [terms](https://ai.google.dev/gemini-api/terms) say the API is not for consumer use, not for apps that people under 18 are likely to use, and only for paid keys in the EEA, Switzerland and the UK. OpenRouter still has Google's models, under its own terms, which we have not checked for this.
- **Alibaba's Coding Plan** forbids use outside coding tools, so it is not offered.
- **API keys** are kept as plain text in the mod's settings file, never in a save or a log.

## Approach

We write our own mod from scratch. RimAgent is only a source of ideas: we don't copy or build on its code.

### What the game already gives us
Checked in the 1.7.5041 game code.

- **The AI can be in charge.** The usual raids, diseases and traders only run if a storyteller lists them, so ours doesn't. We still inherit `BaseStoryteller`, which adds the game endings, DLC quests and a few special events such as infestations from deep drilling. `<comps Inherit="False">` would remove those too, including the endings. Active quests can also trigger their own events.
- **Regular checks.** The game calls each component every 1,000 ticks, 60 times per in-game day.
- **Don't use the game's event queue.** If an event in `Find.Storyteller.incidentQueue` throws, it is never removed: it throws again every tick and stops the rest of `StorytellerTick`. We need our own small scheduler that runs each event in its own try/catch.
- **`CanFireNow` is cached per tick.** It ignores the parameters on a second call in the same tick, so checking one event for two targets can give a wrong answer. Spread checks over ticks and catch errors from modded events.
- **Events that say yes and do nothing.** `IncidentWorker.TryExecute` returns true without running if the event has `requireColonistsPresent` (traders, visitors, refugee pods and more) and no free colonist is on the map. We ask that ourselves first (`Catalog.NobodyThere`), so such an event waits, and is not written down as if it had happened.
- **AI-written letters.** `IncidentParms.customLetterText` only works on some events, and others show its `{BASETEXT}` mark to the player. So we put the AI's words on the first letter that arrives while the event runs (`Recorder.cs`).
- **Other mods are never named in the code.** `OtherMods.cs` and `Recorder.cs` go by what a mod's content and code do:
  - An event is in the AI's list as long as its mod gives it a chance, asked at every plan. One that would bring just any quest is left out, because the AI picks quests by name.
  - An event counts as happened only if something is new: the game numbers all things, letters, conditions and quests, and `Traces` compares the numbers. If all it did is open a window that stops the game, the AI's words, the rest of its steps and other plans wait for the player's answer.
  - An event of the AI or the backup storyteller that logs or throws an error failed if the player could notice nothing new (`Seen`). An error alone doesn't count, because many mods log some in events that work. One that threw isn't offered again until the game is restarted.
  - A quest that breaks while it is made is refused at `QuestManager.Add`, because the game starts it half-built. A broken one that a mod started by itself stays, but `Quest.IncreasesPopulation` no longer throws for it (`PopulationHook`), which would stop every other quest.
  - The game's dev tools and many mods look for an `OnOffCycle` or `RandomMain` part in the storyteller, to ask how strong a raid should be. Ours has `StorytellerComp_Silent` for them, which never starts anything.
  - Mods that work out the strength themselves call `DefaultThreatPointsNow` or override `ResolveRaidPoints`. While an event of the AI runs, the first is scaled and the second is limited to what the AI chose.
  - A storyteller's special rules are code that reads `Storyteller.def`. In the assemblies that a storyteller of a mod brings along, these reads give the backup storyteller while ours is active (`SeeBackup`). The rest of the game, and every other mod, still sees ours.
  - Kinds of passion are described with the game's own `GetLabel` and `GetLearningFactor`, which a mod has to change anyway to show its own.
- **Raid strength has a floor.** Below `StorytellerUtility.GlobalPointsMin()` a raid can't pay for one raider and silently fails, which hits young colonies.
- **A faction that is set is not checked.** With `IncidentParms.faction` filled in, `CanFireNow` skips the game's own test of who can come. A raid by someone who isn't hostile then silently becomes somebody else's, and one with fewer points than the faction needs logs an error. So we ask `FactionCanBeGroupSource`, the least points and the raid strategies ourselves (`Arrivals.cs`).
- **Many events ignore the faction:** orbital traders, everything that meets caravans, the tribute collector, shamblers and the ritual siege. There is no flag for it. `Catalog.TakesFaction` reads the worker's code: it must build on the game's raids or neutral groups, and no class on top of them may write `parms.faction`.
- **Reacting to disasters.** Components receive `Notify_PawnEvent`, for example when a colonist is hurt or lost.
- **Fallback.** `Storyteller.MakeIncidentsForInterval(comp, targets)` is public, so we should be able to run a normal storyteller's components when the AI is unavailable. Not tested.

Components don't save their own data, so our memory of the story belongs in a `GameComponent`.

### Structure
All C#, inside the mod, with no helper program:

- `Recorder.cs` notes what happens, `Briefing.cs` turns it into a size-limited report, `Protocol.cs` holds the rules and the answer format. `Character.cs` writes what the AI reads about people.
- `Defences.cs` describes how strong the colony is, `Fights.cs` writes down how each fight went.
- `Conversation.cs` runs one planning talk. `Service.cs` lists the AI services, `Programs.cs` starts Claude Code, Codex or Antigravity in the background, `WebAi.cs` asks local models and API services.
- `Steps.cs` checks and runs the building blocks, `World.cs` those for the world map, `Arrivals.cs` who comes with an event. `Catalog.cs` finds every event and quest, also from other mods.
- `GameMaster.cs` decides when to plan, runs what is due, holds dice rolls, remembers past threats and brings in the backup storyteller.
- `Rhythm.cs` reads the backup storyteller's pace, `StorytellerScreen.cs` adds its choice to the game's own screen.
- `Prayers.cs` is how the player turns to the storyteller, and how it answers.
- `Rolls.cs` catches the game's own dice. `Settings.cs` and `StoryTab.cs` are what the player sees.

### Rules the checker enforces
- What comes within a day must be possible now. Later steps and consequences of a choice only need to exist.
- Big threats keep their distance, delays counted. What the player chooses themselves is exempt. This is asked again when a planned one is due, because the backup storyteller, a quest or a mod may have sent one since. It then waits up to half a day (a custom event two days) and is dropped after that.
- Settlement changes do the same: 3 days apart. A settlement stays if it is its faction's last one, if a quest, a trade request, pods or a player's caravan on their way need it, or if it has a map open. No new one closer than 7 tiles, or with 12 already within 27 tiles. At most 3 camps within 27 tiles. This holds for later steps too, and is asked again when the step runs.
- A faction the AI names for an event must be able to come: checked for what comes within a day, and again when it runs. A later one, or one whose goodwill an earlier step changes, may still change sides. If it can't come in the end, nobody comes in its place, because the letter names it. A raid gets the least points the faction needs, up to the strongest event allowed.
- How a raid attacks (`tactic`, `arrival`) can be chosen only together with a faction, from what the game would allow that faction with those points.
- The last choice of a letter is always free. Its window can't be put off forever, so a colony with nothing would be stuck.
- When someone dies, is taken, sold, released, banished or sent to another faction in a pod, plans and open letters about them are withdrawn. Parts that don't name them stay, but a choice that names them or has no effect left goes, and so does a letter left with fewer than two choices or no free last one.

### Difficulty and rhythm
Decided: no difficulty setting of our own. There was one (Harshness), and it counted on top of the game's. A personality ([below](#personalities)) leans within these limits and never moves them.

- **Strength** comes from the game's difficulty. `StorytellerUtility.DefaultThreatPointsNow` already contains its `threatScale`, so strength 1 is what the game itself would send.
- **Rhythm** comes from the backup storyteller, read from its def and not from its name, so storytellers of other mods work. `Rhythm.cs` knows the timers `OnOffCycle`, `RandomMain`, `CategoryMTB` and `SingleMTB` that count for the player's home. A mod's own class with the same fields as `OnOffCycle` or `RandomMain` is read like it, but only if the storyteller has none of the game's timers for that size of threat. Without any of these for big threats, Cassandra's are used and the report says so.
- **Hard limits** are few: the first big threat (`minDaysPassed`), the least gap (`minSpacingDays`, or `offDays` if there is at most one per cycle, never under a day) and the strongest event (1.3, or the top of `randomPointsFactorRange`). The rest is a reference that the AI may leave for the story.
- **The gap also depends on the difficulty:** 3 days divided by `threatScale`, between 1 and 6, or the backup storyteller's own if that is longer. With Randy's single day, a fake AI that always attacked nearly wiped out a colony in 12 days.
- **Randy's average** is one big threat every 7.1 days. His weights alone would give 8.9, but after 13 days without one (`maxThreatBigIntervalDays`) his next event is always a big threat. A simulation gave the same.
- **The choice** is on the game's storyteller screen, below our description. The game creates the colony's `Game`, with its components, before that screen opens, so the choice goes straight into `GameMaster` and is saved with the colony. The last one is kept in the mod settings as the default. A mod that replaces that screen hides the choice, and the default counts.
- **Without the mod** the colony goes on with it: the save names the backup storyteller as the game's own, and ours in a node beside it (`SavedStoryteller` in `GameMaster.cs`), which only the mod reads. Tried on 25 December 2026 with saves full of our letters, plans and moods: without the mod they load, play 3 days with events, and after saving again nothing of ours is left. Before this, the storyteller was empty and every tick gave errors.
- **Past threats:** the game keeps only the last big threat of each map, and none for caravans. `GameMaster` keeps the last 50, whoever sent them and wherever they were, and all of them count for the gap.
- **No stacking:** after a big threat of the AI, the backup storyteller's are skipped until the gap is over. Its own may come as close to each other as it likes.

### Personalities
Decided: each personality is a storyteller of its own on the game's screen. The game then shows, chooses and saves it, and another mod can add one in XML alone.

- **What makes one of ours** is the extension `Personality` on the `StorytellerDef` (`Catalog.IsOurs`). All share the parent `UnwrittenStoryteller` with its components. `Catalog.Ours` is only the plain one, whose personality the player can write. That text is saved with the colony, and the last one is the default for the next.
- **Its portrait** can be the player's too (`Portrait.cs`). The file window is the engine's own (`Waylith.Windowing`), so it works on every system. A copy cut to 580 x 620 goes to `UnwrittenPortraits` in the save data folder, named after its content. The colony saves that name, and without a file, a storyteller the player wrote gets the plain hooded figure (`Placeholder.png`), and the balanced one keeps the portraits of the muffalo. The left edge of the large one is faded out, because the game writes its text over it. The engine reads only PNG and JPG, and ignores the rotation a phone notes in a photo.
- **Only text for the AI,** under "WHO YOU ARE" in the rules (`Protocol.RulesFor`). What holds for everybody stays in the rules: a way out, never destroying the colony, the limits. What was a matter of taste there ("fair, not kind", the dry narrator) is now the balanced personality (`Protocol.Balanced`).
- **They want different things** instead of being five steps of difficulty: feel at home, a tale, a laugh, a worthy opponent, suffering. Each text says the same things: what it sends, how it leans on threats in numbers, a struggling and a thriving colony, held rolls, voice.
- **Letters** take on the voice but never say "I", because the storyteller isn't part of the world. The one exception is its answer to somebody who [spoke to it](#speaking-to-the-storyteller). In the reasons under **Story** it speaks for itself. The writer of custom events gets the personality only for the voice of the letters.
- **After a switch** the plans and notes of the one before stay, and the new one is told to drop what doesn't suit it. It plans soon after the switch, at the earliest 6 hours after the last plan.
- **The backup storyteller** has no personality.

### Speaking to the storyteller
Decided on 25 December 2026: inside the story it is a higher being the colony can turn to. Writing to it as a player breaks the immersion, so that is a setting and off by default.

- **A prayer:** a button on a colonist, once a day. With Ideology only on the leader and the moral guides, unless the player lets everyone. Without Ideology nobody has such a role, so everyone can. The answer comes with the next plan, so it costs no request.
- **A ritual** that went well, also from other mods, brings a letter that opens the same window (a hook on `RitualOutcomeEffectWorker_FromQuality.GetOutcome`; trials and rituals without an outcome don't pass there). The next plan then comes earlier, at most one every 6 hours.
- **Writing directly:** the page **Talk** in the Story tab. Each message is a request with the whole report, and makes a plan like any other. It never shares an answer with a prayer, and stays out of the colony's history.
- **What the AI gets:** what was said is in its report under SPOKEN TO YOU, between « and ». The rules for answering and the field `answer` are only sent then (`Protocol.AnswerRules`, `WithAnswer`). The answer is checked as a letter step, so a deal follows the same rules as any letter with choices.
- **Not a wishing well:** the player's words are a wish and never an order, and the limits hold. The storyteller owes nothing and gives nothing for free, unless its personality is generous or the need is dire. In the first version Jasper sent ten gold as a joke when asked for ten thousand, and that was too accommodating.
- **It can ignore them:** `ignore` in the answer. The player then gets a letter that says only that, or "(ignored you)" under **Talk**. An answer that stays broken after the correction looks the same.
- **Tried and left out:** a shrine for offerings, because a deal can be made in a prayer. It is in the history of the pull request.
- **Known limits:** a promise such as "no raiders this week" only lives in the AI's notes, nothing enforces it. No building block can send somebody with a certain skill.

### More than one colony
- The main colony is the one with the most colonists, so it can change at any time. A plan, a letter and what comes of them keep the id of the colony they were made for (`Colony.HomeOf`). "home" in a step means that colony.
- If that colony is gone, the main one takes over. A gravship destroys the map it leaves, also the last one, so there may be no map at all during the flight. With a grav anchor the old map stays. If it is still a home of the player, plans and prices stay there, even with nobody on it.

### Settings
Three pages: **AI** (which one, how often), **Story** (what the AI decides) and **Advanced** (fine-tuning). Each fits without scrolling, and the test checks that. Only Advanced scrolls a little while custom events are switched on. New settings go on the page that fits, with a grey line below only if the player needs it to choose. Everything else is a tooltip.

- **AI service and model:** a list of models for each service. Under Advanced any other name can be typed. All ten of Claude Code were tried on 24 December 2026 (Claude Code 2.1.358).
- **Plan limits:** bars below the model, asked once each time the settings open. The programs say it themselves, without a request (`Programs.PlanLimits`): Claude Code through the control request `get_usage` (experimental, tried with 2.1.358), Codex through `codex app-server` (tried with 0.180.0), with the provider and addresses fixed because it reads the player's settings file. A limit for one model only shows while that model is used for something. Antigravity has `agy usage --json`, but its fields are not documented and we could not try it.
- **Request limit:** a number per real hour, day or week, counted back from now.
- **Which model does what (advanced):** every request belongs to a job: planning (with its lookups, and the chapters) or correcting a plan, and with the add-on also writing a custom event or fixing one. Each has a model and a reasoning level (`Settings.Planning`, `Correcting`, `CustomEventsSettings.Writing`, `Repairing`). Left alone, correcting follows planning and fixing follows writing. All use the same service. Changing the service clears the models.
- **Reasoning level (advanced):** `--effort`. Each level has its own time limit, and code gets at least 400 seconds. One plan took 8 s (Sonnet, low), 22 s (Sonnet, high), 64 s (Sonnet, max) and 203 s (Opus, max). At full game speed that can be more than a day, so events are timed from when the answer arrives.
- **Report size (advanced):** the most people, factions, settlements nearby, active quests, days of recent events, events and new quests the report lists. The size limit of each part grows with its setting. With everything at the maximum the report stays under about 100,000 characters.

### Problem report
The button **Copy problem report** in the Story tab (`ProblemReport.cs`). It is always there, on every page, and the alert "AI storyteller away" leads to it.

- **What is in it:** the state of the mod, the last decisions, the mod's own lines from the game's log, and the last request with its answer. A lookup or correction repeats the whole talk, so one request is enough. The rules are left out: they are the same for everybody with this version, except for the personality and what the add-on adds. An answer that could not be read is in it word for word (`heard` in `Programs.Ask` and `WebAi.Ask`).
- **The one that failed stays,** next to the last one: the mod tries again by itself, and that would push it out before the player looks.
- **Private:** everything goes through `Text.WithoutPrivate` before it is cut to length: the saved keys, keys and tokens from the environment, whatever looks like one, mail addresses, the user name, and any name in a path under `Users` or `home`.
- **60,000 characters at most,** cut in the middle of a part, because GitHub takes 65,536 in an issue. It is written as a code block, or every #12 would become a link there.
- Requests are only kept in memory. After a restart, only the state, the decisions and the log are left.

### Who controls what
Decided: the AI controls everything that can happen, unless a mod or quest forces an event at that moment.

- **Storyteller events and new quests:** only the AI starts them. Our storyteller inherits `BaseStoryteller`, but has its own list of components (`Storyteller.xml`): the game endings, one-time story quests and direct consequences such as drilling infestations. Its randomly timed components (work sites, epic quests, beggars, pilgrims, Gauranlen pods, Polux trees, noxious haze) are left out, so the AI decides those too.
- **Exceptions that come by themselves,** as with every storyteller of the game, also while the AI is in charge. The backup storyteller skips them, so nothing comes twice:
  - the raids while the ship starts up. The AI can plan no big threat for that time, as the game's storytellers send no others either. One that was planned before is skipped. These raids count as past threats, so the AI knows of them,
  - the man in black, when no colonist is left standing. The AI can't send him, because he comes at most every 60 days,
  - allies who help in a fight (`AlliedHelp.cs`). The AI can send them too. The game's component picks its moments all over the year, which meets only a few percent of the fights. Ours throws its dice every 1,000 ticks of high danger, at most once every 2 days. In nine raids timed in the game that means help in about half of them: 10 to 30 percent of the quick ones, most of the sieges.
- **The game's own random rolls:** mental breaks, weather, inspirations, parties, prison breaks, slave rebellions, social fights, random illness and breakdowns. These don't go through the storyteller, so each kind needs its own Harmony hook. A roll becomes a proposal that the AI can release, delay, change or drop. The AI can also start one itself.
- **Mental breaks can't be held forever:** the AI can delay one by up to two in-game days. After that the game's normal roll takes over, so bad mood still matters.
- **The world map:** the AI can make two other factions hostile, neutral or allied, destroy a settlement, let another faction take it, found a new one near the colony, and set up a camp the player can raid. The game does all of this silently, so each step sends its own letter with a link to the place. Relations with the player stay with the goodwill step. Raid sources and condition causers are left out, because they attack outside our threat spacing.
- **Forced events:** anything a mod, scenario or accepted quest starts directly goes ahead. One hook on `IncidentWorker.TryExecute` records most of them, and the AI plans around them. We can't tell a mod's scripted event from its private random timer, so both count as forced.
- **Direct consequences** such as wounds, starvation and fire spreading stay with the game.
- **AI unavailable:** the backup storyteller and the game's own rolls take over.

### Other mods' events
Read every `IncidentDef` and `QuestScriptDef` when the game loads and hard-code none. In a library of 1,416 installed mods, 64 add about 278 events on top of the 91 in the base game and DLCs. Almost none have a description, so send name, letter text, category and source mod. Leave out events with a base chance of 0 by default, because their mod normally starts them itself.

### Custom events: recipes
Decided: the AI writes events as data, not code. A recipe is a list of steps made from building blocks we write and test (letter with choices, any event, items, illness, faction relations, settlements, camps, weather, delay). The consequences sit inside each choice.

- **Check:** all names exist, strength is within limits, it fits the current colony.
- **Repair:** on failure, send the errors back once, then fall back to a normal event.
- **Run:** each step is isolated. Recipes are stored as text in the save.

Tested outside the game on a made-up colony: linking steps by ID gave 2 of 6 valid recipes, nesting them inside choices gave 4 of 6. The checker caught every bad one.

### Custom events written as code (an experimental add-on)
Decided on 25 December 2026: a mod of its own (`custom-events/`). It compiles code while the game runs and starts a hidden second game, which looks suspicious while fake mods with malware are appearing on the Workshop (since 30 November 2026). So Unwritten itself ships without a compiler and without any of this, and only the add-on carries the warnings. It is still off until the player switches it on.

- **How it joins:** `AddOn.cs` in Unwritten is a class that does nothing. The add-on puts `Workshop` in its place (`AddOn.Make`), adds the step `custom` to `Steps.Blocks` and names the models it uses. It sees Unwritten's internals (`InternalsVisibleTo`), so both have to be built and published from the same state. Steam may still update one before the other. So each build of Unwritten has a number (`NumberTheCode` in its project file), the add-on keeps the one it was built with, and stays off when they differ. Without that, one missing method in `Tick` would stop the whole storyteller.
- **Saves:** the add-on writes its node `workshop` into the data of `GameMaster`. Without the add-on nobody reads it there: the game reports an error for every class it can't find, also for a `GameComponent`. Plans with a step nobody knows are cancelled when the colony loads (`Steps.Known`). The game keeps old letters for a long time, so `LostLetters` turns the add-on's into ordinary ones. That is a patch and no `BackCompatibilityConverter`, because the game skips those when the mod list hasn't changed.
- **Its settings** are on the Advanced page of Unwritten, as decided by the user (`UnwrittenMod.AddOnPage`), but in a file of their own. Only when its version doesn't fit it has a page of its own, which says so. `Dialog_CustomEvents` comes up once after the welcome, says what the add-on does and leads to the switch.
- **Mod list:** without Harmony or Unwritten the add-on stays off (`IfModActiveAll`).

Recipes only combine what we built. As a last resort the AI may also invent an event of its own, which is real C# code. Decided order: events and quests of the game, then recipes, and code only if the heart of the idea is impossible with both. Made at least 3 days ahead, so there is time to test it:

1. **Idea:** a plan may contain `custom`: missing (what events and recipes can't do, no idea is taken without it), title, in_days (3 to 15) and the idea in words.
2. **Writing** (`EventWriter.cs`): a second talk, with its own rules (`EventProtocol.cs`) and model. The AI looks up what the game offers (`EventReference.cs` reads it from the running game, because models remember older versions) and sends one class, `Event : StoryEvent`.
3. **Check** (`custom-events/compiler/`, `Allowed.cs`): compiled with Roslyn in memory. The reference tables of the finished library may only name what is on the allow list: no files, network, processes, reflection or threads. This is the part that protects the computer, so read a type's members before adding it.
   `CheckWrites` reads the source and refuses changes to definitions and to the game's static fields (`GenAdj.CardinalDirections.Shuffle()`), which would last until the game is restarted. It follows a variable only to the value it is declared with. Of the static properties of allowed types only `Rand.Seed` can be set, and that is refused by name: check this again when adding a type.
4. **Rehearsal** (`Rehearsal.cs`): a hidden second copy of the game (`-headless`) loads a copy of the colony with the same mods, runs the event, saves and loads in the middle, tries every answer to the first question and looks for new errors, too many enemies or gifts, direct kills and slowdowns.
5. **Fixing:** problems go back to Claude, six times at most. Only what passes is put on the calendar (`Workshop.cs`).

- Approved code is stored in the player's config folder and the save only holds its fingerprint. So a save from someone else can't bring code, and on another computer the event is dropped.
- The event keeps nothing but texts in `Memory`, so its class never gets into a save.
- When it happens, the game is saved first ("Before a custom event"), a loop that never ends is stopped, and an error ends the event.
- They use the service the player chose. The models for writing and for fixing them can be set on their own.
- They may only use half of the request limit, the rest is for planning. After each one, made or given up, the next idea waits a week.
- Nobody plays in the hidden copy, so what depends on the player (rescuing, capturing) is not rehearsed, only the answers to letters are.
- In the hidden copy no storyteller sends anything, and the man in black stays away too. What comes by itself would count as the event's own: his gear made a good event "too generous".
- The hidden copy loads "autostart" by itself, which needs dev mode in its own Prefs. In a small colony it was ready after 10 s and used 1 GB instead of 2.
- `LongEventHandler` waits until the window is drawn, so never use it for something that must also work while the screen is locked. The hidden copy never draws, so it empties the text, otherwise the first autosave would block it forever.
- The hidden copy gets the settings of a mod only if none of its code names a network class (`CanGoOnline`), because API keys look like any other setting. So RimTalk, Camera+ and our own mod run with their defaults there. Any other file in the config folder stays behind too, also those a mod names itself.
- Not proven: big modded colonies, where the copy needs more memory and time, and mods that write outside the save data folder.

### Harness
A small loop of our own. The AI answers each round with either lookups (a colonist, a faction, an event search) or a finished plan. The mod answers lookups from the live game and sends back checker errors. Limit the rounds.

**People:** everybody has one line in the report. The lookup `colonist` gives the whole file of one person, up to 6,000 characters (about 1,500 tokens), or more on one topic with a word after the name ("#123 health"). It also finds prisoners, guests, visitors, faction leaders, relatives, the kidnapped and the dead, but steps can only be about the player's own people. The rules ask for it before the AI writes something personal. With RimTalk, the file also has the personality text of that mod, under the traits. It is not in the lines of the report, because those cost tokens with every plan. RimTalk's API has no call to read it (v1.4.10), so `Character.cs` looks for a condition with a text field named `Personality`. RimTalk gives somebody a personality when it first needs one, so it can be missing at first. `test.ps1` uses a stand-in for it, and with `-WorkshopMods 2009463077,3551203752` the real RimTalk (its checks passed with v1.4.10, without a key, so it sends nothing). In a small try with real answers (Sonnet, low effort, 3 for each of two opposite personalities and 3 without), every scene about a colonist fitted the personality.

**Language:** the last line of the report names the language of the game, and the rules say to write everything the player reads in it (`Briefing.Language`). Names, internal names and the JSON stay as they are. The AI writes people as "Rose #123" in every language. The number is removed before the player sees it, also next to letters of a language without spaces, and when the name has another ending (`Text.EndsWithName`). The mod's own windows and lines are still English.

**Broken mods:** every part, line and fact of what the AI reads is guarded on its own (`Briefing.Safely`). What throws is left out, with one warning in the log.

Claude Code is used only as "text in, JSON out", with its own tools switched off, so no MCP server is needed. Codex and Antigravity are used the same way.

Tested outside the game: 4 of 4 runs gave a valid recipe first time, in 8 to 13 seconds. Sonnet used one lookup round each time; Haiku used none.

### Saving tokens
Looked into on 26 December 2026, with real requests to Claude Code 2.1.358. The report is about two thirds of what a plan costs and the answer most of the rest. The rules cost next to nothing while they are cached, so shortening them, or sending parts of them only sometimes, is not worth it.

- **The same facts, written shorter:** a line of the report can begin with a heading and a tab. Lines with the same heading (a mod, a day) go below it together (`Briefing.UnderHeadings`). The size limits still count the heading for every line. Otherwise older entries would fill the room, and nothing would be saved. How factions stand with each other keeps a line per pair: with a line per faction, Sonnet left some out or added some. The day changes at midnight (`Briefing.Day`), not at 6 as the game counts from the start of a colony: under a heading, "4h" after the evening was taken for the next day.
- **Follow-ups:** what is added to a talk is a part of its own (`Programs.Ask`), because Claude's cache matches only whole parts. As one text that grows, the report was paid again with every lookup and correction. Each model and reasoning level has its own cache, so with another model for corrections it still is. The web services and the other programs still get one text.
- **Session title:** Claude Code sends the whole report a second time, to Haiku, to give the session a name. `CLAUDE_CODE_DISABLE_TERMINAL_TITLE` stops it.
- **Cache for 5 minutes, not an hour** (`CLAUDE_CODE_PROMPT_CACHE_TTL`): on a plan, Claude Code pays twice the price to keep something for an hour, and 1.25 times for 5 minutes. Only the rules are used again by the next plan. A plan comes about every 0.7 days of the game, which is 12 minutes at normal speed, 4 at fast and 2 at the fastest, pauses not counted. The input costs about a third less if the next plan comes within 5 minutes, and a little more if it takes longer.
- **Measured** on three saved colonies with few event mods, Sonnet at low effort, 18 plans each: 21,900 tokens in before and 13,900 after, 5.0 and 3.7 cents. Nearly all of that is the session title, because the report itself is only about 3% shorter there. All 36 plans were valid, and Sonnet answered questions about both reports equally well (863 and 867 of 882).
- **Not known:** how much a plan's limits count what is read from the cache. Anthropic doesn't say.

### What it costs with an API key
- **Tokens, not guesses:** every answer says how many tokens it used, also a useless one. Claude Code (`modelUsage`, with `costBasis`) and OpenRouter (`usage.cost`) report the amount too. For the others the price list is in `Costs.cs`, with its sources and date. Look the prices up again now and then, and when a model is added. Without a price only the tokens are shown.
- **"So far"** means every request to that service, in all colonies, since the first one counted. It is kept in the mod's settings: in a save, loading an older one would make spent money disappear.
- **Too low by:** requests that end without an answer (a time limit, a cancelled plan), because nobody says what they used. **Too high by:** discounts and free quotas.
- Not yet tried with a real key. The answers in the tests are from the documentation, and one amount is from a real Claude Code session.

### Memory
Each part has a size limit, so the briefing doesn't grow with the colony's age. What is left out is counted:

- **Chronicle:** the whole game in brief. The mod itself records deaths, births and marriages.
- **Recent days:** detailed events from the last 7 days (a setting). The AI condenses older ones into the chronicle during its normal planning call. What doesn't fit waits for the next one.
- **Colony now:** people, mood, food, wealth and threats, and a line for each other colony and caravan.
- **Story notes:** the AI's open plot threads, one line each with the day it began, up to 2,000 characters.
- **Its own plans:** what waits, with the steps still to come, and letters the player has not answered. What steps did without a letter (goodwill, mood, items, weather) goes into the log, and so do decisions about held rolls and cancelled plans.
- **Fights** (`Fights.cs`): one record per fight and map, looked at every 250 ticks. The last 5 are in the report, 40 are kept, and older ones are only counted.
  - A fight begins when the game itself sees a danger on the map, or prisoners break out. It ends after 750 quiet ticks, or 2,000 while somebody is still running away. That is shorter than the wait before the next plan, so the plan knows how it ended.
  - For another day it follows who is captured or dies of their wounds.
  - The verdict comes from the numbers only (`Fight.Judge`). A single mad animal, or a breakdown that harms nobody, leaves no record.
  - A mechanoid cluster that only guards its place counts once it attacks. How closed the walls are is left out, because there is no cheap and reliable way to tell.
- **Chapters:** short stories the player asks for, one request each. They are made from the full log, but only from the lines marked `told`: what the player saw too. The AI's decisions, cancelled plans and quiet events are in the log as well and must stay out, so a new kind of line is left out until it is marked.

Keep the full log in the save, but never send all of it. The game's own archive keeps only the last 200 unpinned messages.

### Build order
Steps 1 to 6 are done.

1. **Hello storyteller:** our own entry in the storyteller list that fires one fixed event. This proves building, loading and firing.
2. **Claude picks one event:** send a colony summary to `claude -p` in the background, check the answer, schedule the event and show the AI's letter. Never wait for the AI on the game thread.
3. **Safety:** fall back to a normal storyteller on errors or timeouts, limit how often the AI is called and show that to the player.
4. **Real game master:** add memory and the lookup loop, plan about a day ahead and re-plan after big moments.
5. **Recipes:** start with a few building blocks and the checker.
6. **Full control:** take over the game's own random rolls, one kind at a time.
   Custom events written as code came on top of this, and are an add-on now, see above.
7. **More freedom:** done, with extra AI services and personalities.

Rules to keep: the AI only chooses from events that can fire now, and the mod has the final say on event strength.

Tests:
- `dotnet run --project tests`: a few seconds, without the game. Never two at once from the same checkout. `dotnet run --project tests -- ask codex gpt-6-luna low report.txt` sends one real report to any service.
- `./test.ps1`: about a minute, in the real game with a fake Claude and without the add-on. It uses a small muted window and a separate save folder, prints PASS or FAIL, and saves screenshots in `%TEMP%\unwritten-test\<checkout>\test\Screenshots` (not while the screen is locked). It points `Mods\Unwritten` and `Mods\UnwrittenCustomEvents` at this checkout, so the player's own game loads the version tested last.
  - **Several at once:** different tests, or the same one from different checkouts. The game looks for its mods next to its own program, so every run gets a game folder of its own in `%TEMP%\unwritten-game`, made of links (no space, half a second), with a copy of the mod, and with `-Custom` of the add-on. It is removed at the end. All games also write to the same `Player.log`, so tests use `-NoFileLog` and keep the output in their own folder.
  - Only builds of the same checkout take turns. At most three games run at a time (`$slots`), because of memory. `-Bench` waits until no other test runs, because it measures time. All of them wait while the player's own game is open.
  The THREATS part of the report for Cassandra, Phoebe and Randy ends up in `%TEMP%\unwritten-test\<checkout>\test\threats.txt`.
- `./test.ps1 -Custom`: a few minutes. Custom events from idea to event, with a real rehearsal in a hidden second copy. Then the game loads that colony without the add-on, and saves and loads it with the add-on again.
- `./test.ps1 -Mods -WorkshopMods 2009463077,<id>,...`: about a minute. Tries every event, item, faction and storyteller of these mods, Harmony first and then in load order. What came of each is in `%TEMP%\unwritten-test\<checkout>\mods\mods.txt`, the AI's report in `report.txt`. `-Name` gives another folder, so several can run at once. `-WorkshopDir` takes mods from another folder than Steam's. Events that behave as those of awkward mods do are also in the normal test (`OddEvents`).
- `./test.ps1 -Bench`: about half a minute. Measures how long each part of the mod keeps the game waiting, in a colony with a full history. Compare it before and after a change.
- `./test.ps1 -Live -Idea "..." -Model opus -MaxCalls 12`: the real Claude Code writes one custom event. The talk and the code end up in `%TEMP%\unwritten-test\<checkout>\custom\live`. Uses the plan.
- `./test.ps1 -Live -Model sonnet -Effort low`: a few days with the real Claude Code. Uses the plan.
- `./test.ps1 -Long`: a colony of seven plays 30 days without a person, to see how the story, the pacing and the difficulty hold up. `-Fake` does it for free, `-Continue` goes on from the last save. Other switches: `-Language 'German (Deutsch)'` (also for `-Live`), `-Days`, `-MaxCalls` (a hard stop for the whole run, by default three a day), `-Difficulty`, `-Backup`, `-Seed`, `-Model`, `-Effort`.
  - Everything ends up in `%TEMP%\unwritten-long\<date-time>`, which no other test touches. Start with `summary.md`. `plans\` has every request, answer and accepted plan.
  - The colony is built by code (`Autopilot.cs`) and starts on day 60, only the clock is moved. The automatic player fights from behind sandbags, attacks sieges, fetches the downed, answers letters and accepts about half of the quests. It doesn't trade, travel, hunt or build more, and food, medicine and repair material are topped up when they run out. The summary lists each time.
  - The game stands still while the AI thinks. At this speed most of a day would pass during a request otherwise, and the pacing would say nothing. The limit per hour is replaced by `-MaxCalls`.
  - The seed fixes the world, the map and the player's choices. The game's own dice and the AI still differ from run to run.
  - The game draws people where they were while time is paused, and the tests always move time themselves. So a test has to reset `pawn.Drawer.tweener` before a screenshot.

## Before publishing
- **Names:** until 25 December 2026 the mod and its repo were called Rim Slop. Old links to the repo lead to the new one, as long as nobody makes a new repo with the old name. Colonies and settings from before are not carried over, because nobody else had the mod. From the first upload on, `packageId`, namespace, def names, `UnwrittenMod` (part of the settings file's name) and the folders for portraits and events have to stay, or players lose their colonies, settings or files. A checkout from before needs its `Assemblies` and `Compiler` folders deleted once, or the old DLLs load too.
- **Private paths:** the debug data inside our DLLs (it gives error logs their line numbers) held the builder's folder and user name. `PathMap` in all project files removes it, and Source Link is off because its data held the path too. `DeterministicSourcePaths` is no alternative: without `.git` it leaves the path in. After changing such a property on the command line only, build with `--no-incremental`, otherwise the old DLL stays. The tests check the built DLLs, so build before testing and publishing.
- **Two mods:** publish `mod` and `custom-events/mod` from the same build, and Unwritten first. Always both, even when only one changed: the add-on stays off with any other build of Unwritten. The add-on then needs the Workshop address of Unwritten in its `About.xml`. The offline tests check that Unwritten can't load code and has nothing of custom events in it. A `mod/Compiler` from before the split has to go.
- **Pictures:** `design/render.ps1` draws the Workshop preview and the mod icon from the files next to it. The title is the name in `About.xml` up to a colon, so run it again after a rename. The colony is a real screenshot of a staged scene, the rest is drawn by AI. Fake mods made AI thumbnails suspicious, so put ordinary screenshots on the Workshop page too.
- **Compiler:** the add-on needs `custom-events/mod/Compiler` (about 10 MB, `dotnet build custom-events/compiler -c Release`). The build puts Roslyn's licence text (MIT) and the third-party notices from its package next to it.
- **Claude:** Anthropic's [rules](https://code.claude.com/docs/en/legal-and-compliance) don't let third-party developers offer Claude login or route requests through users' plans without approval. Starting the player's own unmodified Claude Code is a grey area. Decided on 25 December 2026: do as T3 Code does, which starts the player's own Claude Code too. That is no guarantee: [one of its users](https://github.com/pingdotgg/t3code/issues/52859) reports a Claude account put on hold, cause unknown. Never read or store login tokens.
- **Claude, the clauses that matter** (read on 26 December 2026): developers "should use API key authentication" and may not "route requests through" plans on behalf of their users. The consumer terms forbid helping others to use Claude automatically, except with a key or where Anthropic allows it. On our side: users may sign in to the unmodified Claude Code themselves. Free or hobby projects get no exception. Ask Anthropic before the upload to Steam.
- **ChatGPT:** OpenAI lets "local or open-source" apps that already use the Codex sign-in [go on](https://learn.chatgpt.com/docs/app-server), and recommends Sign in with ChatGPT. It has a [plan sign-in for open-source and local apps](https://developers.openai.com/siwc/token-sharing-open-source). Exact eligibility is unconfirmed.
- **Licence:** MIT, in the repo and in both mod folders, because players on the Workshop never see the repo. Only for what is ours. Roslyn (MIT) keeps its own.
- **Custom events add-on:** better not on the Workshop for now. It compiles code and starts a hidden game, which can look like malware.
- **RimWorld [licence](https://rimworldgame.com/eula/):** the mod must be free, contain no substantial part of the game's code or art, and show Ludeon's disclaimer.

## Open decisions
- Are the defaults right (one plan per in-game day, Sonnet, low reasoning, 40 requests per hour)? Needs real play.
- Do the personalities hold up over weeks? They were tried on single reports only.
