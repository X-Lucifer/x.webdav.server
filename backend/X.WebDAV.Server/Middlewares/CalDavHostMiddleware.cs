using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// CalDAV 协议中间件
/// </summary>
public class CalDavHostMiddleware : DavMiddlewareBase
{
    private static readonly XNamespace _cns = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace _cs = "http://calendarserver.org/ns/";

    private static readonly FrozenSet<string> _cal_methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "OPTIONS", "GET", "HEAD", "PROPFIND", "MKCOL", "PUT", "DELETE", "REPORT", "MOVE", "COPY", "LOCK", "UNLOCK",
        "PROPPATCH", "MKCALENDAR"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    protected override string DavPath => "/caldav";
    protected override string LogLabel => "CalDAV";
    protected override string DefaultContentType => "text/calendar; charset=utf-8";
    protected override string AllowExtraMethods => ", MKCALENDAR";
    protected override string DavExtensions => ", calendar-access, calendar-auto-schedule, extended-mkcol";
    protected override bool SupportsDirectoryListing => true;
    protected override FrozenSet<string> SupportedMethods => _cal_methods;

    public CalDavHostMiddleware(IWebHostEnvironment env, ILogger<CalDavHostMiddleware> logger) : base(env, logger)
    {
    }

    protected override async Task<bool> HandleMethodDispatch(string method, HttpContext context, string base_dir,
        CancellationToken token)
    {
        if (method == "MKCALENDAR")
        {
            await HandleMakeCalendar(context, base_dir);
            return true;
        }

        return await base.HandleMethodDispatch(method, context, base_dir, token);
    }

    // ---------------------------------------------------------------
    // 路径分类
    // ---------------------------------------------------------------

    private static (bool isRoot, bool isPrincipal, bool isCalendar,
        string userName, string collectionName, string displayName)
        ClassifyResource(string path_trimmed, string local_path)
    {
        var parts = path_trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 1)
            return (true, true, false, null, null, string.Empty);

        if (parts.Length == 2)
        {
            if (Directory.Exists(local_path))
            {
                var has_sub_dirs = Directory.GetDirectories(local_path).Length > 0;
                var has_ics_files = Directory.GetFiles(local_path, "*.ics", SearchOption.TopDirectoryOnly).Length > 0;
                if (has_sub_dirs)
                    return (false, true, false, parts[1], null, parts[1]);
                if (has_ics_files)
                    return (false, false, true, null, parts[1], parts[1]);
            }
            return (false, true, false, parts[1], null, parts[1]);
        }

