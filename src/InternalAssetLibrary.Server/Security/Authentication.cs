using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using InternalAssetLibrary.Contracts;
using InternalAssetLibrary.Server.Data;

namespace InternalAssetLibrary.Server.Security;

internal sealed record RequestIdentity(
    Guid UserId,
    Guid SessionId,
    string Username,
    bool IsAdmin,
    HashSet<string> Permissions)
{
    public bool HasPermission(string permission) => IsAdmin || Permissions.Contains(permission);
}

internal static class TokenService
{
    public static string CreateToken() => Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

internal sealed class BearerSessionMiddleware(RequestDelegate next)
{
    public const string IdentityKey = "InternalAssetLibrary.Identity";

    public async Task InvokeAsync(HttpContext context, IAppDataStore store)
    {
        var token = GetAccessToken(context);
        if (token is not null)
        {
            if (token.Length is >= 32 and <= 256)
            {
                var now = DateTimeOffset.UtcNow;
                var tokenHash = TokenService.HashToken(token);
                var identity = await store.ProjectAsync(state =>
                {
                    var session = state.Sessions.FirstOrDefault(item =>
                        item.TokenHash.Equals(tokenHash, StringComparison.Ordinal) && item.ExpiresAt > now);
                    if (session is null)
                    {
                        return null;
                    }

                    var user = state.Users.FirstOrDefault(item => item.Id == session.UserId && item.IsEnabled);
                    return user is null
                        ? null
                        : new RequestIdentity(
                            user.Id,
                            session.Id,
                            user.Username,
                            user.IsAdmin,
                            new HashSet<string>(user.Permissions, StringComparer.OrdinalIgnoreCase));
                }, context.RequestAborted);

                if (identity is not null)
                {
                    context.Items[IdentityKey] = identity;
                }
            }
        }

        await next(context);
    }

    private static string? GetAccessToken(HttpContext context)
    {
        var header = context.Request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return header[7..].Trim();
        }

        if (context.Request.Path.StartsWithSegments(LibraryRealtimeProtocol.HubPath))
        {
            var queryToken = context.Request.Query["access_token"].ToString().Trim();
            return queryToken.Length == 0 ? null : queryToken;
        }

        return null;
    }
}

internal static class AccessControl
{
    public static RequestIdentity RequireUser(HttpContext context)
    {
        if (context.Items[BearerSessionMiddleware.IdentityKey] is not RequestIdentity identity)
        {
            throw new ApiException(StatusCodes.Status401Unauthorized, "authentication_required", "请先登录。", "Bearer");
        }

        return identity;
    }

    public static RequestIdentity RequirePermission(HttpContext context, string permission)
    {
        var identity = RequireUser(context);
        if (!identity.HasPermission(permission))
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "permission_denied", "当前账号没有执行此操作的权限。");
        }

        return identity;
    }

    public static RequestIdentity RequireAdmin(HttpContext context)
    {
        var identity = RequireUser(context);
        if (!identity.IsAdmin)
        {
            throw new ApiException(StatusCodes.Status403Forbidden, "administrator_required", "此操作仅管理员可用。");
        }

        return identity;
    }
}
