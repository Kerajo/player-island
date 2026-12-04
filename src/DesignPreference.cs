using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using Microsoft.Win32;

internal static class DesignPreference
{
    private const string Key = @"HKEY_CURRENT_USER\Software\YandexMusicMiniPlayer";

    public static int Load()
    {
        try
        {
            var value = Registry.GetValue(Key, "Design", PlayerDesign.IslandIndex);
            if (value is int && (int)value >= 0 && (int)value < PlayerDesign.Names.Length) return (int)value;
        }
        catch (SecurityException error) { Trace.WriteLine(error); }
        catch (UnauthorizedAccessException error) { Trace.WriteLine(error); }
        catch (IOException error) { Trace.WriteLine(error); }
        return PlayerDesign.IslandIndex;
    }

    public static void Save(int design)
    {
        try { Registry.SetValue(Key, "Design", design, RegistryValueKind.DWord); }
        catch (SecurityException error) { Trace.WriteLine(error); }
        catch (UnauthorizedAccessException error) { Trace.WriteLine(error); }
        catch (IOException error) { Trace.WriteLine(error); }
    }
}
