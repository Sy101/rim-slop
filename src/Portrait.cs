using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using RimWorld;
using UnityEngine;
using Verse;
using Waylith;
using Waylith.Windowing;

namespace Unwritten;

// The player's own picture for the storyteller whose personality they can write.
// A copy cut to the game's portrait size stays in the save data folder, so the original may be moved or deleted. A colony saves only the copy's name.
public static class Portrait
{
    private static string Folder => Path.Combine(GenFilePaths.SaveDataFolderPath, "UnwrittenPortraits");

    private static (Texture2D large, Texture2D tiny)? normal; // From Storyteller.xml.
    private static (Texture2D large, Texture2D tiny)? loaded; // The player's.
    private static (string, bool) shown = ("", false);

    // The game draws what the def holds, but each colony has its own picture. Without one, a storyteller the player wrote (written) is a plain figure and not the muffalo.
    public static void Show(string name, bool written)
    {
        if ((name, written) == shown) return;
        shown = (name, written);
        var def = Catalog.Ours;
        normal ??= (def.portraitLargeTex, def.portraitTinyTex);
        var placeholder = ContentFinder<Texture2D>.Get("Unwritten/Placeholder");
        (def.portraitLargeTex, def.portraitTinyTex) = written ? (placeholder, placeholder) : normal.Value;
        if (loaded is { } old)
        {
            UnityEngine.Object.Destroy(old.large);
            UnityEngine.Object.Destroy(old.tiny);
            loaded = null;
        }
        string path = Path.Combine(Folder, name);
        if (name == "" || !File.Exists(path)) return; // It is gone when a save comes from another computer.
        var large = Texture2D.LoadFromFile(path);
        var pixels = large.GetPixels32();
        for (int i = 0; i < pixels.Length; i++) pixels[i].a = (byte)(pixels[i].a * Mathf.InverseLerp(55, 115, i % large.width)); // The game writes its text over the left edge.
        large.SetPixels32(pixels);
        large.Apply();
        loaded = (large, Texture2D.LoadFromFile(path));
        (def.portraitLargeTex, def.portraitTinyTex) = loaded.Value;
    }

    public static void Choose(GameMaster master)
    {
        var app = EngineApplication.Instance;
        var options = new FileDialogOptions { Parent = app.Window, Title = "Choose a portrait", Filters = [new FileFilter("Pictures (PNG, JPG)", ["png", "jpg", "jpeg"])] };
        app.WindowSystem.System.Dialogs.OpenFileAsync(options).ContinueWith(done => app.InvokeOnApplicationThread(() =>
        {
            try
            {
                if (done.Result.Files.FirstOrDefault() is { } file && file.TryGetLocalPath(out string path)) master.Portrait = Add(path);
            }
            catch (Exception e)
            {
                Log.Warning("[Unwritten] The portrait could not be used. " + e);
                Messages.Message("This picture can't be used. Choose another PNG or JPG.", MessageTypeDefOf.RejectInput, false);
            }
        }));
    }

    // Returns the name of the copy. What sticks out is cut off, but not at the top, where the face usually is.
    public static string Add(string path)
    {
        var picture = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: true);
        var portrait = new Texture2D((int)Storyteller.PortraitSizeLarge.x, (int)Storyteller.PortraitSizeLarge.y, TextureFormat.RGBA32, mipChain: false);
        var target = RenderTexture.GetTemporary(portrait.width, portrait.height, 0);
        try
        {
            if (!picture.LoadImage(File.ReadAllBytes(path))) throw new InvalidDataException("It is neither PNG nor JPG.");
            picture.filterMode = FilterMode.Trilinear;
            picture.Apply();
            float wide = (float)picture.width / picture.height * portrait.height / portrait.width;
            var part = new Vector2(Math.Min(1, 1 / wide), Math.Min(1, wide));
            Graphics.Blit(picture, target, part, new Vector2((1 - part.x) / 2, 1 - part.y));
            RenderTexture.active = target;
            portrait.ReadPixels(new Rect(0, 0, portrait.width, portrait.height), 0, 0);
            byte[] copy = portrait.EncodeToPNG();
            string name = Convert.ToHexString(SHA256.HashData(copy))[..16] + ".png";
            Directory.CreateDirectory(Folder);
            File.WriteAllBytes(Path.Combine(Folder, name), copy);
            return name;
        }
        finally
        {
            RenderTexture.active = null;
            RenderTexture.ReleaseTemporary(target);
            UnityEngine.Object.Destroy(picture);
            UnityEngine.Object.Destroy(portrait);
        }
    }
}
