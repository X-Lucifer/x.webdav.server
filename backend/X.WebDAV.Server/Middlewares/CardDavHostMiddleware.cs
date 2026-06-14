using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// CardDAV 协议中间件
/// </summary>
public class CardDavHostMiddleware : DavMiddlewareBase
{
    private static readonly XNamespace _cns = "urn:ietf:params:xml:ns:carddav";
    private static readonly XNamespace _cs = "http://calendarserver.org/ns/";

    protected override string DavPath => "/carddav";
    protected override string LogLabel => "CardDAV";
    protected override string DefaultContentType => "text/vcard; charset=utf-8";
    protected override string DavExtensions => ", addressbook, extended-mkcol";
    protected override bool SupportsDirectoryListing => true;

    public CardDavHostMiddleware(IWebHostEnvironment env, ILogger<CardDavHostMiddleware> logger) : base(env, logger)
    {
    }

    /// <summary>
    /// 解析请求路径
    /// </summary>
    private static (bool isRoot, bool isPrincipal, bool isAddressBook,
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
                var has_vcf_files = Directory.GetFiles(local_path, "*.vcf", SearchOption.TopDirectoryOnly).Length > 0;
                if (has_sub_dirs)
                    return (false, true, false, parts[1], null, parts[1]);
                if (has_vcf_files)
                    return (false, false, true, null, parts[1], parts[1]);
            }
            return (false, true, false, parts[1], null, parts[1]);
        }

        return (false, false, true, parts[1], string.Join("/", parts.Skip(2)), parts[^1]);
    }

    /// <summary>
    /// 判断某个本地目录是否为地址簿（包含 .vcf 文件或可包含 .vcf 的目录）
    /// 简化策略：不是 principal 目录的集合目录就是地址簿
    /// </summary>
    private static bool IsAddressBookDirectory(string local_path)
    {
        return Directory.Exists(local_path);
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
            new XAttribute(XNamespace.Xmlns + "CR", _cns.NamespaceName),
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
                        new XElement(_cns + "addressbook-description"),
                        new XElement(_cns + "supported-address-data"),
                        new XElement(_cns + "addressbook-home-set"),
                        new XElement(_cns + "address-data"),
                        new XElement(_cns + "max-resource-size")
                    ),
                    new XElement(Ns + "status", "HTTP/1.1 200 OK")));
            }
            else
            {
                var prop_elements = new List<object>();

                var path_trimmed = resource.Path.TrimEnd('/');
                var local_res_path = GetLocalPath(base_dir, path_trimmed);
                var (is_root, is_principal, is_address_book, _, _, _) = ClassifyResource(path_trimmed, local_res_path);

                // displayname: 根为 ""
                var display_name = is_root ? "" : resource.Name;
                AddProp(prop_elements, Ns + "displayname", display_name, requested_props, mode);

                // resourcetype
                {
                    var rt_children = new List<XElement> { new(Ns + "collection") };
                    if (is_principal) rt_children.Add(new(Ns + "principal"));
                    if (is_address_book || (!is_root && !is_principal && resource.IsCollection))
                        rt_children.Add(new(_cns + "addressbook"));
                    AddProp(prop_elements, Ns + "resourcetype",
                        rt_children.ToArray(), requested_props, mode);
                }

                AddProp(prop_elements, Ns + "getlastmodified",
                    resource.LastModified.ToString("R"), requested_props, mode);

                if (!resource.IsCollection)
                    AddProp(prop_elements, Ns + "getcontentlength",
                        resource.ContentLength.ToString(), requested_props, mode);

                AddProp(prop_elements, Ns + "getetag", resource.ETag, requested_props, mode);

                if (!resource.IsCollection)
                    AddProp(prop_elements, Ns + "getcontenttype",
                        resource.ContentType ?? "text/vcard; charset=utf-8", requested_props, mode);

                AddProp(prop_elements, Ns + "creationdate",
                    resource.CreationDate.ToString("O"), requested_props, mode);

                // supportedlock
                AddProp(prop_elements, Ns + "supportedlock", new object[]
                {
                    BuildLockEntry("exclusive", "write"),
                    BuildLockEntry("shared", "write")
                }, requested_props, mode, true);

                // lockdiscovery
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

                // owner
                AddProp(prop_elements, Ns + "owner",
                    new XElement(Ns + "href", user_principal_path + "/"), requested_props, mode);

                // current-user-privilege-set
                AddProp(prop_elements, Ns + "current-user-privilege-set", new object[]
                {
                    new XElement(Ns + "privilege", new XElement(Ns + "all")),
                    new XElement(Ns + "privilege", new XElement(Ns + "read")),
                    new XElement(Ns + "privilege", new XElement(Ns + "write")),
                    new XElement(Ns + "privilege", new XElement(Ns + "write-content")),
                    new XElement(Ns + "privilege", new XElement(Ns + "write-properties"))
                }, requested_props, mode, true);

                // principal 专用属性
                if (is_principal)
                {
                    AddProp(prop_elements, Ns + "current-user-principal",
                        new XElement(Ns + "href", user_principal_path + "/"),
                        requested_props, mode);

                    AddProp(prop_elements, _cns + "addressbook-home-set",
                        new XElement(Ns + "href", user_principal_path + "/"),
                        requested_props, mode);

                    AddProp(prop_elements, Ns + "principal-collection-set",
                        new XElement(Ns + "href", DavPath + "/"),
                        requested_props, mode);
                }

                // addressbook 专用属性
                if (is_address_book || (!is_root && !is_principal && resource.IsCollection))
                {
                    AddProp(prop_elements, _cns + "addressbook-description",
                        resource.Name, requested_props, mode);

                    AddProp(prop_elements, _cns + "supported-address-data",
                        new XElement(_cns + "address-data-type",
                            new XAttribute("content-type", "text/vcard"),
                            new XAttribute("version", "4.0")),
                        requested_props, mode);

                    AddProp(prop_elements, _cns + "max-resource-size",
                        ((long)int.MaxValue).ToString(), requested_props, mode);

                    // getctag: 基于目录内容计算的 tag（Radicale 风格）
                    var ctag = ComputeCTag(local_res_path);
                    AddProp(prop_elements, _cs + "getctag", ctag, requested_props, mode);

                    // sync-token: 动态 token，内容变化时更新
                    var sync_token = ComputeSyncToken(local_res_path);
                    AddProp(prop_elements, Ns + "sync-token", sync_token, requested_props, mode);

                    // supported-report-set
                    AddProp(prop_elements, Ns + "supported-report-set", new object[]
                    {
                        BuildSupportedReport(Ns, "sync-collection"),
                        BuildSupportedReport(_cns, "addressbook-multiget"),
                        BuildSupportedReport(_cns, "addressbook-query")
                    }, requested_props, mode, true);
                }

                // dead properties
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
            "addressbook-multiget" => HandleAddressBookMultiGet(report_doc, path, base_dir),
            "addressbook-query" => HandleAddressBookQuery(report_doc, path, base_dir),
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
    /// sync-collection REPORT — 返回集合中所有 .vcf 文件。
    /// 支持增量同步：如果客户端 token 等于当前 token，返回空。
    /// </summary>
    private XDocument HandleSyncCollection(XDocument report_doc, string dir_path, string base_dir)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CR", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));

        var current_token = ComputeSyncToken(dir_path);

        // 读取客户端 token
        var client_token = report_doc?.Root?.Element(Ns + "sync-token")?.Value ?? "";
        if (!string.IsNullOrEmpty(client_token) &&
            string.Equals(client_token.Trim(), current_token, StringComparison.Ordinal))
        {
            // 无变化：仅返回 sync-token
            root.Add(new XElement(Ns + "sync-token", current_token));
            return new XDocument(root);
        }

        // 增量同步（简化：总是全量返回）
        root.Add(new XElement(Ns + "sync-token", current_token));

        foreach (var file in Directory.GetFiles(dir_path, "*.vcf", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(file);
            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            var resource = MakeResource(rel_path, info.Name, false, info.LastWriteTime, info.Length, file);
            root.Add(BuildAddressDataResponse(resource, file));
        }

        return new XDocument(root);
    }

    /// <summary>
    /// addressbook-multiget REPORT — 按 href 列表批量获取联系人数据
    /// </summary>
    private XDocument HandleAddressBookMultiGet(XDocument report_doc, string dir_path, string base_dir)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CR", _cns.NamespaceName),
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
            root.Add(BuildAddressDataResponse(resource, file_path));
        }

        return new XDocument(root);
    }

    /// <summary>
    /// addressbook-query REPORT — 支持 prop-filter 过滤
    /// </summary>
    private XDocument HandleAddressBookQuery(XDocument report_doc, string dir_path, string base_dir)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CR", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));

        // 解析 prop-filter
        var prop_filters = new List<(string name, string match)>();
        if (report_doc != null)
        {
            foreach (var pf in report_doc.Descendants(_cns + "prop-filter"))
            {
                var name = pf.Attribute("name")?.Value;
                var text_match = pf.Descendants(_cns + "text-match").FirstOrDefault()?.Value ?? "";
                if (name != null)
                    prop_filters.Add((name, text_match));
            }
        }

        // 只搜索当前目录（TopDirectoryOnly）
        foreach (var file in Directory.GetFiles(dir_path, "*.vcf", SearchOption.TopDirectoryOnly))
        {
            if (prop_filters.Count > 0 && !MatchesVCardFilters(file, prop_filters))
                continue;

            var info = new FileInfo(file);
            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            var resource = MakeResource(rel_path, info.Name, false, info.LastWriteTime, info.Length, file);
            root.Add(BuildAddressDataResponse(resource, file));
        }

        return new XDocument(root);
    }

    /// <summary>
    /// 默认 REPORT — 返回当前目录所有 .vcf（TopDirectoryOnly）
    /// </summary>
    private XDocument HandleDefaultReport(string dir_path, string base_dir)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CR", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));

        foreach (var file in Directory.GetFiles(dir_path, "*.vcf", SearchOption.TopDirectoryOnly))
        {
            var info = new FileInfo(file);
            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            var resource = MakeResource(rel_path, info.Name, false, info.LastWriteTime, info.Length, file);
            root.Add(BuildAddressDataResponse(resource, file));
        }

        return new XDocument(root);
    }

    /// <summary>
    /// 构建单个 address-data 响应（包含 getetag + getcontenttype + getlastmodified + address-data CDATA）
    /// </summary>
    private XElement BuildAddressDataResponse(WebDavResource resource, string file_path)
    {
        var prop_elements = new List<object>
        {
            new XElement(Ns + "getetag", resource.ETag),
            new XElement(Ns + "getcontenttype", "text/vcard; charset=utf-8"),
            new XElement(Ns + "getlastmodified", resource.LastModified.ToString("R"))
        };

        if (File.Exists(file_path))
        {
            try
            {
                var addr_data = File.ReadAllText(file_path);
                prop_elements.Add(new XElement(_cns + "address-data", new XCData(addr_data)));
            }
            catch
            {
                // 读取失败时跳过 address-data
            }
        }

        return new XElement(Ns + "response",
            new XElement(Ns + "href", resource.Path),
            new XElement(Ns + "propstat",
                new XElement(Ns + "prop", prop_elements.ToArray()),
                new XElement(Ns + "status", "HTTP/1.1 200 OK")));
    }

    private static bool MatchesVCardFilters(string vcf_path, List<(string name, string match)> prop_filters)
    {
        try
        {
            using var reader = new StreamReader(vcf_path);
            while (reader.ReadLine() is { } line)
            {
                var colon_idx = line.IndexOf(':');
                if (colon_idx < 0) continue;

                var prop_part = line.AsSpan(0, colon_idx);
                var semi_idx = prop_part.IndexOf(';');
                var prop_name = semi_idx >= 0 ? prop_part[..semi_idx] : prop_part;
                var value_span = line.AsSpan(colon_idx + 1);

                foreach (var (filter_name, match_val) in prop_filters)
                {
                    if (string.IsNullOrWhiteSpace(match_val)) continue;
                    if (!prop_name.Equals(filter_name, StringComparison.OrdinalIgnoreCase)) continue;
                    if (value_span.IndexOf(match_val, StringComparison.OrdinalIgnoreCase) >= 0)
                        return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 计算 sync-token：基于目录路径 + 最后修改时间的 SHA256（前 16 位 hex）
    /// 内容变化时 token 变化，客户端可据此检测增量更新。
    /// </summary>
    private static string ComputeSyncToken(string dir_path)
    {
        try
        {
            var dir_info = new DirectoryInfo(dir_path);
            var files = dir_info.GetFiles("*.vcf", SearchOption.TopDirectoryOnly);
            // 组合：路径 + 最后写入时间 + 所有文件名 + 文件修改时间戳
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

    /// <summary>
    /// 计算 getctag（Radicale 风格的 collection tag），内容感知
    /// </summary>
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
            new XAttribute(XNamespace.Xmlns + "CR", _cns.NamespaceName),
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
