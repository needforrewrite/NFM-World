namespace NFMWorldLibrary.Navigation;

public static class NavigationVersion
{
    /// <summary>
    /// Bump when navigation, stage or collision code changes the map cells, gate routes, launch ramps or
    /// jump probes. Every baked cache, here and on the archive, is rebuilt when this or the replay
    /// physics version changes; nothing else notices a code change.
    /// </summary>
    public const int CURRENT_VERSION = 8;
}
