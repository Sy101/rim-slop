# Rim Slop: handoff

**Goal:** a RimWorld 1.7 mod where an LLM is the storyteller (game master), running on the player's own AI subscription.

**Status (24 December 2026):** step 1 works in the game: our storyteller appears in the list and fires one fixed event with its own letter. No AI yet.

## What we found

### RimWorld 1.7
- It replaced Unity with Ludeon's own engine, Waylith, on .NET 10. Many older modding guides are out of date.
- Mods target `net10.0` and reference `Assembly-CSharp.dll`, `UnityStubs.dll` and `Waylith.dll`. Building needs the .NET 10 **SDK**, not just the runtime.
- Harmony 3 is needed only if we patch existing game code.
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
claude -p "<colony summary>" --model haiku --effort low --safe-mode --tools "" --strict-mcp-config --no-session-persistence --system-prompt "<storyteller rules>" --output-format json --json-schema "<schema>"
```

The answer is in the `structured_output` field.

## Approach

We write our own mod from scratch. RimAgent is only a source of ideas: we don't copy or build on its code.

### What the game already gives us
Checked in the 1.7.5041 game code.

- **The AI can be in charge.** The usual raids, diseases and traders only run if a storyteller lists them, so ours doesn't. We still inherit `BaseStoryteller`, which adds the game endings, DLC quests and a few special events such as infestations from deep drilling. `<comps Inherit="False">` would remove those too, including the endings. Active quests can also trigger their own events.
- **Regular checks.** The game calls each component every 1,000 ticks, 60 times per in-game day.
- **Don't use the game's event queue.** If an event in `Find.Storyteller.incidentQueue` throws, it is never removed: it throws again every tick and stops the rest of `StorytellerTick`. We need our own small scheduler that runs each event in its own try/catch.
- **`CanFireNow` is cached per tick.** It ignores the parameters on a second call in the same tick, so checking one event for two targets can give a wrong answer. Spread checks over ticks and catch errors from modded events.
- **AI-written letters.** `IncidentParms.customLetterLabel` and `customLetterText` replace the text on events that use the standard letter. The text is treated as a format string, so handle `{` and `}` in AI output.
- **Reacting to disasters.** Components receive `Notify_PawnEvent`, for example when a colonist is hurt or lost.
- **Fallback.** `Storyteller.MakeIncidentsForInterval(comp, targets)` is public, so we should be able to run a normal storyteller's components when the AI is unavailable. Not tested.

Components don't save their own data, so our memory of the story belongs in a `GameComponent`.

### Structure
All C#, inside the mod, with no helper program:

1. **Recorder:** notes what happens in the colony.
2. **Briefing:** turns that into a size-limited summary.
3. **Harness:** runs the conversation with the AI on a background thread.
4. **Checker:** rejects invalid or too harsh plans.
5. **Director:** schedules events, runs them and handles failures.

### Who controls what
Decided: the AI controls everything that can happen, unless a mod or quest forces an event at that moment.

- **Storyteller events and new quests:** only the AI starts them. Keep inheriting `BaseStoryteller` for the game endings, one-time story quests and direct consequences such as drilling infestations. Its randomly timed components (work sites, epic quests, beggars, pilgrims, Gauranlen pods, Polux trees, noxious haze) should be removed from our storyteller, so the AI decides those too.
- **The game's own random rolls:** mental breaks, weather, inspirations, parties, prison breaks, slave rebellions, social fights, random illness and breakdowns. These don't go through the storyteller, so each kind needs its own Harmony hook. A roll becomes a proposal that the AI can release, delay, change or drop. The AI can also start one itself.
- **Mental breaks can't be held forever:** the AI can delay one by up to two in-game days. After that the game's normal roll takes over, so bad mood still matters.
- **Forced events:** anything a mod, scenario or accepted quest starts directly goes ahead. One hook on `IncidentWorker.TryExecute` records most of them, and the AI plans around them. We can't tell a mod's scripted event from its private random timer, so both count as forced.
- **Direct consequences** such as wounds, starvation and fire spreading stay with the game.
- **AI unavailable:** a normal storyteller and the game's own rolls take over.

### Other mods' events
Read every `IncidentDef` and `QuestScriptDef` when the game loads and hard-code none. In a library of 1,416 installed mods, 64 add about 278 events on top of the 91 in the base game and DLCs. Almost none have a description, so send name, letter text, category and source mod. Leave out events with a base chance of 0 by default, because their mod normally starts them itself.

### Custom events: recipes
Decided: the AI writes events as data, not code. A recipe is a list of steps made from building blocks we write and test (letter with choices, any event, items, illness, faction relations, weather, delay). The consequences sit inside each choice.

- **Check:** all names exist, strength is within limits, it fits the current colony.
- **Repair:** on failure, send the errors back once, then fall back to a normal event.
- **Run:** each step is isolated. Recipes are stored as text in the save.

Tested outside the game on a made-up colony: linking steps by ID gave 2 of 6 valid recipes, nesting them inside choices gave 4 of 6. The checker caught every bad one.

### Harness
A small loop of our own. The AI answers each round with either lookups (a colonist, a faction, an event search) or a finished plan. The mod answers lookups from the live game and sends back checker errors. Limit the rounds.

Claude Code is used only as "text in, JSON out", with its own tools switched off, so no MCP server is needed. Decided: the first version supports Claude Code only. The same loop should later work with Codex (`codex exec --output-schema`) and API keys.

Tested outside the game: 4 of 4 runs gave a valid recipe first time, in 8 to 13 seconds. Sonnet used one lookup round each time; Haiku used none. Codex was not tested.

### Memory
Each part has a fixed size limit, so the briefing doesn't grow with the colony's age:

- **Chronicle:** the whole game in brief. The mod itself records deaths, births and marriages.
- **Recent days:** detailed events from about the last 5 to 10 days. The AI condenses older ones into the chronicle during its normal planning call.
- **Colony now:** people, mood, food, wealth and threats.
- **Story notes:** the AI's open plot threads.

Keep the full log in the save, but never send it. The game's own archive keeps only the last 200 unpinned messages.

### Build order
1. **Hello storyteller (done):** our own entry in the storyteller list that fires one fixed event. This proves building, loading and firing.
2. **Claude picks one event:** send a colony summary to `claude -p` in the background, check the answer, schedule the event and show the AI's letter. Never wait for the AI on the game thread.
3. **Safety:** fall back to a normal storyteller on errors or timeouts, limit how often the AI is called and show that to the player.
4. **Real game master:** add memory and the lookup loop, plan about a day ahead and re-plan after big moments.
5. **Recipes:** start with a few building blocks and the checker.
6. **Full control:** take over the game's own random rolls, one kind at a time.
7. **More freedom:** extra AI services and a personality.

Rules to keep: the AI only chooses from events that can fire now, and the mod has the final say on event strength.

Run `./test.ps1` to test in the real game. It builds the mod, opens a small muted window with only our mod loaded and a separate save folder, prints PASS or FAIL, and saves screenshots in `%TEMP%\rimslop-test\Screenshots`. It links `mod/` into the game's `Mods` folder the first time.

## Before publishing
- **Claude:** Anthropic's [rules](https://code.claude.com/docs/en/legal-and-compliance) don't let third-party developers offer Claude login or route requests through users' plans without approval. Starting the player's own unmodified Claude Code is a grey area, so ask Anthropic first. Never read or store login tokens.
- **ChatGPT:** OpenAI has a [plan sign-in for open-source and local apps](https://developers.openai.com/siwc/token-sharing-open-source). Exact eligibility is unconfirmed.
- **API key:** offer it as the safe option.
- **RimWorld [licence](https://rimworldgame.com/eula/):** the mod must be free, contain no substantial part of the game's code or art, and show Ludeon's disclaimer.

## Open decisions
- How often should the AI plan, and how harsh can it be?
- Should the storyteller have a personality or a chat window?
