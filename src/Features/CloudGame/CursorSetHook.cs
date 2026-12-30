using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Arietta.Features.CloudGame;

internal static class CursorSetHook
{

    public static volatile int Suppress;

    public static long Calls;

    public static long SuppressedCalls;

    private static bool _installed;
    private static readonly List<string> _patchedModules = [];
    private static IntPtr _origSetCursor;

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate IntPtr SetCursorDelegate(IntPtr hCursor);

    private static SetCursorDelegate? _origDelegate;

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static IntPtr Hook(IntPtr hCursor)
    {
        _ = System.Threading.Interlocked.Increment(ref Calls);
        if (Suppress != 0)
        {
            _ = System.Threading.Interlocked.Increment(ref SuppressedCalls);
            return CallOrig(IntPtr.Zero);
        }
        return CallOrig(hCursor);
    }

    private static IntPtr CallOrig(IntPtr hCursor)
    {
        return _origDelegate is null ? IntPtr.Zero : _origDelegate(hCursor);
    }

    public static string PatchedModules => string.Join(",", _patchedModules);

    public static bool Install()
    {
        if (_installed)
        {
            return true;
        }
        try
        {
            IntPtr hookPtr = (IntPtr)(delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)&Hook;
            IntPtr self = GetModuleHandleW(null);
            foreach (ProcessModule mod in Process.GetCurrentProcess().Modules)
            {
                try
                {
                    IntPtr hMod = mod.BaseAddress;
                    if (hMod == IntPtr.Zero || hMod == self)
                    {
                        continue;
                    }
                    IntPtr slot = FindImportSlot(hMod, "USER32.dll", "SetCursor");
                    if (slot == IntPtr.Zero)
                    {
                        continue;
                    }
                    if (_origSetCursor == IntPtr.Zero)
                    {
                        _origSetCursor = Marshal.ReadIntPtr(slot);
                        _origDelegate = Marshal.GetDelegateForFunctionPointer<SetCursorDelegate>(_origSetCursor);
                    }
                    if (!VirtualProtect(slot, (nuint)IntPtr.Size, 0x04 , out uint oldProtect))
                    {
                        AppConfig.GetLogger<CloudGamePlayWindow>().LogWarning("CursorSetHook: VirtualProtect failed for {Mod}: {Err}", mod.ModuleName, Marshal.GetLastWin32Error());
                        continue;
                    }
                    try
                    {
                        Marshal.WriteIntPtr(slot, hookPtr);
                    }
                    finally
                    {
                        _ = VirtualProtect(slot, (nuint)IntPtr.Size, oldProtect, out _);
                    }
                    _patchedModules.Add(mod.ModuleName);
                }
                catch
                {

                }
            }
            _installed = _patchedModules.Count > 0;
            AppConfig.GetLogger<CloudGamePlayWindow>().LogInformation(
                "CursorSetHook installed={Ok} orig={Orig} modules={Modules}",
                _installed, _origSetCursor, PatchedModules);
            return _installed;
        }
        catch (Exception e)
        {
            AppConfig.GetLogger<CloudGamePlayWindow>().LogWarning(e, "CursorSetHook install failed");
            return false;
        }
    }

    private static IntPtr FindImportSlot(IntPtr module, string dllName, string funcName)
    {

        int peOffset = Marshal.ReadInt32(module, 0x3C);
        IntPtr pe = module + peOffset;
        if (Marshal.ReadInt32(pe) != 0x00004550 )
        {
            return IntPtr.Zero;
        }
        IntPtr opt = pe + 24;
        ushort magic = (ushort)Marshal.ReadInt16(opt);
        int dataDirOffset = magic == 0x20B ? 112 : 96;

        int importRva = Marshal.ReadInt32(opt, dataDirOffset + 8);
        if (importRva == 0)
        {
            return IntPtr.Zero;
        }
        IntPtr desc = module + importRva;
        while (true)
        {
            int originalFirstThunk = Marshal.ReadInt32(desc, 0);
            int nameRva = Marshal.ReadInt32(desc, 12);
            int firstThunk = Marshal.ReadInt32(desc, 16);
            if (originalFirstThunk == 0 && nameRva == 0 && firstThunk == 0)
            {
                break;
            }
            string? name = Marshal.PtrToStringAnsi(module + nameRva);
            if (string.Equals(name, dllName, StringComparison.OrdinalIgnoreCase))
            {
                IntPtr thunk = module + (originalFirstThunk != 0 ? originalFirstThunk : firstThunk);
                int index = 0;
                while (true)
                {
                    long entry = Marshal.ReadInt64(thunk, index * 8);
                    if (entry == 0)
                    {
                        break;
                    }

                    if ((entry & (1L << 63)) == 0)
                    {
                        IntPtr importByName = module + (int)(entry & 0x7FFFFFFF);
                        string? func = Marshal.PtrToStringAnsi(importByName + 2);
                        if (string.Equals(func, funcName, StringComparison.Ordinal))
                        {
                            return module + firstThunk + index * 8;
                        }
                    }
                    index++;
                }
            }
            desc += 20;
        }
        return IntPtr.Zero;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string? lpModuleName);

    [DllImport("kernel32.dll")]
    private static extern bool VirtualProtect(IntPtr lpAddress, nuint dwSize, uint flNewProtect, out uint lpflOldProtect);
}
