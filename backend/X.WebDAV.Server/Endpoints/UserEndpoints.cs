// -- Function：UserEndpoints.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：业务API端点, NativeAOT兼容
//  ---- Author：Lucifer
//  ------ Date：2025/06/12

using X.WebDAV.Server.Models.Dtos;
using X.WebDAV.Server.Services;

namespace X.WebDAV.Server.Endpoints;
// ReSharper disable InconsistentNaming

public static class UserEndpoints
{
    public static IApplicationBuilder UseApiEndpoint(this IApplicationBuilder app)
    {
        if (app is not WebApplication web)
            return app;

        web.MapPost("/api/user/login", Login);
        web.MapPost("/api/user/change-password", ChangePassword).RequireAuthorization();
        return app;
    }

    private static async Task<IResult> Login(LoginQo input, IUserService service)
    {
        var result = await service.LoginAsync(input);
        return Results.Json(result, AppJsonSerializerContext.Default.ApiResultLoginVo, "application/json");
    }

    private static async Task<IResult> ChangePassword(ChangePasswordQo input, HttpContext ctx, IUserService service)
    {
        var uid_claim = ctx.User.Claims.FirstOrDefault(x => x.Type == "uid")
                        ?? throw new Exception("No user claim found");
        var uid = Guid.Parse(uid_claim.Value);
        var result = await service.ChangePasswordAsync(uid, input);
        return Results.Json(result, AppJsonSerializerContext.Default.ApiResultBoolean, "application/json");
    }
}