// The harness game is silent for as long as the harness runs in it, tests or idle: nobody plays a left-running
// test game. The game plays through Unity's own audio, so AudioListener.volume silences all of it; it is a runtime
// value, never saved, so the player's audio settings (config.dat) are untouched and the next game is loud again.
using UnityEngine;

namespace BetterHotkeys.Tests;

public static class Sound
{
    private static float? _saved; // the volume before muting; null = not muted by the harness

    /// <summary>Each frame: mute, and mute again if a scene or mission load reset the listener volume.</summary>
    public static void Keep()
    {
        try
        {
            if (_saved == null) { _saved = AudioListener.volume; TestPlugin.L.LogInfo($"Sound muted in the harness game (volume was {_saved.Value:0.##})."); }
            if (AudioListener.volume != 0f) AudioListener.volume = 0f;
        }
        catch (System.Exception e) { _saved ??= 1f; TestPlugin.L.LogWarning($"Sound mute failed: {e.Message}"); }
    }

    /// <summary>The test host unloads this build: the volume as it was (the next build mutes it again).</summary>
    public static void Restore()
    {
        if (_saved == null) return;
        try { AudioListener.volume = _saved.Value; } catch { /* best effort */ }
        _saved = null;
    }
}
