#if DEBUG
using System;
using System.IO;
using System.Linq;
using RimWorld;
using Verse;

namespace RimSlop;

// Debug builds only. test.ps1 starts the game with -rimsloptest and reads selftest.txt from the save folder.
public class SelfTest(Game game) : GameComponent
{
    private const int EndTick = 3500; // three storyteller checks, so a repeated event would show up
    private static readonly bool Enabled = Environment.GetCommandLineArgs().Contains("-rimsloptest");
    private readonly Game game = game;
    private int frames;

    public override void StartedNewGame()
    {
        if (!Enabled) return;
        game.storyteller.def = DefDatabase<StorytellerDef>.GetNamed("RimSlop");
        game.storyteller.Notify_DefChanged();
    }

    public override void GameComponentUpdate()
    {
        if (!Enabled || Find.CurrentMap == null) return;
        if (Find.TickManager.TicksGame < EndTick)
        {
            Find.TickManager.CurTimeSpeed = TimeSpeed.Ultrafast;
            return;
        }
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;

        // Spread over frames so each window is drawn before its screenshot.
        switch (frames++)
        {
            case 0:
                Check();
                Find.LetterStack.LettersListForReading.FirstOrDefault(IsHello)?.OpenLetter();
                break;
            case 60: ScreenshotTaker.TakeNonSteamShot("letter"); break;
            case 90:
                Find.WindowStack.TryRemove(typeof(Dialog_NodeTree), false);
                Find.WindowStack.Add(new Page_SelectStorytellerInGame());
                break;
            case 150: ScreenshotTaker.TakeNonSteamShot("storyteller"); break;
            case 210: Root.Shutdown(); break;
        }
    }

    private static bool IsHello(Letter letter) => letter.Label.ToString() == StorytellerComp_RimSlop.HelloLabel;

    private static void Check()
    {
        int letters = Find.LetterStack.LettersListForReading.Count(IsHello);
        int comps = Find.Storyteller.storytellerComps.Count(comp => comp is StorytellerComp_RimSlop);
        var fired = Find.CurrentMap.StoryState.lastFireTicks.Keys.Select(def => def.defName).ToList();
        bool ok = letters == 1 && comps == 1 && fired.Count == 1;
        File.WriteAllText(Path.Combine(GenFilePaths.SaveDataFolderPath, "selftest.txt"),
            $"{(ok ? "PASS" : "FAIL")} letters={letters} comps={comps} fired={fired.ToCommaList()}");
    }
}
#endif
