using Microsoft.Extensions.Logging;
using Arietta.Core;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Arietta.Features.GamePacks;

public static class GamePackLauncher
{

    public const string Verb = "launchpack";

    public readonly record struct LaunchResult(string? Error, int AnchorPid, int GamePid);

    public static LaunchResult Launch(GamePack pack)
    {
        if (pack.Launch.UseProvider)
        {
            return LaunchByProvider(pack);
        }

        string? exe = pack.ExePath;
        if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
        {
            return new("game exe not set", 0, 0);
        }

        bool needsDecoy = !string.IsNullOrWhiteSpace(pack.Launch.DecoyParent);
        try
        {
            if (needsDecoy)
            {
                var args = new List<string>
                {
                    Verb,
                    "--exe", exe,
                    "--decoy", pack.Launch.DecoyParent!,
                };
                if (!string.IsNullOrWhiteSpace(pack.Launch.Args))
                {
                    args.Add("--args");
                    args.Add(pack.Launch.Args!);
                }
                args.Add("--cwd");
                args.Add(Path.GetDirectoryName(exe)!);

                Process? helper = SpawnSelf(args, elevate: pack.Launch.RequireAdmin || !DecoyParentLauncher.IsElevated);
                return new(null, helper?.Id ?? 0, 0);
            }

            var psi = new ProcessStartInfo(exe)
            {
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                UseShellExecute = true,
            };
            if (!string.IsNullOrWhiteSpace(pack.Launch.Args))
            {
                psi.Arguments = pack.Launch.Args!;
            }

            Process? game = Process.Start(psi);
            return new(null, game?.Id ?? 0, game?.Id ?? 0);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogError(ex, "Failed to launch pack {Id}", pack.Id);
            return new(ex.Message, 0, 0);
        }
    }

    private static LaunchResult LaunchByProvider(GamePack pack)
    {
        try
        {
            string method = string.IsNullOrWhiteSpace(pack.Launch.ProviderMethod)
                ? "launch"
                : pack.Launch.ProviderMethod!;
            if (!GamePackService.CanProvide(pack, method))
            {
                string error = "该游戏包没有配置启动方法";
                Arietta.Helpers.InAppToast.MainWindow?.ErrorSingle(error);
                return new(error, 0, 0);
            }

            string? gameRoot = GamePackService.GetGameRoot(pack);
            var req = new System.Text.Json.Nodes.JsonObject
            {
                ["game_root"] = gameRoot ?? "",
                ["server"] = pack.ServerCode ?? "",
            };
            JsonElement result = Task.Run(() => GamePackService.RunProviderAsync(pack, method, req, 30))
                .GetAwaiter().GetResult();
            int pid = 0;
            if (result.ValueKind == JsonValueKind.Object
                && (result.TryGetProperty("game_pid", out JsonElement pidEl)
                    || result.TryGetProperty("pid", out pidEl))
                && pidEl.TryGetInt32(out int parsed))
            {
                pid = parsed;
            }
            if (pid <= 0)
            {
                string error = "启动失败：未获取到游戏进程";
                Arietta.Helpers.InAppToast.MainWindow?.ErrorSingle(error);
                return new(error, 0, 0);
            }
            return new(null, pid, pid);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogError(ex, "Provider launch failed for {Id}", pack.Id);

            return new(ex.Message, 0, 0);
        }
    }


    private static Process? SpawnSelf(List<string> args, bool elevate)
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath ?? "Arietta.exe")
        {
            UseShellExecute = true,
        };
        if (elevate)
        {
            psi.Verb = "runas";
        }
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }
        return Process.Start(psi);
    }

    public static int RunVerb(string[] args)
    {
        string? exe = null;
        string? decoy = null;
        string? gameArgs = null;
        string? cwd = null;

        for (int i = 1; i < args.Length - 1; i++)
        {
            switch (args[i])
            {
                case "--exe": exe = args[++i]; break;
                case "--decoy": decoy = args[++i]; break;
                case "--args": gameArgs = args[++i]; break;
                case "--cwd": cwd = args[++i]; break;
            }
        }

        if (string.IsNullOrWhiteSpace(exe))
        {
            return 2;
        }

        try
        {
            return DecoyParentLauncher.RunAndWait(exe, gameArgs, cwd, decoy);
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("GamePack").LogError(ex, "launchpack failed for {Exe}", exe);
            return 1;
        }
    }

}
