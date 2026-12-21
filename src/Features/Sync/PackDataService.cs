using Dapper;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Arietta.Core;
using Arietta.Features.Database;
using Arietta.Features.GamePacks;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Arietta.Features.Sync;

internal static class PackDataService
{
    private const string CommunityFileName = "community.json";

    private sealed record PackDataRow(string Name, byte[]? Content, long UpdateTime)
    {
        public string? Text => Content is null ? null : Encoding.UTF8.GetString(Content);
    }

    [ModuleInitializer]
    internal static void Register()
    {
        PackDataHooks.Collect = Collect;
        PackDataHooks.Restore = Restore;
    }

    public static void Collect()
    {
        foreach (GamePack pack in GamePackService.Packs)
        {
            try
            {

                if (PackDataStore.IsMigrated(pack.Id))
                {
                    continue;
                }
                if (pack.Capabilities.DataStore)
                {

                    EnsureImported(pack);
                    continue;
                }

                using var connection = DatabaseService.CreateConnection();
                CollectFiles(connection, pack.Id, PackCommunityPage.DataDir(pack), pack.SyncFiles);
                if (pack.Capabilities.Community)
                {
                    CollectCommunity(connection, pack.Id, PackCommunityPage.DataDir(pack));
                }
            }
            catch (Exception ex)
            {
                AppConfig.GetLogger("PackData").LogWarning(ex, "Collect pack data failed for {PackId}", pack.Id);
            }
        }
    }

    public static void EnsureImported(GamePack pack)
    {
        if (PackDataStore.IsMigrated(pack.Id) || !pack.Capabilities.DataStore)
        {
            return;
        }
        ImportPackData(pack);
    }

