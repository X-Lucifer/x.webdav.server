// -- Function：WebDavHostMiddleware.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：RFC 4918 / 2518 兼容的 WebDAV 中间件
//  ---- Author：Lucifer
//  ------ Date：2025/04/05 16:34

using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Xml.Linq;
using X.WebDAV.Server.Models;

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// WebDav Host
/// </summary>
public class WebDavHostMiddleware : IMiddleware
{
    private const string DavPath = "/webdav";
    private readonly IWebHostEnvironment _env;
    private readonly ILogger<WebDavHostMiddleware> _logger;

    private static readonly FrozenSet<string> _supported_methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "OPTIONS", "GET", "HEAD", "PROPFIND", "MKCOL", "PUT", "DELETE", "REPORT", "MOVE", "COPY", "LOCK", "UNLOCK", "PROPPATCH"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 锁存储（跨请求共享）
    /// key: 文件本地路径, value: 锁列表
    /// </summary>
    private static readonly ConcurrentDictionary<string, List<LockInfo>> _locks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 自定义属性存储（PROPPATCH 持久化，跨请求共享）
    /// key: 本地路径, value: 属性名→属性值
    /// </summary>
    private static readonly ConcurrentDictionary<string, Dictionary<string, string>> _dead_properties = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// init
    /// </summary>
    /// <param name="env"></param>
    /// <param name="logger"></param>
    public WebDavHostMiddleware(IWebHostEnvironment env, ILogger<WebDavHostMiddleware> logger)
    {
        _env = env;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.StartsWithSegments(DavPath))
        {
            await next(context);
            return;
        }

