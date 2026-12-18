using Dapper;
using Microsoft.Extensions.Logging;
using Microsoft.Windows.AppLifecycle;
using Arietta.Core;
using Arietta.Features.Database;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Arietta.Features.PlayTime;

internal class PlayTimeRecordService
{
    private readonly ILogger<PlayTimeRecordService> _logger;

    private readonly PlayTimeStatsService _playTimeStatsService;

    public PlayTimeRecordService(ILogger<PlayTimeRecordService> logger, PlayTimeStatsService playTimeStatsService)
    {
        _logger = logger;
        _playTimeStatsService = playTimeStatsService;
    }

    public static PlayTimeRecordService Create()
    {
        return new PlayTimeRecordService(
            AppConfig.GetLogger<PlayTimeRecordService>(),
            AppConfig.GetService<PlayTimeStatsService>());
    }

    public async Task LogPlayTimeAsync(string key, int pid)
    {
        try
        {

            Arietta.Helpers.WorkingSet.Trim();
            var instance = AppInstance.FindOrRegisterForKey($"playtime_{pid}");
            if (!instance.IsCurrent)
            {
                _logger.LogWarning("Game process ({key}, {gamePid}) has been recorded by process ({playtimePid})", key, pid, instance.ProcessId);
                return;
            }
            _logger.LogInformation("Start to log playtime ({key}, {pid})", key, pid);
            var process = Process.GetProcessById(pid);

            DateTime sessionStart = TryGetStartTime(process) ?? DateTime.Now;
            LogStartState(key, process, sessionStart);
            var sw = Stopwatch.StartNew();
            long last = 0;
            while (true)
            {
                await Task.Delay(Random.Shared.Next(800, 1200));
                if (HasExitedSafe(process))
                {
                    var now = DateTimeOffset.Now;
                    Log(key, pid, PlayTimeState.Stop, now.ToUnixTimeMilliseconds(), $"{SafeProcessName(process)} [{now}]");
                    SavePlayTimeStats(key, pid, sessionStart, now.DateTime);
                    break;
                }
                else
                {
                    if (sw.ElapsedMilliseconds - last > 30000)
                    {
                        Log(key, pid, PlayTimeState.Play);
                        last = sw.ElapsedMilliseconds;
                    }
                }
            }
            DatabaseService.SetValue($"playtime_total_{key}", _playTimeStatsService.GetPlayTimeTotal(key));
            _logger.LogInformation("End log playtime ({key}, {pid})", key, pid);
        }
        catch (Exception ex)
        {
            Log(key, pid, PlayTimeState.Error, 0, ex.Message);
            _logger.LogError(ex, "Log play time: GameBiz {key}, Pid {pid}", key, pid);
        }
    }

    private void LogStartState(string key, Process process, DateTime processStartTime)
    {
        var startTime = new DateTimeOffset(processStartTime);
        Log(key, process.Id, PlayTimeState.Start, startTime.ToUnixTimeMilliseconds(), $"{SafeProcessName(process)} [{startTime}]");
        using var dapper = DatabaseService.CreateConnection();

        var last = dapper.QueryFirstOrDefault<PlayTimeItemStruct>("SELECT * FROM PlayTimeItem WHERE GameBiz = @key AND Pid = @Id ORDER BY TimeStamp DESC LIMIT 1;", new { key, process.Id });
        DateTimeOffset time = startTime;
        if (last.TimeStamp > startTime.ToUnixTimeMilliseconds())
        {
            time = DateTimeOffset.FromUnixTimeMilliseconds(last.TimeStamp);
        }

        var now = DateTimeOffset.Now;
        if (now - time >= TimeSpan.FromSeconds(60))
        {
            List<PlayTimeItem> list = new List<PlayTimeItem>();
            while (true)
            {
                time = time.AddMilliseconds(Random.Shared.Next(30_000, 32_000));
                if (time < now)
                {
                    list.Add(new PlayTimeItem
                    {
                        TimeStamp = time.ToUnixTimeMilliseconds(),
                        GameBiz = key,
                        Pid = process.Id,
                        State = PlayTimeState.Play,
                    });
                }
                else
                {
                    break;
                }
            }
            using var t = dapper.BeginTransaction();
            dapper.Execute("INSERT OR REPLACE INTO PlayTimeItem (TimeStamp, GameBiz, Pid, State, CursorPos, Message) VALUES (@TimeStamp, @GameBiz, @Pid, @State, @CursorPos, @Message);", list, t);
            t.Commit();
        }
    }

