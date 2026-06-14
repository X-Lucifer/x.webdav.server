using System.Collections.Concurrent;
using System.Xml.Linq;

namespace X.WebDAV.Server.Middlewares;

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

    #region PROPFIND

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
                foreach (var entry in Directory.EnumerateFileSystemEntries(path))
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
        else
        {
            var file_info = new FileInfo(path);
            resources.Add(MakeResource(context.Request.Path, file_info.Name, false, file_info.LastWriteTime,
                file_info.Length, path));
        }

        var response = SerializePropFind(resources, mode, requested_props, DeadProperties);
        context.Response.ContentType = "application/xml";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(response.ToString(), token);
        await context.Response.CompleteAsync();
    }

    private XDocument SerializePropFind(
        IEnumerable<WebDavResource> resources,
        string mode, HashSet<string> requested_props,
        ConcurrentDictionary<string, Dictionary<string, string>> dead_properties)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CR", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));
        foreach (var resource in resources)
        {
            var response = new XElement(Ns + "response",
                new XElement(Ns + "href", resource.Path.Replace("\\", "/")));

            if (string.Equals(mode, "propname", StringComparison.OrdinalIgnoreCase))
            {
                var prop_name_elements = new XElement(Ns + "prop",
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
                    new XElement(_cns + "address-data")
                );
                response.Add(new XElement(Ns + "propstat", prop_name_elements,
                    new XElement(Ns + "status", "HTTP/1.1 200 OK")));
            }
            else
            {
                var prop_elements = new List<object>();

                var path_trimmed = resource.Path.TrimEnd('/');
                var is_root = resource.IsCollection &&
                              string.Equals(path_trimmed, DavPath, StringComparison.OrdinalIgnoreCase);
                var is_addressbook = resource.IsCollection && !is_root &&
                    path_trimmed.StartsWith(DavPath + "/", StringComparison.OrdinalIgnoreCase) &&
                    !path_trimmed[(DavPath.Length + 1)..].Contains('/');
                var display_name = is_root ? "" : resource.Name;

                AddPropIfRequested(prop_elements, Ns + "displayname", display_name, requested_props, mode);
                if (resource.IsCollection)
                {
                    var res_type_children = new List<XElement> { new(Ns + "collection") };
                    if (is_root) res_type_children.Add(new(Ns + "principal"));
                    if (is_addressbook) res_type_children.Add(new(_cns + "addressbook"));
                    AddPropIfRequested(prop_elements, Ns + "resourcetype",
                        res_type_children.ToArray(), requested_props, mode);
                }
                else
                    AddPropIfRequested(prop_elements, Ns + "resourcetype", null, requested_props, mode, true);
                AddPropIfRequested(prop_elements, Ns + "getlastmodified", resource.LastModified.ToString("R"),
                    requested_props, mode);
                if (!resource.IsCollection)
                    AddPropIfRequested(prop_elements, Ns + "getcontentlength", resource.ContentLength.ToString(),
                        requested_props, mode);
                AddPropIfRequested(prop_elements, Ns + "getetag", resource.ETag, requested_props, mode);
                if (!resource.IsCollection)
                    AddPropIfRequested(prop_elements, Ns + "getcontenttype",
                        resource.ContentType ?? "text/vcard; charset=utf-8", requested_props, mode);
                AddPropIfRequested(prop_elements, Ns + "creationdate", resource.CreationDate.ToString("O"),
                    requested_props, mode);

                AddPropIfRequested(prop_elements, Ns + "supportedlock", new object[]
                {
                    new XElement(Ns + "lockentry",
                        new XElement(Ns + "lockscope", new XElement(Ns + "exclusive")),
                        new XElement(Ns + "locktype", new XElement(Ns + "write"))),
                    new XElement(Ns + "lockentry",
                        new XElement(Ns + "lockscope", new XElement(Ns + "shared")),
                        new XElement(Ns + "locktype", new XElement(Ns + "write")))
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
                            new XElement(Ns + "locktoken", new XElement(Ns + "href", resource.LockToken)))));

                AddPropIfRequested(prop_elements, Ns + "owner",
                    new XElement(Ns + "href", DavPath + "/"), requested_props, mode);

                if (resource.IsCollection && is_root)
                {
                    AddPropIfRequested(prop_elements, Ns + "current-user-principal",
                        new XElement(Ns + "href", DavPath + "/"), requested_props, mode);
                    AddPropIfRequested(prop_elements, _cns + "addressbook-home-set",
                        new XElement(Ns + "href", DavPath + "/"), requested_props, mode);
                    AddPropIfRequested(prop_elements, Ns + "principal-collection-set",
                        new XElement(Ns + "href", DavPath + "/"), requested_props, mode);
                }

                if (is_addressbook)
                {
                    AddPropIfRequested(prop_elements, _cns + "addressbook-description",
                        resource.Name, requested_props, mode);
                    AddPropIfRequested(prop_elements, _cns + "supported-address-data",
                        new XElement(_cns + "address-data-type", new XAttribute("content-type", "text/vcard"),
                            new XAttribute("version", "4.0")),
                        requested_props, mode);
                    AddPropIfRequested(prop_elements, _cs + "getctag", resource.ETag, requested_props, mode);
                    AddPropIfRequested(prop_elements, Ns + "sync-token",
                        "data:,sync-" + Convert.ToHexStringLower(
                            System.Security.Cryptography.SHA256.HashData(
                                System.Text.Encoding.UTF8.GetBytes(resource.Path)))[..16],
                        requested_props, mode);
                    AddPropIfRequested(prop_elements, Ns + "supported-report-set",
                        new object[]
                        {
                            BuildSupportedReport(Ns, "sync-collection"),
                            BuildSupportedReport(_cns, "addressbook-multiget"),
                            BuildSupportedReport(_cns, "addressbook-query")
                        }, requested_props, mode, true);
                }

                AddPropIfRequested(prop_elements, Ns + "current-user-privilege-set",
                    new object[]
                    {
                        new XElement(Ns + "privilege", new XElement(Ns + "all")),
                        new XElement(Ns + "privilege", new XElement(Ns + "read")),
                        new XElement(Ns + "privilege", new XElement(Ns + "write")),
                        new XElement(Ns + "privilege", new XElement(Ns + "write-content")),
                        new XElement(Ns + "privilege", new XElement(Ns + "write-properties"))
                    }, requested_props, mode, true);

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

    private static bool IsPropRequested(string prop_name, HashSet<string> requested_props, string mode)
    {
        if (string.IsNullOrEmpty(mode) || string.Equals(mode, "allprop", StringComparison.OrdinalIgnoreCase))
            return true;
        if (requested_props != null) return requested_props.Contains(prop_name);
        return false;
    }

    private static XElement BuildSupportedReport(XNamespace ns, string reportName)
    {
        return new XElement(Ns + "supported-report",
            new XElement(Ns + "report",
                new XElement(ns + reportName)));
    }

    private static void AddPropIfRequested(List<object> list, XName name, object value, HashSet<string> requested_props,
        string mode, bool allow_empty = false)
    {
        if (!IsPropRequested(name.LocalName, requested_props, mode)) return;
        if (value == null && !allow_empty) return;
        if (value is object[] children)
            list.Add(new XElement(name, children));
        else
            list.Add(value == null ? new XElement(name) : new XElement(name, value));
    }

    #endregion

    #region REPORT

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

        XDocument response;
        switch (report_type)
        {
                case "addressbook-multiget":
                    response = HandleAddressBookMultiGet(report_doc, path, base_dir);
                    break;
                case "addressbook-query":
                case "sync-collection":
                    response = HandleAddressBookQuery(report_doc, path, base_dir);
                    break;
                case "expand-property":
                case "principal-search-property-set":
                case "principal-property-search":
                    response = new XDocument(new XElement(Ns + "multistatus",
                        new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
                        new XAttribute(XNamespace.Xmlns + "CR", _cns.NamespaceName),
                        new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName)));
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
            if (File.Exists(file_path))
            {
                var info = new FileInfo(file_path);
                var resource = MakeResource(href, info.Name, false, info.LastWriteTime, info.Length, file_path);
                root.Add(BuildAddressDataResponse(resource, file_path));
            }
        }

        return new XDocument(root);
    }

    private XDocument HandleAddressBookQuery(XDocument report_doc, string dir_path, string base_dir)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CR", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));

        var client_token = report_doc?.Root?.Element(Ns + "sync-token")?.Value ?? "";
        var current_token = "data:,sync-" + Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(dir_path)))[..16];
        if (!string.IsNullOrEmpty(client_token) &&
            string.Equals(client_token.Trim(), current_token, StringComparison.Ordinal))
        {
            root.Add(new XElement(Ns + "sync-token", current_token));
            return new XDocument(root);
        }

        var prop_filters = new List<(string name, string match)>();
        if (report_doc != null)
            foreach (var prop_filter in report_doc.Descendants(_cns + "prop-filter"))
            {
                var prop_name = prop_filter.Attribute("name")?.Value;
                var text_match = prop_filter.Descendants(_cns + "text-match").FirstOrDefault();
                if (prop_name == null)
                    continue;

                var match_value = text_match?.Value ?? "";
                prop_filters.Add((prop_name, match_value));
            }

        foreach (var file in Directory.GetFiles(dir_path, "*.vcf", SearchOption.AllDirectories))
        {
            var info = new FileInfo(file);
            if (prop_filters.Count > 0 && !MatchesVCardFilters(file, prop_filters))
                continue;

            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            var resource = MakeResource(rel_path, info.Name, false, info.LastWriteTime, info.Length, file);
            root.Add(BuildAddressDataResponse(resource, file));
        }

        return new XDocument(root);
    }

    private XDocument HandleDefaultReport(string dir_path, string base_dir)
    {
        var root = new XElement(Ns + "multistatus",
            new XAttribute(XNamespace.Xmlns + "D", Ns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CR", _cns.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "CS", _cs.NamespaceName));
        foreach (var file in Directory.GetFiles(dir_path, "*.vcf"))
        {
            var info = new FileInfo(file);
            var rel_path = file.Replace(base_dir, "").Replace("\\", "/");
            var resource = MakeResource(rel_path, info.Name, false, info.LastWriteTime, info.Length, file);
            root.Add(BuildAddressDataResponse(resource, file));
        }

        return new XDocument(root);
    }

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
                // 文件读取失败（编码问题等），跳过
            }
        }

        return new XElement(Ns + "response",
            new XElement(Ns + "href", resource.Path),
            new XElement(Ns + "propstat",
                new XElement(Ns + "prop", prop_elements.ToArray()),
                new XElement(Ns + "status", "HTTP/1.1 200 OK")));
    }

    #endregion

    #region vCard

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

    #endregion
}