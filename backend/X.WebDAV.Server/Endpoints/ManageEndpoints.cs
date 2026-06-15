// -- Function：ManageEndpoints.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：管理后台 API（NativeAOT 兼容，统一 ApiResult 返回）
//  ---- Author：Lucifer
//  ------ Date：2025/06/12

using System.Collections.Frozen;
using System.Security.Claims;
using System.Text;
using X.WebDAV.Server.Middlewares;
using X.WebDAV.Server.Models.Dtos;
using X.WebDAV.Server.Services;

namespace X.WebDAV.Server.Endpoints;

public static class ManageEndpoints
{
    private static readonly FrozenDictionary<string, string> _type_roots = new Dictionary<string, string>
    {
        ["webdav"] = "webdav",
        ["caldav"] = "caldav",
        ["carddav"] = "carddav"
    }.ToFrozenDictionary(StringComparer.Ordinal);

    private static readonly FrozenDictionary<string, string> _content_types =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".ics"] = "text/calendar",
            [".vcf"] = "text/vcard",
            [".vcard"] = "text/vcard",
            [".txt"] = "text/plain",
            [".html"] = "text/html",
            [".htm"] = "text/html",
            [".json"] = "application/json",
            [".xml"] = "application/xml",
            [".pdf"] = "application/pdf",
            [".png"] = "image/png",
            [".jpg"] = "image/jpeg",
            [".jpeg"] = "image/jpeg",
            [".gif"] = "image/gif"
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static IApplicationBuilder UseManageEndpoint(this IApplicationBuilder app)
    {
        if (app is not WebApplication web)
        {
            return app;
        }

        // -- File management --
        web.MapGet("/api/manage/files", ListFiles).RequireAuthorization();
        web.MapGet("/api/manage/files/content", ReadFileContent).RequireAuthorization();
        web.MapGet("/api/manage/files/raw", ServeRawFile).RequireAuthorization();
        web.MapPut("/api/manage/files/content", WriteFileContent).RequireAuthorization();
        web.MapPost("/api/manage/files/upload", UploadFile).RequireAuthorization();
        web.MapDelete("/api/manage/files", DeleteFile).RequireAuthorization();
        web.MapPost("/api/manage/files/move", MoveFile).RequireAuthorization();
        web.MapPost("/api/manage/files/mkdir", MkDir).RequireAuthorization();
        web.MapPost("/api/manage/files/batch-delete", BatchDeleteFiles).RequireAuthorization();

        // -- User management --
        web.MapGet("/api/manage/users", ListUsers).RequireAuthorization();
        web.MapPost("/api/manage/users", CreateUser).RequireAuthorization();
        web.MapDelete("/api/manage/users/{id:guid}", DeleteUser).RequireAuthorization();
        web.MapPut("/api/manage/users/{id:guid}/password", ResetPassword).RequireAuthorization();
        web.MapGet("/api/manage/users/{id:guid}/delete-impact", GetUserDeleteImpact).RequireAuthorization();

        return app;
    }

    #region File Management

    private static IResult ListFiles(
        HttpContext ctx,
        IWebHostEnvironment env,
        string path = "",
        string type = "webdav",
        int page = 1,
        int pageSize = 20
    )
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Json(new ApiResult<FileListVo>().Error("不支持的类型"),
                        AppJsonSerializerContext.Default.ApiResultFileListVo);
        }

        if (!TryResolveManagedPath(ctx, env, root_name, path,
                                   AppJsonSerializerContext.Default.ApiResultFileListVo,
                                   out var dir_path,
                                   out var error))
        {
            return error!;
        }

        if (!Directory.Exists(dir_path))
        {
            Directory.CreateDirectory(dir_path);
            return Json(
                        new ApiResult<FileListVo>().Success(new FileListVo
                                                                { Entries = [], Total = 0, Page = 1, PageSize = pageSize }),
                        AppJsonSerializerContext.Default.ApiResultFileListVo);
        }

        if (page < 1)
        {
            page = 1;
        }

        if (pageSize < 1)
        {
            pageSize = 20;
        }

        var all_entries = new List<FileEntryVo>();
        var dir_info = new DirectoryInfo(dir_path);

        foreach (var entry in dir_info.EnumerateFileSystemInfos())
        {
            var is_dir = entry is DirectoryInfo;
            var size = is_dir ? 0 : ((FileInfo)entry).Length;
            var is_empty = !is_dir || !((DirectoryInfo)entry).EnumerateFileSystemInfos().Any();

            all_entries.Add(new FileEntryVo
            {
                Name = entry.Name,
                IsDirectory = is_dir,
                Size = size,
                LastModified = entry.LastWriteTime.ToString("O"),
                ContentType = is_dir ? null : GetContentType(entry.Name),
                IsEmpty = is_empty
            });
        }

        all_entries.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory)
            {
                return a.IsDirectory ? -1 : 1;
            }

            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        var total = all_entries.Count;
        var entries = all_entries.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        return Json(
                    new ApiResult<FileListVo>().Success(new FileListVo
                                                            { Entries = entries, Total = total, Page = page, PageSize = pageSize }),
                    AppJsonSerializerContext.Default.ApiResultFileListVo);
    }

    private static async Task<IResult> ReadFileContent(
        HttpContext ctx,
        IWebHostEnvironment env,
        string path = "",
        string type = "webdav"
    )
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Json(new ApiResult<FileContentVo>().Error("不支持的类型"),
                        AppJsonSerializerContext.Default.ApiResultFileContentVo);
        }

        if (!TryResolveManagedPath(ctx, env, root_name, path,
                                   AppJsonSerializerContext.Default.ApiResultFileContentVo,
                                   out var file_path,
                                   out var error))
        {
            return error!;
        }

        if (!File.Exists(file_path))
        {
            return Json(new ApiResult<FileContentVo>().Error("文件不存在"),
                        AppJsonSerializerContext.Default.ApiResultFileContentVo);
        }

        var content = await File.ReadAllTextAsync(file_path, ctx.RequestAborted);
        return Json(new ApiResult<FileContentVo>().Success(new FileContentVo
        {
            Name = Path.GetFileName(file_path),
            Content = content,
            ContentType = GetContentType(file_path)
        }), AppJsonSerializerContext.Default.ApiResultFileContentVo);
    }

    private static IResult ServeRawFile(
        HttpContext ctx,
        IWebHostEnvironment env,
        string path = "",
        string type = "webdav"
    )
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Results.BadRequest("不支持的类型");
        }

        string file_path;
        try
        {
            var tenant_root = GetTenantRoot(ctx, env, root_name);
            file_path = NormalizePathUnderRoot(tenant_root, path);
        }
        catch
        {
            return Results.BadRequest("非法路径");
        }

        if (!File.Exists(file_path))
        {
            return Results.NotFound();
        }

        var ct = GetContentType(file_path);
        return Results.File(file_path, ct);
    }

    private static async Task<IResult> WriteFileContent(
        HttpContext ctx,
        IWebHostEnvironment env,
        FileContentVo input,
        string path = "",
        string type = "webdav"
    )
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Json(new ApiResult<bool>().Error("不支持的类型"),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        if (!TryResolveManagedPath(ctx, env, root_name, path,
                                   AppJsonSerializerContext.Default.ApiResultBoolean,
                                   out var file_path,
                                   out var error))
        {
            return error!;
        }

        // 保留你之前已经加过的 CardDAV 多 vCard 拆分逻辑。
        if (IsCardDavVCard(type, file_path))
        {
            var result = await VCardImportHelper.SaveAsync(file_path, input.Content ?? "", ctx.RequestAborted);
            return Json(new ApiResult<bool>().Success(result.Count > 0),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        // 保留你之前已经加过的 CalDAV 多对象 .ics 拆分逻辑。
        if (IsCalDavICalendar(type, file_path))
        {
            var result = await ICalendarImportHelper.SaveAsync(file_path, input.Content ?? "", ctx.RequestAborted);
            return Json(new ApiResult<bool>().Success(result.Count > 0),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        EnsureParentDir(file_path);
        await File.WriteAllTextAsync(file_path, input.Content ?? "", ctx.RequestAborted);
        return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static async Task<IResult> UploadFile(
        HttpContext ctx,
        IWebHostEnvironment env,
        string path = "",
        string type = "webdav"
    )
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Json(new ApiResult<int>().Error("不支持的类型"),
                        AppJsonSerializerContext.Default.ApiResultInt32);
        }

        if (!TryResolveManagedPath(ctx, env, root_name, path,
                                   AppJsonSerializerContext.Default.ApiResultInt32,
                                   out var dir_path,
                                   out var error))
        {
            return error!;
        }

        var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
        if (form.Files.Count == 0)
        {
            return Json(new ApiResult<int>().Error("请选择文件"),
                        AppJsonSerializerContext.Default.ApiResultInt32);
        }

        Directory.CreateDirectory(dir_path);

        var count = 0;

        foreach (var file in form.Files)
        {
            if (file.Length == 0)
            {
                continue;
            }

            if (!IsSafePathSegment(file.FileName))
            {
                return Json(new ApiResult<int>().Error("文件名非法"),
                            AppJsonSerializerContext.Default.ApiResultInt32);
            }

            var file_path = Path.Combine(dir_path, file.FileName);

            // 保留 CardDAV 导入拆分。
            if (IsCardDavVCard(type, file_path))
            {
                using var reader = new StreamReader(
                                                    file.OpenReadStream(),
                                                    Encoding.UTF8,
                                                    true);

                var content = await reader.ReadToEndAsync(ctx.RequestAborted);
                var result = await VCardImportHelper.SaveAsync(file_path, content, ctx.RequestAborted);
                count += result.Count;
                continue;
            }

            // 保留 CalDAV 导入拆分。
            if (IsCalDavICalendar(type, file_path))
            {
                using var reader = new StreamReader(
                                                    file.OpenReadStream(),
                                                    Encoding.UTF8,
                                                    true);

                var content = await reader.ReadToEndAsync(ctx.RequestAborted);
                var result = await ICalendarImportHelper.SaveAsync(file_path, content, ctx.RequestAborted);
                count += result.Count;
                continue;
            }

            EnsureParentDir(file_path);
            await using var stream = new FileStream(file_path, FileMode.Create);
            await file.CopyToAsync(stream, ctx.RequestAborted);
            count++;
        }

        return Json(new ApiResult<int>().Success(count), AppJsonSerializerContext.Default.ApiResultInt32);
    }

    private static IResult DeleteFile(
        HttpContext ctx,
        IWebHostEnvironment env,
        string path = "",
        string type = "webdav"
    )
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Json(new ApiResult<bool>().Error("不支持的类型"),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        if (!TryResolveManagedPath(ctx, env, root_name, path,
                                   AppJsonSerializerContext.Default.ApiResultBoolean,
                                   out var full_path,
                                   out var error))
        {
            return error!;
        }

        if (Directory.Exists(full_path))
        {
            if (Directory.EnumerateFileSystemEntries(full_path).Any())
            {
                return Json(new ApiResult<bool>().Error("目录不为空，无法删除"),
                            AppJsonSerializerContext.Default.ApiResultBoolean);
            }

            Directory.Delete(full_path, false);
            return Json(new ApiResult<bool>().Success(true),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        if (File.Exists(full_path))
        {
            File.Delete(full_path);
            return Json(new ApiResult<bool>().Success(true),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        return Json(new ApiResult<bool>().Error("文件或目录不存在"),
                    AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static IResult MoveFile(
        HttpContext ctx,
        IWebHostEnvironment env,
        MoveFileQo input
    )
    {
        if (!_type_roots.TryGetValue(input.Type, out var root_name))
        {
            return Json(new ApiResult<bool>().Error("不支持的类型"),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        if (!TryResolveManagedPath(ctx, env, root_name, input.SourcePath,
                                   AppJsonSerializerContext.Default.ApiResultBoolean,
                                   out var src_path,
                                   out var src_error))
        {
            return src_error!;
        }

        if (!TryResolveManagedPath(ctx, env, root_name, input.DestPath,
                                   AppJsonSerializerContext.Default.ApiResultBoolean,
                                   out var dest_path,
                                   out var dest_error))
        {
            return dest_error!;
        }

        if (!File.Exists(src_path) && !Directory.Exists(src_path))
        {
            return Json(new ApiResult<bool>().Error("源文件不存在"),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        EnsureParentDir(dest_path);

        if (File.Exists(src_path))
        {
            File.Move(src_path, dest_path, true);
        }
        else
        {
            Directory.Move(src_path, dest_path);
        }

        return Json(new ApiResult<bool>().Success(true),
                    AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static IResult MkDir(
        HttpContext ctx,
        IWebHostEnvironment env,
        string path = "",
        string type = "webdav"
    )
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Json(new ApiResult<bool>().Error("不支持的类型"),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        if (!TryResolveManagedPath(ctx, env, root_name, path,
                                   AppJsonSerializerContext.Default.ApiResultBoolean,
                                   out var dir_path,
                                   out var error))
        {
            return error!;
        }

        if (!Directory.Exists(dir_path))
        {
            Directory.CreateDirectory(dir_path);
            return Json(new ApiResult<bool>().Success(true),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        return Json(new ApiResult<bool>().Error("目录已存在"),
                    AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static IResult BatchDeleteFiles(
        HttpContext ctx,
        IWebHostEnvironment env,
        BatchDeleteQo input
    )
    {
        if (!_type_roots.TryGetValue(input.Type, out var root_name))
        {
            return Json(new ApiResult<int>().Error("不支持的类型"),
                        AppJsonSerializerContext.Default.ApiResultInt32);
        }

        string tenant_root;
        try
        {
            tenant_root = GetTenantRoot(ctx, env, root_name);
        }
        catch
        {
            return Json(new ApiResult<int>().Error("无法获取当前用户目录"),
                        AppJsonSerializerContext.Default.ApiResultInt32);
        }

        var deleted = 0;
        var errors = new List<string>();

        foreach (var p in input.Paths)
        {
            if (string.IsNullOrWhiteSpace(p))
            {
                continue;
            }

            string full;
            try
            {
                full = NormalizePathUnderRoot(tenant_root, p);
            }
            catch
            {
                errors.Add(p + " (非法路径)");
                continue;
            }

            try
            {
                if (File.Exists(full))
                {
                    File.Delete(full);
                    deleted++;
                }
                else if (Directory.Exists(full))
                {
                    if (Directory.EnumerateFileSystemEntries(full).Any())
                    {
                        errors.Add(p + " (目录不为空)");
                        continue;
                    }

                    Directory.Delete(full, false);
                    deleted++;
                }
            }
            catch
            {
                errors.Add(p + " (删除失败)");
            }
        }

        return Json(errors.Count == 0
                        ? new ApiResult<int>().Success(deleted)
                        : new ApiResult<int>().Error(string.Join("; ", errors)),
                    AppJsonSerializerContext.Default.ApiResultInt32);
    }

    #endregion

    #region User Management

    private static async Task<IResult> ListUsers(IUserService service)
    {
        var result = await service.GetAllUsersAsync();
        return Json(result, AppJsonSerializerContext.Default.ApiResultListUserVo);
    }

    private static async Task<IResult> CreateUser(IUserService service, IWebHostEnvironment env, CreateUserQo input)
    {
        if (string.IsNullOrWhiteSpace(input.UserName) || string.IsNullOrWhiteSpace(input.Password))
        {
            return Json(new ApiResult<UserVo>().Error("用户名和密码不能为空"),
                        AppJsonSerializerContext.Default.ApiResultUserVo);
        }

        input.UserName = input.UserName.Trim();

        if (!IsSafePathSegment(input.UserName))
        {
            return Json(new ApiResult<UserVo>().Error("用户名不能包含 /、\\、.. 或非法路径字符"),
                        AppJsonSerializerContext.Default.ApiResultUserVo);
        }

        var result = await service.CreateUserAsync(input);

        if (result.Code == 1)
        {
            EnsureUserTenantDirs(env, input.UserName);
        }

        return Json(result, AppJsonSerializerContext.Default.ApiResultUserVo);
    }

    private static async Task<IResult> DeleteUser(
        HttpContext ctx,
        IWebHostEnvironment env,
        IUserService service,
        Guid id,
        bool force = false
    )
    {
        var current_user_id = GetCurrentUserId(ctx);
        if (id.ToString().Equals(current_user_id, StringComparison.OrdinalIgnoreCase))
        {
            return Json(new ApiResult<bool>().Error("不能删除当前正在登录的用户"),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        var user = await GetUserById(service, id);
        if (user == null)
        {
            return Json(new ApiResult<bool>().Error("用户不存在"),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        var impact = BuildUserDeleteImpact(env, user);

        if (impact.HasData && !force)
        {
            return Json(new ApiResult<bool>().Error(
                                                    $"危险操作：用户 {user.UserName} 存在文件数据。删除该用户会同时删除 webdav、carddav、caldav 下该用户的所有数据。如确认删除，请使用 force=true。",
                                                    subcode: StatusCodes.Status409Conflict),
                        AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        var result = await service.DeleteUserAsync(id);
        if (result.Code != 1)
        {
            return Json(result, AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        DeleteUserTenantDirectories(env, user.UserName);

        return Json(result, AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static async Task<IResult> GetUserDeleteImpact(
        HttpContext ctx,
        IWebHostEnvironment env,
        IUserService service,
        Guid id
    )
    {
        var current_user_id = GetCurrentUserId(ctx);
        if (id.ToString().Equals(current_user_id, StringComparison.OrdinalIgnoreCase))
        {
            return Json(new ApiResult<UserDeleteImpactVo>().Error("不能删除当前正在登录的用户"),
                        AppJsonSerializerContext.Default.ApiResultUserDeleteImpactVo);
        }

        var user = await GetUserById(service, id);
        if (user == null)
        {
            return Json(new ApiResult<UserDeleteImpactVo>().Error("用户不存在"),
                        AppJsonSerializerContext.Default.ApiResultUserDeleteImpactVo);
        }

        var impact = BuildUserDeleteImpact(env, user);
        return Json(new ApiResult<UserDeleteImpactVo>().Success(impact),
                    AppJsonSerializerContext.Default.ApiResultUserDeleteImpactVo);
    }

    private static async Task<IResult> ResetPassword(IUserService service, Guid id, ResetPasswordQo input)
    {
        if (string.IsNullOrWhiteSpace(input.NewPassword))
        {
            return Json(new ApiResult<bool>().Error("新密码不能为空"), AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        var result = await service.ResetPasswordAsync(id, input);
        return Json(result, AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    #endregion

    #region Helpers

    private static IResult Json<T>(ApiResult<T> result,
                                   System.Text.Json.Serialization.Metadata.JsonTypeInfo<ApiResult<T>> type_info
    )
    {
        return Results.Json(result, type_info, "application/json");
    }

    private static bool TryResolveManagedPath<T>(
        HttpContext ctx,
        IWebHostEnvironment env,
        string root_name,
        string relative_path,
        System.Text.Json.Serialization.Metadata.JsonTypeInfo<ApiResult<T>> type_info,
        out string full_path,
        out IResult error
    )
    {
        try
        {
            var tenant_root = GetTenantRoot(ctx, env, root_name);
            full_path = NormalizePathUnderRoot(tenant_root, relative_path);
            error = null;
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or ArgumentException or IOException)
        {
            full_path = "";
            error = Json(new ApiResult<T>().Error(e.Message), type_info);
            return false;
        }
    }

    private static string GetCurrentUserId(HttpContext ctx)
    {
        var uid = ctx.User.Claims.FirstOrDefault(x => x.Type == "uid")?.Value;
        if (string.IsNullOrWhiteSpace(uid))
        {
            throw new UnauthorizedAccessException("未获取到当前用户ID");
        }

        return uid;
    }

    private static async Task<UserVo> GetUserById(IUserService service, Guid id)
    {
        var result = await service.GetAllUsersAsync();
        if (result.Code != 1 || result.Data == null)
        {
            return null;
        }

        return result.Data.FirstOrDefault(x =>
                                              x.Id.Equals(id.ToString(), StringComparison.OrdinalIgnoreCase));
    }

    private static UserDeleteImpactVo BuildUserDeleteImpact(IWebHostEnvironment env, UserVo user)
    {
        var roots = new List<UserTenantRootImpactVo>();

        foreach (var item in _type_roots)
        {
            var type = item.Key;
            var root_name = item.Value;
            var root = GetUserTenantPhysicalRoot(env, root_name, user.UserName);

            roots.Add(BuildRootImpact(type, root));
        }

        return new UserDeleteImpactVo
        {
            UserId = user.Id,
            UserName = user.UserName,
            Roots = roots,
            TotalDirectories = roots.Sum(x => x.DirectoryCount),
            TotalFiles = roots.Sum(x => x.FileCount),
            TotalBytes = roots.Sum(x => x.TotalBytes),
            HasData = roots.Any(x => x.Exists && !x.IsEmpty)
        };
    }

    private static UserTenantRootImpactVo BuildRootImpact(string type, string root)
    {
        if (!Directory.Exists(root))
        {
            return new UserTenantRootImpactVo
            {
                Type = type,
                Path = root,
                Exists = false,
                IsEmpty = true,
                DirectoryCount = 0,
                FileCount = 0,
                TotalBytes = 0
            };
        }

        var directory_count = 0;
        var file_count = 0;
        long total_bytes = 0;

        foreach (var _ in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
        {
            directory_count++;
        }

        foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
        {
            file_count++;
            try
            {
                total_bytes += new FileInfo(file).Length;
            }
            catch
            {
                // 忽略单个文件统计失败
            }
        }

        var is_empty = directory_count == 0 && file_count == 0;

        return new UserTenantRootImpactVo
        {
            Type = type,
            Path = root,
            Exists = true,
            IsEmpty = is_empty,
            DirectoryCount = directory_count,
            FileCount = file_count,
            TotalBytes = total_bytes
        };
    }

    private static void DeleteUserTenantDirectories(IWebHostEnvironment env, string user_name)
    {
        if (!IsSafePathSegment(user_name))
        {
            throw new InvalidOperationException("用户名不能作为安全路径片段");
        }

        foreach (var root_name in _type_roots.Values)
        {
            var root = GetUserTenantPhysicalRoot(env, root_name, user_name);

            if (!Directory.Exists(root))
            {
                continue;
            }

            Directory.Delete(root, true);
        }
    }

    private static string GetUserTenantPhysicalRoot(IWebHostEnvironment env, string root_name, string user_name)
    {
        if (!IsSafePathSegment(root_name))
        {
            throw new InvalidOperationException("协议根目录名称非法");
        }

        if (!IsSafePathSegment(user_name))
        {
            throw new InvalidOperationException("用户名不能作为安全路径片段");
        }

        var base_dir = Path.GetFullPath(GetDataRoot(env));
        var full = Path.GetFullPath(Path.Combine(base_dir, root_name, user_name));

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var base_prefix = base_dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;

        if (!full.StartsWith(base_prefix, comparison))
        {
            throw new UnauthorizedAccessException("非法用户目录");
        }

        return full;
    }

    private static bool IsSafePathSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment))
        {
            return false;
        }

        if (segment is "." or "..")
        {
            return false;
        }

        if (segment.Contains('/') || segment.Contains('\\'))
        {
            return false;
        }

        return segment.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    private static string GetTenantRoot(HttpContext ctx, IWebHostEnvironment env, string root_name)
    {
        var user_name = GetCurrentUserName(ctx);

        if (!IsSafePathSegment(user_name))
        {
            throw new UnauthorizedAccessException("当前用户名不能作为文件夹名称");
        }

        var root = Path.Combine(GetDataRoot(env), root_name, user_name);
        root = Path.GetFullPath(root);

        Directory.CreateDirectory(root);
        return root;
    }

    private static string GetCurrentUserName(HttpContext ctx)
    {
        var user_name =
            ctx.User.FindFirst(ClaimTypes.Name)?.Value
         ?? ctx.User.FindFirst("name")?.Value
         ?? ctx.User.Identity?.Name;

        if (string.IsNullOrWhiteSpace(user_name))
        {
            throw new UnauthorizedAccessException("未获取到当前登录用户");
        }

        return user_name.Trim();
    }

    private static string NormalizePathUnderRoot(string tenant_root, string relative_path)
    {
        var root = Path.GetFullPath(tenant_root)
                       .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        var relative = NormalizeRelativePath(relative_path);

        var full_path = string.IsNullOrWhiteSpace(relative)
            ? root
            : Path.GetFullPath(Path.Combine(root, relative));

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var root_prefix = root + Path.DirectorySeparatorChar;

        if (!string.Equals(full_path, root, comparison)
         && !full_path.StartsWith(root_prefix, comparison))
        {
            throw new UnauthorizedAccessException("非法路径");
        }

        return full_path;
    }

    private static string NormalizeRelativePath(string relative_path)
    {
        relative_path = (relative_path ?? "")
                        .Replace('\\', '/')
                        .Trim('/');

        if (string.IsNullOrWhiteSpace(relative_path))
        {
            return "";
        }

        var parts = relative_path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var part in parts)
        {
            if (!IsSafePathSegment(part))
            {
                throw new ArgumentException("路径包含非法片段");
            }
        }

        return Path.Combine(parts);
    }

    private static void EnsureUserTenantDirs(IWebHostEnvironment env, string user_name)
    {
        if (!IsSafePathSegment(user_name))
        {
            return;
        }

        var base_dir = GetDataRoot(env);

        foreach (var root in _type_roots.Values)
        {
            Directory.CreateDirectory(Path.Combine(base_dir, root, user_name));
        }
    }

    private static void EnsureParentDir(string file_path)
    {
        var parent = Path.GetDirectoryName(file_path);
        if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
        {
            Directory.CreateDirectory(parent);
        }
    }

    private static string GetDataRoot(IWebHostEnvironment env)
    {
        var data_dir = Environment.GetEnvironmentVariable("DATA_DIR");

        if (!string.IsNullOrWhiteSpace(data_dir))
        {
            return Path.GetFullPath(data_dir);
        }

        return Path.GetFullPath(Path.Combine(env.ContentRootPath, "data"));
    }

    private static string GetContentType(string file_name)
    {
        var ext = Path.GetExtension(file_name);
        return _content_types.GetValueOrDefault(ext, "application/octet-stream");
    }

    private static bool IsCardDavVCard(string type, string file_path)
    {
        return type.Equals("carddav", StringComparison.OrdinalIgnoreCase)
            && VCardImportHelper.IsVCardFile(file_path);
    }

    private static bool IsCalDavICalendar(string type, string file_path)
    {
        return type.Equals("caldav", StringComparison.OrdinalIgnoreCase)
            && ICalendarImportHelper.IsICalendarFile(file_path);
    }

    #endregion
}