        var base_dir = Environment.GetEnvironmentVariable("DATA_DIR");
        if (string.IsNullOrWhiteSpace(base_dir))
            base_dir = _env.WebRootPath ?? _env.ContentRootPath;
        var xpath = DavPath.Replace("/", "");
        var dav_dir = Path.Combine(base_dir, xpath);
        if (!Directory.Exists(dav_dir))
        {
            Directory.CreateDirectory(dav_dir);
        }
        var cancel_token = context.RequestAborted;
        var method = context.Request.Method;
        if (!_supported_methods.Contains(method))
        {
            await next(context);
        }
        else
        {
            try
            {
                switch (method)
                {
                    case "OPTIONS":
                        await HandleOptions(context);
                        break;
                    case "GET":
                        await HandleGet(context, base_dir, cancel_token);
                        break;
                    case "HEAD":
                        await HandleHead(context, base_dir);
                        break;
                    case "PROPFIND":
                        await HandlePropFind(context, base_dir, cancel_token);
                        break;
                    case "MKCOL":
                        await HandleMakeDirectory(context, base_dir);
                        break;
                    case "PUT":
                        await HandlePut(context, base_dir, cancel_token);
                        break;
                    case "DELETE":
                        await HandleDelete(context, base_dir);
                        break;
                    case "REPORT":
                        await HandlerReport(context, base_dir);
                        break;
                    case "MOVE":
                        await HandleMove(context, base_dir);
                        break;
                    case "COPY":
                        await HandleCopy(context, base_dir);
                        break;
                    case "LOCK":
                        await HandleLock(context, base_dir);
                        break;
                    case "UNLOCK":
                        await HandleUnlock(context, base_dir);
                        break;
                    case "PROPPATCH":
                        await HandlePropPatch(context, base_dir, cancel_token);
                        break;
                }
            }
            catch (Exception e)
            {
                _logger.LogError(e, "WebDAV {Method} {Path} 处理失败", method, context.Request.Path);
                if (!context.Response.HasStarted)
                {
                    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                    context.Response.ContentType = "text/plain";
                    await context.Response.WriteAsync("Internal Server Error", cancellationToken: cancel_token);
                    await context.Response.CompleteAsync();
                }
            }
        }
    }

    #region Helpers

    private static string GetLocalPath(string basedir, string path)
    {
        path = path.TrimEnd('/');
        return OperatingSystem.IsWindows()
            ? Path.Join(basedir, path.TrimStart(Path.DirectorySeparatorChar)).Replace("/", "\\")
            : Path.Join(basedir, path.TrimStart(Path.DirectorySeparatorChar)).Replace("\\", "/");
    }

    private static void EnsureParentDirectoryExists(string file_path)
    {
        var parent = Path.GetDirectoryName(file_path);
        if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
        {
            Directory.CreateDirectory(parent);
        }
    }

    /// <summary>
    /// 从 If 头中提取锁令牌（如果有）
    /// </summary>
    private static string GetLockTokenFromHeader(HttpContext context)
    {
        if (context.Request.Headers.TryGetValue("If", out var if_header))
        {
            var raw = if_header.ToString();
            var start = raw.IndexOf('(');
            var end = raw.IndexOf(')');
            if (start >= 0 && end > start)
            {
                return raw[(start + 1)..end].Trim();
            }
        }
        return null;
    }

    /// <summary>
    /// 清理过期锁，返回仍有活跃锁的列表
    /// </summary>
    private static void PurgeExpiredLocks(string path)
    {
        if (!_locks.TryGetValue(path, out var lock_list))
            return;
        lock_list.RemoveAll(l => l.IsExpired);
        if (lock_list.Count == 0)
            _locks.TryRemove(path, out _);
    }

    /// <summary>
    /// 检查资源是否被锁，且请求者不持有锁令牌 — 返回 true 表示被锁定
    /// </summary>
    private static bool IsLockedByOthers(string local_path, string request_token)
    {
        PurgeExpiredLocks(local_path);

        if (!_locks.TryGetValue(local_path, out var lock_list) || lock_list.Count == 0)
            return false;

        // 有锁在，检查请求者是否持有任一锁令牌
        if (string.IsNullOrEmpty(request_token))
            return true;

        return !lock_list.Any(l => string.Equals(l.Token, request_token, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// 生成弱 ETag（基于最后写入时间 + 文件大小）
    /// </summary>
    private static string ComputeETag(DateTime last_write_time, long length)
    {
        return "W/\"" + last_write_time.Ticks.ToString("x") + "-" + length.ToString("x") + "\"";
    }

    /// <summary>
    /// 解析 PROPFIND 请求体，返回 (mode, requestedProps)
    /// mode: null="allprop", "allprop", "propname", "prop"
    /// </summary>
    private static (string mode, HashSet<string> props) ParsePropFindBody(HttpContext context)
    {
        string mode = null;
        var props = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (context.Request.ContentLength > 0)
        {
            try
            {
                using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
                var xml = reader.ReadToEnd();
                var doc = XDocument.Parse(xml);
                var ns = (XNamespace)"DAV:";
                var root = doc.Root;
                if (root == null) return (null, null);

                if (root.Element(ns! + "allprop") != null)
                {
                    mode = "allprop";
                }
                else if (root.Element(ns + "propname") != null)
                {
                    mode = "propname";
                }
                else
                {
                    var prop_el = root.Element(ns + "prop");
                    if (prop_el != null)
                    {
                        mode = "prop";
                        foreach (var el in prop_el.Elements())
                        {
                            props.Add(el.Name.LocalName);
                        }
                    }
                }
            }
            catch
            {
                // 解析失败默认 allprop
            }
        }

        return (mode, props.Count > 0 ? props : null);
    }

    /// <summary>
    /// 创建 WebDavResource 并填充 ETag 和锁信息
    /// </summary>
    private static WebDavResource MakeResource(string href, string name, bool is_collection,
        DateTime last_modified, long content_length, string local_path)
    {
        var resource = new WebDavResource
        {
            Path = href,
            Name = name,
            IsCollection = is_collection,
            LastModified = last_modified,
            ContentLength = content_length,
            CreationDate = last_modified, // 文件系统通常没有独立创建时间
            ETag = ComputeETag(last_modified, content_length),
            ContentType = is_collection ? null : "application/octet-stream"
        };

        // 填充活跃锁信息
        if (_locks.TryGetValue(local_path, out var lock_list) && lock_list.Count > 0)
        {
            var first_lock = lock_list[0];
            resource.LockToken = first_lock.Token;
            resource.LockOwner = first_lock.Owner;
        }

        return resource;
    }

    #endregion

    #region OPTIONS

    private static async Task HandleOptions(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentLength = 0;
        context.Response.Headers.Append("Allow","OPTIONS, GET, HEAD, PROPFIND, MKCOL, PUT, DELETE, REPORT, MOVE, COPY, LOCK, UNLOCK, PROPPATCH");
        context.Response.Headers.Append("DAV", "1, 2");
        context.Response.Headers.Append("MS-Author-Via", "DAV");
        context.Response.Headers.Append("X-Author", "Lucifer");
        await context.Response.CompleteAsync();
    }

    #endregion

    #region GET

    private static async Task HandleGet(HttpContext context, string base_dir, CancellationToken token = default)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (File.Exists(path))
        {
            context.Response.ContentType = "application/octet-stream";
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.SendFileAsync(path, token);
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
        }

        await context.Response.CompleteAsync();
    }

    #endregion

    #region HEAD

    private static async Task HandleHead(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/octet-stream";
            context.Response.ContentLength = info.Length;
            context.Response.Headers.Append("Last-Modified", info.LastWriteTimeUtc.ToString("R"));
            context.Response.Headers.Append("ETag", ComputeETag(info.LastWriteTimeUtc, info.Length));
        }
        else if (Directory.Exists(path))
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "text/html";
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
        }

        await context.Response.CompleteAsync();
    }

    #endregion

    #region PROPFIND

    private static async Task HandlePropFind(HttpContext context, string base_dir, CancellationToken token = default)
    {
        var is_depth = context.Request.Headers.TryGetValue("Depth", out var depth);
        if (!is_depth || string.IsNullOrWhiteSpace(depth))
        {
            depth = "0";
        }

        // RFC 4918 §9.2: 服务端可以拒绝 Depth: infinity
        if (string.Equals(depth, "infinity", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.CompleteAsync();
            return;
        }

        var path = GetLocalPath(base_dir, context.Request.Path);
        var is_dir = Directory.Exists(path);
        var is_file = File.Exists(path);

        // RFC 4918 §9.1: Request-URI 标识的资源不存在 → 404，与 depth 无关
        if (!is_dir && !is_file)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.CompleteAsync();
            return;
        }

        // 解析请求体：客户端想要哪些属性
        var (mode, requested_props) = ParsePropFindBody(context);

        var resources = new List<WebDavResource>();

        if (is_dir)
        {
            var dir_info = new DirectoryInfo(path);
            resources.Add(MakeResource(context.Request.Path, dir_info.Name, true, dir_info.LastWriteTime, 0, path));
            // depth=1: 列出直接子项（RFC 4918 §9.1）
            if (depth == "1")
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(path))
                {
                    if (Directory.Exists(entry))
                    {
                        var info = new DirectoryInfo(entry);
                        resources.Add(MakeResource(
                            context.Request.Path + "/" + info.Name,
                            info.Name, true, info.LastWriteTime, 0, entry));
                    }
                    else if (File.Exists(entry))
                    {
                        var info = new FileInfo(entry);
                        resources.Add(MakeResource(
                            context.Request.Path + "/" + info.Name,
                            info.Name, false, info.LastWriteTime, info.Length, entry));
                    }
                }
            }
        }
        else // isFile
        {
            var file_info = new FileInfo(path);
            resources.Add(MakeResource(context.Request.Path, file_info.Name, false, file_info.LastWriteTime, file_info.Length, path));
        }

        var response = WebDavSerializer.SerializeToXml(resources, mode, requested_props, _dead_properties);
        context.Response.ContentType = "application/xml";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(response.ToString(), token);
        await context.Response.CompleteAsync();
    }

    #endregion

    #region MKCOL

    private static async Task HandleMakeDirectory(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (!Directory.Exists(path))
        {
            if (string.IsNullOrEmpty(path))
            {
                context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            }
            else
            {
                Directory.CreateDirectory(path);
                context.Response.StatusCode = StatusCodes.Status201Created;
            }
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        }

        await context.Response.CompleteAsync();
    }

    #endregion

    #region PUT

    private static async Task HandlePut(HttpContext context, string base_dir, CancellationToken token = default)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);

        if (IsLockedByOthers(path, GetLockTokenFromHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status423Locked;
            await context.Response.CompleteAsync();
            return;
        }

        EnsureParentDirectoryExists(path);
        await using var stream = new FileStream(path, FileMode.Create);
        await context.Request.Body.CopyToAsync(stream, token);
        context.Response.StatusCode = StatusCodes.Status201Created;
        await context.Response.CompleteAsync();
    }

    #endregion

    #region DELETE

    private static async Task HandleDelete(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);

        if (IsLockedByOthers(path, GetLockTokenFromHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status423Locked;
            await context.Response.CompleteAsync();
            return;
        }

        if (File.Exists(path))
        {
            File.Delete(path);
            context.Response.StatusCode = StatusCodes.Status200OK;
        }
        else if (Directory.Exists(path))
        {
            Directory.Delete(path, true);
            context.Response.StatusCode = StatusCodes.Status200OK;
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
        }

        await context.Response.CompleteAsync();
    }

    #endregion

    #region REPORT

    private static async Task HandlerReport(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (!Directory.Exists(path))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        var files = Directory.GetFiles(path);
        var resources = (from file in files
                         let info = new FileInfo(file)
                         select new WebDavResource
                         {
                             Path = file.Replace(base_dir, ""),
                             Name = info.Name,
                             ContentLength = info.Length,
                             LastModified = info.LastWriteTime,
                             IsCollection = false
                         }).ToList();
        var response = WebDavSerializer.SerializeToXml(resources);
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        context.Response.ContentType = "application/xml";
        await context.Response.WriteAsync(response.ToString());
        await context.Response.CompleteAsync();
    }

    #endregion

    #region MOVE

    private static async Task HandleMove(HttpContext context, string base_dir)
    {
        var src = GetLocalPath(base_dir, context.Request.Path);
        var is_dest = context.Request.Headers.TryGetValue("Destination", out var destination);
        if (string.IsNullOrWhiteSpace(src) || !is_dest || string.IsNullOrWhiteSpace(destination))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        // 锁检查（源文件）
        if (IsLockedByOthers(src, GetLockTokenFromHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status423Locked;
            await context.Response.CompleteAsync();
            return;
        }

        var dest = new Uri(destination).AbsolutePath.TrimStart('/');
        var dest_path = GetLocalPath(base_dir, dest);

        // RFC 4918 §9.8.4: Overwrite 头检查
        var overwrite_header = context.Request.Headers["Overwrite"];
        var no_overwrite = string.Equals(overwrite_header, "F", StringComparison.OrdinalIgnoreCase);
        if (no_overwrite && (File.Exists(dest_path) || Directory.Exists(dest_path)))
        {
            context.Response.StatusCode = StatusCodes.Status412PreconditionFailed;
            await context.Response.CompleteAsync();
            return;
        }

        // 目标文件锁检查
        if (IsLockedByOthers(dest_path, GetLockTokenFromHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status423Locked;
            await context.Response.CompleteAsync();
            return;
        }

        EnsureParentDirectoryExists(dest_path);
        if (File.Exists(src))
        {
            File.Move(src, dest_path!, overwrite: true);
        }
        else if (Directory.Exists(src))
        {
            Directory.Move(src, dest_path!);
        }

        context.Response.StatusCode = no_overwrite ? StatusCodes.Status201Created : StatusCodes.Status204NoContent;
        await context.Response.CompleteAsync();
    }

    #endregion

    #region COPY

    private static async Task HandleCopy(HttpContext context, string base_dir)
    {
        var src = GetLocalPath(base_dir, context.Request.Path);
        var is_dest = context.Request.Headers.TryGetValue("Destination", out var destination);
        if (string.IsNullOrWhiteSpace(src) || !is_dest || string.IsNullOrWhiteSpace(destination))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var dest = new Uri(destination).AbsolutePath.TrimStart('/');
        var dest_path = GetLocalPath(base_dir, dest);

        // RFC 4918 §9.8.4: Overwrite 头检查
        var overwrite_header = context.Request.Headers["Overwrite"];
        var no_overwrite = string.Equals(overwrite_header, "F", StringComparison.OrdinalIgnoreCase);
        if (no_overwrite && (File.Exists(dest_path) || Directory.Exists(dest_path)))
        {
            context.Response.StatusCode = StatusCodes.Status412PreconditionFailed;
            await context.Response.CompleteAsync();
            return;
        }

        EnsureParentDirectoryExists(dest_path);
        if (File.Exists(src))
        {
            File.Copy(src, dest_path!, overwrite: true);
        }
        else if (Directory.Exists(src))
        {
            CopyDirectory(src, dest_path);
        }

        context.Response.StatusCode = no_overwrite ? StatusCodes.Status201Created : StatusCodes.Status204NoContent;
        await context.Response.CompleteAsync();
    }

    private static void CopyDirectory(string src, string dest)
    {
        if (!Directory.Exists(dest))
        {
            Directory.CreateDirectory(dest!);
        }

        foreach (var file in Directory.GetFiles(src))
        {
            var dest_file = Path.Combine(dest, Path.GetFileName(file));
            File.Copy(file, dest_file, overwrite: true);
        }

        foreach (var directory in Directory.GetDirectories(src))
        {
            var dest_dir = Path.Combine(dest, Path.GetFileName(directory));
            CopyDirectory(directory, dest_dir);
        }
    }

    #endregion

    #region LOCK

    private static async Task HandleLock(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);

        // 解析 lockinfo XML
        var lock_scope = "exclusive";
        var lock_type = "write";
        var lock_owner = "unknown";
        var timeout = TimeSpan.FromMinutes(5); // 默认 5 分钟

        var ns = (XNamespace)"DAV:";

        if (context.Request.ContentLength > 0)
        {
            try
            {
                using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
                var xml = await reader.ReadToEndAsync();
                var doc = XDocument.Parse(xml);
                lock_scope = doc.Descendants(ns! + "exclusive").Any() ? "exclusive" : "shared";
                lock_type = doc.Descendants(ns + "write").Any() ? "write" : "read";
                lock_owner = doc.Descendants(ns + "owner").FirstOrDefault()?.Value ?? "unknown";
            }
            catch
            {
                // 解析失败使用默认值
            }
        }

        // RFC 4918 §6.4: 解析客户端请求的超时
        if (context.Request.Headers.TryGetValue("Timeout", out var timeout_header))
        {
            var raw = timeout_header.ToString();
            if (raw.StartsWith("Second-", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(raw.AsSpan(7), out var seconds) && seconds > 0)
                {
                    timeout = TimeSpan.FromSeconds(seconds);
                }
            }
            // "Infinite" → 永不过期（null ExpiresAt）
            else if (raw.StartsWith("Infinite", StringComparison.OrdinalIgnoreCase))
            {
                timeout = TimeSpan.Zero; // 标记为无限
            }
        }

        // 检查是否已被排他锁占用
        PurgeExpiredLocks(path);
        if (_locks.TryGetValue(path, out var existing) && existing.Count > 0)
        {
            if (existing.Any(l => l.Scope == "exclusive"))
            {
                // 资源已被排他锁定，检查 If 头是否带正确 token（刷新锁）
                var refresh_token = GetLockTokenFromHeader(context);
                if (refresh_token != null && existing.Any(l => string.Equals(l.Token, refresh_token, StringComparison.OrdinalIgnoreCase)))
                {
                    // 锁刷新：返回已有锁信息
                    var first_lock = existing[0];
                    await BuildLockResponse(context, ns, first_lock.Scope, first_lock.Type, first_lock.Owner, first_lock.Token);
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status423Locked;
                await context.Response.CompleteAsync();
                return;
            }
        }

        // 确保资源存在
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            EnsureParentDirectoryExists(path);
            await File.WriteAllTextAsync(path, string.Empty);
        }

        // 生成锁令牌
        var token = "urn:uuid:" + Guid.NewGuid().ToString("D");
        var lock_info = new LockInfo
        {
            Token = token,
            Scope = lock_scope,
            Type = lock_type,
            Owner = lock_owner,
            Depth = 0,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = timeout == TimeSpan.Zero ? null : DateTime.UtcNow + timeout
        };

        _locks.AddOrUpdate(path,
            _ => [lock_info],
            (_, list) =>
            {
                list.Add(lock_info);
                return list;
            });

        await BuildLockResponse(context, ns, lock_scope, lock_type, lock_owner, token);
    }

    private static async Task BuildLockResponse(HttpContext context, XNamespace ns,
        string lock_scope, string lock_type, string lock_owner, string token)
    {
        const string timeout_val = "Second-300";
        var prop = new XElement(ns + "prop",
            new XElement(ns + "lockdiscovery",
                new XElement(ns + "activelock",
                    new XElement(ns + "lockscope", new XElement(ns + lock_scope)),
                    new XElement(ns + "locktype", new XElement(ns + lock_type)),
                    new XElement(ns + "depth", "infinity"),
                    new XElement(ns + "owner", lock_owner),
                    new XElement(ns + "timeout", timeout_val),
                    new XElement(ns + "locktoken",
                        new XElement(ns + "href", token)
                    )
                )
            )
        );

        var xml_doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            prop
        );

        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentType = "application/xml";
        context.Response.Headers.Append("Lock-Token", "<" + token + ">");
        await context.Response.WriteAsync(xml_doc.ToString());
        await context.Response.CompleteAsync();
    }

    #endregion

    #region UNLOCK

    private static async Task HandleUnlock(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);

        var is_token = context.Request.Headers.TryGetValue("Lock-Token", out var lock_token_header);
        if (!is_token || string.IsNullOrWhiteSpace(lock_token_header))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.CompleteAsync();
            return;
        }

        // 去掉 < > 包裹
        var token = lock_token_header.ToString().Trim().Trim('<').Trim('>');

        PurgeExpiredLocks(path);

        if (_locks.TryGetValue(path, out var lock_list))
        {
            var to_remove = lock_list.FirstOrDefault(l => string.Equals(l.Token, token, StringComparison.OrdinalIgnoreCase));
            if (to_remove != null)
            {
                lock_list.Remove(to_remove);
                if (lock_list.Count == 0)
                {
                    _locks.TryRemove(path, out _);
                }
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                await context.Response.CompleteAsync();
                return;
            }
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.CompleteAsync();
    }

    #endregion

    #region PROPPATCH

    private static async Task HandlePropPatch(HttpContext context, string base_dir, CancellationToken token = default)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);

        if (!File.Exists(path) && !Directory.Exists(path))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.CompleteAsync();
            return;
        }

        // RFC 4918 §14: 锁检查
        if (IsLockedByOthers(path, GetLockTokenFromHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status423Locked;
            await context.Response.CompleteAsync();
            return;
        }

        var ns = (XNamespace)"DAV:";
        var multistatus = new XElement(ns! + "multistatus",
            new XElement(ns + "response",
                new XElement(ns + "href", context.Request.Path),
                new XElement(ns + "propstat",
                    new XElement(ns + "prop"),
                    new XElement(ns + "status", "HTTP/1.1 200 OK")
                )
            )
        );

        if (context.Request.ContentLength > 0)
        {
            try
            {
                using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
                var xml = await reader.ReadToEndAsync(token);
                var doc = XDocument.Parse(xml);

                var set_props = doc.Descendants(ns + "set").Descendants(ns + "prop").Elements();
                var remove_props = doc.Descendants(ns + "remove").Descendants(ns + "prop").Elements();

                // 持久化自定义属性
                var x_elements = set_props as XElement[] ?? set_props.ToArray();
                foreach (var prop in x_elements)
                {
                    var pname = prop.Name.LocalName;
                    // 跳过 live property（不允许客户端直接设置 DAV: 命名空间的属性）
                    if (prop.Name.Namespace == ns) continue;

                    _dead_properties.AddOrUpdate(path,
                        _ => new Dictionary<string, string> { [pname] = prop.Value },
                        (_, d) => { d[pname] = prop.Value; return d; });
                }

                var enumerable = remove_props as XElement[] ?? remove_props.ToArray();
                foreach (var prop in enumerable)
                {
                    var pname = prop.Name.LocalName;
                    if (_dead_properties.TryGetValue(path, out var d))
                    {
                        d.Remove(pname);
                        if (d.Count == 0)
                            _dead_properties.TryRemove(path, out _);
                    }
                }

                var prop_element = multistatus.Descendants(ns + "prop").First();
                foreach (var prop in x_elements)
                {
                    prop_element.Add(new XElement(prop.Name, prop.Value));
                }
                foreach (var prop in enumerable)
                {
                    prop_element.Add(new XElement(prop.Name));
                }
            }
            catch
            {
                // 解析失败仍返回 207
            }
        }

        var xml_doc = new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            multistatus
        );

        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        context.Response.ContentType = "application/xml";
        await context.Response.WriteAsync(xml_doc.ToString(), token);
        await context.Response.CompleteAsync();
    }

    #endregion
}