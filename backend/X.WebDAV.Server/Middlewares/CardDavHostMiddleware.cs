using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

#nullable enable

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// CardDAV 协议中间件
/// </summary>
public class CardDavHostMiddleware : DavMiddlewareBase
{
    private static readonly XNamespace _cr = "urn:ietf:params:xml:ns:carddav";
    private static readonly XNamespace _cs = "http://calendarserver.org/ns/";
    private const string SyncTokenPrefix = "data:,x-webdav-carddav-sync-";
    protected override string DavPath => "/carddav";
    protected override string LogLabel => "CardDAV";
    protected override string DefaultContentType => "text/vcard; charset=utf-8";
    protected override string DavExtensions => ", addressbook";

    public CardDavHostMiddleware(IWebHostEnvironment env, ILogger<CardDavHostMiddleware> logger) : base(env, logger)
    {
    }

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
            return (false, false, true); // ≥3 段目录 → addressbook
        }

        // 2 段目录：永远是 principal（Radicale: /{user}/ 仅是 principal，不是 addressbook）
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

        var request_href = DecodeHrefPath(context.Request.Path.Value ?? string.Empty).TrimEnd('/');
        var path = GetLocalPath(base_dir, request_href);
        var is_dir = Directory.Exists(path);
        var is_file = File.Exists(path);

        // Radicale 风格：目录不存在时自动创建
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
                                       new XAttribute(XNamespace.Xmlns + "CR", _cr.NamespaceName),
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
                var (is_root, is_principal, is_address_book) = Classify(path_trimmed, local_path);

                if (is_root && !HasUserDirs(local_path))
                {
                    is_principal = true;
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
        bool is_root,
        bool is_principal,
        bool is_address_book,
        string principal_href,
        string root_href,
        string mode,
        HashSet<string>? requested_props
    )
    {
        var props = new List<object>();
        var path_trimmed = res.Path.TrimEnd('/');

        // displayname
        var dn = is_principal ? "" : res.Name;
        AddProp(props, Ns + "displayname", dn, mode, requested_props);

        // resourcetype
        {
            var rt = new List<XElement>();
            if (res.IsCollection)
            {
                rt.Add(new XElement(Ns + "collection"));
            }

            if (is_principal)
            {
                rt.Add(new XElement(Ns + "principal"));
            }

            if (is_address_book || (res.IsCollection && !is_root && !is_principal))
            {
                rt.Add(new XElement(_cr + "addressbook"));
            }

            AddProp(props, Ns + "resourcetype", rt.ToArray(), mode, requested_props);
        }

        // getetag
        AddProp(props, Ns + "getetag", res.ETag, mode, requested_props);

        // getlastmodified
        AddProp(props, Ns + "getlastmodified", res.LastModified.ToString("R"), mode, requested_props);

        // getcontentlength（仅文件）
        if (!res.IsCollection)
        {
            AddProp(props, Ns + "getcontentlength", res.ContentLength.ToString(), mode, requested_props);
        }

        // getcontenttype（仅文件）— Radicale 使用 "text/vcard" 不含 charset
        if (!res.IsCollection)
        {
            AddProp(props, Ns + "getcontenttype", "text/vcard", mode, requested_props);
        }

        // creationdate
        AddProp(props, Ns + "creationdate", res.CreationDate.ToString("O"), mode, requested_props);

        // supportedlock — Radicale 始终返回 exclusive+shared write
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
                                                new XElement(Ns + "locktoken",
                                                             new XElement(Ns + "href", res.LockToken)))));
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
            {
                props.Add(new XElement(_cr + "supported-address-data",
                                       new XElement(_cr + "address-data-type",
                                                    new XAttribute("content-type", "text/vcard"),
                                                    new XAttribute("version", "3.0")),
                                       new XElement(_cr + "address-data-type",
                                                    new XAttribute("content-type", "text/vcard"),
                                                    new XAttribute("version", "4.0"))));
            }

            // max-resource-size
            AddProp(props, _cr + "max-resource-size", "2147483647", mode, requested_props);

            // supported-report-set（Radicale 风格）
            if (IsRequested("supported-report-set", mode, requested_props))
            {
                props.Add(new XElement(Ns + "supported-report-set",
                                       SupportedReport(Ns + "sync-collection"),
                                       SupportedReport(_cr + "addressbook-multiget"),
                                       SupportedReport(_cr + "addressbook-query")));
            }
        }

        // Dead properties
        var local_key = res.Path.Replace("/", "\\").TrimEnd('\\');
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
        var dir_path = GetLocalPath(base_dir, context.Request.Path);

        // 如果路径是文件，取父目录作为集合路径（REPORT 应对集合发送）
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
            "addressbook-multiget" => DoAddressBookMultiGet(report_doc, dir_path, base_dir),
            "addressbook-query" => DoAddressBookQuery(report_doc, dir_path, base_dir),
            _ => DoSyncCollection(null, dir_path, base_dir) // 默认全量返回
        };

        context.Response.ContentType = "application/xml; charset=utf-8";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(XmlToString(response));
    }

    protected override async Task HandlePut(HttpContext context, string base_dir, CancellationToken token = default)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);

        // 非 vCard 文件仍走默认 DAV PUT，不影响其它 CardDAV 附属文件。
        if (!VCardImportHelper.IsVCardFile(path))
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
        await VCardImportHelper.SaveAsync(path, content, token);

        context.Response.StatusCode = StatusCodes.Status201Created;
        await context.Response.CompleteAsync();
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
            var href = LocalPathToHref(base_dir, file);
            multistatus.Add(BuildAddressDataResponse(href, file, info));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
    }

    /// <summary>addressbook-multiget REPORT（RFC 6352 §8.2）</summary>
    private XDocument DoAddressBookMultiGet(XDocument? report_doc, string dir_path, string base_dir)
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
            {
                continue;
            }

            var info = new FileInfo(file);
            var href = LocalPathToHref(base_dir, file);
            multistatus.Add(BuildAddressDataResponse(href, file, info));
        }

        return new XDocument(new XDeclaration("1.0", "utf-8", null), multistatus);
    }

    private XElement BuildAddressDataResponse(string href, string file_path, FileInfo info)
    {
        var etag = ComputeETag(info.LastWriteTimeUtc, info.Length);
        var props = new List<object>
        {
            new XElement(Ns + "getetag", etag),
            new XElement(Ns + "getcontenttype", "text/vcard")
        };

        try
        {
            var content = File.ReadAllText(file_path);
            props.Add(new XElement(_cr + "address-data", content));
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

    private static List<(string name, string match)> ParsePropFilters(XDocument? doc)
    {
        var list = new List<(string, string)>();
        if (doc == null)
        {
            return list;
        }

        foreach (var pf in doc.Descendants(_cr + "prop-filter"))
        {
            var name = pf.Attribute("name")?.Value;
            var tm = pf.Descendants(_cr + "text-match").FirstOrDefault()?.Value ?? "";
            if (name != null)
            {
                list.Add((name, tm));
            }
        }

        return list;
    }

    private static bool MatchVCardProps(string vcf_path, List<(string name, string match)> filters)
    {
        try
        {
            using var reader = new StreamReader(vcf_path);
            var content = reader.ReadToEnd();
            foreach (var (name, match) in filters)
            {
                if (string.IsNullOrWhiteSpace(match))
                {
                    continue;
                }

                // 在 vCard 内容中搜索属性名:匹配值
                var idx = 0;
                while (idx < content.Length)
                {
                    var colon = content.IndexOf(':', idx);
                    if (colon < 0)
                    {
                        break;
                    }

                    var line_end = content.IndexOf('\n', colon);
                    if (line_end < 0)
                    {
                        line_end = content.Length;
                    }

                    var prop_part = content[idx..colon];
                    // 去除 folded line
                    var semi_idx = prop_part.IndexOf(';');
                    var prop_name = semi_idx >= 0 ? prop_part[..semi_idx] : prop_part;
                    // 处理行首可能有空格
                    prop_name = prop_name.TrimStart();
                    var value = content[(colon + 1)..line_end].Trim();
                    if (prop_name.Equals(name, StringComparison.OrdinalIgnoreCase)
                     && value.Contains(match, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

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
                && Directory.GetDirectories(local_path).Length > 0;
        }
        catch
        {
            return false;
        }
    }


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