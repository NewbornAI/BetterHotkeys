// The game's pause menu: the game takes its own keys away while it is open, but the mod reads the keyboard itself.
using KingArt.GameCore;
using KingArt.GameCore.ApplicationState;

namespace BetterHotkeys;

internal static class PauseMenu
{
    private static IApplicationStateHandler _handler;

    /// <summary>The game is paused (read once a frame in battle, so the service is kept).</summary>
    internal static bool Open
    {
        get
        {
            try
            {
                if (_handler == null || _handler.WasCollected) _handler = ServiceLocator.GetService<IApplicationStateHandler>();
                return _handler != null && _handler.CurrentState == ApplicationState.Paused;
            }
            catch { _handler = null; return false; }
        }
    }
}
