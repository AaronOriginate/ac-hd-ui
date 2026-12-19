// AcUiHd: HD interface images for the Unity AC client.
//
// The client keeps loading the original DAT images exactly as it does now and keeps using them for
// everything that depends on their pixel size: layout, tiling, native-size drawing, scrollbars,
// meters and pixel work such as the toolbar orb cut-outs. Only at the moment an image is drawn is
// it swapped for an HD copy of the same picture, drawn into the same rectangle with the same
// (normalised) texture coordinates and smooth filtering. Nothing can change size or position.
//
// Two hooks (see INTEGRATION.md):
//   AcUiPanel.Tex(id)              ->  AcUiHd.Attach(texture, id) on the texture it returns
//   AcGuiBatch.DrawTexture...      ->  image = AcUiHd.ForDraw(image[, texCoords]) on entry
//
// HD images are read from <persistentDataPath>/ui-hd/<id>.png (override with AC_UI_HD_DIR) and
// loaded on first draw, so only images that are actually shown use memory. AC_UI_HD=0 turns it off.
// Any image the pack does not have is drawn as the original. With AC_UI_HD_LOG=1, ids drawn without
// an HD copy are listed in ui-hd/missing.txt.
//
// MIT licence.

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

public static class AcUiHd
{
    public static bool On = Environment.GetEnvironmentVariable("AC_UI_HD") != "0";

    private static string s_Dir;
    private static readonly bool s_Log = Environment.GetEnvironmentVariable("AC_UI_HD_LOG") == "1";

    // original texture instance id -> image id
    private static readonly Dictionary<int, string> s_Ids = new Dictionary<int, string>();
    // original texture instance id -> HD copy (null when there is none), one per wrap mode
    private static readonly Dictionary<int, Texture2D> s_Clamp = new Dictionary<int, Texture2D>();
    private static readonly Dictionary<int, Texture2D> s_Repeat = new Dictionary<int, Texture2D>();
    private static readonly HashSet<string> s_Missing = new HashSet<string>();

    private static int s_Loaded;
    private static long s_Bytes;

    public static string Dir
    {
        get
        {
            if (s_Dir == null)
            {
                string env = Environment.GetEnvironmentVariable("AC_UI_HD_DIR");
                s_Dir = !string.IsNullOrWhiteSpace(env) ? env.Trim() : Path.Combine(Application.persistentDataPath, "ui-hd");
            }
            return s_Dir;
        }
        set { s_Dir = value; Clear(); }
    }

    /// <summary>Remember which image id a loaded original texture is. Returns the texture unchanged.</summary>
    public static Texture2D Attach(Texture2D original, string id)
    {
        if (original != null && !string.IsNullOrEmpty(id))
        {
            s_Ids[original.GetInstanceID()] = id;
        }
        return original;
    }

    /// <summary>The texture to draw in place of <paramref name="image"/> for a full (0..1) draw.</summary>
    public static Texture ForDraw(Texture image)
    {
        return Swap(image, tiled: false);
    }

    /// <summary>The texture to draw for a draw with texture coordinates; coordinates outside 0..1 tile.</summary>
    public static Texture ForDraw(Texture image, Rect texCoords)
    {
        bool tiled = texCoords.xMin < -0.0001f || texCoords.yMin < -0.0001f || texCoords.xMax > 1.0001f || texCoords.yMax > 1.0001f;
        return Swap(image, tiled);
    }

    private static Texture Swap(Texture image, bool tiled)
    {
        if (!On || image == null)
        {
            return image;
        }
        int key = image.GetInstanceID();
        if (!s_Ids.TryGetValue(key, out string id))
        {
            return image;
        }
        Dictionary<int, Texture2D> cache = tiled ? s_Repeat : s_Clamp;
        if (!cache.TryGetValue(key, out Texture2D hd))
        {
            hd = Load(id, tiled ? TextureWrapMode.Repeat : TextureWrapMode.Clamp);
            cache[key] = hd;
        }
        return hd != null ? hd : image;
    }

    private static Texture2D Load(string id, TextureWrapMode wrap)
    {
        string path = Path.Combine(Dir, id + ".png");
        if (!File.Exists(path))
        {
            NoteMissing(id);
            return null;
        }
        try
        {
            byte[] bytes = File.ReadAllBytes(path);
            Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: true);
            if (!t.LoadImage(bytes, markNonReadable: false))
            {
                UnityEngine.Object.Destroy(t);
                return null;
            }
            t.name = "hd " + id;
            t.filterMode = FilterMode.Trilinear;
            t.wrapMode = wrap;
            t.anisoLevel = 0;
            t.Apply(updateMipmaps: true, makeNoLongerReadable: true);
            s_Loaded++;
            s_Bytes += (long)t.width * t.height * 4 * 4 / 3;
            return t;
        }
        catch (Exception ex)
        {
            Debug.LogWarning("[AcUiHd] " + id + ": " + ex.Message);
            return null;
        }
    }

    private static void NoteMissing(string id)
    {
        if (!s_Log || !s_Missing.Add(id))
        {
            return;
        }
        try
        {
            File.AppendAllText(Path.Combine(Dir, "missing.txt"), id + "\n");
        }
        catch (Exception)
        {
        }
    }

    /// <summary>Drop every HD copy (for a pack change or a settings toggle); they reload on next draw.</summary>
    public static void Clear()
    {
        foreach (Texture2D t in s_Clamp.Values) if (t != null) UnityEngine.Object.Destroy(t);
        foreach (Texture2D t in s_Repeat.Values) if (t != null) UnityEngine.Object.Destroy(t);
        s_Clamp.Clear();
        s_Repeat.Clear();
        s_Loaded = 0;
        s_Bytes = 0;
    }

    public static string Stats()
    {
        return string.Format("HD UI {0}: {1} images loaded, about {2:0} MB, from {3}", On ? "on" : "off", s_Loaded, s_Bytes / 1048576.0, Dir);
    }
}