        return (false, false, true, parts[1], string.Join("/", parts.Skip(2)), parts[^1]);
    }

    protected override async Task HandlePropFind(HttpContext context, string base_dir, CancellationToken token)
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
            var href_prefix = context.Request.Path.Value?.TrimEnd('/') ?? "";
            var dir_info = new DirectoryInfo(path);
            resources.Add(MakeResource(href_prefix, dir_info.Name, true, dir_info.LastWriteTime, 0, path));

            if (depth == "1")
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(path))
                {
                    if (Directory.Exists(entry))
                    {
                        var info = new DirectoryInfo(entry);
                        resources.Add(MakeResource(href_prefix + "/" + info.Name, info.Name, true,
                            info.LastWriteTime, 0, entry));
                    }
                    else if (File.Exists(entry))
                    {
                        var info = new FileInfo(entry);
                        resources.Add(MakeResource(href_prefix + "/" + info.Name, info.Name, false,
                            info.LastWriteTime, info.Length, entry));
                    }
                }
            }
        }
        else
        {
            var file_info = new FileInfo(path);
            resources.Add(MakeResource(context.Request.Path, file_info.Name, false, file_info.LastWriteTime,
                file_info.Length, path));
        }

        var response = SerializePropFind(context, base_dir, resources, mode, requested_props, DeadProperties);
        context.Response.ContentType = "application/xml";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(response.ToString(), token);
        await context.Response.CompleteAsync();
    }

    private XDocument SerializePropFind(
        HttpContext context,
        string base_dir,
        IEnumerable<WebDavResource> resources,
        string mode, HashSet<string> requested_props,
        ConcurrentDictionary<string, Dictionary<string, string>> dead_properties)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "C", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));

        var user_name = GetUserName(context);
        var user_principal_path = DavPath + "/" + user_name;

        foreach (var resource in resources)
        {
            var response = new XElement(Ns + "response",
                new XElement(Ns + "href", resource.Path.Replace("\\", "/")));

            if (string.Equals(mode, "propname", StringComparison.OrdinalIgnoreCase))
            {
                response.Add(new XElement(Ns + "propstat",
                    new XElement(Ns + "prop",
                        new XElement(Ns + "displayname"),
                        new XElement(Ns + "resourcetype"),
                        new XElement(Ns + "getlastmodified"),
                        new XElement(Ns + "getcontentlength"),
                        new XElement(Ns + "getetag"),
                        new XElement(Ns + "getcontenttype"),
                        new XElement(Ns + "creationdate"),
                        new XElement(Ns + "supportedlock"),
                        new XElement(Ns + "lockdiscovery"),
                        new XElement(Ns + "current-user-privilege-set"),
                        new XElement(Ns + "owner"),
                        new XElement(Ns + "current-user-principal"),
                        new XElement(Ns + "principal-collection-set"),
                        new XElement(Ns + "supported-report-set"),
                        new XElement(Ns + "sync-token"),
                        new XElement(_cs + "getctag"),
                        new XElement(_cns + "calendar-description"),
                        new XElement(_cns + "calendar-timezone"),
                        new XElement(_cns + "supported-calendar-component-set"),
                        new XElement(_cns + "calendar-home-set"),
                        new XElement(_cns + "calendar-data"),
                        new XElement(_cns + "max-resource-size")
                    ),
                    new XElement(Ns + "status", "HTTP/1.1 200 OK")));
            }
            else
            {
                var prop_elements = new List<object>();

                var path_trimmed = resource.Path.TrimEnd('/');
                var local_res_path = GetLocalPath(base_dir, path_trimmed);
                var (is_root, is_principal, is_calendar, _, _, _) = ClassifyResource(path_trimmed, local_res_path);

                var display_name = is_root ? "" : resource.Name;
                AddProp(prop_elements, Ns + "displayname", display_name, requested_props, mode);

                var rt_children = new List<XElement> { new(Ns + "collection") };
                if (is_principal) rt_children.Add(new(Ns + "principal"));
                if (is_calendar || (!is_root && !is_principal && resource.IsCollection))
                    rt_children.Add(new(_cns + "calendar"));
                AddProp(prop_elements, Ns + "resourcetype",
                    rt_children.ToArray(), requested_props, mode);

                AddProp(prop_elements, Ns + "getlastmodified",
                    resource.LastModified.ToString("R"), requested_props, mode);

                if (!resource.IsCollection)
                    AddProp(prop_elements, Ns + "getcontentlength",
                        resource.ContentLength.ToString(), requested_props, mode);

                AddProp(prop_elements, Ns + "getetag", resource.ETag, requested_props, mode);

                if (!resource.IsCollection)
                    AddProp(prop_elements, Ns + "getcontenttype",
                        resource.ContentType ?? "text/calendar; charset=utf-8", requested_props, mode);

                AddProp(prop_elements, Ns + "creationdate",
                    resource.CreationDate.ToString("O"), requested_props, mode);

                AddProp(prop_elements, Ns + "supportedlock", new object[]
                {
                    BuildLockEntry("exclusive", "write"),
                    BuildLockEntry("shared", "write")
                }, requested_props, mode, true);

                if (!string.IsNullOrEmpty(resource.LockToken) &&
                    IsPropRequested("lockdiscovery", requested_props, mode))
                    prop_elements.Add(new XElement(Ns + "lockdiscovery",
                        new XElement(Ns + "activelock",
                            new XElement(Ns + "lockscope", new XElement(Ns + "exclusive")),
                            new XElement(Ns + "locktype", new XElement(Ns + "write")),
                            new XElement(Ns + "depth", "0"),
                            new XElement(Ns + "owner", resource.LockOwner ?? ""),
                            new XElement(Ns + "timeout", "Second-3600"),
                            new XElement(Ns + "locktoken",
                                new XElement(Ns + "href", resource.LockToken)))));

                AddProp(prop_elements, Ns + "owner",
                    new XElement(Ns + "href", user_principal_path + "/"), requested_props, mode);

                AddProp(prop_elements, Ns + "current-user-privilege-set", new object[]
                {
                    new XElement(Ns + "privilege", new XElement(Ns + "all")),
                    new XElement(Ns + "privilege", new XElement(Ns + "read")),
                    new XElement(Ns + "privilege", new XElement(Ns + "write")),
                    new XElement(Ns + "privilege", new XElement(Ns + "write-content")),
                    new XElement(Ns + "privilege", new XElement(Ns + "write-properties"))
                }, requested_props, mode, true);

                if (is_principal)
                {
                    AddProp(prop_elements, Ns + "current-user-principal",
                        new XElement(Ns + "href", user_principal_path + "/"),
                        requested_props, mode);

                    AddProp(prop_elements, _cns + "calendar-home-set",
                        new XElement(Ns + "href", user_principal_path + "/"),
                        requested_props, mode);

                    AddProp(prop_elements, Ns + "principal-collection-set",
                        new XElement(Ns + "href", DavPath + "/"),
                        requested_props, mode);

                    AddProp(prop_elements, _cns + "schedule-inbox-URL",
                        new XElement(Ns + "href", user_principal_path + "/"),
                        requested_props, mode);

                    AddProp(prop_elements, _cns + "schedule-outbox-URL",
                        new XElement(Ns + "href", user_principal_path + "/"),
                        requested_props, mode);
                }

                if (is_calendar || (!is_root && !is_principal && resource.IsCollection))
                {
                    AddProp(prop_elements, _cns + "calendar-description",
                        resource.Name, requested_props, mode);

                    AddProp(prop_elements, _cns + "supported-calendar-component-set",
                        new object[]
                        {
                            new XElement(_cns + "comp", new XAttribute("name", "VEVENT")),
                            new XElement(_cns + "comp", new XAttribute("name", "VTODO")),
                            new XElement(_cns + "comp", new XAttribute("name", "VJOURNAL"))
                        }, requested_props, mode);

                    AddProp(prop_elements, _cns + "max-resource-size",
                        ((long)int.MaxValue).ToString(), requested_props, mode);

                    var ctag = ComputeCTag(local_res_path);
                    AddProp(prop_elements, _cs + "getctag", ctag, requested_props, mode);

                    var sync_token = ComputeSyncToken(local_res_path);
                    AddProp(prop_elements, Ns + "sync-token", sync_token, requested_props, mode);

                    AddProp(prop_elements, Ns + "supported-report-set", new object[]
                    {
                        BuildSupportedReport(Ns, "sync-collection"),
                        BuildSupportedReport(_cns, "calendar-multiget"),
                        BuildSupportedReport(_cns, "calendar-query")
                    }, requested_props, mode, true);
                }

                if (dead_properties != null)
                {
                    var local_path = resource.Path.Replace("/", "\\").TrimEnd('\\');
                    if (dead_properties.TryGetValue(local_path, out var dead))
                        foreach (var kv in dead)
                            if (IsPropRequested(kv.Key, requested_props, mode))
                                prop_elements.Add(new XElement(XNamespace.None + kv.Key, kv.Value));
                }

                response.Add(new XElement(Ns + "propstat",
                    new XElement(Ns + "prop", prop_elements.ToArray()),
                    new XElement(Ns + "status", "HTTP/1.1 200 OK")));
            }

            root.Add(response);
        }

        return new XDocument(root);
    }

    private static async Task HandleMakeCalendar(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (string.IsNullOrEmpty(path)) return;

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

    protected override async Task HandleReport(HttpContext context, string base_dir)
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
        try
        {
            context.Request.EnableBuffering();
            using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
            var xml = await reader.ReadToEndAsync();
            if (!string.IsNullOrWhiteSpace(xml))
            {
                report_doc = XDocument.Parse(xml);
                report_type = report_doc.Root?.Name.LocalName;
            }
        }
        catch
        {
            report_doc = null;
            report_type = null;
        }

        var response = report_type switch
        {
            "sync-collection" => HandleSyncCollection(report_doc, path, base_dir),
            "calendar-multiget" => HandleCalendarMultiGet(report_doc, path, base_dir),
            "calendar-query" => HandleCalendarQuery(report_doc, path, base_dir),
            "expand-property" or "principal-search-property-set" or "principal-property-search" =>
                EmptyMultiStatus(),
            _ => HandleDefaultReport(path, base_dir)
        };

        context.Response.ContentType = "application/xml";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(response.ToString());
        await context.Response.CompleteAsync();
    }

    /// <summary>
    /// sync-collection REPORT — 增量/全量同步
    /// </summary>
    private XDocument HandleSyncCollection(XDocument report_doc, string dir_path, string base_dir)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "C", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));

        var current_token = ComputeSyncToken(dir_path);

        var client_token = report_doc?.Root?.Element(Ns + "sync-token")?.Value ?? "";
        if (!string.IsNullOrEmpty(client_token) &&
            string.Equals(client_token.Trim(), current_token, StringComparison.Ordinal))
        {
            root.Add(new XElement(Ns + "sync-token", current_token));
            return new XDocument(root);
        }

        root.Add(new XElement(Ns + "sync-token", current_token));

        foreach (var file in Directory.GetFiles(dir_path, "*.ics", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(file);
            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            var resource = MakeResource(rel_path, info.Name, false, info.LastWriteTime, info.Length, file);
            root.Add(BuildCalendarDataResponse(resource, file));
        }

        return new XDocument(root);
    }

    /// <summary>
    /// calendar-multiget REPORT — 按 href 列表批量获取
    /// </summary>
    private XDocument HandleCalendarMultiGet(XDocument report_doc, string dir_path, string base_dir)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "C", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));

        var hrefs = report_doc?.Descendants(Ns + "href")
            .Select(x => x.Value.TrimEnd('/'))
            .ToList() ?? [];

        foreach (var href in hrefs)
        {
            var file_path = GetLocalPath(base_dir, href);
            if (!File.Exists(file_path)) continue;

            var info = new FileInfo(file_path);
            var resource = MakeResource(href, info.Name, false, info.LastWriteTime, info.Length, file_path);
            root.Add(BuildCalendarDataResponse(resource, file_path));
        }

        return new XDocument(root);
    }

    /// <summary>
    /// calendar-query REPORT — 支持 time-range 过滤
    /// </summary>
    private XDocument HandleCalendarQuery(XDocument report_doc, string dir_path, string base_dir)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "C", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));

        // 解析 time-range
        DateTime? time_start = null, time_end = null;
        var comp_filters = new List<string>(); // VEVENT, VTODO, etc.
        if (report_doc != null)
        {
            // 提取 comp-filter 名称
            foreach (var cf in report_doc.Descendants(_cns + "comp-filter"))
            {
                var comp_name = cf.Attribute("name")?.Value;
                if (comp_name != null && !comp_filters.Contains(comp_name))
                    comp_filters.Add(comp_name);
            }

            var time_range = report_doc.Descendants(_cns + "time-range").FirstOrDefault();
            if (time_range != null)
            {
                var start_attr = time_range.Attribute("start")?.Value;
                var end_attr = time_range.Attribute("end")?.Value;
                time_start = ParseICalDate(start_attr);
                time_end = ParseICalDate(end_attr);
            }
        }

        foreach (var file in Directory.GetFiles(dir_path, "*.ics", SearchOption.TopDirectoryOnly))
        {
            if (time_start.HasValue)
            {
                if (!HasComponentInRange(file, comp_filters, time_start.Value, time_end ?? DateTime.MaxValue))
                    continue;
            }

            var info = new FileInfo(file);
            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            var resource = MakeResource(rel_path, info.Name, false, info.LastWriteTime, info.Length, file);
            root.Add(BuildCalendarDataResponse(resource, file));
        }

        return new XDocument(root);
    }

    /// <summary>
    /// 默认 REPORT — 返回当前目录所有 .ics（TopDirectoryOnly）
    /// </summary>
    private XDocument HandleDefaultReport(string dir_path, string base_dir)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "C", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));

        foreach (var file in Directory.GetFiles(dir_path, "*.ics", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(file);
            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            var resource = MakeResource(rel_path, info.Name, false, info.LastWriteTime, info.Length, file);
            root.Add(BuildCalendarDataResponse(resource, file));
        }

        return new XDocument(root);
    }

    /// <summary>
    /// 构建单个 calendar-data 响应
    /// </summary>
    private XElement BuildCalendarDataResponse(WebDavResource resource, string file_path)
    {
        var prop_elements = new List<object>
        {
            new XElement(Ns + "getetag", resource.ETag),
            new XElement(Ns + "getcontenttype", "text/calendar; charset=utf-8"),
            new XElement(Ns + "getlastmodified", resource.LastModified.ToString("R"))
        };

        if (File.Exists(file_path))
        {
            try
            {
                var cal_data = File.ReadAllText(file_path);
                prop_elements.Add(new XElement(_cns + "calendar-data", new XCData(cal_data)));
            }
            catch
            {
                // 读取失败时跳过
            }
        }

        return new XElement(Ns + "response",
            new XElement(Ns + "href", resource.Path),
            new XElement(Ns + "propstat",
                new XElement(Ns + "prop", prop_elements.ToArray()),
                new XElement(Ns + "status", "HTTP/1.1 200 OK")));
    }

    /// <summary>
    /// 判断 .ics 文件中是否包含指定组件且在时间范围内。
    /// </summary>
    private static bool HasComponentInRange(string ics_path, List<string> comp_filters,
        DateTime range_start, DateTime range_end)
    {
        // 如果没有指定组件过滤器，默认匹配 VEVENT + VTODO + VJOURNAL
        var target_comps = comp_filters.Count > 0
            ? comp_filters
            : ["VEVENT", "VTODO", "VJOURNAL"];

        try
        {
            using var reader = new StreamReader(ics_path);
            string current_comp = null;
            string dt_start = null, dt_end = null;

            while (reader.ReadLine() is { } raw_line)
            {
                var line = raw_line.Trim();

                if (line.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase))
                {
                    var comp_name = line["BEGIN:".Length..].Trim();
                    if (target_comps.Contains(comp_name, StringComparer.OrdinalIgnoreCase))
                    {
                        current_comp = comp_name;
                        dt_start = null;
                        dt_end = null;
                    }
                    else
                    {
                        current_comp = null;
                    }

                    continue;
                }

                if (line.StartsWith("END:", StringComparison.OrdinalIgnoreCase) && current_comp != null)
                {
                    if (dt_start != null)
                    {
                        var start_dt = ParseICalDate(dt_start);
                        var end_dt = dt_end != null ? ParseICalDate(dt_end) : start_dt;
                        if (start_dt < range_end && end_dt > range_start)
                            return true;
                    }

                    current_comp = null;
                    continue;
                }

                if (current_comp == null) continue;

                if (line.StartsWith("DTSTART", StringComparison.OrdinalIgnoreCase))
                    dt_start = ExtractICalValue(line);
                else if (line.StartsWith("DTEND", StringComparison.OrdinalIgnoreCase))
                    dt_end = ExtractICalValue(line);
                else if (line.StartsWith("DUE", StringComparison.OrdinalIgnoreCase))
                    dt_end = ExtractICalValue(line); // VTODO uses DUE instead of DTEND
            }
        }
        catch
        {
            // 解析失败，默认包含
        }

        return false;
    }

    private static string ExtractICalValue(string line)
    {
        var colon_idx = line.IndexOf(':');
        return colon_idx < 0 ? null : line[(colon_idx + 1)..].Trim();
    }

    private static DateTime ParseICalDate(string ical_date)
    {
        if (string.IsNullOrWhiteSpace(ical_date)) return DateTime.MinValue;
        var value = ical_date.Trim();

        // 支持多种 iCalendar 日期格式
        if (DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var d)
            || DateTime.TryParseExact(value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal, out d)
            || DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal, out d)
            || DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out d))
            return d;

        return DateTime.MinValue;
    }

    /// <summary>
    /// 计算 sync-token：基于目录内容动态计算，内容变化时 token 变化。
    /// </summary>
    private static string ComputeSyncToken(string dir_path)
    {
        try
        {
            var dir_info = new DirectoryInfo(dir_path);
            var files = dir_info.GetFiles("*.ics", SearchOption.TopDirectoryOnly);
            var sb = new StringBuilder();
            sb.Append(dir_path);
            sb.Append('|');
            sb.Append(dir_info.LastWriteTimeUtc.Ticks);
            foreach (var f in files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                sb.Append('|');
                sb.Append(f.Name);
                sb.Append(':');
                sb.Append(f.LastWriteTimeUtc.Ticks);
                sb.Append(':');
                sb.Append(f.Length);
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return "data:,sync-" + Convert.ToHexStringLower(hash)[..16];
        }
        catch
        {
            return "data:,sync-0000000000000000";
        }
    }

    private static string ComputeCTag(string dir_path)
    {
        return ComputeSyncToken(dir_path);
    }

    private static XElement BuildLockEntry(string scope, string type)
    {
        return new XElement(Ns + "lockentry",
            new XElement(Ns + "lockscope", new XElement(Ns + scope)),
            new XElement(Ns + "locktype", new XElement(Ns + type)));
    }

    private static XElement BuildSupportedReport(XNamespace ns, string report_name)
    {
        return new XElement(Ns + "supported-report",
            new XElement(Ns + "report",
                new XElement(ns + report_name)));
    }

    private static XDocument EmptyMultiStatus()
    {
        return new XDocument(new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "C", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName)));
    }

    private static bool IsPropRequested(string prop_name, HashSet<string> requested_props, string mode)
    {
        if (string.IsNullOrEmpty(mode) || string.Equals(mode, "allprop", StringComparison.OrdinalIgnoreCase))
            return true;
        if (requested_props != null) return requested_props.Contains(prop_name);
        return false;
    }

    private static void AddProp(List<object> list, XName name, object value,
        HashSet<string> requested_props, string mode, bool allow_empty = false)
    {
        if (!IsPropRequested(name.LocalName, requested_props, mode)) return;
        if (value == null && !allow_empty) return;
        if (value is object[] children)
            list.Add(new XElement(name, children));
        else
            list.Add(value == null ? new XElement(name) : new XElement(name, value));
    }
}
