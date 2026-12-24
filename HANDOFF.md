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
- **Delayed events.** `Find.Storyteller.incidentQueue.Add(def, fireTick, parms, retryDurationTicks)` schedules an event, saves it with the colony and checks it again when it fires. We don't need our own scheduler.
- **AI-written letters.** `IncidentParms.customLetterLabel` and `customLetterText` replace the text on events that use the standard letter. The text is treated as a format string, so handle `{` and `}` in AI output.
- **Reacting to disasters.** Components receive `Notify_PawnEvent`, for example when a colonist is hurt or lost.
- **Fallback.** `Storyteller.MakeIncidentsForInterval(comp, targets)` is public, so we should be able to run a normal storyteller's components when the AI is unavailable. Not tested.

Components don't save their own data, so our memory of the story belongs in a `GameComponent`.

### Build order
1. **Hello storyteller (done):** our own entry in the storyteller list that fires one fixed event. This proves building, loading and firing.
2. **Claude picks one event:** send a colony summary to `claude -p` in the background, check the answer, queue the event and show the AI's letter. Never wait for the AI on the game thread.
3. **Safety:** fall back to a normal storyteller on errors or timeouts, limit how often the AI is called and show that to the player.
4. **Real game master:** remember past events, plan several ahead and re-plan after big moments.
5. **More freedom:** extra AI services, a personality and custom events.

Rules to keep: the AI only chooses from events that can fire now, and the mod has the final say on event strength.

Run `./test.ps1` to test in the real game. It builds the mod, opens a small muted window with only our mod loaded and a separate save folder, prints PASS or FAIL, and saves screenshots in `%TEMP%\rimslop-test\Screenshots`. It links `mod/` into the game's `Mods` folder the first time.

## Before publishing
- **Claude:** Anthropic's [rules](https://code.claude.com/docs/en/legal-and-compliance) don't let third-party developers offer Claude login or route requests through users' plans without approval. Starting the player's own unmodified Claude Code is a grey area, so ask Anthropic first. Never read or store login tokens.
- **ChatGPT:** OpenAI has a [plan sign-in for open-source and local apps](https://developers.openai.com/siwc/token-sharing-open-source). Exact eligibility is unconfirmed.
- **API key:** offer it as the safe option.
- **RimWorld [licence](https://rimworldgame.com/eula/):** the mod must be free, contain no substantial part of the game's code or art, and show Ludeon's disclaimer.

## Open decisions
- Which AI services should the first version support?
- How often should the AI plan, and how harsh can it be?
- Should the storyteller have a personality or a chat window?
