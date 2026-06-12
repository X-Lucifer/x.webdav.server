// -- Function：MiddlewareExtensions.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/05 16:34

using System.Text;
using Org.BouncyCastle.Crypto.Digests;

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
        var encrypt = new Sha256Digest();
        var input_bytes = Encoding.UTF8.GetBytes(input);
        encrypt.BlockUpdate(input_bytes, 0, input_bytes.Length);
        var hash_bytes = new byte[encrypt.GetDigestSize()];
        encrypt.DoFinal(hash_bytes, 0);
        return Convert.ToHexStringLower(hash_bytes);
    }

    #endregion
    
    #region WebDAV

    /// <summary>
    /// 添加WebDAV
    /// </summary>
    /// <param name="services"></param>
    /// <returns></returns>
    public static IServiceCollection AddWebDav(this IServiceCollection services)
    {
        services.AddSingleton<WebDavHostMiddleware>();
        return services;
    }

    /// <summary>
    /// 启用WebDAV
    /// </summary>
    /// <param name="app"></param>
    /// <returns></returns>
    public static IApplicationBuilder UseWebDav(this IApplicationBuilder app)
    {
        app.UseMiddleware<WebDavHostMiddleware>();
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

    #region CalDAV

    public static IServiceCollection AddCalDav(this IServiceCollection services)
    {
        services.AddSingleton<CalDavHostMiddleware>();
        return services;
    }

    public static IApplicationBuilder UseCalDav(this IApplicationBuilder app)
    {
        app.UseMiddleware<CalDavHostMiddleware>();
        return app;
    }

    #endregion

    #region CardDAV

    public static IServiceCollection AddCardDav(this IServiceCollection services)
    {
        services.AddSingleton<CardDavHostMiddleware>();
        return services;
    }

    public static IApplicationBuilder UseCardDav(this IApplicationBuilder app)
    {
        app.UseMiddleware<CardDavHostMiddleware>();
        return app;
    }

    #endregion
}