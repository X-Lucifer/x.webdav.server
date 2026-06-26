// -- Function：BasicAuthenticationMiddleware.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/05 23:23

using System.Text;
using Microsoft.Data.Sqlite;

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// Basic Auth
/// </summary>
public class BasicAuthenticationMiddleware(
    ILoggerFactory logger_factory,
    string connection_string)
    : IMiddleware
{
    private const string Scheme = "Basic";

    private static readonly string[] _auth_paths = ["/webdav", "/caldav", "/carddav", "/.well-known/carddav", "/.well-known/caldav"];

    /// <inheritdoc />
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var logger = logger_factory.CreateLogger<BasicAuthenticationMiddleware>();
        try
        {
            var is_auth = _auth_paths.Any(path => context.Request.Path.StartsWithSegments(path));

            if (is_auth)
            {
                if (!context.Request.Headers.ContainsKey("Authorization"))
                {
                    await Challenge(context);
                    return;
                }

                var auth_header = context.Request.Headers.Authorization.ToString();
                if (!auth_header.StartsWith(Scheme + " ", StringComparison.OrdinalIgnoreCase))
                {
                    await Challenge(context);
                    return;
                }

                var encode_auth = auth_header[Scheme.Length..].Trim();
                string decode_auth;
                try
                {
                    decode_auth = Encoding.UTF8.GetString(Convert.FromBase64String(encode_auth));
                }
                catch (FormatException)
                {
                    await Challenge(context);
                    return;
                }

                var auth = decode_auth.Split(':', StringSplitOptions.RemoveEmptyEntries);
                if (auth.Length != 2)
                {
                    await Challenge(context);
                    return;
                }

                var username = auth[0];
                var password = auth[1];
                await using var db = new SqliteConnection(connection_string);
                await db.OpenAsync();
                await using var cmd = db.CreateCommand();
                cmd.CommandText = "SELECT PasswordHash FROM AppUsers WHERE UserName = @name COLLATE NOCASE";
                cmd.Parameters.AddWithValue("@name", username);
                if (await cmd.ExecuteScalarAsync() is not string hash)
                {
                    await Challenge(context);
                    return;
                }

                var hash_password = MiddlewareExtensions.Encrypt(password);
                if (!hash.Equals(hash_password, StringComparison.OrdinalIgnoreCase))
                {
                    await Challenge(context);
                    return;
                }

                context.Items["DavUser"] = username;
                await next(context);
            }
            else
            {
                await next(context);
            }
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "出现异常");
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.ContentType = "text/plain";
            await context.Response.WriteAsync("Internal Server Error");
            await context.Response.CompleteAsync();
        }
    }

    private static async Task Challenge(HttpContext context)
    {
        context.Response.Headers.WWWAuthenticate = """
                                                   Basic realm="WebDAV"
                                                   """;
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        context.Response.ContentType = "text/plain";
        await context.Response.WriteAsync("Authentication required");
        await context.Response.CompleteAsync();
    }
}
