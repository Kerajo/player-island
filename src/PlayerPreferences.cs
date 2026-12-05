using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;

internal static class PlayerPreferences
{
    private const string Key = @"HKEY_CURRENT_USER\Software\YandexMusicMiniPlayer";

    public static int LoadDesign()
    {
        return LoadIndex("Design", PlayerDesign.Names.Length, PlayerDesign.IslandIndex);
    }

    public static RevealAnimation? LoadAnimation()
    {
        int index = LoadIndex("Animation", PlayerRevealMotion.Names.Length, -1);
        return index < 0 ? (RevealAnimation?)null : (RevealAnimation)index;
    }

    public static bool LoadFrostedGlass() { return LoadIndex("FrostedGlass", 2, 1) == 1; }

    public static void SaveDesign(int design) { SaveIndex("Design", design); }
    public static void SaveAnimation(RevealAnimation animation) { SaveIndex("Animation", (int)animation); }
    public static void SaveFrostedGlass(bool enabled) { SaveIndex("FrostedGlass", enabled ? 1 : 0); }

    private static int LoadIndex(string name, int count, int fallback)
    {
        try
        {
            var value = Registry.GetValue(Key, name, fallback);
            if (value is int && (int)value >= 0 && (int)value < count) return (int)value;
        }
        catch (SecurityException error) { Trace.WriteLine(error); }
        catch (UnauthorizedAccessException error) { Trace.WriteLine(error); }
        catch (IOException error) { Trace.WriteLine(error); }
        return fallback;
    }

    private static void SaveIndex(string name, int value)
    {
        try { Registry.SetValue(Key, name, value, RegistryValueKind.DWord); }
        catch (SecurityException error) { Trace.WriteLine(error); }
        catch (UnauthorizedAccessException error) { Trace.WriteLine(error); }
        catch (IOException error) { Trace.WriteLine(error); }
    }
}
