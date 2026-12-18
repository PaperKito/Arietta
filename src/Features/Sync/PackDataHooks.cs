using System;

namespace Arietta.Features.Sync;

internal static class PackDataHooks
{
    public static Action? Collect;
    public static Action? Restore;
}
