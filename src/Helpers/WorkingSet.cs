using System;
using System.Runtime;
using System.Runtime.InteropServices;

namespace Arietta.Helpers;

internal static class WorkingSet
{

    [DllImport("kernel32.dll")]
    private static extern bool SetProcessWorkingSetSize(nint hProcess, nint min, nint max);

    public static void Trim()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        try { SetProcessWorkingSetSize(-1, -1, -1); } catch { }
    }
}
