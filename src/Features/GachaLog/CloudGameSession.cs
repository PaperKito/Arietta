using System;

namespace Arietta.Features.GachaLog;

public static class CloudGameSession
{

    private static readonly TimeSpan ValidWindow = TimeSpan.FromMinutes(10);

    private static readonly object Gate = new();

    private static string? _cookie;
    private static string? _xToken;
    private static string? _traceId;
    private static DateTime _updatedAtUtc;

    public static bool IsValid
    {
        get
        {
            lock (Gate)
            {
                return HasCredentials() && (DateTime.UtcNow - _updatedAtUtc) <= ValidWindow;
            }
        }
    }

    public static void Update(string? cookie, string? xToken, string? traceId)
    {
        if (string.IsNullOrWhiteSpace(cookie) && string.IsNullOrWhiteSpace(xToken))
        {
            return;
        }
        lock (Gate)
        {
            _cookie = cookie;
            _xToken = xToken;
            _traceId = traceId;
            _updatedAtUtc = DateTime.UtcNow;
        }
    }

    public static SessionSnapshot? TryGetSnapshot()
    {
        lock (Gate)
        {
            if (!HasCredentials() || (DateTime.UtcNow - _updatedAtUtc) > ValidWindow)
            {
                return null;
            }
            return new SessionSnapshot(_cookie, _xToken, _traceId);
        }
    }

    public static void Clear()
    {
        lock (Gate)
        {
            _cookie = null;
            _xToken = null;
            _traceId = null;
            _updatedAtUtc = default;
        }
    }

    private static bool HasCredentials() =>
        !string.IsNullOrWhiteSpace(_cookie) || !string.IsNullOrWhiteSpace(_xToken);

    public sealed record SessionSnapshot(string? Cookie, string? XToken, string? TraceId);
}
