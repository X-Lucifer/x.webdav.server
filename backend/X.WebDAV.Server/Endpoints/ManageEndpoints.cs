// -- Function：ManageEndpoints.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：管理后台 API（NativeAOT 兼容，统一 ApiResult 返回）
//  ---- Author：Lucifer
//  ------ Date：2025/06/12

using X.WebDAV.Server.Models.Dtos;
using X.WebDAV.Server.Services;

namespace X.WebDAV.Server.Endpoints;

public static class ManageEndpoints
{
    private static readonly Dictionary<string, string> TypeRoots = new()
    {
        ["webdav"] = "webdav",
        ["caldav"] = "caldav",
        ["carddav"] = "carddav"
    };

    public static IApplicationBuilder UseManageEndpoint(this IApplicationBuilder app)
    {
        if (app is not WebApplication web) return app;

        // -- File management --
        web.MapGet("/api/manage/files", ListFiles).RequireAuthorization();
        web.MapGet("/api/manage/files/content", ReadFileContent).RequireAuthorization();
        web.MapGet("/api/manage/files/raw", ServeRawFile).RequireAuthorization();
        web.MapPut("/api/manage/files/content", WriteFileContent).RequireAuthorization();
        web.MapPost("/api/manage/files/upload", UploadFile).RequireAuthorization();
        web.MapDelete("/api/manage/files", DeleteFile).RequireAuthorization();
        web.MapPost("/api/manage/files/move", MoveFile).RequireAuthorization();
        web.MapPost("/api/manage/files/mkdir", MkDir).RequireAuthorization();

        // -- User management --
        web.MapGet("/api/manage/users", ListUsers).RequireAuthorization();
        web.MapPost("/api/manage/users", CreateUser).RequireAuthorization();
        web.MapDelete("/api/manage/users/{id:guid}", DeleteUser).RequireAuthorization();
        web.MapPut("/api/manage/users/{id:guid}/password", ResetPassword).RequireAuthorization();

        return app;
    }

    #region File Management

    private static IResult ListFiles(IWebHostEnvironment env, string path = "", string type = "webdav", int page = 1, int pageSize = 20)
    {
        if (!TypeRoots.TryGetValue(type, out var rootName))
            return Json(new ApiResult<FileListVo>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultFileListVo);

        var baseDir = GetDataRoot(env);
        var dirPath = NormalizePath(baseDir, rootName, path);

        if (!Directory.Exists(dirPath))
        {
            Directory.CreateDirectory(dirPath!);
            return Json(new ApiResult<FileListVo>().Success(new FileListVo { Entries = [], Total = 0, Page = 1, PageSize = pageSize }), AppJsonSerializerContext.Default.ApiResultFileListVo);
        }

        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 20;

        var allEntries = new List<FileEntryVo>();
        foreach (var entry in Directory.GetFileSystemEntries(dirPath))
        {
            var isDir = Directory.Exists(entry);
            var info = isDir ? new DirectoryInfo(entry) : new FileInfo(entry) as FileSystemInfo;
            var size = isDir ? 0 : ((FileInfo)info).Length;
            allEntries.Add(new FileEntryVo
            {
                Name = info.Name,
                IsDirectory = isDir,
                Size = size,
                LastModified = info.LastWriteTime.ToString("O"),
                ContentType = isDir ? null : GetContentType(info.Name)
            });
        }

        allEntries.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        var total = allEntries.Count;
        var entries = allEntries.Skip((page - 1) * pageSize).Take(pageSize).ToList();

        return Json(new ApiResult<FileListVo>().Success(new FileListVo { Entries = entries, Total = total, Page = page, PageSize = pageSize }), AppJsonSerializerContext.Default.ApiResultFileListVo);
    }

    private static async Task<IResult> ReadFileContent(IWebHostEnvironment env, string path = "", string type = "webdav")
    {
        if (!TypeRoots.TryGetValue(type, out var rootName))
            return Json(new ApiResult<FileContentVo>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultFileContentVo);

        var baseDir = GetDataRoot(env);
        var filePath = NormalizePath(baseDir, rootName, path);

        if (!File.Exists(filePath))
            return Json(new ApiResult<FileContentVo>().Error("文件不存在"), AppJsonSerializerContext.Default.ApiResultFileContentVo);

        var content = await File.ReadAllTextAsync(filePath);
        return Json(new ApiResult<FileContentVo>().Success(new FileContentVo
        {
            Name = Path.GetFileName(filePath),
            Content = content,
            ContentType = GetContentType(filePath)
        }), AppJsonSerializerContext.Default.ApiResultFileContentVo);
    }

    private static IResult ServeRawFile(IWebHostEnvironment env, string path = "", string type = "webdav")
    {
        if (!TypeRoots.TryGetValue(type, out var rootName))
            return Results.BadRequest("不支持的类型");

        var baseDir = GetDataRoot(env);
        var filePath = NormalizePath(baseDir, rootName, path);
        if (!File.Exists(filePath)) return Results.NotFound();
        var ct = GetContentType(filePath);
        return Results.File(filePath, ct);
    }