    private void Log(string key, int pid, PlayTimeState state, long ts = 0, string? message = null)
    {
        try
        {
            using var dapper = DatabaseService.CreateConnection();
            var item = new PlayTimeItem
            {
                TimeStamp = ts == 0 ? DateTimeOffset.Now.ToUnixTimeMilliseconds() : ts,
                GameBiz = key,
                Pid = pid,
                State = state,
                Message = message,
            };
            dapper.Execute("INSERT OR REPLACE INTO PlayTimeItem (TimeStamp, GameBiz, Pid, State, CursorPos, Message) VALUES (@TimeStamp, @GameBiz, @Pid, @State, @CursorPos, @Message);", item);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Log play time: GameBiz {key}, Pid {pid}, State {state}, Message {message}", key, pid, state, message);
        }
    }

    private void SavePlayTimeStats(string key, int pid, DateTime startTime, DateTime endTime)
    {
        try
        {
            using var dapper = DatabaseService.CreateConnection();
            var stats = new PlayTimeStats
            {
                GameBiz = key,
                Pid = pid,
                StartTime = new DateTimeOffset(startTime).ToUnixTimeMilliseconds(),
                EndTime = new DateTimeOffset(endTime).ToUnixTimeMilliseconds(),
            };
            using var t = dapper.BeginTransaction();
            dapper.Execute("INSERT OR REPLACE INTO PlayTimeStats (GameBiz, Pid, StartTime, EndTime, Interruption, Type) VALUES (@GameBiz, @Pid, @StartTime, @EndTime, @Interruption, @Type);", stats);
            dapper.Execute("DELETE FROM PlayTimeItem WHERE GameBiz = @GameBiz AND Pid = @Pid AND TimeStamp >= @StartTime AND TimeStamp <= @EndTime;", stats);
            t.Commit();
            _logger.LogInformation("Save play time stats: GameBiz {key}, Pid {pid}, StartTime {startTime}, EndTime {endTime}, Interruption {interruption}", key, pid, startTime, endTime, false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Save play time stats: GameBiz {key}, Pid {pid}, StartTime {startTime}, EndTime {endTime}, Interruption {interruption}", key, pid, startTime, endTime, false);
        }
    }

    public Task StartProcessToLogAsync(string key, int? anchorPid = null)
    {
        try
        {
            _logger.LogInformation("Start to log playtime ({key}), waiting for the game process in the helper process", key);
            StartPlayTimeLoggerProcess(key, null, anchorPid);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Start process to log play time: {key}", key);
        }
        return Task.CompletedTask;
    }

    public Task StartProcessToLogAsync(string key, int launchedPid, string launchedProcessName)
    {
        string[] names = GetGameExeNames(key);
        bool launchedIsGame = names.Length > 0
            && string.Equals(launchedProcessName, Path.GetFileNameWithoutExtension(names[0]), StringComparison.OrdinalIgnoreCase);
        if (launchedIsGame)
        {
            return StartProcessToLogAsync(key, launchedPid);
        }
        StartProcessToLogAsync(key, anchorPid: launchedPid);
        return Task.CompletedTask;
    }

    public async Task WaitGameProcessAndLogAsync(string key, int anchorPid = 0)
    {
        try
        {

            var waiter = AppInstance.FindOrRegisterForKey($"playtime_wait_{key.Replace(':', '_')}");
            if (!waiter.IsCurrent)
            {
                _logger.LogWarning("Another helper process is waiting for the game process ({key}, {pid})", key, waiter.ProcessId);
                return;
            }
            string[] names = GetGameExeNames(key);
            if (names.Length == 0)
            {

                _logger.LogError("No exe names resolved for key {key}: game entry not found (game pack registry not loaded?)", key);
                return;
            }
            DateTime deadline = DateTime.Now.AddSeconds(30);
            DateTime hardCap = DateTime.Now.AddMinutes(10);
            Process? lastResort = null;
            while (true)
            {
                await Task.Delay(2000);
                var parents = anchorPid > 0 ? ProcessTree.BuildParentMap() : null;

                var process = parents is { Count: > 0 }
                    ? FindLoggableProcess(key, names, anchorPid, anchorPid, parents)
                    : FindLoggableProcess(key, names, anchorPid, 0, null);
                if (process is not null)
                {
                    await LogPlayTimeAsync(key, process.Id);
                    return;
                }

                if (anchorPid > 0)
                {
                    lastResort?.Dispose();
                    lastResort = FindLoggableProcess(key, names, anchorPid, 0, null);
                }

                if (anchorPid > 0 && IsProcessAlive(anchorPid) && DateTime.Now < hardCap)
                {
                    continue;
                }
                if (DateTime.Now < deadline)
                {
                    continue;
                }
                if (lastResort is not null)
                {

                    _logger.LogWarning("Anchored wait found no descendant ({key}, anchor {anchor}); falling back to pid {pid}",
                        key, anchorPid, lastResort.Id);
                    await LogPlayTimeAsync(key, lastResort.Id);
                    return;
                }
                _logger.LogWarning("No game process found within 30s ({key}), playtime not recorded: {names}", key, string.Join("/", names));
                return;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Wait game process to log play time: {key}", key);
        }
    }


    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !HasExitedSafe(process);
        }
        catch
        {
            return false;
        }
    }

