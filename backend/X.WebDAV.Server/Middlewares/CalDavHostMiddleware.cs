using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

#nullable enable

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// CalDAV 协议中间件
/// </summary>
public class CalDavHostMiddleware : DavMiddlewareBase
{
    private static readonly XNamespace _c = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace _cs = "http://calendarserver.org/ns/";
    private const string SyncTokenPrefix = "data:,x-webdav-caldav-sync-";

    private static readonly FrozenSet<string> _methods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "OPTIONS", "GET", "HEAD", "PROPFIND", "MKCOL", "PUT", "DELETE",
        "REPORT", "MOVE", "COPY", "LOCK", "UNLOCK", "PROPPATCH", "MKCALENDAR"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    protected override string DavPath => "/caldav";
    protected override string LogLabel => "CalDAV";
    protected override string DefaultContentType => "text/calendar; charset=utf-8";
    protected override string AllowExtraMethods => ", MKCALENDAR";
    protected override string DavExtensions => ", calendar-access, calendar-auto-schedule, extended-mkcol";
    protected override FrozenSet<string> SupportedMethods => _methods;

    public CalDavHostMiddleware(IWebHostEnvironment env, ILogger<CalDavHostMiddleware> logger) : base(env, logger)
    {
    }

    protected override async Task<bool> HandleMethodDispatch(string method,
                                                             HttpContext context,
                                                             string base_dir,
                                                             CancellationToken token
    )
    {
        if (method == "MKCALENDAR")
        {
            var path = GetLocalPath(base_dir, DecodeHrefPath(context.Request.Path.Value ?? string.Empty));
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
            return true;
        }

        return await base.HandleMethodDispatch(method, context, base_dir, token);
    }

