using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using NLog;
using NLog.Web;
using X.WebDAV.Server.Endpoints;
using X.WebDAV.Server.Middlewares;
using X.WebDAV.Server.Models.Dtos;
using X.WebDAV.Server.Services;
using static System.Text.CodePagesEncodingProvider;
using static X.WebDAV.Server.Middlewares.MiddlewareExtensions;

namespace X.WebDAV.Server;

/// <summary>
/// Program
/// </summary>
public class Program
{
    /// <summary>
    /// Main
    /// </summary>
    public static async Task Main(string[] args)
    {
        var nlog = Path.Combine(AppContext.BaseDirectory, "nlog.config");
        var log = LogManager.Setup().LoadConfigurationFromFile(nlog).GetCurrentClassLogger();
        try
        {
            Encoding.RegisterProvider(Instance);
            var builder = WebApplication.CreateSlimBuilder(args);

            var static_root = Environment.GetEnvironmentVariable("STATIC_ROOT");
            if (!string.IsNullOrWhiteSpace(static_root)) builder.WebHost.UseWebRoot(static_root);

            builder.Services.AddCors
            (x =>
                {
                    x.AddPolicy
                    (
                        CorsPolicy,
                        z =>
                        {
                            z.AllowAnyHeader()
                                .AllowAnyMethod()
                                .AllowAnyOrigin()
                                .SetIsOriginAllowed(_ => true);
                        }
                    );
                }
            );
            var config = builder.Configuration;
            var sqlite_config = config.GetConnectionString("Default");

            // database init
            await InitDatabase(sqlite_config);

            builder.Services.Configure<SsoConfig>(config.GetSection(nameof(SsoConfig)));
            builder.Services.AddSingleton<ISsoConfig>(x => x.GetRequiredService<IOptions<SsoConfig>>().Value);
            builder.Services.Configure<ForwardedHeadersOptions>(x => { x.ForwardedHeaders = ForwardedHeaders.All; });
            builder.Services.AddLogging(x => { x.ClearProviders().AddNLogWeb(); });
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<IUserService>(x => new UserService(sqlite_config,
                x.GetRequiredService<ISsoConfig>(), x.GetRequiredService<ILogger<UserService>>()));
            builder.Services.AddAuthentication(x =>
            {
                x.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
                x.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                x.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            }).AddJwtBearer(x =>
            {
                var ssocfg = config.GetSection(nameof(SsoConfig)).Get<SsoConfig>();
                var bytes = Encoding.UTF8.GetBytes(ssocfg.SigningKey);
                x.SaveToken = true;
                x.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateIssuerSigningKey = true,
                    ValidAudience = ssocfg.Audience,
                    ValidIssuer = ssocfg.Issuer,
                    IssuerSigningKey = new SymmetricSecurityKey(bytes)
                };
                x.Events = new JwtBearerEvents
                {
                    OnChallenge = async ctx =>
                    {
                        var api = new ApiResult
                        {
                            Code = -2,
                            SubCode = StatusCodes.Status401Unauthorized,
                            Message = "Authentication Failed"
                        };
                        ctx.HandleResponse();
                        ctx.Response.StatusCode = StatusCodes.Status200OK;
                        ctx.Response.ContentType = "application/json";
                        await ctx.Response.WriteAsync(api.ToString());
                    }
                };
            });
            builder.Services.AddAuthorization();
            builder.Services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(x =>
            {
                x.SerializerOptions.TypeInfoResolver = AppJsonSerializerContext.Default;
            });
            builder.Services.AddBasicAuth(sqlite_config).AddWebDav().AddCalDav().AddCardDav();
            builder.WebHost.UseKestrel(x =>
            {
                x.AllowAlternateSchemes = true;
                x.Limits.MaxRequestBodySize = null;
                x.Limits.MaxRequestBufferSize = null;
                x.Limits.KeepAliveTimeout = TimeSpan.FromMinutes(3);
                x.Limits.RequestHeadersTimeout = TimeSpan.FromSeconds(60);
                x.UseSystemd();
            });

            builder.Host.UseConsoleLifetime().UseNLog();
            builder.Services.AddResponseCaching();
            var app = builder.Build();

            EnsureBaseDirectories(app.Environment);

            app.UseApiEndpoint();
            app.UseManageEndpoint();

            app.UseBasicAuth().UseWebDav().UseCalDav().UseCardDav();
            app.UseStaticFiles(new StaticFileOptions
            {
                ContentTypeProvider = new FileExtensionContentTypeProvider()
            });
            app.UseRouting();
            app.UseCors(CorsPolicy);
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapFallbackToFile("/admin/{*path}", "admin/index.html");
            await app.RunAsync();
        }
        catch (Exception e)
        {
            log.Fatal(e);
        }
        finally
        {
            LogManager.Shutdown();
        }
    }

    private static void EnsureBaseDirectories(IWebHostEnvironment env)
    {
        var base_dir = Environment.GetEnvironmentVariable("DATA_DIR");

        if (string.IsNullOrWhiteSpace(base_dir)) base_dir = Path.Combine(env.ContentRootPath, "data");

        foreach (var dir in new[] { "webdav", "caldav", "carddav" })
        {
            var path = Path.Combine(base_dir, dir);
            if (!Directory.Exists(path))
            {
                Directory.CreateDirectory(path);
            }
        }

        foreach (var dav in new[] { "caldav", "carddav" })
        {
            var default_path = Path.Combine(base_dir, dav, "default");
            if (!Directory.Exists(default_path))
            {
                Directory.CreateDirectory(default_path);
            }
        }
    }

    private static async Task InitDatabase(string config)
    {
        await using var db = new SqliteConnection(config);
        await db.OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = """
                          CREATE TABLE IF NOT EXISTS AppUsers (
                              Id TEXT PRIMARY KEY,
                              UserName TEXT NOT NULL,
                              PasswordHash TEXT NOT NULL,
                              CreateTime TEXT NOT NULL
                          )
                          """;
        await cmd.ExecuteNonQueryAsync();

        await using var check = db.CreateCommand();
        check.CommandText = "SELECT COUNT(1) FROM AppUsers";
        var count = (long)(await check.ExecuteScalarAsync())!;
        if (count == 0)
        {
            await using var insert = db.CreateCommand();
            insert.CommandText =
                "INSERT INTO AppUsers (Id, UserName, PasswordHash, CreateTime) VALUES (@id, @name, @hash, @time)";
            insert.Parameters.AddWithValue("@id", Guid.NewGuid().ToString());
            insert.Parameters.AddWithValue("@name", "admin");
            insert.Parameters.AddWithValue("@hash", Encrypt("1q2w3E*"));
            insert.Parameters.AddWithValue("@time", DateTime.Now.ToString("O"));
            await insert.ExecuteNonQueryAsync();
        }
    }
}