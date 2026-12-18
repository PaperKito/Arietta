using System.Collections.Concurrent;

namespace Arietta.Core;

internal static class GameLaunchAnchor
{
    private static readonly ConcurrentDictionary<string, int> _anchors = new();

    public static void Set(string key, int pid) => _anchors[key] = pid;

    public static int Get(string key) => _anchors.TryGetValue(key, out int pid) ? pid : 0;

    public static void Clear(string key) => _anchors.TryRemove(key, out _);
}
