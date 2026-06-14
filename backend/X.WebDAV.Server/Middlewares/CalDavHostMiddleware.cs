// -- Function：CalDavHostMiddleware.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：RFC 4791 兼容的 CalDAV 中间件
//  ---- Author：Lucifer
//  ------ Date：2025/06/12

using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Xml.Linq;
using X.WebDAV.Server.Models;

namespace X.WebDAV.Server.Middlewares;

public class CalDavHostMiddleware(IWebHostEnvironment env, ILogger<CalDavHostMiddleware> logger) : IMiddleware
{
    private const string DavPath = "/caldav";
    private static readonly XNamespace _ns = "DAV:";
    private static readonly XNamespace _cns = "urn:ietf:params:xml:ns:caldav";

    private static readonly FrozenSet<string> _supported_methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "OPTIONS", "GET", "HEAD", "PROPFIND", "MKCOL", "PUT", "DELETE", "REPORT", "MOVE", "COPY", "LOCK", "UNLOCK", "PROPPATCH", "MKCALENDAR"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, List<LockInfo>> _locks = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, Dictionary<string, string>> _dead_properties = new(StringComparer.OrdinalIgnoreCase);

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        if (!context.Request.Path.StartsWithSegments(DavPath))
        {
            await next(context);
            return;
        }

