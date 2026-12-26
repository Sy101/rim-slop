# Unwritten: AI Storyteller

A RimWorld 1.7 mod that makes an AI the storyteller. It reads what is going on in your colony and decides what happens next: raids, traders, quests, weather, breakdowns, and events it makes up itself. It runs on your own AI plan, a free model on your computer, or an API key.

**Status:** playable, but early. Balance and very long games are not proven yet. Built and tested on Windows only.

- [For players](#for-players)
- [How it works](#how-it-works)
- [For modders](#for-modders)

## For players

### Install

You need RimWorld 1.7 and [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077). Without Harmony the mod stays switched off. DLCs are optional.

There is no ready-made download yet, so you build it once:

1. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) and subscribe to Harmony on Steam.
2. Download this repository and run this in its folder:
   ```
   dotnet build src -c Release
   ```
   If RimWorld is not in Steam's default folder, see [Build](#build).
3. Copy the `mod` folder into RimWorld's `Mods` folder and name it `Unwritten`.
4. Turn on Harmony and Unwritten in the game's mod list.

### Choose an AI

A small window comes up in the first colony you play with the mod.

1. Click **Connect your AI**. If Ollama or LM Studio is already running with a model, it is found and chosen for you. Otherwise pick an **AI service** from the list below. If you pick a plan, you first read what the risk is. Then use the button next to it: **Open install page**, **Get a key** or **Get Ollama**.
2. Click **Test the connection**. For a plan or Claude Code it only checks that you are signed in, which costs nothing. If you are not, it gives you the command to sign in and says where to paste it. For the others it sends one very short request.
3. Close the settings, and pick an AI storyteller if you haven't yet.

You find the same page later under **Options > Mod options > Unwritten**. What you chose yourself is never changed.

| Service | What you need |
|---|---|
| Claude plan | [Claude Code](https://code.claude.com/docs), signed in |
| ChatGPT plan | [Codex](https://github.com/openai/codex), signed in |
| Google AI plan | [Antigravity](https://antigravity.google), signed in. **The riskiest choice:** users of similar setups report that Google suspended them from Antigravity |
| Local model, free | [Ollama](https://ollama.com) or [LM Studio](https://lmstudio.ai) with a model downloaded, and its context length set to 32,000 tokens or more. In LM Studio, also start the server. If you have several models, pick one under **Model** |
| Claude Code with an API key or cloud service, paid per request | [Claude Code](https://code.claude.com/docs), set up with your key. The mod never sees it |
| API key, paid per request | A key from OpenAI, Qwen, Mistral, DeepSeek or OpenRouter. Click **Get a key**, copy it there, then click **Paste** |

The Claude plan is the best tested. The Google AI plan, LM Studio and the API keys have not yet made a real plan in our tests.

Using a plan starts that company's own program on your computer. The mod never reads your login, and tells Claude Code and Codex that it is the one asking. The Claude and ChatGPT plan services use only the plan: an API key or cloud service set up on your computer is ignored, because it would cost extra.

**Use a plan at your own risk.** With a plan, nothing is sent on its own: the mod waits until you click **Send**. You get a letter on the right of the screen, where your events appear, whenever it wants to ask something. To let it ask by itself, switch off **Ask me before each request** under **Advanced**.

No company has approved this mod. We know of no confirmed ban for using a Claude or ChatGPT plan like this, but can't rule it out:

- **Claude:** Anthropic asks developers to use API keys. Starting your own Claude Code, as this mod does, is a grey area. One user of a similar app reports that their account was put on hold, for an unknown reason.
- **ChatGPT:** OpenAI lets existing local and open-source apps use a plan through Codex, but doesn't say clearly whether new ones may.
- **Google AI:** Google allows automated use of Antigravity, but not as a mere pipe to its models. This mod comes close to that, and some users of similar setups report that they were suspended from Antigravity.

The safest choices are a local model, because no company's account is involved, or an API key, which is what most companies want apps to use. There is no Gemini key here, because Google says its API is not for consumer use, nor for apps that people under 18 are likely to use. Check the terms of your service, also for your age: Claude, Google, OpenRouter and Ollama ask for 18 or older.

### Play

1. Pick [one of the six AI storytellers](#storytellers), for a new colony or on the storyteller screen of a running game.
2. On the same screen, pick the **difficulty** and a **backup storyteller** ([below](#difficulty-and-backup-storyteller)). You can change both at any time.
3. Play as usual. The AI makes a plan about once per in-game day, and sooner after big moments such as a death or the end of a fight.
4. Some letters let you choose. The price is on the choice, and the last choice is always free.
5. Your people can turn to the storyteller ([below](#prayers-and-rituals)).
6. Click **Story** at the bottom of the screen to see what the AI decided and why, the history of your colony, and what is coming up (hidden until you ask for spoilers). **Copy history** copies the history as text, to keep or share. **Write a chapter** lets your storyteller tell what happened since the last one, in about 500 words and only from what you saw yourself. After a very long time that is only the latest part. That sends one request. **Plan now** asks for a new plan.

If the AI can't be reached or you hit your request limit, your backup storyteller stands in once the last plan has run out, and an alert tells you. The AI takes over again by itself, and tries at once when you close the mod's settings.

### Storytellers

It is always the AI you chose in the settings, but with a different personality:

| Storyteller | What they want | What to expect |
|---|---|---|
| Large Language Muffalo | A fair story | Balanced. Or write a **personality of your own**: click **Personality** on the storyteller screen, and **Portrait** to give it your own picture (PNG or JPG). Until then it is a plain hooded figure |
| Martha Mercy | You to feel at home | Guests, gifts and small worries. Few and weak big threats, and help when things go wrong |
| Selma Saga | A tale worth telling | Few events, linked into threads that build up to a climax. Old enemies come back |
| Jasper Jest | To laugh | Gifts with a catch, odd things at odd times, luck as absurd as the disasters |
| Viktor Valor | A worthy opponent | Many fights, most of them announced, and rewards for winning. No plagues, and he never strikes those who are down |
| Drusilla Dread | You to suffer | One misery on top of the other, aimed at what your colonists love, and big threats as often as allowed |

You can switch at any time. The new one plans within a few hours of the game, and decides then what stays of the old story. A personality changes how the AI plays, but not the limits below, so on the game's own difficulties even Drusilla can't send a raid every day.

### Prayers and rituals

To your colony, the storyteller is a higher being. They can beg, offer a deal, give thanks or defy it, in your own words if you like, and it answers in character. It owes you nothing: expect a price, a catch, a no, or to be ignored, except from the kind ones.

- **Prayer:** select your leader or a moral guide and click **Pray**, once a day. The answer comes with the next plan and costs no extra request. Without Ideology, every colonist can pray. A leader needs a few believers, so if you start alone, switch on **Everyone can pray** in the settings.
- **Ritual:** after a ritual that went well, such as a festival, a funeral or a speech, the storyteller listens for half a day. Open the letter to speak to it. The next plan then comes earlier, so this can cost an extra request.

A prayer doesn't move the limits below.

### Difficulty and backup storyteller

These two decide how hard and how often threats come. The AI knows both. How far it leans away from what is normal depends on the storyteller, and on the story.

- **Difficulty** is the game's own. It sets how strong a normal threat is, and how many days the AI must leave between two big ones. Your own custom difficulty works too: its threat scale counts.
- **Backup storyteller** is any other storyteller, also from mods. It stands in when the AI is away, and its rhythm is the AI's reference. If it comes from a mod, the special rules its mod has for it count all the time. It is saved with the colony, and your last choice is the default for the next one. The mod reads three limits from it that the AI can't break:

| Backup storyteller | Usual rhythm of big threats | First one | Least time between two | Strongest event |
|---|---|---|---|---|
| Cassandra Classic (default) | 1 to 2 every 10.6 days | day 11 | 1.9 days | 130% of normal |
| Phoebe Chillax | 1 every 16 days | day 13 | 8 days | 130% |
| Randy Random | about 1 every 7 days, at random | day 1 | 1 day | 150% |

The difficulty can only make the time between two longer, never shorter. At least:

| Community builder | Adventure story | Strive to survive | Blood and dust | Losing is fun |
|---|---|---|---|---|
| 6 days | 5 days | 3 days | 1.9 days | 1.4 days |

What you choose in a letter may come on top of that.

### Settings worth knowing

The settings have three pages: **AI**, **Story** and **Advanced**.

| Setting | Default | What it does |
|---|---|---|
| Model | Newest Sonnet | Small models are faster and use less of your plan. Large ones tell better stories |
| Five-hour and weekly limit | | Bars that show how much of your plan is used, by everything you do with it. Only for Claude Code and Codex |
| Request limit | 40 per real hour | A plan usually takes one or two. With an API key, the tokens and the estimated cost so far are next to it ([below](#what-an-api-key-costs)) |
| Days between plans | 1 | Shorter reacts faster and costs more |
| The AI also decides | all on | Untick mental breaks, weather and so on to leave them to the game's dice |
| Everyone can pray to the storyteller | off | Not only the leader and the moral guides. Only with Ideology |
| Write to the storyteller directly | off | A **Talk** page in the Story tab, where you write to the AI as yourself. Every message is at least one request |
| Which model does what (advanced) | all as planning | A model and a reasoning level for each job: planning (also used for chapters) and correcting a plan. You can type any other model name |
| Custom events (advanced) | off | Only there with the add-on ([below](#custom-events-experimental-add-on)) |
| How much the AI is told (advanced) | | More detail gives a better picture and costs more |
| Ask me before each request (advanced) | on with a plan, otherwise off | You send every request yourself, from a letter, the alert on the right or the Story tab. A chapter needs no second click. If you don't, your backup storyteller takes over once the last plan has run out |

### What an API key costs

If you pay with a key, the settings and the **Story** tab show the tokens used so far and what they cost, for example "310,000 tokens so far, about $1.23 (estimate)". Point at it for the details and the day the count began.

- It covers every request to that service that got an answer, in all your colonies: plans, lookups, corrections, custom events, chapters and connection tests. Loading an older save doesn't lower it. Each service has its own amount.
- It is worked out from the tokens in each answer. Claude Code and OpenRouter report the amount themselves. For OpenAI, Qwen, Mistral and DeepSeek the mod uses the prices on their websites on 25 December 2026.
- For a model without a known price you see the tokens, but no amount.
- Requests that ended without an answer are missing, and discounts, free quotas, fees and taxes are not counted. Only your bill is exact.

### Custom events (experimental add-on)

**Unwritten: Custom Events** is a separate mod, in the folder `custom-events`. Unwritten is complete without it, and has no compiler and no way to run code from the AI.

**Know what it does before you turn it on:** it compiles and runs program code written by an AI on your computer, and it starts a second, hidden copy of RimWorld to test that code. It is experimental, and no check is perfect.

As a last resort, when neither the game's events nor the AI's own mix of building blocks can do what the story needs, the AI may write a new event as program code, 3 to 15 days ahead. The code may only use an approved part of the game: no files, internet or other programs. A hidden second copy of RimWorld then plays it through with a copy of your colony, and only what passes ever happens.

Each one takes several requests and memory for the second copy. The game is saved as "Before a custom event" just before one starts, except in commitment mode. Only Claude has written real ones so far, and big modded colonies are not tested.

To install it, run this too, copy `custom-events/mod` into RimWorld's `Mods` folder as `UnwrittenCustomEvents`, and turn it on below Unwritten in the mod list:

```
dotnet build custom-events/compiler -c Release
dotnet build custom-events/src -c Release
```

Then switch it on under **Options > Mod options > Unwritten > Advanced**, where the add-on puts its part. A window reminds you of it once, after the welcome. There you also choose which model writes and which one fixes them (Opus, if you use Claude Code). Always build both mods from the same download.

Switch it on before you load a colony that has custom events: with the switch off, one that is going on ends. If you had custom events on when they were still part of Unwritten, you have to switch them on again here. The two mods must be from the same version, otherwise the add-on stays off and says so.

You can add or remove it in a running colony. Without it, custom events that were planned or going on are dropped, and a question that is still open becomes an ordinary letter.

### Privacy

The AI service gets a report on your colony: people with their past, health, moods and relationships, their personality from RimTalk if you use that mod, weapons, fights, factions, your colonies and caravans, and recent events. With a local model, nothing leaves your computer. API keys are kept as plain text in the mod's settings file, so don't share that file.

### Problems

| You see | Do this |
|---|---|
| "... was not found" | Click **Open install page** in the settings, install the program and sign in. If you already have it, enter its location under **Advanced** in the settings. It must be the real program, not a `.cmd` or `.ps1` script |
| "... is not signed in with a ... plan" | Click **Test the connection** in the settings, then **Copy command**, and follow the line below it. An API key does not count here: to pay with one, choose a service with an API key |
| "... is not signed in with a paid API key or cloud service" | To use your plan, choose **Claude Code (Claude plan)**. To pay with a key, click **Test the connection**, then **Copy command**, and follow the line below it. That can switch all of your Claude Code to paid use |
| "The request limit per ... is reached" | Wait, or raise the request limit |
| "... did not answer within ..." | Choose a smaller model or a lower reasoning level |
| "... read only part of the report" | Raise the context length in Ollama or LM Studio |
| Anything else | Click **Copy problem report** in the **Story** tab and paste it into [a new issue](https://github.com/Sy101/unwritten/issues). It has the last request to the AI and its answer. API keys and your user name are left out, but your colony and spoilers are in it, so read it before you post it. If the game itself shows errors, add your `Player.log` too (that one can contain your user name), from `%USERPROFILE%\AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Logs` |

### Uninstalling

You can unsubscribe or switch the mod off at any time. Your colony goes on with its **backup storyteller**, and what the AI had planned is gone. The game warns about the missing mod when you load, and logs some red errors about our letters and moods. They are gone once you have saved again. If you put the mod back later, load an older save, or pick an AI storyteller again on the storyteller screen.

This works for colonies saved with this version or a later one. Load and save an older one once before you remove the mod. If your backup storyteller comes from a mod too, keep that one.

## How it works

The AI never touches the game itself. It gets text and answers with JSON, and the mod checks everything before it happens. The one exception is a separate mod, [custom events](#custom-events-experimental-add-on): there the AI writes code, which is checked and rehearsed first.

```
What happens in the colony          Recorder
        |
Report with a size limit            Briefing  <- Catalog (what can happen now)
        |
The AI, in the background           Conversation -> Programs or WebAi
        |  may look things up twice
Check                               Steps, World
        |  mistakes go back to the AI once
Schedule, saved with the colony     GameMaster
        |
Run each step on its own            Steps, World
```

A planned event is a list of steps. Choices and chances hold their own steps:

```json
{
  "title": "The hungry stranger",
  "in_hours": 6,
  "why": "A small kindness to pay off later.",
  "steps": [
    { "do": "letter", "title": "A stranger at the gate", "text": "A thin man asks for food.",
      "choices": [
        { "label": "Feed him", "if_not": "The caravan he spoke of never came.", "steps": [
          { "do": "take_items", "name": "MealSimple", "amount": 5 },
          { "do": "delay", "hours": 48 },
          { "do": "event", "name": "TraderCaravanArrival" } ] },
        { "label": "Send him away", "if_not": "", "steps": [] } ] }
  ]
}
```

`if_not` is what the player reads if the promised event turns out to be impossible.

**The game's own dice.** Harmony hooks catch random rolls such as mental breaks. Each becomes a held roll that the AI can release, delay, change (mental breaks only) or drop. Weather is different: the AI plans it ahead. If a hook fails, the game rolls as usual.

**Memory.** The history (the last 5,000 entries) is saved with the colony. The report holds only recent days, a short chronicle and the AI's own notes, so it doesn't keep growing. The AI can search the rest, and look up the whole file of any person.

| File in `src/` | Job |
|---|---|
| `GameMaster.cs` | When to plan, what is due, held rolls, memory, past threats, the backup storyteller. Most of what is saved |
| `Rhythm.cs` | Reads from a storyteller how often and how strong its threats come: the reference for the AI |
| `Personality.cs`, and `Storyteller.xml` in `mod/Defs/` | The storytellers' personalities, and the window for your own |
| `Portrait.cs` | Your own picture for that storyteller |
| `Conversation.cs` | One planning talk: report, lookups, plan, corrections |
| `Chapter.cs` | One chapter about the colony, when the player asks for it |
| `Briefing.cs` | Writes the report and answers lookups |
| `Defences.cs`, `Fights.cs` | How strong the colony is, and a record of each fight |
| `Character.cs` | One line about everybody for the report, and the whole file of one person for a lookup |
| `Protocol.cs` | The rules the AI gets, and the JSON schema of its answer |
| `Steps.cs`, `World.cs`, `Arrivals.cs` | The building blocks: a check and a run for each. `Arrivals.cs` is about who comes with an event |
| `Catalog.cs` | Finds every event and quest, and which can happen now |
| `OtherMods.cs` | Lets the code of other mods work with our storyteller: the rules of a backup storyteller, and the strength of events that measure the colony themselves |
| `Prayers.cs` | Prayers, rituals and writing to the storyteller, and its answers |
| `Rolls.cs` | Hooks into the game's dice |
| `Recorder.cs` | Writes down what happens, and puts the AI's words on letters |
| `Service.cs`, `Programs.cs`, `WebAi.cs` | The AI services and how to ask them |
| `Costs.cs`, `Spent.cs` | What a request cost, with the price list, and the total so far |
| `Settings.cs`, `StoryTab.cs`, `StorytellerScreen.cs` | What the player sees |
| `ProblemReport.cs` | What the player can copy for a bug report |
| `Colony.cs`, `Text.cs` | Finding people and places by name, cleaning text, reading JSON safely |
| `AddOn.cs` | Where a separate mod can join in. Does nothing by itself |
| `SelfTest*.cs` | The tests in the game (debug builds only) |
| `LongRun.cs`, `Autopilot.cs` | The long run: its records, and the colony with its automatic player (debug builds only) |

The add-on for custom events is a mod of its own in `custom-events/`:

| File in `custom-events/` | Job |
|---|---|
| `src/CustomEventsMod.cs` | Its settings, and how it joins Unwritten |
| `src/Workshop.cs` | From an idea to an event that runs. What is saved |
| `src/EventWriter.cs`, `src/EventProtocol.cs`, `src/EventReference.cs` | Having the code written: the talk, its rules, and what the game offers |
| `src/EventBuilder.cs`, `src/Allowed.cs`, `compiler/` | Compiling the code and checking what it may use |
| `src/Rehearsal.cs` | The hidden copy of the game |
| `src/StoryEvent.cs` | What the code builds on |
| `src/CustomTest.cs` | Its tests in the game (debug builds only) |

[HANDOFF.md](HANDOFF.md) has the reasons behind these choices, and what we learned about RimWorld 1.7.

## For modders

### Make your mod work with Unwritten

Mostly, you do nothing. The AI picks from what is loaded:

- **Events:** any `IncidentDef` with a base chance above 0, that another storyteller lists, that is a disease, or that has its own timing per biome (`mtbDaysByBiome`). For something soon, its `CanFireNow` must say yes. The AI sees its name, label, mod, whether it is a threat or a disease, and the first 90 characters of `letterText`, so make those say what it does.
- **Who comes:** if your event's worker builds on the game's `IncidentWorker_RaidEnemy`, `IncidentWorker_RaidFriendly` or `IncidentWorker_NeutralGroup`, the AI can choose the faction. It asks your `FactionCanBeGroupSource` first. An event whose own code sets `parms.faction` keeps doing that, and the AI can't choose.
- **Quests:** any `QuestScriptDef` the game may pick at random, or that is epic.
- **Weather and illnesses** are listed too, and the AI can look up **items**. Your **mental breaks and inspirations** work, but the AI mostly hears of them only when the game rolls one.
- **Incidents your mod starts itself** always go ahead. If they run through `IncidentWorker.TryExecute` or send a letter, the AI is told and plans around them.

Any other event with a base chance of 0 is left out, because its mod normally starts it.

### Add a storyteller

A personality is plain text in a `StorytellerDef`, so a mod needs no code for it. Copy one from [`Storyteller.xml`](mod/Defs/Storyteller.xml), with `ParentName="UnwrittenStoryteller"`, make your mod load after Unwritten, and change the `defName`, the name, the description, the two portraits and the text, which may have up to 1,500 characters. Say what the storyteller sends, how it leans on threats, what it does with a struggling and a thriving colony, and how it sounds.

### Add building blocks

There is no stable API for adding building blocks from another mod. Add them here, as below. (`AddOn.cs` is only for our own add-on, and may change at any time.)

### Build

You need the .NET 10 SDK, RimWorld 1.7 and Harmony. The result goes to `mod/Assemblies`.

```
dotnet build src -c Release "-p:RimWorldDir=D:\Games\RimWorld" "-p:HarmonyDir=D:\path\to\Harmony\1.7\Assemblies"
```

Leave out both options if you use Steam's default folder. `HarmonyDir` is only needed if Harmony is not in the Steam Workshop folder next to the game.

### Test

| Command | What it does |
|---|---|
| `dotnet run --project tests` | Seconds, without the game: talking to AI services, reading answers, and what custom events may do. Build both mods first |
| `./test.ps1` | About a minute, in the real game with a fake AI and its own save folder. Unwritten alone, without the add-on |
| `./test.ps1 -Custom` | About four minutes: a custom event from idea to event, with a real rehearsal. Then the same colony without the add-on, and with it again |
| `./test.ps1 -Live` | A few days with the real Claude Code. Uses your plan |
| `./test.ps1 -Long` | A developed colony plays 30 days by itself with the real Claude Code. Uses your plan. Add `-Fake` for a free run with a fake AI |
| `dotnet run --project tests -- ask claude haiku low report.txt` | Sends one saved report to a real service and prints the answer. Set `UNWRITTEN_PERSONALITY` to a name such as `Unwritten_Martha` to ask as that storyteller. `./test.ps1` leaves reports in `%TEMP%\unwritten-test\<your checkout>\test\fake\prompt-*.txt`. An API key goes in `UNWRITTEN_KEY` |

Several `./test.ps1` can run at once, up to three games at a time. Just start them in separate terminals. They wait while you play the game yourself.

If Windows blocks the script, use `powershell -ExecutionPolicy Bypass -File test.ps1`. It needs Harmony and [Leo - Events](https://steamcommunity.com/sharedfiles/filedetails/?id=3730168769) from the Steam Workshop. It takes `-RimWorldDir` and links `Mods\Unwritten` and `Mods\UnwrittenCustomEvents` to your checkout for your own game. Folders you copied there yourself are left alone.

### Add something

**A building block** (something new the AI can do):
1. Add a line to `Blocks` in `Steps.cs` with a check and a run. The check calls `check.Fail(...)` with a message that tells the AI how to fix it. The run returns `Done`, `Later` (tried again every hour, for about half a day) or `Failed`.
2. Describe it under "Steps" in `Protocol.Rules`.
3. Add its name to the `do` list in `Protocol.Schema`, and any new field too.
4. If it can turn out to be impossible later, add it to the `if_not` line in `CheckList` and to the sentences about `if_not` in `Protocol.Rules`.
5. Test it in `EveryBlock` in `SelfTest.cs`.

**A dice roll:** add it to `Kinds` in `Rolls.cs`, with a Harmony patch that calls `Hold`. It needs a building block with the same name, which runs when the AI lets it happen.

**An AI service:** if it speaks OpenAI's chat completions, add one entry in `Service.cs` and the prices of its models in `Costs.cs`. A program on the player's computer also needs its arguments and an answer reader in `Programs.cs`.

**Something the AI should know:** add a `Part` in `Briefing.Write`. For details it can ask for, add a kind to `Briefing.Lookup` and to both halves of `Protocol.cs`.

### Rules to keep

- Never wait for the AI on the game thread.
- Never trust an answer: check every name, number and type. Read JSON with the `Json` helpers and pass outside text through `Text.Clean`.
- Check again when a step runs. The colony may have changed since the plan was made.
- One broken event or hook must never stop the others or the game.
- Hard-code no events, so other mods' events keep working.
- Rules and schema together must stay under 25,000 characters, or they don't fit on a Windows command line.

Pull requests are welcome. Run both `dotnet run --project tests` and `./test.ps1` first, and `./test.ps1 -Custom` if you touched the add-on, `AddOn.cs` or what is saved.

## Legal

The code, texts and pictures of this mod are under the [MIT licence](LICENSE): do what you like with them, but keep the licence with your copy, including the line that names this mod and links to it. That goes for forks and for mods that take over larger parts. If you publish one, please also name Unwritten and link to it in your mod's description. It comes without any warranty, and you use it at your own risk. The licence covers only what is ours, not what belongs to RimWorld, such as the screenshot in `design/colony.png`. The storytellers' portraits were made with AI. RimWorld's own [licence](https://rimworldgame.com/eula/) says that mods must be free.

The add-on for custom events comes with Microsoft's Roslyn, which has its own MIT licence next to it.

This is a hobby project. It is not affiliated with or endorsed by Anthropic, OpenAI, Google or any other AI company. You use your own account or key, and are responsible for its terms and costs.

Portions of the materials used to create this content/mod are trademarks and/or copyrighted works of Ludeon Studios Inc. All rights reserved by Ludeon. This content/mod is not official and is not endorsed by Ludeon.
