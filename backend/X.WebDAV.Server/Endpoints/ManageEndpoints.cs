// -- Function：ManageEndpoints.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：管理后台 API（NativeAOT 兼容，统一 ApiResult 返回）
//  ---- Author：Lucifer
//  ------ Date：2025/06/12

using System.Collections.Frozen;
using System.Text;
using X.WebDAV.Server.Middlewares;
using X.WebDAV.Server.Models.Dtos;
using X.WebDAV.Server.Services;

namespace X.WebDAV.Server.Endpoints;

// ReSharper disable InconsistentNaming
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

        return app;
    }

    #region File Management

    private static IResult ListFiles(IWebHostEnvironment env,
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

        var base_dir = GetDataRoot(env);
        var dir_path = NormalizePath(base_dir, root_name, path);
        if (string.IsNullOrWhiteSpace(dir_path))
        {
            return Json(new ApiResult<bool>().Error("目录为空"), AppJsonSerializerContext.Default.ApiResultBoolean);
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

    private static async Task<IResult> ReadFileContent(IWebHostEnvironment env,
                                                       string path = "",
                                                       string type = "webdav"
    )
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Json(new ApiResult<FileContentVo>().Error("不支持的类型"),
                        AppJsonSerializerContext.Default.ApiResultFileContentVo);
        }

        var base_dir = GetDataRoot(env);
        var file_path = NormalizePath(base_dir, root_name, path);

        if (!File.Exists(file_path))
        {
            return Json(new ApiResult<FileContentVo>().Error("文件不存在"),
                        AppJsonSerializerContext.Default.ApiResultFileContentVo);
        }

        var content = await File.ReadAllTextAsync(file_path);
        return Json(new ApiResult<FileContentVo>().Success(new FileContentVo
        {
            Name = Path.GetFileName(file_path),
            Content = content,
            ContentType = GetContentType(file_path)
        }), AppJsonSerializerContext.Default.ApiResultFileContentVo);
    }

    private static IResult ServeRawFile(IWebHostEnvironment env, string path = "", string type = "webdav")
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Results.BadRequest("不支持的类型");
        }

        var base_dir = GetDataRoot(env);
        var file_path = NormalizePath(base_dir, root_name, path);
        if (!File.Exists(file_path))
        {
            return Results.NotFound();
        }

        var ct = GetContentType(file_path);
        return Results.File(file_path, ct);
    }

    private static async Task<IResult> WriteFileContent(IWebHostEnvironment env,
                                                        FileContentVo input,
                                                        string path = "",
                                                        string type = "webdav"
    )
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Json(new ApiResult<bool>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        var base_dir = GetDataRoot(env);
        var file_path = NormalizePath(base_dir, root_name, path);

        if (IsCardDavVCard(type, file_path))
        {
            var result = await VCardImportHelper.SaveAsync(file_path, input.Content ?? "");
            return Json(new ApiResult<bool>().Success(result.Count > 0), AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        if (IsCalDavICalendar(type, file_path))
        {
            var result = await ICalendarImportHelper.SaveAsync(file_path, input.Content ?? "");
            return Json(new ApiResult<bool>().Success(result.Count > 0), AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        EnsureParentDir(file_path);
        await File.WriteAllTextAsync(file_path, input.Content ?? "");
        return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static async Task<IResult> UploadFile(HttpContext ctx,
                                                  IWebHostEnvironment env,
                                                  string path = "",
                                                  string type = "webdav"
    )
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Json(new ApiResult<int>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultInt32);
        }

        var form = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
        if (form.Files.Count == 0)
        {
            return Json(new ApiResult<int>().Error("请选择文件"), AppJsonSerializerContext.Default.ApiResultInt32);
        }

        var base_dir = GetDataRoot(env);
        var dir_path = NormalizePath(base_dir, root_name, path);

        var count = 0;

        foreach (var file in form.Files)
        {
            if (file.Length == 0)
            {
                continue;
            }

            var file_path = Path.Combine(dir_path, file.FileName);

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

            if (IsCalDavICalendar(type, file_path))
            {
                using var reader = new StreamReader(
                                                    file.OpenReadStream(),
                                                    Encoding.UTF8,
                                                    true);

                var content = await reader.ReadToEndAsync(ctx.RequestAborted);
                var result = await ICalendarImportHelper.SaveAsync(file_path, content, ctx.RequestAborted);

                // CalDAV 场景下 count 表示导入后的逻辑日历对象数量。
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

    private static IResult DeleteFile(IWebHostEnvironment env, string path = "", string type = "webdav")
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Json(new ApiResult<bool>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        var base_dir = GetDataRoot(env);
        var full_path = NormalizePath(base_dir, root_name, path);

        if (Directory.Exists(full_path))
        {
            if (Directory.EnumerateFileSystemEntries(full_path).Any())
            {
                return Json(new ApiResult<bool>().Error("目录不为空，无法删除"),
                            AppJsonSerializerContext.Default.ApiResultBoolean);
            }

            Directory.Delete(full_path, false);
            return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        if (File.Exists(full_path))
        {
            File.Delete(full_path);
            return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        return Json(new ApiResult<bool>().Error("文件或目录不存在"), AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static IResult MoveFile(IWebHostEnvironment env, MoveFileQo input)
    {
        if (!_type_roots.TryGetValue(input.Type, out var root_name))
        {
            return Json(new ApiResult<bool>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        var base_dir = GetDataRoot(env);
        var src_path = NormalizePath(base_dir, root_name, input.SourcePath);
        var dest_path = NormalizePath(base_dir, root_name, input.DestPath);

        if (!File.Exists(src_path) && !Directory.Exists(src_path))
        {
            return Json(new ApiResult<bool>().Error("源文件不存在"), AppJsonSerializerContext.Default.ApiResultBoolean);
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

        return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static IResult MkDir(IWebHostEnvironment env, string path = "", string type = "webdav")
    {
        if (!_type_roots.TryGetValue(type, out var root_name))
        {
            return Json(new ApiResult<bool>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        var base_dir = GetDataRoot(env);
        var dir_path = NormalizePath(base_dir, root_name, path);
        if (!Directory.Exists(dir_path))
        {
            if (dir_path != null)
            {
                Directory.CreateDirectory(dir_path);
            }

            return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
        }

        return Json(new ApiResult<bool>().Error("目录已存在"), AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static IResult BatchDeleteFiles(IWebHostEnvironment env, BatchDeleteQo input)
    {
        if (!_type_roots.TryGetValue(input.Type, out var root_name))
        {
            return Json(new ApiResult<int>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultInt32);
        }

        var base_dir = GetDataRoot(env);
        var deleted = 0;
        var errors = new List<string>();

        foreach (var p in input.Paths)
        {
            if (string.IsNullOrWhiteSpace(p))
            {
                continue;
            }

            var full = NormalizePath(base_dir, root_name, p);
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

    private static async Task<IResult> CreateUser(IUserService service, CreateUserQo input)
    {
        if (string.IsNullOrWhiteSpace(input.UserName) || string.IsNullOrWhiteSpace(input.Password))
        {
            return Json(new ApiResult<UserVo>().Error("用户名和密码不能为空"), AppJsonSerializerContext.Default.ApiResultUserVo);
        }

        var result = await service.CreateUserAsync(input);
        return Json(result, AppJsonSerializerContext.Default.ApiResultUserVo);
    }

    private static async Task<IResult> DeleteUser(IUserService service, Guid id)
    {
        var result = await service.DeleteUserAsync(id);
        return Json(result, AppJsonSerializerContext.Default.ApiResultBoolean);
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

    private static string NormalizePath(string base_dir, string root, string relative_path)
    {
        relative_path = (relative_path ?? "").Trim('/');
        var combined = string.IsNullOrEmpty(relative_path)
            ? Path.Combine(base_dir, root)
            : Path.Combine(base_dir, root, relative_path);
        return OperatingSystem.IsWindows()
            ? combined.Replace("/", "\\")
            : combined.Replace("\\", "/");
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
        return !string.IsNullOrWhiteSpace(data_dir) ? data_dir : Path.Combine(env.ContentRootPath, "data");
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