        var base_dir = Environment.GetEnvironmentVariable("DATA_DIR");
        if (string.IsNullOrWhiteSpace(base_dir))
            base_dir = env.WebRootPath ?? env.ContentRootPath;
        var xpath = DavPath.Replace("/", "");
        var dav_dir = Path.Combine(base_dir, xpath);
        if (!Directory.Exists(dav_dir))
            Directory.CreateDirectory(dav_dir);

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
                    case "OPTIONS": await HandleOptions(context); break;
                    case "GET": await HandleGet(context, base_dir, cancel_token); break;
                    case "HEAD": await HandleHead(context, base_dir); break;
                    case "PROPFIND": await HandlePropFind(context, base_dir, cancel_token); break;
                    case "MKCOL": await HandleMakeCollection(context, base_dir); break;
                    case "MKCALENDAR": await HandleMakeCalendar(context, base_dir); break;
                    case "PUT": await HandlePut(context, base_dir, cancel_token); break;
                    case "DELETE": await HandleDelete(context, base_dir); break;
                    case "REPORT": await HandleReport(context, base_dir); break;
                    case "MOVE": await HandleMove(context, base_dir); break;
                    case "COPY": await HandleCopy(context, base_dir); break;
                    case "LOCK": await HandleLock(context, base_dir); break;
                    case "UNLOCK": await HandleUnlock(context, base_dir); break;
                    case "PROPPATCH": await HandlePropPatch(context, base_dir, cancel_token); break;
                }
            }
            catch (Exception e)
            {
                logger.LogError(e, "CalDAV {Method} {Path} 处理失败", method, context.Request.Path);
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

    private static string ComputeETag(DateTime last_write_time, long length)
    {
        return "W/\"" + last_write_time.Ticks.ToString("x") + "-" + length.ToString("x") + "\"";
    }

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
                var root = doc.Root;
                if (root == null) return (null, null);
                if (root.Element(_ns + "allprop") != null)
                    mode = "allprop";
                else if (root.Element(_ns + "propname") != null)
                    mode = "propname";
                else
                {
                    var prop_el = root.Element(_ns + "prop");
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
        }
        return (mode, props.Count > 0 ? props : null);
    }

    private static WebDavResource MakeResource(string href, string name, bool is_collection, DateTime last_modified, long content_length, string local_path)
    {
        var resource = new WebDavResource
        {
            Path = href, Name = name, IsCollection = is_collection,
            LastModified = last_modified, ContentLength = content_length,
            CreationDate = last_modified, ETag = ComputeETag(last_modified, content_length),
            ContentType = is_collection ? null : "text/calendar; charset=utf-8"
        };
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
        context.Response.Headers.Append("Allow", "OPTIONS, GET, HEAD, PROPFIND, MKCOL, PUT, DELETE, REPORT, MOVE, COPY, LOCK, UNLOCK, PROPPATCH, MKCALENDAR");
        context.Response.Headers.Append("DAV", "1, 2, calendar-access, calendar-auto-schedule");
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
            context.Response.ContentType = "text/calendar; charset=utf-8";
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.SendFileAsync(path, token);
        }
        else if (Directory.Exists(path))
        {
            context.Response.ContentType = "text/html";
            context.Response.StatusCode = StatusCodes.Status200OK;
            await context.Response.WriteAsync("<html><body>" + string.Join("<br>", Directory.GetFileSystemEntries(path).Select(Path.GetFileName)) + "</body></html>", token);
        }
        else
            context.Response.StatusCode = StatusCodes.Status404NotFound;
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
            context.Response.ContentType = "text/calendar; charset=utf-8";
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
            context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.CompleteAsync();
    }

    #endregion

    #region PROPFIND

    private static async Task HandlePropFind(HttpContext context, string base_dir, CancellationToken token = default)
    {
        var is_depth = context.Request.Headers.TryGetValue("Depth", out var depth);
        if (!is_depth || string.IsNullOrWhiteSpace(depth)) depth = "0";

        if (string.Equals(depth, "infinity", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.CompleteAsync();
            return;
        }

        var path = GetLocalPath(base_dir, context.Request.Path);
        var is_dir = Directory.Exists(path);
        var is_file = File.Exists(path);

        if (!is_dir && !is_file)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.CompleteAsync();
            return;
        }

        var (mode, requested_props) = ParsePropFindBody(context);
        var resources = new List<WebDavResource>();

        if (is_dir)
        {
            var dir_info = new DirectoryInfo(path);
            resources.Add(MakeResource(context.Request.Path, dir_info.Name, true, dir_info.LastWriteTime, 0, path));
            if (depth == "1")
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(path))
                {
                    if (Directory.Exists(entry))
                    {
                        var info = new DirectoryInfo(entry);
                        resources.Add(MakeResource(context.Request.Path + "/" + info.Name, info.Name, true, info.LastWriteTime, 0, entry));
                    }
                    else if (File.Exists(entry))
                    {
                        var info = new FileInfo(entry);
                        resources.Add(MakeResource(context.Request.Path + "/" + info.Name, info.Name, false, info.LastWriteTime, info.Length, entry));
                    }
                }
            }
        }
        else
        {
            var file_info = new FileInfo(path);
            resources.Add(MakeResource(context.Request.Path, file_info.Name, false, file_info.LastWriteTime, file_info.Length, path));
        }

        var response = SerializePropFind(resources, mode, requested_props, _dead_properties);
        context.Response.ContentType = "application/xml";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(response.ToString(), token);
        await context.Response.CompleteAsync();
    }

    private static XDocument SerializePropFind(
        IEnumerable<WebDavResource> resources,
        string mode, HashSet<string> requested_props,
        ConcurrentDictionary<string, Dictionary<string, string>> dead_properties)
    {
        var root = new XElement(_ns + "multistatus");
        foreach (var resource in resources)
        {
            var response = new XElement(_ns + "response",
                new XElement(_ns + "href", resource.Path.Replace("\\", "/")));

            if (string.Equals(mode, "propname", StringComparison.OrdinalIgnoreCase))
            {
                var prop_name_elements = new XElement(_ns + "prop",
                    new XElement(_ns + "displayname"),
                    new XElement(_ns + "resourcetype"),
                    new XElement(_ns + "getlastmodified"),
                    new XElement(_ns + "getcontentlength"),
                    new XElement(_ns + "getetag"),
                    new XElement(_ns + "getcontenttype"),
                    new XElement(_ns + "creationdate"),
                    new XElement(_ns + "supportedlock"),
                    new XElement(_ns + "lockdiscovery"),
                    new XElement(_ns + "current-user-privilege-set"),
                    new XElement(_cns + "calendar-description"),
                    new XElement(_cns + "calendar-timezone"),
                    new XElement(_cns + "supported-calendar-component-set"),
                    new XElement(_cns + "calendar-home-set"),
                    new XElement(_cns + "schedule-inbox-URL"),
                    new XElement(_cns + "schedule-outbox-URL"),
                    new XElement(_cns + "calendar-user-address-set"),
                    new XElement(_cns + "calendar-data")
                );
                response.Add(new XElement(_ns + "propstat", prop_name_elements, new XElement(_ns + "status", "HTTP/1.1 200 OK")));
            }
            else
            {
                var prop_elements = new List<object>();

                AddPropIfRequested(prop_elements, _ns + "displayname", resource.Name, requested_props, mode);
                if (resource.IsCollection)
                    AddPropIfRequested(prop_elements, _ns + "resourcetype",
                        new[] { new XElement(_ns + "collection"), new XElement(_cns + "calendar") }, requested_props, mode);
                else
                    AddPropIfRequested(prop_elements, _ns + "resourcetype", null, requested_props, mode, true);
                AddPropIfRequested(prop_elements, _ns + "getlastmodified", resource.LastModified.ToString("R"), requested_props, mode);
                if (!resource.IsCollection)
                    AddPropIfRequested(prop_elements, _ns + "getcontentlength", resource.ContentLength.ToString(), requested_props, mode);
                AddPropIfRequested(prop_elements, _ns + "getetag", resource.ETag, requested_props, mode);
                if (!resource.IsCollection)
                    AddPropIfRequested(prop_elements, _ns + "getcontenttype", resource.ContentType ?? "text/calendar; charset=utf-8", requested_props, mode);
                AddPropIfRequested(prop_elements, _ns + "creationdate", resource.CreationDate.ToString("O"), requested_props, mode);

                AddPropIfRequested(prop_elements, _ns + "supportedlock", new object[]
                {
                    new XElement(_ns + "lockentry",
                        new XElement(_ns + "lockscope", new XElement(_ns + "exclusive")),
                        new XElement(_ns + "locktype", new XElement(_ns + "write"))),
                    new XElement(_ns + "lockentry",
                        new XElement(_ns + "lockscope", new XElement(_ns + "shared")),
                        new XElement(_ns + "locktype", new XElement(_ns + "write")))
                }, requested_props, mode, true);

                if (!string.IsNullOrEmpty(resource.LockToken) && IsPropRequested("lockdiscovery", requested_props, mode))
                {
                    prop_elements.Add(new XElement(_ns + "lockdiscovery",
                        new XElement(_ns + "activelock",
                            new XElement(_ns + "lockscope", new XElement(_ns + "exclusive")),
                            new XElement(_ns + "locktype", new XElement(_ns + "write")),
                            new XElement(_ns + "depth", "0"),
                            new XElement(_ns + "owner", resource.LockOwner ?? ""),
                            new XElement(_ns + "timeout", "Second-3600"),
                            new XElement(_ns + "locktoken", new XElement(_ns + "href", resource.LockToken)))));
                }

                if (resource.IsCollection)
                {
                    AddPropIfRequested(prop_elements, _cns + "calendar-description", "Calendar", requested_props, mode);
                    AddPropIfRequested(prop_elements, _cns + "supported-calendar-component-set",
                        new XElement(_cns + "comp", new XAttribute("name", "VEVENT")),
                        requested_props, mode);
                }

                if (dead_properties != null)
                {
                    var local_path = resource.Path.Replace("/", "\\").TrimEnd('\\');
                    if (dead_properties.TryGetValue(local_path, out var dead))
                    {
                        foreach (var kv in dead)
                        {
                            if (IsPropRequested(kv.Key, requested_props, mode))
                                prop_elements.Add(new XElement(XNamespace.None + kv.Key, kv.Value));
                        }
                    }
                }

                response.Add(new XElement(_ns + "propstat",
                    new XElement(_ns + "prop", prop_elements.ToArray()),
                    new XElement(_ns + "status", "HTTP/1.1 200 OK")));
            }
            root.Add(response);
        }
        return new XDocument(root);
    }

    private static bool IsPropRequested(string prop_name, HashSet<string> requested_props, string mode)
    {
        if (string.IsNullOrEmpty(mode) || string.Equals(mode, "allprop", StringComparison.OrdinalIgnoreCase))
            return true;
        if (requested_props != null) return requested_props.Contains(prop_name);
        return false;
    }

    private static void AddPropIfRequested(List<object> list, XName name, object value, HashSet<string> requested_props, string mode, bool allow_empty = false)
    {
        if (!IsPropRequested(name.LocalName, requested_props, mode)) return;
        if (value == null && !allow_empty) return;
        if (value is object[] children)
            list.Add(new XElement(name, children));
        else
            list.Add(value == null ? new XElement(name) : new XElement(name, value));
    }

    #endregion

    #region MKCALENDAR

    private static async Task HandleMakeCalendar(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (!Directory.Exists(path))
        {
            if (path != null)
            {
                Directory.CreateDirectory(path);
            }

            context.Response.StatusCode = StatusCodes.Status201Created;
        }
        else
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        await context.Response.CompleteAsync();
    }

    #endregion

    #region MKCOL

    private static async Task HandleMakeCollection(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (!Directory.Exists(path))
        {
            if (path != null)
            {
                Directory.CreateDirectory(path);
            }

            context.Response.StatusCode = StatusCodes.Status201Created;
        }
        else
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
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
            context.Response.StatusCode = StatusCodes.Status404NotFound;
        await context.Response.CompleteAsync();
    }

    #endregion

    #region REPORT

    private static async Task HandleReport(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (!Directory.Exists(path))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.CompleteAsync();
            return;
        }

        string report_type = null;
        XDocument report_doc = null;
        if (context.Request.ContentLength > 0)
        {
            using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
            var xml = await reader.ReadToEndAsync();
            report_doc = XDocument.Parse(xml);
            var root = report_doc.Root;
            report_type = root?.Name.LocalName;
        }

        XDocument response;
        switch (report_type)
        {
            case "calendar-multiget":
                response = HandleCalendarMultiGet(report_doc, path, base_dir);
                break;
            case "calendar-query":
                response = HandleCalendarQuery(report_doc, path, base_dir);
                break;
            default:
                response = HandleDefaultReport(path, base_dir);
                break;
        }

        context.Response.ContentType = "application/xml";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(response.ToString());
        await context.Response.CompleteAsync();
    }

    private static XDocument HandleCalendarMultiGet(XDocument report_doc, string dir_path, string base_dir)
    {
        var root = new XElement(_ns + "multistatus");

        var hrefs = report_doc?.Descendants(_ns + "href")
            .Select(x => x.Value.TrimEnd('/'))
            .ToList() ?? [];

        foreach (var href in hrefs)
        {
            var file_path = GetLocalPath(base_dir, href);
            if (File.Exists(file_path))
            {
                var info = new FileInfo(file_path);
                var resource = MakeResource(href, info.Name, false, info.LastWriteTime, info.Length, file_path);
                root.Add(BuildCalendarDataResponse(resource, file_path));
            }
        }

        return new XDocument(root);
    }

    private static XDocument HandleCalendarQuery(XDocument report_doc, string dir_path, string base_dir)
    {
        var root = new XElement(_ns + "multistatus");

        DateTime? time_start = null, time_end = null;
        if (report_doc != null)
        {
            var time_range = report_doc.Descendants(_cns + "time-range").FirstOrDefault();
            if (time_range != null)
            {
                var start_attr = time_range.Attribute("start")?.Value;
                var end_attr = time_range.Attribute("end")?.Value;
                time_start = ParseICalDate(start_attr);
                time_end = ParseICalDate(end_attr);
            }
        }

        foreach (var file in Directory.GetFiles(dir_path, "*.ics", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            if (time_start.HasValue && time_end.HasValue)
            {
                if (!HasEventInRange(file, time_start.Value, time_end.Value))
                    continue;
            }

            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            var resource = MakeResource(rel_path, info.Name, false, info.LastWriteTime, info.Length, file);
            root.Add(BuildCalendarDataResponse(resource, file));
        }

        return new XDocument(root);
    }

    private static XDocument HandleDefaultReport(string dir_path, string base_dir)
    {
        var root = new XElement(_ns + "multistatus");
        foreach (var file in Directory.GetFiles(dir_path, "*.ics"))
        {
            var info = new FileInfo(file);
            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            var resource = MakeResource(rel_path, info.Name, false, info.LastWriteTime, info.Length, file);
            root.Add(new XElement(_ns + "response",
                new XElement(_ns + "href", resource.Path),
                new XElement(_ns + "propstat",
                    new XElement(_ns + "prop",
                        new XElement(_ns + "getetag", resource.ETag)),
                    new XElement(_ns + "status", "HTTP/1.1 200 OK"))));
        }
        return new XDocument(root);
    }

    private static XElement BuildCalendarDataResponse(WebDavResource resource, string file_path)
    {
        var prop_elements = new List<object>
        {
            new XElement(_ns + "getetag", resource.ETag),
            new XElement(_ns + "getcontenttype", "text/calendar; charset=utf-8"),
            new XElement(_ns + "getlastmodified", resource.LastModified.ToString("R"))
        };

        if (File.Exists(file_path))
        {
            var cal_data = File.ReadAllText(file_path);
            prop_elements.Add(new XElement(_cns + "calendar-data", new XCData(cal_data)));
        }

        return new XElement(_ns + "response",
            new XElement(_ns + "href", resource.Path),
            new XElement(_ns + "propstat",
                new XElement(_ns + "prop", prop_elements.ToArray()),
                new XElement(_ns + "status", "HTTP/1.1 200 OK")));
    }

    #endregion

    #region iCalendar

    private static bool HasEventInRange(string ics_path, DateTime range_start, DateTime range_end)
    {
        try
        {
            using var reader = new StreamReader(ics_path);
            bool in_event = false;
            string dtstart = null, dtend = null;

            string raw_line;
            while ((raw_line = reader.ReadLine()) != null)
            {
                var line = raw_line.Trim();
                if (line == "BEGIN:VEVENT")
                {
                    in_event = true;
                    dtstart = dtend = null;
                    continue;
                }

                if (line == "END:VEVENT")
                {
                    if (in_event && dtstart != null)
                    {
                        var start_dt = ParseICalDate(dtstart);
                        var end_dt = dtend != null ? ParseICalDate(dtend) : start_dt;
                        if (start_dt < range_end && end_dt > range_start)
                            return true;
                    }

                    in_event = false;
                    continue;
                }

                if (in_event)
                {
                    if (line.StartsWith("DTSTART", StringComparison.OrdinalIgnoreCase))
                        dtstart = ExtractICalValue(line);
                    else if (line.StartsWith("DTEND", StringComparison.OrdinalIgnoreCase))
                        dtend = ExtractICalValue(line);
                }
            }
        }
        catch
        {
            //默认处理
        }
        return false;
    }

    private static string ExtractICalValue(string line)
    {
        var colon_idx = line.IndexOf(':');
        if (colon_idx < 0) return null;
        return line[(colon_idx + 1)..].Trim();
    }

    private static DateTime ParseICalDate(string ical_date)
    {
        if (string.IsNullOrWhiteSpace(ical_date)) return DateTime.MinValue;
        var value = ical_date.Trim();

        if (DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)) return d;
        if (DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out d)) return d;
        if (DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out d)) return d;
        if (DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out d)) return d;

        return DateTime.MinValue;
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
        if (File.Exists(src)) File.Move(src, dest_path!, overwrite: true);
        else if (Directory.Exists(src)) Directory.Move(src, dest_path!);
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
        var overwrite_header = context.Request.Headers["Overwrite"];
        var no_overwrite = string.Equals(overwrite_header, "F", StringComparison.OrdinalIgnoreCase);
        if (no_overwrite && (File.Exists(dest_path) || Directory.Exists(dest_path)))
        {
            context.Response.StatusCode = StatusCodes.Status412PreconditionFailed;
            await context.Response.CompleteAsync();
            return;
        }
        EnsureParentDirectoryExists(dest_path);
        if (File.Exists(src)) File.Copy(src, dest_path!, overwrite: true);
        else if (Directory.Exists(src)) CopyDirectory(src, dest_path);
        context.Response.StatusCode = no_overwrite ? StatusCodes.Status201Created : StatusCodes.Status204NoContent;
        await context.Response.CompleteAsync();
    }

    private static void CopyDirectory(string src, string dest)
    {
        if (!Directory.Exists(dest)) Directory.CreateDirectory(dest!);
        foreach (var file in Directory.GetFiles(src))
        {
            var dest_file = Path.Combine(dest, Path.GetFileName(file));
            File.Copy(file, dest_file, overwrite: true);
        }
        foreach (var dir in Directory.GetDirectories(src))
        {
            var dest_dir = Path.Combine(dest, Path.GetFileName(dir));
            CopyDirectory(dir, dest_dir);
        }
    }

    #endregion

    #region LOCK

    private static async Task HandleLock(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        var lock_scope = "exclusive";
        var lock_type = "write";
        var lock_owner = "unknown";
        var timeout = TimeSpan.FromMinutes(5);

        if (context.Request.ContentLength > 0)
        {
            try
            {
                using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
                var xml = await reader.ReadToEndAsync();
                var doc = XDocument.Parse(xml);
                lock_scope = doc.Descendants(_ns + "exclusive").Any() ? "exclusive" : "shared";
                lock_type = doc.Descendants(_ns + "write").Any() ? "write" : "read";
                lock_owner = doc.Descendants(_ns + "owner").FirstOrDefault()?.Value ?? "unknown";
            }
            catch
            {
                //默认处理
            }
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
                timeout = TimeSpan.Zero;
        }

        PurgeExpiredLocks(path);
        if (_locks.TryGetValue(path, out var existing) && existing.Count > 0)
        {
            if (existing.Any(l => l.Scope == "exclusive"))
            {
                var refresh_token = GetLockTokenFromHeader(context);
                if (refresh_token != null && existing.Any(l => string.Equals(l.Token, refresh_token, StringComparison.OrdinalIgnoreCase)))
                {
                    var first_lock = existing[0];
                    await BuildLockResponse(context, first_lock.Scope, first_lock.Type, first_lock.Owner, first_lock.Token);
                    return;
                }
                context.Response.StatusCode = StatusCodes.Status423Locked;
                await context.Response.CompleteAsync();
                return;
            }
        }

        if (!File.Exists(path) && !Directory.Exists(path))
        {
            EnsureParentDirectoryExists(path);
            await File.WriteAllTextAsync(path, string.Empty);
        }

        var token = "urn:uuid:" + Guid.NewGuid().ToString("D");
        var lock_info = new LockInfo
        {
            Token = token, Scope = lock_scope, Type = lock_type, Owner = lock_owner,
            Depth = 0, CreatedAt = DateTime.UtcNow,
            ExpiresAt = timeout == TimeSpan.Zero ? null : DateTime.UtcNow + timeout
        };
        _locks.AddOrUpdate(path, _ => [lock_info], (_, list) => { list.Add(lock_info); return list; });
        await BuildLockResponse(context, lock_scope, lock_type, lock_owner, token);
    }

    private static async Task BuildLockResponse(HttpContext context, string lock_scope, string lock_type, string lock_owner, string token)
    {
        var prop = new XElement(_ns + "prop",
            new XElement(_ns + "lockdiscovery",
                new XElement(_ns + "activelock",
                    new XElement(_ns + "lockscope", new XElement(_ns + lock_scope)),
                    new XElement(_ns + "locktype", new XElement(_ns + lock_type)),
                    new XElement(_ns + "depth", "infinity"),
                    new XElement(_ns + "owner", lock_owner),
                    new XElement(_ns + "timeout", "Second-300"),
                    new XElement(_ns + "locktoken", new XElement(_ns + "href", token)))));
        var xml_doc = new XDocument(new XDeclaration("1.0", "utf-8", null), prop);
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
        var token = lock_token_header.ToString().Trim().Trim('<').Trim('>');
        PurgeExpiredLocks(path);
        if (_locks.TryGetValue(path, out var lock_list))
        {
            var to_remove = lock_list.FirstOrDefault(l => string.Equals(l.Token, token, StringComparison.OrdinalIgnoreCase));
            if (to_remove != null)
            {
                lock_list.Remove(to_remove);
                if (lock_list.Count == 0) _locks.TryRemove(path, out _);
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
        if (IsLockedByOthers(path, GetLockTokenFromHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status423Locked;
            await context.Response.CompleteAsync();
            return;
        }

        var multistatus = new XElement(_ns + "multistatus",
            new XElement(_ns + "response",
                new XElement(_ns + "href", context.Request.Path),
                new XElement(_ns + "propstat",
                    new XElement(_ns + "prop"),
                    new XElement(_ns + "status", "HTTP/1.1 200 OK"))));

        if (context.Request.ContentLength > 0)
        {
            try
            {
                using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
                var xml = await reader.ReadToEndAsync(token);
                var doc = XDocument.Parse(xml);
                var set_props = doc.Descendants(_ns + "set").Descendants(_ns + "prop").Elements();
                var remove_props = doc.Descendants(_ns + "remove").Descendants(_ns + "prop").Elements();

                var set_arr = set_props as XElement[] ?? set_props.ToArray();
                foreach (var prop in set_arr)
                {
                    if (prop.Name.Namespace == _ns) continue;
                    _dead_properties.AddOrUpdate(path,
                        _ => new Dictionary<string, string> { [prop.Name.LocalName] = prop.Value },
                        (_, d) => { d[prop.Name.LocalName] = prop.Value; return d; });
                }
                var rem_arr = remove_props as XElement[] ?? remove_props.ToArray();
                foreach (var prop in rem_arr)
                {
                    if (_dead_properties.TryGetValue(path, out var d))
                    {
                        d.Remove(prop.Name.LocalName);
                        if (d.Count == 0) _dead_properties.TryRemove(path, out _);
                    }
                }
                var prop_el = multistatus.Descendants(_ns + "prop").First();
                foreach (var prop in set_arr) prop_el.Add(new XElement(prop.Name, prop.Value));
                foreach (var prop in rem_arr) prop_el.Add(new XElement(prop.Name));
            }
            catch
            {
                //默认处理
            }
        }

        var xml_doc = new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        context.Response.ContentType = "application/xml";
        await context.Response.WriteAsync(xml_doc.ToString(), token);
        await context.Response.CompleteAsync();
    }

    #endregion
}