    private static DateTime? TryGetStartTime(Process process)
    {
        try
        {
            return process.StartTime;
        }
        catch
        {
            return null;
        }
    }


    private static string SafeProcessName(Process process)
    {
        try
        {
            return process.ProcessName;
        }
        catch
        {
            return "?";
        }
    }

    private static bool HasExitedSafe(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch
        {

        }
        if (ProcessImage.GetPath(process) is not null)
        {
            return false;
        }
        try
        {
            Process[] all = Process.GetProcesses();
            try
            {
                int pid = process.Id;
                return !all.Any(x => x.Id == pid);
            }
            finally
            {
                foreach (Process p in all)
                {
                    p.Dispose();
                }
            }
        }
        catch
        {
            return true;
        }
    }

    private static IEnumerable<Process> EnumerateSessionProcesses(string[] names)
    {
        int session = Process.GetCurrentProcess().SessionId;
        foreach (string name in names)
        {
            foreach (Process process in Process.GetProcessesByName(name))
            {
                bool inSession;
                try
                {
                    inSession = process.SessionId == session;
                }
                catch
                {
                    inSession = true;
                }
                if (inSession)
                {
                    yield return process;
                }
                else
                {
                    process.Dispose();
                }
            }
        }
    }

    public static bool HasOwnStartRecord(string key, int pid)
    {
        try
        {
            using var dapper = DatabaseService.CreateConnection();

            return dapper.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM PlayTimeItem WHERE GameBiz = @key AND Pid = @pid AND State = @state;",
                new { key, pid, state = (int)PlayTimeState.Start }) > 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsOwnRestartedSession(string key, int pid, DateTime processStartTime)
    {
        try
        {

            if (HasOwnStartRecord(key, pid))
            {
                return false;
            }
            using var dapper = DatabaseService.CreateConnection();
            long lastEndMs = dapper.ExecuteScalar<long>(
                "SELECT COALESCE(MAX(EndTime), 0) FROM PlayTimeStats WHERE GameBiz = @key;", new { key });
            if (lastEndMs <= 0)
            {
                return false;
            }
            long startMs = new DateTimeOffset(processStartTime).ToUnixTimeMilliseconds();
            if (startMs < lastEndMs - 5_000 || startMs > lastEndMs + 30_000)
            {
                return false;
            }

            return !HasStartRecordForOtherKey(key, pid);
        }
        catch
        {
            return false;
        }
    }

    public static bool HasStatsRecord(string key, long minEndTimeMs)
    {
        try
        {
            using var dapper = DatabaseService.CreateConnection();

            return dapper.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM PlayTimeStats WHERE GameBiz = @key AND EndTime >= @minEndTimeMs;",
                new { key, minEndTimeMs }) > 0;
        }
        catch
        {
            return false;
        }
    }

