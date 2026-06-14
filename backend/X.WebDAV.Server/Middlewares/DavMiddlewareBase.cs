using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Xml.Linq;
using X.WebDAV.Server.Models;

namespace X.WebDAV.Server.Middlewares;

public abstract class DavMiddlewareBase : IMiddleware
{
    protected static readonly XNamespace Ns = "DAV:";

    private static readonly FrozenSet<string> _base_methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "OPTIONS", "GET", "HEAD", "PROPFIND", "MKCOL", "PUT", "DELETE", "REPORT", "MOVE", "COPY", "LOCK", "UNLOCK",
        "PROPPATCH"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, List<LockInfo>> _locks = new(StringComparer.OrdinalIgnoreCase);

    protected static ConcurrentDictionary<string, Dictionary<string, string>> DeadProperties { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly IWebHostEnvironment _env;
    private readonly ILogger _logger;

    protected abstract string DavPath { get; }
    protected abstract string LogLabel { get; }
    protected abstract string DefaultContentType { get; }
    protected virtual string AllowExtraMethods => "";
    protected virtual string DavExtensions => "";
    protected virtual bool SupportsDirectoryListing => false;
    protected virtual FrozenSet<string> SupportedMethods => _base_methods;

    protected DavMiddlewareBase(IWebHostEnvironment env, ILogger logger)
    {
        _env = env;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.StartsWithSegments(DavPath))
        {
            var well_known = "/.well-known" + DavPath;
            if (context.Request.Path.StartsWithSegments(well_known, StringComparison.OrdinalIgnoreCase))
            {
                var user = GetUserName(context);
                var target = DavPath + "/" + user + "/";
                var qs = context.Request.QueryString.Value;
                context.Response.Redirect(target + (string.IsNullOrEmpty(qs) ? "" : qs), true);
                return;
            }

            await next(context);
            return;
        }

        // Radicale 风格：访问根路径时重定向到用户主体
        var reqPath = (context.Request.Path.Value ?? "").TrimEnd('/');
        if (string.Equals(reqPath, DavPath, StringComparison.OrdinalIgnoreCase))
        {
            var user = GetUserName(context);
            var target = DavPath + "/" + user + "/";
            var qs = context.Request.QueryString.Value;
            context.Response.Redirect(target + (string.IsNullOrEmpty(qs) ? "" : qs), true);
            return;
        }

        var base_dir = Environment.GetEnvironmentVariable("DATA_DIR");
        if (string.IsNullOrWhiteSpace(base_dir))
            base_dir = _env.WebRootPath ?? _env.ContentRootPath;
        var xpath = DavPath.Replace("/", "");
        var dav_dir = Path.Combine(base_dir, xpath);
        if (!Directory.Exists(dav_dir))
            Directory.CreateDirectory(dav_dir);

        var cancel_token = context.RequestAborted;
        var method = context.Request.Method;
        if (!SupportedMethods.Contains(method))
        {
            await next(context);
            return;
        }

        try
        {
            if (!await HandleMethodDispatch(method, context, base_dir, cancel_token)) await next(context);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "{Label} {Method} {Path} 处理失败", LogLabel, method, context.Request.Path);
            if (!context.Response.HasStarted)
            {
                context.Response.StatusCode = StatusCodes.Status500InternalServerError;
                context.Response.ContentType = "text/plain";
                await context.Response.WriteAsync("Internal Server Error", cancel_token);
                await context.Response.CompleteAsync();
            }
        }
    }

    protected virtual async Task<bool> HandleMethodDispatch(string method, HttpContext context, string base_dir,
        CancellationToken token)
    {
        switch (method)
        {
            case "OPTIONS":
                await HandleOptions(context);
                return true;
            case "GET":
                await HandleGet(context, base_dir, token);
                return true;
            case "HEAD":
                await HandleHead(context, base_dir);
                return true;
            case "PROPFIND":
                await HandlePropFind(context, base_dir, token);
                return true;
            case "MKCOL":
                await HandleMakeCollection(context, base_dir);
                return true;
            case "PUT":
                await HandlePut(context, base_dir, token);
                return true;
            case "DELETE":
                await HandleDelete(context, base_dir);
                return true;
            case "REPORT":
                await HandleReport(context, base_dir);
                return true;
            case "MOVE":
                await HandleMove(context, base_dir);
                return true;
            case "COPY":
                await HandleCopy(context, base_dir);
                return true;
            case "LOCK":
                await HandleLock(context, base_dir);
                return true;
            case "UNLOCK":
                await HandleUnlock(context, base_dir);
                return true;
            case "PROPPATCH":
                await HandlePropPatch(context, base_dir, token);
                return true;
        }

        return false;
    }

    #region Helpers

    protected static string GetUserName(HttpContext context)
    {
        if (context.Items.TryGetValue("DavUser", out var user) && user is string s)
            return s;
        // fallback: extract from Authorization header
        var auth = context.Request.Headers.Authorization.ToString();
        if (auth.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var decoded = System.Text.Encoding.UTF8.GetString(
                    Convert.FromBase64String(auth["Basic ".Length..].Trim()));
                var colon = decoded.IndexOf(':');
                if (colon >= 0) return decoded[..colon];
            }
            catch
            {
                //默认行为
            }
        }

        return "default";
    }

    protected static string GetLocalPath(string basedir, string path)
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
            Directory.CreateDirectory(parent);
    }

    private static string GetLockTokenFromHeader(HttpContext context)
    {
        if (context.Request.Headers.TryGetValue("If", out var if_header))
        {
            var raw = if_header.ToString();
            var start = raw.IndexOf('(');
            var end = raw.IndexOf(')');
            if (start >= 0 && end > start)
                return raw[(start + 1)..end].Trim();
        }

        return null;
    }

    private static void PurgeExpiredLocks(string path)
    {
        if (!_locks.TryGetValue(path, out var lock_list)) return;
        lock_list.RemoveAll(l => l.IsExpired);
        if (lock_list.Count == 0) _locks.TryRemove(path, out _);
    }

    private static bool IsLockedByOthers(string local_path, string request_token)
    {
        PurgeExpiredLocks(local_path);
        if (!_locks.TryGetValue(local_path, out var lock_list) || lock_list.Count == 0)
            return false;
        if (string.IsNullOrEmpty(request_token)) return true;
        return !lock_list.Any(l => string.Equals(l.Token, request_token, StringComparison.OrdinalIgnoreCase));
    }

    protected static string ComputeETag(DateTime last_write_time, long length)
    {
        return "W/\"" + last_write_time.Ticks.ToString("x") + "-" + length.ToString("x") + "\"";
    }

    protected static (string mode, HashSet<string> props) ParsePropFindBody(HttpContext context)
    {
        string mode = null;
        var props = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (context.Request.ContentLength > 0)
            try
            {
                using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
                var xml = reader.ReadToEnd();
                var doc = XDocument.Parse(xml);
                var root = doc.Root;
                if (root == null) return (null, null);

                if (root.Element(Ns + "allprop") != null)
                {
                    mode = "allprop";
                }
                else if (root.Element(Ns + "propname") != null)
                {
                    mode = "propname";
                }
                else
                {
                    var prop_el = root.Element(Ns + "prop");
                    if (prop_el != null)
                    {
                        mode = "prop";
                        foreach (var el in prop_el.Elements())
                            props.Add(el.Name.LocalName);
                    }
                }
            }
            catch
            {
                //默认处理
            }

        return (mode, props.Count > 0 ? props : null);
    }

    protected WebDavResource MakeResource(string href, string name, bool is_collection,
        DateTime last_modified, long content_length, string local_path)
    {
        var resource = new WebDavResource
        {
            Path = href,
            Name = name,
            IsCollection = is_collection,
            LastModified = last_modified,
            ContentLength = content_length,
            CreationDate = last_modified,
            ETag = ComputeETag(last_modified, content_length),
            ContentType = is_collection ? null : DefaultContentType
        };

        if (_locks.TryGetValue(local_path, out var lock_list) && lock_list.Count > 0)
        {
            var first_lock = lock_list[0];
            resource.LockToken = first_lock.Token;
            resource.LockOwner = first_lock.Owner;
        }

        return resource;
    }

    private static void CopyDirectory(string src, string dest)
    {
        if (!Directory.Exists(dest))
            Directory.CreateDirectory(dest);

        foreach (var file in Directory.GetFiles(src))
        {
            var dest_file = Path.Combine(dest, Path.GetFileName(file));
            File.Copy(file, dest_file, true);
        }

        foreach (var dir in Directory.GetDirectories(src))
        {
            var dest_dir = Path.Combine(dest, Path.GetFileName(dir));
            CopyDirectory(dir, dest_dir);
        }
    }

    #endregion

    #region Handlers

    private async Task HandleOptions(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status200OK;
        context.Response.ContentLength = 0;
        context.Response.Headers.Append("Allow",
            "OPTIONS, GET, HEAD, PROPFIND, MKCOL, PUT, DELETE, REPORT, MOVE, COPY, LOCK, UNLOCK, PROPPATCH" +
            AllowExtraMethods);
        context.Response.Headers.Append("DAV", "1, 2" + DavExtensions);
        context.Response.Headers.Append("MS-Author-Via", "DAV");
        context.Response.Headers.Append("X-Author", "Lucifer");
        await context.Response.CompleteAsync();
    }

    private async Task HandleGet(HttpContext context, string base_dir, CancellationToken token = default)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            context.Response.ContentType = DefaultContentType;
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentLength = info.Length;
            context.Response.Headers.Append("Last-Modified", info.LastWriteTimeUtc.ToString("R"));
            context.Response.Headers.Append("ETag", ComputeETag(info.LastWriteTimeUtc, info.Length));
            await context.Response.SendFileAsync(path, token);
        }
        else if (Directory.Exists(path) && SupportsDirectoryListing)
        {
            context.Response.ContentType = "text/html";
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsync(
                "<html><body>" + string.Join("<br>", Directory.GetFileSystemEntries(path).Select(Path.GetFileName)) +
                "</body></html>", token);
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
        }

        await context.Response.CompleteAsync();
    }

    private async Task HandleHead(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (File.Exists(path))
        {
            var info = new FileInfo(path);
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = DefaultContentType;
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

    protected virtual async Task HandleMakeCollection(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (!Directory.Exists(path))
        {
            Directory.CreateDirectory(path);
            context.Response.StatusCode = StatusCodes.Status201Created;
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        }

        await context.Response.CompleteAsync();
    }

    private async Task HandlePut(HttpContext context, string base_dir, CancellationToken token = default)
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

    private async Task HandleDelete(HttpContext context, string base_dir)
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

    private async Task HandleMove(HttpContext context, string base_dir)
    {
        var src = GetLocalPath(base_dir, context.Request.Path);
        var is_dest = context.Request.Headers.TryGetValue("Destination", out var destination);
        if (string.IsNullOrWhiteSpace(src) || !is_dest || string.IsNullOrWhiteSpace(destination))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (IsLockedByOthers(src, GetLockTokenFromHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status423Locked;
            await context.Response.CompleteAsync();
            return;
        }

        var dest = new Uri(destination).AbsolutePath.TrimStart('/');
        var dest_path = GetLocalPath(base_dir, dest);

        var overwrite_header = context.Request.Headers["Overwrite"];
        var no_overwrite = string.Equals(overwrite_header, "F", StringComparison.OrdinalIgnoreCase);
        if (no_overwrite && (File.Exists(dest_path) || Directory.Exists(dest_path)))
        {
            context.Response.StatusCode = StatusCodes.Status412PreconditionFailed;
            await context.Response.CompleteAsync();
            return;
        }

        if (IsLockedByOthers(dest_path, GetLockTokenFromHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status423Locked;
            await context.Response.CompleteAsync();
            return;
        }

        EnsureParentDirectoryExists(dest_path);
        if (File.Exists(src))
            File.Move(src, dest_path!, true);
        else if (Directory.Exists(src))
            Directory.Move(src, dest_path!);

        context.Response.StatusCode = no_overwrite ? StatusCodes.Status201Created : StatusCodes.Status204NoContent;
        await context.Response.CompleteAsync();
    }

    private async Task HandleCopy(HttpContext context, string base_dir)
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
            File.Copy(src, dest_path!, true);
        else if (Directory.Exists(src))
            CopyDirectory(src, dest_path);

        context.Response.StatusCode = no_overwrite ? StatusCodes.Status201Created : StatusCodes.Status204NoContent;
        await context.Response.CompleteAsync();
    }

    private async Task HandleLock(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);

        var lock_scope = "exclusive";
        var lock_type = "write";
        var lock_owner = "unknown";
        var timeout = TimeSpan.FromMinutes(5);

        if (context.Request.ContentLength > 0)
            try
            {
                using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
                var xml = await reader.ReadToEndAsync();
                var doc = XDocument.Parse(xml);
                lock_scope = doc.Descendants(Ns + "exclusive").Any() ? "exclusive" : "shared";
                lock_type = doc.Descendants(Ns + "write").Any() ? "write" : "read";
                lock_owner = doc.Descendants(Ns + "owner").FirstOrDefault()?.Value ?? "unknown";
            }
            catch
            {
                //默认处理
            }

        if (context.Request.Headers.TryGetValue("Timeout", out var timeout_header))
        {
            var raw = timeout_header.ToString();
            if (raw.StartsWith("Second-", StringComparison.OrdinalIgnoreCase))
            {
                if (int.TryParse(raw.AsSpan(7), out var seconds) && seconds > 0)
                    timeout = TimeSpan.FromSeconds(seconds);
            }
            else if (raw.StartsWith("Infinite", StringComparison.OrdinalIgnoreCase))
            {
                timeout = TimeSpan.Zero;
            }
        }

        PurgeExpiredLocks(path);
        if (_locks.TryGetValue(path, out var existing) && existing.Count > 0)
            if (existing.Any(l => l.Scope == "exclusive"))
            {
                var refresh_token = GetLockTokenFromHeader(context);
                if (refresh_token != null && existing.Any(l =>
                        string.Equals(l.Token, refresh_token, StringComparison.OrdinalIgnoreCase)))
                {
                    var first_lock = existing[0];
                    await BuildLockResponse(context, first_lock.Scope, first_lock.Type, first_lock.Owner,
                        first_lock.Token);
                    return;
                }

                context.Response.StatusCode = StatusCodes.Status423Locked;
                await context.Response.CompleteAsync();
                return;
            }

        if (!File.Exists(path) && !Directory.Exists(path))
        {
            EnsureParentDirectoryExists(path);
            await File.WriteAllTextAsync(path, string.Empty);
        }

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

        await BuildLockResponse(context, lock_scope, lock_type, lock_owner, token);
    }

    private static async Task BuildLockResponse(HttpContext context,
        string lock_scope, string lock_type, string lock_owner, string token)
    {
        var prop = new XElement(Ns + "prop",
            new XElement(Ns + "lockdiscovery",
                new XElement(Ns + "activelock",
                    new XElement(Ns + "lockscope", new XElement(Ns + lock_scope)),
                    new XElement(Ns + "locktype", new XElement(Ns + lock_type)),
                    new XElement(Ns + "depth", "infinity"),
                    new XElement(Ns + "owner", lock_owner),
                    new XElement(Ns + "timeout", "Second-300"),
                    new XElement(Ns + "locktoken",
                        new XElement(Ns + "href", token)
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

    private async Task HandleUnlock(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);

        var is_token = context.Request.Headers.TryGetValue("Lock-Token", out var lock_token_header);
        if (!is_token || string.IsNullOrWhiteSpace(lock_token_header))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.CompleteAsync();
            return;
        }

        var token = lock_token_header.ToString().Trim().Trim('<').Trim('>');
        PurgeExpiredLocks(path);

        if (_locks.TryGetValue(path, out var lock_list))
        {
            var to_remove =
                lock_list.FirstOrDefault(l => string.Equals(l.Token, token, StringComparison.OrdinalIgnoreCase));
            if (to_remove != null)
            {
                lock_list.Remove(to_remove);
                if (lock_list.Count == 0)
                    _locks.TryRemove(path, out _);
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                await context.Response.CompleteAsync();
                return;
            }
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.CompleteAsync();
    }

    private async Task HandlePropPatch(HttpContext context, string base_dir, CancellationToken token = default)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.CompleteAsync();
            return;
        }

        if (IsLockedByOthers(path, GetLockTokenFromHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status423Locked;
            await context.Response.CompleteAsync();
            return;
        }

        var multistatus = new XElement(Ns + "multistatus",
            new XElement(Ns + "response",
                new XElement(Ns + "href", context.Request.Path),
                new XElement(Ns + "propstat",
                    new XElement(Ns + "prop"),
                    new XElement(Ns + "status", "HTTP/1.1 200 OK")
                )
            )
        );

        if (context.Request.ContentLength > 0)
            try
            {
                using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
                var xml = await reader.ReadToEndAsync(token);
                var doc = XDocument.Parse(xml);

                var set_props = doc.Descendants(Ns + "set").Descendants(Ns + "prop").Elements();
                var remove_props = doc.Descendants(Ns + "remove").Descendants(Ns + "prop").Elements();

                var set_arr = set_props as XElement[] ?? set_props.ToArray();
                foreach (var prop in set_arr)
                {
                    if (prop.Name.Namespace == Ns) continue;

                    DeadProperties.AddOrUpdate(path,
                        _ => new Dictionary<string, string> { [prop.Name.LocalName] = prop.Value },
                        (_, d) =>
                        {
                            d[prop.Name.LocalName] = prop.Value;
                            return d;
                        });
                }

                var rem_arr = remove_props as XElement[] ?? remove_props.ToArray();
                foreach (var prop in rem_arr)
                    if (DeadProperties.TryGetValue(path, out var d))
                    {
                        d.Remove(prop.Name.LocalName);
                        if (d.Count == 0) DeadProperties.TryRemove(path, out _);
                    }

                var prop_el = multistatus.Descendants(Ns + "prop").First();
                foreach (var prop in set_arr) prop_el.Add(new XElement(prop.Name, prop.Value));
                foreach (var prop in rem_arr) prop_el.Add(new XElement(prop.Name));
            }
            catch
            {
                //默认处理
            }

        var xml_doc = new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        context.Response.ContentType = "application/xml";
        await context.Response.WriteAsync(xml_doc.ToString(), token);
        await context.Response.CompleteAsync();
    }

    #endregion

    protected abstract Task HandlePropFind(HttpContext context, string base_dir, CancellationToken token);

    protected abstract Task HandleReport(HttpContext context, string base_dir);
}