    private static async Task<IResult> WriteFileContent(IWebHostEnvironment env, FileContentVo input, string path = "", string type = "webdav")
    {
        if (!TypeRoots.TryGetValue(type, out var rootName))
            return Json(new ApiResult<bool>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultBoolean);

        var baseDir = GetDataRoot(env);
        var filePath = NormalizePath(baseDir, rootName, path);

        EnsureParentDir(filePath);
        await File.WriteAllTextAsync(filePath, input.Content);
        return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static async Task<IResult> UploadFile(HttpContext ctx, IWebHostEnvironment env, string path = "", string type = "webdav")
    {
        if (!TypeRoots.TryGetValue(type, out var rootName))
            return Json(new ApiResult<bool>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultBoolean);

        var form = await ctx.Request.ReadFormAsync();
        var file = form.Files.FirstOrDefault();
        if (file == null || file.Length == 0)
            return Json(new ApiResult<bool>().Error("请选择文件"), AppJsonSerializerContext.Default.ApiResultBoolean);

        var baseDir = GetDataRoot(env);
        var dirPath = NormalizePath(baseDir, rootName, path);
        var filePath = Path.Combine(dirPath, file.FileName);
        EnsureParentDir(filePath);

        await using var stream = new FileStream(filePath, FileMode.Create);
        await file.CopyToAsync(stream);
        return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static IResult DeleteFile(IWebHostEnvironment env, string path = "", string type = "webdav")
    {
        if (!TypeRoots.TryGetValue(type, out var rootName))
            return Json(new ApiResult<bool>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultBoolean);

        var baseDir = GetDataRoot(env);
        var fullPath = NormalizePath(baseDir, rootName, path);

        if (Directory.Exists(fullPath))
        {
            if (Directory.EnumerateFileSystemEntries(fullPath).Any())
                return Json(new ApiResult<bool>().Error("目录不为空，无法删除"), AppJsonSerializerContext.Default.ApiResultBoolean);
            Directory.Delete(fullPath, false);
            return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
        }
        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
            return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
        }
        return Json(new ApiResult<bool>().Error("文件或目录不存在"), AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static IResult MoveFile(IWebHostEnvironment env, MoveFileQo input)
    {
        if (!TypeRoots.TryGetValue(input.Type, out var rootName))
            return Json(new ApiResult<bool>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultBoolean);

        var baseDir = GetDataRoot(env);
        var srcPath = NormalizePath(baseDir, rootName, input.SourcePath);
        var destPath = NormalizePath(baseDir, rootName, input.DestPath);

        if (!File.Exists(srcPath) && !Directory.Exists(srcPath))
            return Json(new ApiResult<bool>().Error("源文件不存在"), AppJsonSerializerContext.Default.ApiResultBoolean);

        EnsureParentDir(destPath);
        if (File.Exists(srcPath))
            File.Move(srcPath, destPath, true);
        else
            Directory.Move(srcPath, destPath);
        return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    private static IResult MkDir(IWebHostEnvironment env, string path = "", string type = "webdav")
    {
        if (!TypeRoots.TryGetValue(type, out var rootName))
            return Json(new ApiResult<bool>().Error("不支持的类型"), AppJsonSerializerContext.Default.ApiResultBoolean);

        var baseDir = GetDataRoot(env);
        var dirPath = NormalizePath(baseDir, rootName, path);
        if (!Directory.Exists(dirPath))
        {
            if (dirPath != null)
            {
                Directory.CreateDirectory(dirPath);
            }

            return Json(new ApiResult<bool>().Success(true), AppJsonSerializerContext.Default.ApiResultBoolean);
        }
        return Json(new ApiResult<bool>().Error("目录已存在"), AppJsonSerializerContext.Default.ApiResultBoolean);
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
            return Json(new ApiResult<UserVo>().Error("用户名和密码不能为空"), AppJsonSerializerContext.Default.ApiResultUserVo);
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
            return Json(new ApiResult<bool>().Error("新密码不能为空"), AppJsonSerializerContext.Default.ApiResultBoolean);
        var result = await service.ResetPasswordAsync(id, input);
        return Json(result, AppJsonSerializerContext.Default.ApiResultBoolean);
    }

    #endregion

    #region Helpers

    private static IResult Json<T>(ApiResult<T> result, System.Text.Json.Serialization.Metadata.JsonTypeInfo<ApiResult<T>> typeInfo)
    {
        return Results.Json(result, typeInfo, "application/json");
    }

    private static string NormalizePath(string baseDir, string root, string relativePath)
    {
        relativePath = (relativePath ?? "").Trim('/');
        var combined = string.IsNullOrEmpty(relativePath)
            ? Path.Combine(baseDir, root)
            : Path.Combine(baseDir, root, relativePath);
        return OperatingSystem.IsWindows()
            ? combined.Replace("/", "\\")
            : combined.Replace("\\", "/");
    }

    private static void EnsureParentDir(string filePath)
    {
        var parent = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
            Directory.CreateDirectory(parent);
    }

    private static string GetDataRoot(IWebHostEnvironment env)
    {
        var dataDir = Environment.GetEnvironmentVariable("DATA_DIR");

        if (!string.IsNullOrWhiteSpace(dataDir))
        {
            return dataDir;
        }

        return Path.Combine(env.ContentRootPath, "data");
    }

    private static string GetContentType(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".ics" => "text/calendar",
            ".vcf" or ".vcard" => "text/vcard",
            ".txt" => "text/plain",
            ".html" or ".htm" => "text/html",
            ".json" => "application/json",
            ".xml" => "application/xml",
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            _ => "application/octet-stream"
        };
    }

    #endregion
}
