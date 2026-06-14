using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

#nullable enable

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// CardDAV 协议中间件，严格参照 Radicale（https://github.com/Kozea/Radicale）实现。
///
/// Radicale 的 URL 层级（映射到本项目）：
///   /carddav/                     → 根集合，返回 current-user-principal 指向用户主体
///   /carddav/{user}/              → 用户主体（principal），addressbook-home-set 指向自身
///   /carddav/{user}/{addressbook}/ → 地址簿集合（addressbook），包含 .vcf 文件
///
/// 关键协议行为：
///   - 目录自动创建（参照 Radicale 按需创建文件系统路径）
///   - sync-token 基于目录内容动态计算
///   - getctag 基于目录内容
///   - 所有 REPORT 均使用 SearchOption.TopDirectoryOnly
/// </summary>
public class CardDavHostMiddleware : DavMiddlewareBase
{
    private static readonly XNamespace _cr = "urn:ietf:params:xml:ns:carddav";
    private static readonly XNamespace _cs = "http://calendarserver.org/ns/";

    protected override string DavPath => "/carddav";
    protected override string LogLabel => "CardDAV";
    protected override string DefaultContentType => "text/vcard; charset=utf-8";
    protected override string DavExtensions => ", addressbook";

    public CardDavHostMiddleware(IWebHostEnvironment env, ILogger<CardDavHostMiddleware> logger) : base(env, logger) { }

    // ========================================================================
    // 路径分类 — 参照 Radicale 的文件系统驱动的类型判断
    // ========================================================================

    /// <summary>
    /// Radicale 风格：通过文件系统内容判断类型。
    ///   parts.Length=1 → 根（非 principal，仅 collection）
    ///   parts.Length=2 且有子目录 → principal
    ///   parts.Length=2 且有 .vcf → addressbook（向后兼容 flat 结构）
    ///   parts.Length≥3 → addressbook
    /// </summary>
    private static (bool isRoot, bool isPrincipal, bool isAddressBook)
        Classify(string path_trimmed, string local_path)
    {
        var parts = path_trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 1)
            return (true, false, false); // 根不是 principal

        if (parts.Length >= 3)
            return (false, false, true); // ≥3 段必然是 addressbook

        if (parts.Length == 2 && Directory.Exists(local_path))
        {
            // Radicale 风格：principal 目录也可同时是 addressbook
            var hasSubDirs = Directory.GetDirectories(local_path).Length > 0;
            var hasVcf = Directory.GetFiles(local_path, "*.vcf", SearchOption.TopDirectoryOnly).Length > 0;
            return (false, hasSubDirs, hasVcf || !hasSubDirs);
        }