    private Process? FindLoggableProcess(string key, string[] names, int excludePid = 0, int anchorPid = 0, Dictionary<int, int>? parents = null)
    {
        bool requireDescendant = anchorPid > 0 && parents is { Count: > 0 };
        foreach (var process in EnumerateSessionProcesses(names))
        {
            try
            {
                int id = process.Id;
                if (excludePid > 0 && id == excludePid)
                {

                    process.Dispose();
                    continue;
                }
                if (requireDescendant && !ProcessTree.IsSelfOrDescendant(id, anchorPid, parents!))
                {

                    LogCandidateOnce(id, "notdesc", () => AppConfig.GetLogger<PlayTimeRecordService>().LogInformation(
                        "FindLoggableProcess ({key}) rejected pid {pid}: not a descendant of anchor {anchor}", key, id, anchorPid));
                    process.Dispose();
                    continue;
                }
                if (HasStartRecordForOtherKey(key, id))
                {

                    LogCandidateOnce(id, "otherkey", () => AppConfig.GetLogger<PlayTimeRecordService>().LogInformation(
                        "FindLoggableProcess ({key}) rejected pid {pid}: Start record belongs to another key", key, id));
                    process.Dispose();
                    continue;
                }
                if (AppInstance.GetInstances().Any(x => x.Key == $"playtime_{id}"))
                {

                    LogCandidateOnce(id, "recording", () => AppConfig.GetLogger<PlayTimeRecordService>().LogInformation(
                        "FindLoggableProcess ({key}) rejected pid {pid}: another logger already owns it", key, id));
                    process.Dispose();
                    continue;
                }
                string? image = ProcessImage.GetPath(process);
                if (image is not null && IsUnderOtherGameDir(key, image))
                {

                    LogCandidateOnce(id, "otherdir", () => AppConfig.GetLogger<PlayTimeRecordService>().LogInformation(
                        "FindLoggableProcess ({key}) rejected pid {pid}: image {image} sits under another entry's dir", key, id, image));
                    process.Dispose();
                    continue;
                }
                return process;
            }
            catch (Exception ex)
            {

                LogCandidateOnce(process.Id, "throw", () => AppConfig.GetLogger<PlayTimeRecordService>().LogWarning(
                    "FindLoggableProcess ({key}) failed on pid {pid}: {msg}", key, process.Id, ex.Message));
            }
        }
        return null;
    }