    protected override async Task HandlePut(HttpContext context, string base_dir, CancellationToken token = default)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);

        if (!ICalendarImportHelper.IsICalendarFile(path))
        {
            await base.HandlePut(context, base_dir, token);
            return;
        }

        if (IsLockedByOthers(path, GetLockTokenFromHeader(context)))
        {
            context.Response.StatusCode = StatusCodes.Status423Locked;
            await context.Response.CompleteAsync();
            return;
        }

        using var reader = new StreamReader(
                                            context.Request.Body,
                                            Encoding.UTF8,
                                            true,
                                            leaveOpen: false);

        var content = await reader.ReadToEndAsync(token);
        await ICalendarImportHelper.SaveAsync(path, content, token);

        context.Response.StatusCode = StatusCodes.Status201Created;
        await context.Response.CompleteAsync();
    }


    private static (bool isRoot, bool isPrincipal, bool isCalendar)
        Classify(string path_trimmed, string local_path)
    {
        var parts = path_trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var isDir = Directory.Exists(local_path);

        if (parts.Length == 1)
        {
            return (true, false, false);
        }

        // 文件不是 collection，全部返回 false
        if (!isDir)
        {
            return (false, false, false);
        }

        if (parts.Length >= 3)
        {
            return (false, false, true); // ≥3 段目录 → calendar
        }

        // 2 段目录：永远是 principal（Radicale: /{user}/ 仅是 principal，不是 calendar）
        return (false, true, false);
    }

    protected override async Task HandlePropFind(HttpContext context, string base_dir, CancellationToken token)
    {
        var depth = context.Request.Headers["Depth"].FirstOrDefault() ?? "0";
        if (string.Equals(depth, "infinity", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var request_href = DecodeHrefPath(context.Request.Path.Value ?? string.Empty).TrimEnd('/');
        var path = GetLocalPath(base_dir, request_href);
        var is_dir = Directory.Exists(path);
        var is_file = File.Exists(path);

        if (!is_dir && !is_file)
        {
            var req_path = DecodeHrefPath(context.Request.Path.Value ?? string.Empty);
            if (req_path.StartsWith(DavPath, StringComparison.OrdinalIgnoreCase)
             && !Path.HasExtension(path))
            {
                Directory.CreateDirectory(path);
                is_dir = true;
            }
            else
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
        }

        var (mode, requested_props) = ParsePropFindBody(context);
        var resources = new List<WebDavResource>();

        if (is_dir)
        {
            var href_prefix = request_href;
            var dir_info = new DirectoryInfo(path);

            resources.Add(MakeResource(
                                       href_prefix,
                                       dir_info.Name,
                                       true,
                                       dir_info.LastWriteTime,
                                       0,
                                       path));

            if (depth == "1")
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(path))
                {
                    if (Directory.Exists(entry))
                    {
                        var info = new DirectoryInfo(entry);
                        resources.Add(MakeResource(
                                                   href_prefix + "/" + info.Name,
                                                   info.Name,
                                                   true,
                                                   info.LastWriteTime,
                                                   0,
                                                   entry));
                    }
                    else if (File.Exists(entry))
                    {
                        var info = new FileInfo(entry);
                        resources.Add(MakeResource(
                                                   href_prefix + "/" + info.Name,
                                                   info.Name,
                                                   false,
                                                   info.LastWriteTime,
                                                   info.Length,
                                                   entry));
                    }
                }
            }
        }
        else
        {
            var fi = new FileInfo(path);
            resources.Add(MakeResource(
                                       request_href,
                                       fi.Name,
                                       false,
                                       fi.LastWriteTime,
                                       fi.Length,
                                       path));
        }

        var response = BuildPropFindResponse(context, base_dir, resources, mode, requested_props);
        context.Response.ContentType = "application/xml; charset=utf-8";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(XmlToString(response), token);
    }

    private XDocument BuildPropFindResponse(
        HttpContext context,
        string base_dir,
        IEnumerable<WebDavResource> resources,
        string mode,
        HashSet<string>? requested_props
    )
    {
        var multistatus = new XElement(Ns + "multistatus",
                                       new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
                                       new XAttribute(XNamespace.Xmlns + "C", _c.NamespaceName),
                                       new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));

        var user_name = GetUserName(context);
        var principal_href = EncodeHref(DavPath + "/" + user_name + "/", true);
        var root_href = EncodeHref(DavPath + "/", true);

        foreach (var res in resources)
        {
            var href = DecodeHrefPath(res.Path.Replace("\\", "/"));
            var encoded_href = EncodeHref(href, res.IsCollection);

            var response = new XElement(Ns + "response", new XElement(Ns + "href", encoded_href));

            if (string.Equals(mode, "propname", StringComparison.OrdinalIgnoreCase))
            {
                response.Add(new XElement(Ns + "propstat",
                                          BuildPropNameElement(),
                                          new XElement(Ns + "status", "HTTP/1.1 200 OK")));
            }
            else
            {
                var path_trimmed = href.TrimEnd('/');
                var local_path = GetLocalPath(base_dir, path_trimmed);
                var (is_root, is_principal, is_calendar) = Classify(path_trimmed, local_path);

                if (is_root && !HasUserDirs(local_path))
                {
                    is_principal = true;
                }

                var props = BuildResourceProps(res, is_root, is_principal, is_calendar,
                                               principal_href, root_href, mode, requested_props);

                response.Add(new XElement(Ns + "propstat",
                                          new XElement(Ns + "prop", props),
                                          new XElement(Ns + "status", "HTTP/1.1 200 OK")));
            }

            multistatus.Add(response);
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
    }

    private List<object> BuildResourceProps(
        WebDavResource res,
        bool is_root,
        bool is_principal,
        bool is_calendar,
        string principal_href,
        string root_href,
        string mode,
        HashSet<string>? requested_props
    )
    {
        var props = new List<object>();
        var path_trimmed = DecodeHrefPath(res.Path).TrimEnd('/');

        // displayname
        AddProp(props, Ns + "displayname", is_principal ? "" : res.Name, mode, requested_props);

        var rt = new List<XElement>();
        if (res.IsCollection)
        {
            rt.Add(new XElement(Ns + "collection"));
        }

        if (is_principal)
        {
            rt.Add(new XElement(Ns + "principal"));
        }

        if (is_calendar || (res.IsCollection && !is_root && !is_principal))
        {
            rt.Add(new XElement(_c + "calendar"));
        }

        AddProp(props, Ns + "resourcetype", rt.ToArray(), mode, requested_props);

        // getetag
        AddProp(props, Ns + "getetag", res.ETag, mode, requested_props);

        // getlastmodified
        AddProp(props, Ns + "getlastmodified", res.LastModified.ToString("R"), mode, requested_props);

        // getcontentlength
        if (!res.IsCollection)
        {
            AddProp(props, Ns + "getcontentlength", res.ContentLength.ToString(), mode, requested_props);
        }

        // getcontenttype — Radicale 使用 "text/calendar" 不含 charset
        if (!res.IsCollection)
        {
            AddProp(props, Ns + "getcontenttype", "text/calendar", mode, requested_props);
        }

        // creationdate
        AddProp(props, Ns + "creationdate", res.CreationDate.ToString("O"), mode, requested_props);

        // supportedlock
        if (IsRequested("supportedlock", mode, requested_props))
        {
            props.Add(new XElement(Ns + "supportedlock",
                                   LockEntry("exclusive", "write"),
                                   LockEntry("shared", "write")));
        }

        // lockdiscovery
        if (!string.IsNullOrEmpty(res.LockToken) && IsRequested("lockdiscovery", mode, requested_props))
        {
            props.Add(new XElement(Ns + "lockdiscovery",
                                   new XElement(Ns + "activelock",
                                                new XElement(Ns + "lockscope", new XElement(Ns + "exclusive")),
                                                new XElement(Ns + "locktype", new XElement(Ns + "write")),
                                                new XElement(Ns + "depth", "0"),
                                                new XElement(Ns + "owner", res.LockOwner ?? ""),
                                                new XElement(Ns + "timeout", "Second-3600"),
                                                new XElement(Ns + "locktoken", new XElement(Ns + "href", res.LockToken)))));
        }

        // owner
        AddProp(props, Ns + "owner",
                new XElement(Ns + "href", is_principal ? principal_href : root_href),
                mode, requested_props);

        // current-user-privilege-set
        if (IsRequested("current-user-privilege-set", mode, requested_props))
        {
            props.Add(new XElement(Ns + "current-user-privilege-set",
                                   new XElement(Ns + "privilege", new XElement(Ns + "all"))));
        }

        // current-user-principal — Radicale: 根和 principal 都返回
        if (is_root || is_principal)
        {
            AddProp(props, Ns + "current-user-principal",
                    new XElement(Ns + "href", principal_href), mode, requested_props);
        }

        // ----- principal 属性 -----
        if (is_principal)
        {
            AddProp(props, _c + "calendar-home-set",
                    new XElement(Ns + "href", principal_href), mode, requested_props);

            AddProp(props, Ns + "principal-collection-set",
                    new XElement(Ns + "href", root_href), mode, requested_props);

            // schedule-inbox/outbox URL（iPhone Calendar.app 需要）
            AddProp(props, _c + "schedule-inbox-URL",
                    new XElement(Ns + "href", principal_href), mode, requested_props);

            AddProp(props, _c + "schedule-outbox-URL",
                    new XElement(Ns + "href", principal_href), mode, requested_props);
        }

        // ----- calendar 属性 -----
        if (is_calendar)
        {
            // getctag
            AddProp(props, _cs + "getctag", ComputeContentHash(path_trimmed), mode, requested_props);

            // sync-token
            AddProp(props, Ns + "sync-token", ComputeSyncToken(path_trimmed), mode, requested_props);

            // calendar-description
            AddProp(props, _c + "calendar-description", res.Name, mode, requested_props);

            // calendar-timezone（空，客户端自行管理）
            AddProp(props, _c + "calendar-timezone", "", mode, requested_props);

            // supported-calendar-component-set（VEVENT + VTODO + VJOURNAL）
            if (IsRequested("supported-calendar-component-set", mode, requested_props))
            {
                props.Add(new XElement(_c + "supported-calendar-component-set",
                                       new XElement(_c + "comp", new XAttribute("name", "VEVENT")),
                                       new XElement(_c + "comp", new XAttribute("name", "VTODO")),
                                       new XElement(_c + "comp", new XAttribute("name", "VJOURNAL"))));
            }

            // max-resource-size
            AddProp(props, _c + "max-resource-size", "2147483647", mode, requested_props);

            // supported-report-set
            if (IsRequested("supported-report-set", mode, requested_props))
            {
                props.Add(new XElement(Ns + "supported-report-set",
                                       SupportedReport(Ns + "sync-collection"),
                                       SupportedReport(_c + "calendar-multiget"),
                                       SupportedReport(_c + "calendar-query")));
            }
        }

        // Dead properties
        var local_key = path_trimmed.Replace("/", "\\").TrimEnd('\\');
        if (DeadProperties.TryGetValue(local_key, out var dead))
        {
            foreach (var kv in dead)
            {
                if (IsRequested(kv.Key, mode, requested_props))
                {
                    props.Add(new XElement(XNamespace.None + kv.Key, kv.Value));
                }
            }
        }

        return props;
    }

    protected override async Task HandleReport(HttpContext context, string base_dir)
    {
        var request_href = DecodeHrefPath(context.Request.Path.Value ?? string.Empty);
        var dir_path = GetLocalPath(base_dir, request_href);

        if (File.Exists(dir_path))
        {
            dir_path = Path.GetDirectoryName(dir_path) ?? dir_path;
        }

        if (!Directory.Exists(dir_path))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.CompleteAsync();
            return;
        }

        var (report_type, report_doc) = await ParseReportBody(context);

        var response = report_type switch
        {
            "sync-collection" => DoSyncCollection(report_doc, dir_path, base_dir),
            "calendar-multiget" => DoCalendarMultiGet(report_doc, dir_path, base_dir),
            "calendar-query" => DoCalendarQuery(report_doc, dir_path, base_dir),
            _ => DoSyncCollection(null, dir_path, base_dir)
        };

        context.Response.ContentType = "application/xml; charset=utf-8";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(XmlToString(response));
    }

    /// <summary>
    /// sync-collection REPORT
    /// </summary>
    /// <param name="report_doc"></param>
    /// <param name="dir_path"></param>
    /// <param name="base_dir"></param>
    /// <returns></returns>
    private XDocument DoSyncCollection(XDocument? report_doc, string dir_path, string base_dir)
    {
        var multistatus = NewMultiStatus();
        var current_token = ComputeSyncToken(dir_path);

        var client_token = report_doc?.Root?.Element(Ns + "sync-token")?.Value ?? "";
        if (!string.IsNullOrEmpty(client_token)
         && string.Equals(client_token.Trim(), current_token, StringComparison.Ordinal))
        {
            multistatus.Add(new XElement(Ns + "sync-token", current_token));
            return new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
        }

        multistatus.Add(new XElement(Ns + "sync-token", current_token));

        foreach (var file in Directory.GetFiles(dir_path, "*.ics", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(file);
            var href = LocalPathToHref(base_dir, file);
            multistatus.Add(BuildCalendarDataResponse(href, file, info));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
    }

    /// <summary>calendar-multiget REPORT（RFC 4791 §7.6）</summary>
    private XDocument DoCalendarMultiGet(XDocument? report_doc, string dir_path, string base_dir)
    {
        var multistatus = NewMultiStatus();
        var hrefs = report_doc?.Descendants(Ns + "href")
                              .Select(x => DecodeHrefPath(x.Value.TrimEnd('/')))
                              .ToList() ?? [];

        foreach (var href in hrefs)
        {
            var file_path = GetLocalPath(base_dir, href);
            if (!File.Exists(file_path))
            {
                continue;
            }

            var info = new FileInfo(file_path);
            multistatus.Add(BuildCalendarDataResponse(href, file_path, info));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
    }

    /// <summary>calendar-query REPORT（RFC 4791 §7.3/7.4）— 支持 time-range + comp-filter</summary>
    private XDocument DoCalendarQuery(XDocument? report_doc, string dir_path, string base_dir)
    {
        var multistatus = NewMultiStatus();

        var comp_filters = new List<string>();
        DateTime? time_start = null;
        DateTime? time_end = null;

        if (report_doc != null)
        {
            foreach (var cf in report_doc.Descendants(_c + "comp-filter"))
            {
                var cn = cf.Attribute("name")?.Value;
                if (cn != null && !comp_filters.Contains(cn, StringComparer.OrdinalIgnoreCase))
                {
                    comp_filters.Add(cn);
                }
            }

            var tr = report_doc.Descendants(_c + "time-range").FirstOrDefault();
            if (tr != null)
            {
                time_start = ParseICalDate(tr.Attribute("start")?.Value);
                time_end = ParseICalDate(tr.Attribute("end")?.Value);
            }
        }

        if (comp_filters.Count == 0)
        {
            comp_filters.AddRange(["VEVENT", "VTODO", "VJOURNAL"]);
        }

        foreach (var file in Directory.GetFiles(dir_path, "*.ics", SearchOption.TopDirectoryOnly))
        {
            if (time_start.HasValue
             && !HasComponentInRange(file, comp_filters, time_start.Value, time_end ?? DateTime.MaxValue))
            {
                continue;
            }

            var info = new FileInfo(file);
            var href = LocalPathToHref(base_dir, file);
            multistatus.Add(BuildCalendarDataResponse(href, file, info));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
    }

    private XElement BuildCalendarDataResponse(string href, string file_path, FileInfo info)
    {
        var etag = ComputeETag(info.LastWriteTimeUtc, info.Length);
        var props = new List<object>
        {
            new XElement(Ns + "getetag", etag),
            new XElement(Ns + "getcontenttype", "text/calendar")
        };

        try
        {
            var content = File.ReadAllText(file_path);
            props.Add(new XElement(_c + "calendar-data", content));
        }
        catch
        {
            // 默认行为
        }

        return new XElement(Ns + "response",
                            new XElement(Ns + "href", EncodeHref(href)),
                            new XElement(Ns + "propstat",
                                         new XElement(Ns + "prop", props),
                                         new XElement(Ns + "status", "HTTP/1.1 200 OK")));
    }

    private XElement BuildPropNameElement()
    {
        return new XElement(Ns + "prop",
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
                            new XElement(_c + "calendar-description"),
                            new XElement(_c + "calendar-timezone"),
                            new XElement(_c + "supported-calendar-component-set"),
                            new XElement(_c + "calendar-home-set"),
                            new XElement(_c + "calendar-data"),
                            new XElement(_c + "max-resource-size"),
                            new XElement(_c + "schedule-inbox-URL"),
                            new XElement(_c + "schedule-outbox-URL"));
    }

    private XElement NewMultiStatus()
    {
        return new XElement(Ns + "multistatus",
                            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
                            new XAttribute(XNamespace.Xmlns + "C", _c.NamespaceName),
                            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));
    }

    private static XElement LockEntry(string scope, string type)
    {
        return new XElement(Ns + "lockentry",
                            new XElement(Ns + "lockscope", new XElement(Ns + scope)),
                            new XElement(Ns + "locktype", new XElement(Ns + type)));
    }

    private static XElement SupportedReport(XName name)
    {
        return new XElement(Ns + "supported-report",
                            new XElement(Ns + "report", new XElement(name)));
    }

    // ========================================================================
    // REPORT body 解析
    // ========================================================================

    private static async Task<(string? type, XDocument? doc)> ParseReportBody(HttpContext context)
    {
        try
        {
            context.Request.EnableBuffering();
            using var reader = new StreamReader(context.Request.Body, leaveOpen: true);
            var xml = await reader.ReadToEndAsync();
            context.Request.Body.Position = 0;
            if (string.IsNullOrWhiteSpace(xml))
            {
                return (null, null);
            }

            var doc = XDocument.Parse(xml);
            return (doc.Root?.Name.LocalName, doc);
        }
        catch
        {
            return (null, null);
        }
    }

    // ========================================================================
    // iCalendar 时间范围匹配（参照 Radicale storage 层的 item 过滤）
    // ========================================================================

    private static bool HasComponentInRange(string ics_path,
                                            List<string> comp_filters,
                                            DateTime range_start,
                                            DateTime range_end
    )
    {
        try
        {
            var content = File.ReadAllText(ics_path);
            var lines = content.Split('\n');

            string? current_comp = null;
            string? dt_start = null, dt_end = null;
            var in_alarm = false;

            foreach (var raw in lines)
            {
                var line = raw.TrimEnd('\r');

                if (line.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase))
                {
                    var comp_name = line["BEGIN:".Length..].Trim();
                    if (comp_name.StartsWith("VALARM", StringComparison.OrdinalIgnoreCase))
                    {
                        in_alarm = true;
                        continue;
                    }

                    if (comp_filters.Contains(comp_name, StringComparer.OrdinalIgnoreCase))
                    {
                        current_comp = comp_name;
                        dt_start = null;
                        dt_end = null;
                    }

                    continue;
                }

                if (line.StartsWith("END:", StringComparison.OrdinalIgnoreCase))
                {
                    var comp_name = line["END:".Length..].Trim();
                    if (comp_name.StartsWith("VALARM", StringComparison.OrdinalIgnoreCase))
                    {
                        in_alarm = false;
                        continue;
                    }

                    if (current_comp != null && comp_name.Equals(current_comp, StringComparison.OrdinalIgnoreCase))
                    {
                        if (dt_start != null)
                        {
                            var s = ParseICalDate(dt_start);
                            var e = dt_end != null ? ParseICalDate(dt_end) : s;
                            if (s < range_end && e > range_start)
                            {
                                return true;
                            }
                        }

                        current_comp = null;
                    }

                    continue;
                }

                if (current_comp == null || in_alarm)
                {
                    continue;
                }

                var colon = line.IndexOf(':');
                if (colon < 0)
                {
                    continue;
                }

                var prop_name = line[..colon];
                // 去掉参数（; 之前的部分）
                var semi = prop_name.IndexOf(';');
                if (semi >= 0)
                {
                    prop_name = prop_name[..semi];
                }

                var value = line[(colon + 1)..].Trim();

                if (prop_name.Equals("DTSTART", StringComparison.OrdinalIgnoreCase))
                {
                    dt_start = value;
                }
                else if (prop_name.Equals("DTEND", StringComparison.OrdinalIgnoreCase))
                {
                    dt_end = value;
                }
                else if (prop_name.Equals("DUE", StringComparison.OrdinalIgnoreCase))
                {
                    dt_end = value; // VTODO uses DUE
                }
            }
        }
        catch
        {
            return true;
        } // 解析失败时保守返回 true

        return false;
    }

    private static DateTime ParseICalDate(string? ical_date)
    {
        if (string.IsNullOrWhiteSpace(ical_date))
        {
            return DateTime.MinValue;
        }

        var v = ical_date.Trim();

        if (DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                                   DateTimeStyles.AssumeUniversal, out var d)
         || DateTime.TryParseExact(v, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture,
                                   DateTimeStyles.AssumeLocal, out d)
         || DateTime.TryParseExact(v, "yyyyMMdd", CultureInfo.InvariantCulture,
                                   DateTimeStyles.AssumeLocal, out d)
         || DateTime.TryParse(v, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out d))
        {
            return d;
        }

        return DateTime.MinValue;
    }

    private static string ComputeSyncToken(string path_trimmed)
    {
        return SyncTokenPrefix + ComputeContentHash(path_trimmed);
    }

    private static string ComputeContentHash(string path_trimmed)
    {
        try
        {
            path_trimmed = DecodeHrefPath(path_trimmed);

            var base_dir = Environment.GetEnvironmentVariable("DATA_DIR")
                        ?? Path.Combine(Directory.GetCurrentDirectory(), "data");

            string full_path;
            if (path_trimmed.StartsWith('/') && !path_trimmed.StartsWith(base_dir))
            {
                var local_path = path_trimmed.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
                full_path = Path.Combine(base_dir, local_path);
            }
            else
            {
                full_path = path_trimmed;
            }

            if (!Directory.Exists(full_path))
            {
                return "0000000000000000";
            }

            var dir_info = new DirectoryInfo(full_path);
            var sb = new StringBuilder();

            sb.Append(full_path.ToLowerInvariant());
            sb.Append('|');
            sb.Append(dir_info.LastWriteTimeUtc.Ticks);

            foreach (var f in dir_info.GetFiles("*.ics", SearchOption.TopDirectoryOnly)
                                      .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            {
                sb.Append('|');
                sb.Append(f.Name);
                sb.Append(':');
                sb.Append(f.LastWriteTimeUtc.Ticks);
                sb.Append(':');
                sb.Append(f.Length);
            }

            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
        }
        catch
        {
            return "0000000000000000";
        }
    }

    private static bool HasUserDirs(string local_path)
    {
        try
        {
            return Directory.Exists(local_path)
                && Directory.GetDirectories(local_path).Length > 0;
        }
        catch
        {
            return false;
        }
    }

    // ========================================================================
    // 属性过滤辅助
    // ========================================================================

    private static bool IsRequested(string name, string? mode, HashSet<string>? requested)
    {
        if (string.IsNullOrEmpty(mode) || mode == "allprop")
        {
            return true;
        }

        return requested?.Contains(name) == true;
    }

    private static void AddProp(List<object> list,
                                XName name,
                                object? value,
                                string? mode,
                                HashSet<string>? requested,
                                bool allow_empty = false
    )
    {
        if (!IsRequested(name.LocalName, mode, requested))
        {
            return;
        }

        if (value == null && !allow_empty)
        {
            return;
        }

        if (value is object[] arr)
        {
            list.Add(new XElement(name, arr));
        }
        else
        {
            list.Add(value == null ? new XElement(name) : new XElement(name, value));
        }
    }
}