        // 2 段且不存在 → 后续自动创建，默认为 principal
        return (false, true, false);
    }

    // ========================================================================
    // PROPFIND — 参照 Radicale app/propfind.py
    // ========================================================================

    protected override async Task HandlePropFind(HttpContext context, string base_dir, CancellationToken token)
    {
        var depth = context.Request.Headers["Depth"].FirstOrDefault() ?? "0";
        if (string.Equals(depth, "infinity", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var path = GetLocalPath(base_dir, context.Request.Path);
        var is_dir = Directory.Exists(path);
        var is_file = File.Exists(path);

        // Radicale 风格：目录不存在时自动创建
        if (!is_dir && !is_file)
        {
            var req_path = context.Request.Path.Value ?? "";
            if (req_path.StartsWith(DavPath, StringComparison.OrdinalIgnoreCase)
                && !Path.HasExtension(path)) // 仅目录，不创建文件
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
            var href_prefix = (context.Request.Path.Value ?? "").TrimEnd('/');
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
            var fi = new FileInfo(path);
            resources.Add(MakeResource(context.Request.Path, fi.Name, false, fi.LastWriteTime, fi.Length, path));
        }

        var response = BuildPropFindResponse(context, base_dir, resources, mode, requested_props);
        context.Response.ContentType = "application/xml; charset=utf-8";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(response.ToString(SaveOptions.DisableFormatting), token);
    }

    private XDocument BuildPropFindResponse(
        HttpContext context, string base_dir,
        IEnumerable<WebDavResource> resources,
        string mode, HashSet<string>? requested_props)
    {
        var multistatus = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CR", _cr.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));

        var user_name = GetUserName(context);
        var principal_href = DavPath + "/" + user_name + "/";
        var root_href = DavPath + "/";

        foreach (var res in resources)
        {
            var href = res.Path.Replace("\\", "/");
            var response = new XElement(Ns + "response", new XElement(Ns + "href", href));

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
                var (is_root, is_principal, is_address_book) = Classify(path_trimmed, local_path);

                // 根也是 principal 的兼容模式：当根下没有用户目录时，根兼作 principal + addressbook
                if (is_root && !HasUserDirs(local_path))
                {
                    is_principal = true;
                    if (!is_address_book && Directory.GetFiles(local_path, "*.vcf", SearchOption.TopDirectoryOnly).Length > 0)
                        is_address_book = true;
                }

                var props = BuildResourceProps(res, is_root, is_principal, is_address_book,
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
        bool is_root, bool is_principal, bool is_address_book,
        string principal_href, string root_href,
        string mode, HashSet<string>? requested_props)
    {
        var props = new List<object>();
        var path_trimmed = res.Path.TrimEnd('/');

        // displayname
        var dn = is_principal ? "" : res.Name;
        AddProp(props, Ns + "displayname", dn, mode, requested_props);

        // resourcetype
        {
            var rt = new List<XElement>();
            if (res.IsCollection) rt.Add(new XElement(Ns + "collection"));
            if (is_principal) rt.Add(new XElement(Ns + "principal"));
            if (is_address_book || (res.IsCollection && !is_root && !is_principal))
                rt.Add(new XElement(_cr + "addressbook"));
            AddProp(props, Ns + "resourcetype", rt.ToArray(), mode, requested_props);
        }

        // getetag
        AddProp(props, Ns + "getetag", res.ETag, mode, requested_props);

        // getlastmodified
        AddProp(props, Ns + "getlastmodified", res.LastModified.ToString("R"), mode, requested_props);

        // getcontentlength（仅文件）
        if (!res.IsCollection)
            AddProp(props, Ns + "getcontentlength", res.ContentLength.ToString(), mode, requested_props);

        // getcontenttype（仅文件）
        if (!res.IsCollection)
            AddProp(props, Ns + "getcontenttype", res.ContentType ?? DefaultContentType, mode, requested_props);

        // creationdate
        AddProp(props, Ns + "creationdate", res.CreationDate.ToString("O"), mode, requested_props);

        // supportedlock — Radicale 始终返回 exclusive+shared write
        if (IsRequested("supportedlock", mode, requested_props))
            props.Add(new XElement(Ns + "supportedlock",
                LockEntry("exclusive", "write"),
                LockEntry("shared", "write")));

        // lockdiscovery
        if (!string.IsNullOrEmpty(res.LockToken) && IsRequested("lockdiscovery", mode, requested_props))
            props.Add(new XElement(Ns + "lockdiscovery",
                new XElement(Ns + "activelock",
                    new XElement(Ns + "lockscope", new XElement(Ns + "exclusive")),
                    new XElement(Ns + "locktype", new XElement(Ns + "write")),
                    new XElement(Ns + "depth", "0"),
                    new XElement(Ns + "owner", res.LockOwner ?? ""),
                    new XElement(Ns + "timeout", "Second-3600"),
                    new XElement(Ns + "locktoken",
                        new XElement(Ns + "href", res.LockToken)))));

        // owner
        AddProp(props, Ns + "owner",
            new XElement(Ns + "href", is_principal ? principal_href : root_href),
            mode, requested_props);

        // current-user-privilege-set
        if (IsRequested("current-user-privilege-set", mode, requested_props))
            props.Add(new XElement(Ns + "current-user-privilege-set",
                new XElement(Ns + "privilege", new XElement(Ns + "all"))));

        // current-user-principal — Radicale: 根和 principal 都返回
        if (is_root || is_principal)
        {
            AddProp(props, Ns + "current-user-principal",
                new XElement(Ns + "href", principal_href), mode, requested_props);
        }

        // ----- principal 属性（Radicale 风格）-----
        if (is_principal)
        {
            AddProp(props, _cr + "addressbook-home-set",
                new XElement(Ns + "href", principal_href), mode, requested_props);

            AddProp(props, Ns + "principal-collection-set",
                new XElement(Ns + "href", root_href), mode, requested_props);
        }

        // ----- addressbook 属性 -----
        if (is_address_book)
        {
            // getctag — 基于目录内容
            AddProp(props, _cs + "getctag", ComputeContentHash(path_trimmed), mode, requested_props);

            // sync-token
            AddProp(props, Ns + "sync-token", ComputeSyncToken(path_trimmed), mode, requested_props);

            // addressbook-description
            AddProp(props, _cr + "addressbook-description", res.Name, mode, requested_props);

            // supported-address-data（vCard 3.0 + 4.0）
            if (IsRequested("supported-address-data", mode, requested_props))
                props.Add(new XElement(_cr + "supported-address-data",
                    new XElement(_cr + "address-data-type",
                        new XAttribute("content-type", "text/vcard"),
                        new XAttribute("version", "3.0")),
                    new XElement(_cr + "address-data-type",
                        new XAttribute("content-type", "text/vcard"),
                        new XAttribute("version", "4.0"))));

            // max-resource-size
            AddProp(props, _cr + "max-resource-size", "2147483647", mode, requested_props);

            // supported-report-set（Radicale 风格）
            if (IsRequested("supported-report-set", mode, requested_props))
                props.Add(new XElement(Ns + "supported-report-set",
                    SupportedReport(Ns + "sync-collection"),
                    SupportedReport(_cr + "addressbook-multiget"),
                    SupportedReport(_cr + "addressbook-query")));
        }

        // Dead properties
        var local_key = res.Path.Replace("/", "\\").TrimEnd('\\');
        if (DeadProperties.TryGetValue(local_key, out var dead))
            foreach (var kv in dead)
                if (IsRequested(kv.Key, mode, requested_props))
                    props.Add(new XElement(XNamespace.None + kv.Key, kv.Value));

        return props;
    }

    // ========================================================================
    // REPORT — 参照 Radicale app/report.py
    // ========================================================================

    protected override async Task HandleReport(HttpContext context, string base_dir)
    {
        var dir_path = GetLocalPath(base_dir, context.Request.Path);
        if (!Directory.Exists(dir_path))
        {
            Directory.CreateDirectory(dir_path);
        }

        var (report_type, report_doc) = await ParseReportBody(context);

        XDocument response = report_type switch
        {
            "sync-collection" => DoSyncCollection(report_doc, dir_path, base_dir),
            "addressbook-multiget" => DoAddressBookMultiGet(report_doc, dir_path, base_dir),
            "addressbook-query" => DoAddressBookQuery(report_doc, dir_path, base_dir),
            _ => DoSyncCollection(null, dir_path, base_dir), // 默认全量返回
        };

        context.Response.ContentType = "application/xml; charset=utf-8";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(response.ToString(SaveOptions.DisableFormatting));
    }

    /// <summary>sync-collection REPORT（RFC 6578）</summary>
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

        foreach (var file in Directory.GetFiles(dir_path, "*.vcf", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(file);
            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            multistatus.Add(BuildAddressDataResponse(rel_path, file, info));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
    }

    /// <summary>addressbook-multiget REPORT（RFC 6352 §8.2）</summary>
    private XDocument DoAddressBookMultiGet(XDocument? report_doc, string dir_path, string base_dir)
    {
        var multistatus = NewMultiStatus();
        var hrefs = report_doc?.Descendants(Ns + "href")
            .Select(x => x.Value.TrimEnd('/')).ToList() ?? [];

        foreach (var href in hrefs)
        {
            var file_path = GetLocalPath(base_dir, href);
            if (!File.Exists(file_path)) continue;
            var info = new FileInfo(file_path);
            multistatus.Add(BuildAddressDataResponse(href, file_path, info));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
    }

    /// <summary>addressbook-query REPORT（RFC 6352 §8.3）</summary>
    private XDocument DoAddressBookQuery(XDocument? report_doc, string dir_path, string base_dir)
    {
        var multistatus = NewMultiStatus();

        var prop_filters = ParsePropFilters(report_doc);

        foreach (var file in Directory.GetFiles(dir_path, "*.vcf", SearchOption.TopDirectoryOnly))
        {
            if (prop_filters.Count > 0 && !MatchVCardProps(file, prop_filters))
                continue;

            var info = new FileInfo(file);
            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            multistatus.Add(BuildAddressDataResponse(rel_path, file, info));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
    }

    // ========================================================================
    // XML 构建辅助
    // ========================================================================

    private XElement BuildAddressDataResponse(string href, string file_path, FileInfo info)
    {
        var etag = ComputeETag(info.LastWriteTimeUtc, info.Length);
        var props = new List<object>
        {
            new XElement(Ns + "getetag", etag),
            new XElement(Ns + "getcontenttype", DefaultContentType),
            new XElement(Ns + "getlastmodified", info.LastWriteTimeUtc.ToString("R")),
        };

        try
        {
            var content = File.ReadAllText(file_path);
            props.Add(new XElement(_cr + "address-data", new XCData(content)));
        }
        catch
        {
            //默认行为
        }

        return new XElement(Ns + "response",
            new XElement(Ns + "href", href),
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
            new XElement(_cr + "addressbook-description"),
            new XElement(_cr + "supported-address-data"),
            new XElement(_cr + "addressbook-home-set"),
            new XElement(_cr + "address-data"),
            new XElement(_cr + "max-resource-size"));
    }

    private XElement NewMultiStatus()
    {
        return new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CR", _cr.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));
    }

    private static XElement LockEntry(string scope, string type) =>
        new(Ns + "lockentry",
            new XElement(Ns + "lockscope", new XElement(Ns + scope)),
            new XElement(Ns + "locktype", new XElement(Ns + type)));

    private static XElement SupportedReport(XName name) =>
        new(Ns + "supported-report",
            new XElement(Ns + "report", new XElement(name)));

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
            if (string.IsNullOrWhiteSpace(xml)) return (null, null);
            var doc = XDocument.Parse(xml);
            return (doc.Root?.Name.LocalName, doc);
        }
        catch { return (null, null); }
    }

    private static List<(string name, string match)> ParsePropFilters(XDocument? doc)
    {
        var list = new List<(string, string)>();
        if (doc == null) return list;
        foreach (var pf in doc.Descendants(_cr + "prop-filter"))
        {
            var name = pf.Attribute("name")?.Value;
            var tm = pf.Descendants(_cr + "text-match").FirstOrDefault()?.Value ?? "";
            if (name != null) list.Add((name, tm));
        }
        return list;
    }

    // ========================================================================
    // vCard 匹配
    // ========================================================================

    private static bool MatchVCardProps(string vcf_path, List<(string name, string match)> filters)
    {
        try
        {
            using var reader = new StreamReader(vcf_path);
            var content = reader.ReadToEnd();
            foreach (var (name, match) in filters)
            {
                if (string.IsNullOrWhiteSpace(match)) continue;
                // 在 vCard 内容中搜索属性名:匹配值
                var idx = 0;
                while (idx < content.Length)
                {
                    var colon = content.IndexOf(':', idx);
                    if (colon < 0) break;
                    var line_end = content.IndexOf('\n', colon);
                    if (line_end < 0) line_end = content.Length;
                    var prop_part = content[idx..colon];
                    // 去除 folded line
                    var semi_idx = prop_part.IndexOf(';');
                    var prop_name = semi_idx >= 0 ? prop_part[(prop_part.LastIndexOf(';') + 1)..] : prop_part;
                    // 处理行首可能有空格
                    prop_name = prop_name.TrimStart();
                    var value = content[(colon + 1)..line_end].Trim();
                    if (prop_name.Equals(name, StringComparison.OrdinalIgnoreCase)
                        && value.Contains(match, StringComparison.OrdinalIgnoreCase))
                        return true;
                    idx = line_end + 1;
                }
            }
        }
        catch
        {
            //默认行为
        }
        return false;
    }

    // ========================================================================
    // Token / Hash 计算（Radicale 风格：内容驱动）
    // ========================================================================

    private static string ComputeSyncToken(string path_trimmed)
    {
        return "data:,sync-" + ComputeContentHash(path_trimmed);
    }

    private static string ComputeContentHash(string path_trimmed)
    {
        try
        {
            // pathTrimmed 是 URL 路径（如 /carddav/admin/contacts），转为本地路径
            var base_dir = Environment.GetEnvironmentVariable("DATA_DIR")
                          ?? Path.Combine(Directory.GetCurrentDirectory(), "data");
            var local_path = path_trimmed.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            var full_path = Path.Combine(base_dir, local_path);

            if (!Directory.Exists(full_path)) return "0000000000000000";

            var dir_info = new DirectoryInfo(full_path);
            var sb = new StringBuilder();
            sb.Append(full_path.ToLowerInvariant());
            sb.Append('|');
            sb.Append(dir_info.LastWriteTimeUtc.Ticks);

            foreach (var f in dir_info.GetFiles("*.vcf", SearchOption.TopDirectoryOnly)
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

    /// <summary>判断根目录是否包含用户子目录</summary>
    private static bool HasUserDirs(string local_path)
    {
        try
        {
            return Directory.Exists(local_path)
                && Directory.GetDirectories(local_path)
                    .Any(d => Directory.GetDirectories(d).Length > 0);
        }
        catch { return false; }
    }

    // ========================================================================
    // 属性过滤辅助
    // ========================================================================

    private static bool IsRequested(string name, string? mode, HashSet<string>? requested)
    {
        if (string.IsNullOrEmpty(mode) || mode == "allprop")
            return true;
        return requested?.Contains(name) == true;
    }

    private static void AddProp(List<object> list, XName name, object? value,
        string? mode, HashSet<string>? requested, bool allow_empty = false)
    {
        if (!IsRequested(name.LocalName, mode, requested)) return;
        if (value == null && !allow_empty) return;
        if (value is object[] arr)
            list.Add(new XElement(name, arr));
        else
            list.Add(value == null ? new XElement(name) : new XElement(name, value));
    }
}