    private void StartPlayTimeLoggerProcess(string key, int? pid, int? anchorPid = null)
    {
        try
        {
            string exe = Environment.ProcessPath
                ?? Path.Combine(AppContext.BaseDirectory, $"{AppConfig.AppName}.exe");
            string arguments = pid is null
                ? $"playtime --biz \"{key}\""
                : $"playtime --biz \"{key}\" --pid {pid}";
            if (anchorPid is { } anchor)
            {
                arguments += $" --anchor-pid {anchor}";
            }
            Process.Start(new ProcessStartInfo
            {
                FileName = exe,
                Arguments = arguments,
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory,
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Start playtime logger process: GameBiz {key}, Pid {pid}", key, pid);
        }
    }

    public async Task StartProcessToLogAsync(string key, int pid)
    {
        try
        {
            Process process = Process.GetProcessById(pid);
            string[] names = GetGameExeNames(key);
            string processName = SafeProcessName(process);
            if (names.Length > 0 && !names.Contains(processName, StringComparer.OrdinalIgnoreCase))
            {
                _logger.LogWarning("Game process ({key}, {gamePid}) is not the expected process ({name})", key, pid, processName);
                return;
            }
            if (AppInstance.GetInstances().Any(x => x.Key == $"playtime_{pid}"))
            {
                _logger.LogWarning("Game process ({key}, {gamePid}) has been recorded by another process", key, pid);
                return;
            }

            _logger.LogInformation("Start process to log play time: GameBiz {key}, Pid {pid}", key, pid);
            StartPlayTimeLoggerProcess(key, pid);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Start process to log play time: GameBiz {key}, Pid {pid}", key, pid);
        }
    }

    public string[] GetGameExeNames(string key)
    {

        GameRegistry.GameEntry? entry = GameRegistry.FindEntryByKey(key);
        var names = (entry?.ExeNames ?? Array.Empty<string>())
            .Select(x => Path.GetFileNameWithoutExtension(x))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Cast<string>()
            .ToList();
        string? path = GameRegistry.GetConfiguredExePath(entry);
        if (!string.IsNullOrWhiteSpace(path))
        {
            string configured = Path.GetFileNameWithoutExtension(path);
            if (!string.IsNullOrWhiteSpace(configured))
            {
                names.Add(configured);
            }
        }
        return names.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _candidateDiagLogged = new();

    private static void LogCandidateOnce(int pid, string kind, Action log)
    {
        if (_candidateDiagLogged.TryAdd($"{pid}:{kind}", 0))
        {
            log();
        }
    }

    public Process? FindRunningClient(string key)
    {
        try
        {
            string[] names = GetGameExeNames(key);

            string? root = Path.GetDirectoryName(GameRegistry.GetConfiguredExePath(GameRegistry.FindEntryByKey(key)));

            int anchor = GameLaunchAnchor.Get(key);
            var parents = anchor > 0 ? ProcessTree.BuildParentMap() : null;
            if (parents is { Count: 0 })
            {
                parents = null;
            }
            Process? anchored = null;
            Process? fallback = null;
            foreach (Process process in EnumerateSessionProcesses(names))
            {
                if (HasStartRecordForOtherKey(key, process.Id))
                {

                    process.Dispose();
                    continue;
                }
                string? image = ProcessImage.GetPath(process);
                if (root is not null && IsUnderGameDir(image, root))
                {

                    LogCandidateOnce(process.Id, "match", () => AppConfig.GetLogger<PlayTimeRecordService>().LogInformation(
                        "FindRunningClient ({key}) matched own dir: pid {pid}, image {image}", key, process.Id, image));
                    anchored?.Dispose();
                    fallback?.Dispose();
                    return process;
                }

                if (image is not null && IsUnderOtherGameDir(key, image))
                {
                    LogCandidateOnce(process.Id, "other", () => AppConfig.GetLogger<PlayTimeRecordService>().LogInformation(
                        "FindRunningClient ({key}) excluded other-server process: pid {pid}, image {image}", key, process.Id, image));
                    process.Dispose();
                    continue;
                }

                if (parents is not null && ProcessTree.IsSelfOrDescendant(process.Id, anchor, parents))
                {
                    if (anchored is null)
                    {
                        anchored = process;
                    }
                    else
                    {
                        process.Dispose();
                    }
                    continue;
                }

                if (fallback is null)
                {
                    if (image is null)
                    {
                        LogCandidateOnce(process.Id, "unreadable", () => AppConfig.GetLogger<PlayTimeRecordService>().LogWarning(
                            "FindRunningClient ({key}) pid {pid}: image path unreadable, fallback to name-only match (multi-install attribution unreliable)",
                            key, process.Id));
                    }
                    fallback = process;
                }
                else
                {
                    process.Dispose();
                }
            }

            if (anchored is not null)
            {
                fallback?.Dispose();
                return anchored;
            }
            return fallback;
        }
        catch
        {

        }
        return null;
    }

    public static bool HasStartRecordForOtherKey(string key, int pid)
    {
        try
        {
            using var dapper = DatabaseService.CreateConnection();
            return dapper.ExecuteScalar<long>(
                "SELECT COUNT(*) FROM PlayTimeItem WHERE Pid = @pid AND State = @state AND GameBiz != @key;",
                new { pid, state = (int)PlayTimeState.Start, key }) > 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsUnderOtherGameDir(string key, string imagePath)
    {

        string? ownRoot = NormalizeDir(Path.GetDirectoryName(GameRegistry.GetConfiguredExePath(GameRegistry.FindEntryByKey(key))));
        foreach (GameRegistry.GameEntry entry in GameRegistry.Games)
        {

            if (string.Equals(entry.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            string? otherRoot = NormalizeDir(Path.GetDirectoryName(GameRegistry.GetConfiguredExePath(entry)));
            if (otherRoot is null || string.Equals(otherRoot, ownRoot, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (IsUnderGameDir(imagePath, otherRoot))
            {
                return true;
            }
        }
        return false;
    }

    private static string? NormalizeDir(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
        {
            return null;
        }
        try
        {
            return Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
    }

    private static bool IsUnderGameDir(string? imagePath, string gameRoot)
    {
        string? imageDir = string.IsNullOrEmpty(imagePath) ? null : Path.GetDirectoryName(imagePath);
        if (string.IsNullOrEmpty(imageDir))
        {
            return false;
        }
        string relative = Path.GetRelativePath(gameRoot, imageDir);
        return relative == "." || (!Path.IsPathRooted(relative) && !(relative == ".." || relative.StartsWith(@"..\")));
    }
}
