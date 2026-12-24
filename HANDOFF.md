# Story Slob: handoff

**Goal:** a RimWorld 1.7 mod where an LLM is the storyteller (game master), running on the player's own AI subscription.

**Status (24 December 2026):** research only. No mod code yet, and nothing has been tested in the game.

## What we found

### RimWorld 1.7
- It replaced Unity with Ludeon's own engine, Waylith, on .NET 10. Many older modding guides are out of date.
- Mods target `net10.0` and reference `Assembly-CSharp.dll`, `UnityStubs.dll` and `Waylith.dll`. Building needs the .NET 10 **SDK**, not just the runtime.
- Harmony 3 is needed only if we patch existing game code.
- A storyteller is a `StorytellerDef` (XML) with a list of components. A custom `StorytellerComp` overrides `MakeIntervalIncidents` and returns `FiringIncident`s. Check `incident.Worker.CanFireNow(parms)` first.

### RimAgent, the closest existing mod
[Source](https://github.com/RedstonePanda00/RimAgentOrca), MIT licence, read at commit `f380162`. We read the main parts, not all 35,000 lines, and did not run it.

- Every 4.8 in-game days, starting on day 5, the AI plans a batch of events. The mod validates and schedules them.
- Built-in AI needs an API key (DeepSeek, OpenAI, Gemini or OpenAI-compatible).
- Claude Code or Codex can connect over MCP and plan events without an API key.

Gaps we want to fix:
1. **The agent must stay open.** The mod can't wake it, so it has to keep polling, which could use a lot of the player's plan.
2. **The AI isn't fully in charge.** The storyteller XML also runs the normal raid, disease, trader and quest generators.
3. **Limited choices.** It uses existing events only, with strength limited to 0.75-1.25x.

### Running on a Claude plan
One small test decision each on Haiku and Sonnet took about 3 seconds through headless Claude Code. A real colony summary will be larger. Flags used:

```
claude -p "<colony summary>" --model haiku --effort low --safe-mode --tools "" --strict-mcp-config --no-session-persistence --system-prompt "<storyteller rules>" --output-format json --json-schema "<schema>"
```

The answer is in the `structured_output` field.

## Suggested approach

Start from RimAgent's code and cut it down, rather than writing everything again. Keep its copyright and MIT licence notice.

1. **Baseline:** install the .NET 10 SDK, build RimAgent unchanged and run it in a test colony.
2. **On-demand Claude:** add a planner that starts `claude -p` only when a plan is due.
   - Implement `IAiDecisionProvider`. The game polls it, so return `null` until the answer is ready and never block the game thread.
   - Create it in `OrcaPlanningWorkforce.Create`.
   - Update `OrcaDecisionProvider.IsAvailable` and `UpdateConfiguration`, which currently require an API model or an external controller.
   - Reuse the plan checks in `ExternalIncidentDecisionProvider.Parse`.
3. **AI in charge:** add our own `StorytellerDef` without the normal event generators. Use a normal storyteller as the fallback when the AI fails or the plan limit is reached.
4. **Better stories:** plan again after big events, then consider longer story arcs and custom events.
5. **Trim:** remove the parts we don't use, such as the novel writer, cat persona and play-for-you tools.

Rules to keep: the AI only chooses from a validated list, the mod decides whether an event can fire, and players can see and limit how often the AI is called.

For testing, `-quicktest` starts a small map, `-mod=` loads chosen mods only, and `-savedatafolder=` keeps test saves separate from real ones.

## Before publishing
- **Claude:** Anthropic's [rules](https://code.claude.com/docs/en/legal-and-compliance) don't let third-party developers offer Claude login or route requests through users' plans without approval. Starting the player's own unmodified Claude Code is a grey area, so ask Anthropic first. Never read or store login tokens.
- **ChatGPT:** OpenAI has a [plan sign-in for open-source and local apps](https://developers.openai.com/siwc/token-sharing-open-source). Exact eligibility is unconfirmed.
- **API key:** offer it as the safe option.
- **RimWorld [licence](https://rimworldgame.com/eula/):** the mod must be free, contain no substantial part of the game's code or art, and show Ludeon's disclaimer.

## Open decisions
- Which AI services should the first version support?
- How often should the AI plan, and how harsh can it be?
- Should the storyteller have a personality or a chat window?
