using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Arietta.Features.Database;
using Dapper;
using Microsoft.Data.Sqlite;

namespace Arietta.Features.GamePacks;

public static class PackDataStore
{

    public const string CommunityCredentialName = "community#credential";

    public const string CommunityAccountPrefix = "community#account:";

    private const string MigratedKeyPrefix = "PackData.Migrated.";

    public static byte[]? Get(string packId, string name)
    {
        try
        {
            using var connection = Connection();
            return connection.QueryFirstOrDefault<byte[]?>(
                "SELECT Content FROM PackData WHERE PackId = @packId AND Name = @name;",
                new { packId, name });
        }
        catch
        {
            return null;
        }
    }

    public static string? GetText(string packId, string name)
    {
        byte[]? content = Get(packId, name);
        return content is null ? null : Encoding.UTF8.GetString(content);
    }

    public static void Set(string packId, string name, byte[]? content)
    {
        try
        {
            using var connection = Connection();
            connection.Execute(
                "INSERT INTO PackData (PackId, Name, Content, UpdateTime) VALUES (@packId, @name, @content, @now) " +
                "ON CONFLICT (PackId, Name) DO UPDATE SET Content = excluded.Content, UpdateTime = excluded.UpdateTime;",
                new { packId, name, content, now = Now() });
        }
        catch { }
    }

    public static void SetText(string packId, string name, string? text)
        => Set(packId, name, text is null ? null : Encoding.UTF8.GetBytes(text));

    public static void Delete(string packId, string name)
        => Set(packId, name, null);

    public static List<string> List(string packId, string prefix = "")
    {
        try
        {
            using var connection = Connection();
            return connection.Query<string>(
                "SELECT Name FROM PackData WHERE PackId = @packId AND Content IS NOT NULL AND Name LIKE @pattern ORDER BY Name;",
                new { packId, pattern = EscapeLike(prefix) + "%" }).ToList();
        }
        catch
        {
            return [];
        }
    }

    public static DateTimeOffset? UpdatedAt(string packId, string name)
    {
        try
        {
            using var connection = Connection();
            long? time = connection.QueryFirstOrDefault<long?>(
                "SELECT UpdateTime FROM PackData WHERE PackId = @packId AND Name = @name;",
                new { packId, name });
            return time is null ? null : DateTimeOffset.FromUnixTimeMilliseconds(time.Value);
        }
        catch
        {
            return null;
        }
    }

    public static string AccountKey(PackAccountEntry account)
        => !string.IsNullOrWhiteSpace(account.Uid)
            ? account.Uid
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(account.Credential)))[..16];

    internal static bool IsMigrated(string packId)
        => DatabaseService.GetValue<string>(MigratedKeyPrefix + packId) == "1";

    internal static void MarkMigrated(string packId)
        => DatabaseService.SetValue(MigratedKeyPrefix + packId, "1");

    private static SqliteConnection Connection() => DatabaseService.CreateConnection();

    private static string EscapeLike(string value) => value.Replace("[", "[[]");

    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
}
