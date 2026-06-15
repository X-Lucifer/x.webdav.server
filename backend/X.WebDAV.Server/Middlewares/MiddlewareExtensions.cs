// -- Function：MiddlewareExtensions.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/05 16:34

using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// Middleware
/// </summary>
public static class MiddlewareExtensions
{   
    /// <summary>
    /// Cors Policy
    /// </summary>
    public const string CorsPolicy = "_cors_policy";
    
    #region Encrypt

    /// <summary>
    /// 加密
    /// </summary>
    /// <param name="input"></param>
    /// <returns></returns>
    public static string Encrypt(string input)
    {
        var input_bytes = Encoding.UTF8.GetBytes(input);
        var hash_bytes = SHA256.HashData(input_bytes);
        return Convert.ToHexStringLower(hash_bytes);
    }

    #endregion
    
    #region DAV

    /// <summary>
    /// 添加WebDAV
    /// </summary>
    /// <param name="services"></param>
    /// <returns></returns>
    public static IServiceCollection AddDavService(this IServiceCollection services)
    {
        services.TryAddSingleton<WebDavHostMiddleware>();
        services.TryAddSingleton<CardDavHostMiddleware>();
        services.TryAddSingleton<CalDavHostMiddleware>();
        return services;
    }

    /// <summary>
    /// 启用WebDAV
    /// </summary>
    /// <param name="app"></param>
    /// <returns></returns>
    public static IApplicationBuilder UseDavService(this IApplicationBuilder app)
    {
        app.UseMiddleware<WebDavHostMiddleware>();
        app.UseMiddleware<CardDavHostMiddleware>();
        app.UseMiddleware<CalDavHostMiddleware>();
        return app;
    }

    #endregion

    #region WebDAV Basic Auth

    /// <summary>
    /// 添加Basic认证
    /// </summary>
    public static IServiceCollection AddBasicAuth(this IServiceCollection services, string connection_string)
    {
        services.AddSingleton(x => new BasicAuthenticationMiddleware(x.GetRequiredService<ILoggerFactory>(), connection_string));
        return services;
    }

    /// <summary>
    /// 启用Basic认证
    /// </summary>
    /// <param name="app"></param>
    /// <returns></returns>
    public static IApplicationBuilder UseBasicAuth(this IApplicationBuilder app)
    {
        app.UseMiddleware<BasicAuthenticationMiddleware>();
        return app;
    }

    #endregion
}