    private static void ImportPackData(GamePack pack)
    {
        string dir = PackCommunityPage.DataDir(pack);
        try
        {
            if (Directory.Exists(dir))
            {
                using var connection = DatabaseService.CreateConnection();
                foreach (string file in Directory.EnumerateFiles(dir, "*.json", SearchOption.AllDirectories))
                {
                    string name = Path.GetRelativePath(dir, file).Replace('\\', '/');
                    if (name == CommunityFileName)
                    {

                        CollectCommunity(connection, pack.Id, dir);
                    }
                    else if (!name.Contains('#'))
                    {
                        Upsert(connection, pack.Id, name, File.ReadAllBytes(file), MtimeOf(file));
                    }
                    TryDeleteFile(file);
                }

                foreach (string sub in Directory.EnumerateDirectories(dir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(sub).Any())
                        {
                            Directory.Delete(sub);
                        }
                    }
                    catch { }
                }
            }
            PackDataStore.MarkMigrated(pack.Id);
            AppConfig.GetLogger("PackData").LogInformation(
                "Pack data imported into PackData for {PackId}", pack.Id);
        }
        catch (Exception ex)
        {

            AppConfig.GetLogger("PackData").LogWarning(ex, "Pack data import failed for {PackId}", pack.Id);
        }
    }

    private static void TryDeleteFile(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch { }
    }

    private static void CollectFiles(SqliteConnection connection, string packId, string dir, List<string> patterns)
    {
        if (patterns is not { Count: > 0 })
        {
            return;
        }

        var present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (Directory.Exists(dir))
        {
            foreach (string file in Directory.EnumerateFiles(dir))
            {
                string name = Path.GetFileName(file);
                if (!MatchesAny(name, patterns))
                {
                    continue;
                }
                present.Add(name);
                Upsert(connection, packId, name, File.ReadAllBytes(file), MtimeOf(file));
            }
        }

        long now = Now();
        foreach (PackDataRow row in Rows(connection, packId))
        {
            if (row.Content is not null && !present.Contains(row.Name) && MatchesAny(row.Name, patterns))
            {

                connection.Execute(
                    "UPDATE PackData SET Content = NULL, UpdateTime = @now WHERE PackId = @packId AND Name = @name;",
                    new { packId, name = row.Name, now });
            }
        }
    }

    private static void CollectCommunity(SqliteConnection connection, string packId, string dir)
    {
        string path = Path.Combine(dir, CommunityFileName);
        long now = Now();
        if (!File.Exists(path))
        {

            connection.Execute(
                "UPDATE PackData SET Content = NULL, UpdateTime = @now WHERE PackId = @packId AND Content IS NOT NULL AND (Name = @cred OR Name LIKE @prefix);",
                new { packId, now, cred = PackDataStore.CommunityCredentialName, prefix = PackDataStore.CommunityAccountPrefix + "%" });
            return;
        }

        PackCommunityPage.CredentialFile? file;
        long mtime = MtimeOf(path);
        try
        {
            file = JsonSerializer.Deserialize<PackCommunityPage.CredentialFile>(File.ReadAllText(path));
        }
        catch (Exception ex)
        {
            AppConfig.GetLogger("PackData").LogWarning(ex, "Parse community credential failed for {PackId}", packId);
            return;
        }
        file ??= new PackCommunityPage.CredentialFile();

        Upsert(connection, packId, PackDataStore.CommunityCredentialName, Encoding.UTF8.GetBytes(file.Credential), mtime);

        var keys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var account in file.Accounts)
        {
            if (string.IsNullOrEmpty(account.Credential))
            {
                continue;
            }
            string key = AccountKey(account);
            keys.Add(key);
            Upsert(connection, packId, PackDataStore.CommunityAccountPrefix + key,
                Encoding.UTF8.GetBytes(JsonSerializer.Serialize(account)), mtime);
        }

        foreach (PackDataRow row in Rows(connection, packId))
        {
            if (row.Content is null || !row.Name.StartsWith(PackDataStore.CommunityAccountPrefix, StringComparison.Ordinal))
            {
                continue;
            }
            string key = row.Name[PackDataStore.CommunityAccountPrefix.Length..];
            if (!keys.Contains(key))
            {

                connection.Execute(
                    "UPDATE PackData SET Content = NULL, UpdateTime = @now WHERE PackId = @packId AND Name = @name;",
                    new { packId, name = row.Name, now });
            }
        }
    }

    public static void Restore()
    {
        foreach (GamePack pack in GamePackService.Packs)
        {
            try
            {

                if (PackDataStore.IsMigrated(pack.Id))
                {
                    continue;
                }
                using var connection = DatabaseService.CreateConnection();
                List<PackDataRow> rows = Rows(connection, pack.Id);
                if (rows.Count > 0)
                {
                    RestorePack(pack, PackCommunityPage.DataDir(pack), rows);
                }
            }
            catch (Exception ex)
            {
                AppConfig.GetLogger("PackData").LogWarning(ex, "Restore pack data failed for {PackId}", pack.Id);
            }
        }
    }

    private static void RestorePack(GamePack pack, string dir, List<PackDataRow> rows)
    {
        Directory.CreateDirectory(dir);

        foreach (PackDataRow row in rows)
        {
            if (!MatchesAny(row.Name, pack.SyncFiles))
            {
                continue;
            }
            string file = Path.Combine(dir, row.Name);
            if (row.Content is null)
            {

                if (File.Exists(file) && MtimeOf(file) < row.UpdateTime)
                {
                    File.Delete(file);
                }
                continue;
            }
            if (!File.Exists(file) || MtimeOf(file) < row.UpdateTime)
            {
                WriteAtomic(file, row.Content);
                File.SetLastWriteTimeUtc(file, DateTimeOffset.FromUnixTimeMilliseconds(row.UpdateTime).UtcDateTime);
            }
        }

        if (pack.Capabilities.Community)
        {
            RestoreCommunity(dir, rows);
        }
    }

    private static void RestoreCommunity(string dir, List<PackDataRow> rows)
    {

        var accounts = rows
            .Where(r => r.Name.StartsWith(PackDataStore.CommunityAccountPrefix, StringComparison.Ordinal) && r.Content is not null)
            .Select(r => TryDeserializeAccount(r.Content!))
            .Where(a => a is not null)
            .Select(a => a!)
            .ToList();
        string credential = rows
            .FirstOrDefault(r => r.Name == PackDataStore.CommunityCredentialName && r.Content is not null)?.Text ?? "";

        string path = Path.Combine(dir, CommunityFileName);
        try
        {
            if (JsonSerializer.Deserialize<PackCommunityPage.CredentialFile>(File.ReadAllText(path)) is { } disk)
            {
                var known = accounts.Select(AccountKey).ToHashSet(StringComparer.Ordinal);
                foreach (var account in disk.Accounts)
                {
                    if (!string.IsNullOrEmpty(account.Credential) && known.Add(AccountKey(account)))
                    {
                        accounts.Add(account);
                    }
                }
            }
        }
        catch { }

        WriteAtomic(path, Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
            new PackCommunityPage.CredentialFile { Credential = credential, Accounts = accounts })));
    }

    private static void Upsert(SqliteConnection connection, string packId, string name, byte[]? content, long updateTime)
    {

        connection.Execute("""
            INSERT INTO PackData (PackId, Name, Content, UpdateTime) VALUES (@packId, @name, @content, @updateTime)
            ON CONFLICT (PackId, Name) DO UPDATE SET
                Content = excluded.Content, UpdateTime = excluded.UpdateTime
            WHERE excluded.UpdateTime > PackData.UpdateTime AND excluded.Content IS NOT PackData.Content;
            """, new { packId, name, content, updateTime });
    }

    private static List<PackDataRow> Rows(SqliteConnection connection, string packId) =>
        connection.Query<PackDataRow>(
            "SELECT Name, Content, UpdateTime FROM PackData WHERE PackId = @packId;", new { packId }).ToList();

    private static PackAccountEntry? TryDeserializeAccount(byte[] content)
    {
        try
        {
            return JsonSerializer.Deserialize<PackAccountEntry>(Encoding.UTF8.GetString(content));
        }
        catch
        {
            return null;
        }
    }

    private static string AccountKey(PackAccountEntry account) => PackDataStore.AccountKey(account);

    private static bool MatchesAny(string name, List<string>? patterns)
    {
        if (patterns is not { Count: > 0 })
        {
            return false;
        }
        foreach (string pattern in patterns)
        {

            string regex = "^" + Regex.Escape(pattern).Replace(@"\*", ".*") + "$";
            if (Regex.IsMatch(name, regex, RegexOptions.IgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static long MtimeOf(string file) =>
        new DateTimeOffset(File.GetLastWriteTimeUtc(file)).ToUnixTimeMilliseconds();

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    private static void WriteAtomic(string file, byte[] content)
    {
        string tmp = file + ".tmp";
        File.WriteAllBytes(tmp, content);
        File.Move(tmp, file, overwrite: true);
    }

}
