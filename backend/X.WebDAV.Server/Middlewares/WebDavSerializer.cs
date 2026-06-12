// -- Function：WebDavSerializer.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：RFC 4918 §14 兼容的 PROPFIND 响应序列化器
//  ---- Author：Lucifer
//  ------ Date：2025/04/05 21:04

using System.Collections.Concurrent;
using System.Xml.Linq;

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// WebDAV资源序列化器（RFC 4918 兼容）
/// </summary>
public static class WebDavSerializer
{
    private static readonly XNamespace _ns = "DAV:";

    /// <summary>
    /// 所有服务端支持的 live property 名称
    /// </summary>
    private static readonly HashSet<string> _all_prop_names = new(StringComparer.OrdinalIgnoreCase)
    {
        "displayname", "resourcetype", "getlastmodified", "getcontentlength",
        "getetag", "getcontenttype", "supportedlock", "lockdiscovery",
        "creationdate"
    };

    /// <summary>
    /// 序列化 PROPFIND 响应
    /// </summary>
    /// <param name="resources">资源列表</param>
    /// <param name="mode">propname / allprop / null=allprop</param>
    /// <param name="requested_props">当 mode=prop 时，客户端请求的属性名集合</param>
    /// <param name="dead_properties">自定义属性存储（用于 PROPPATCH set 持久化的属性）</param>
    public static XDocument SerializeToXml(
        IEnumerable<WebDavResource> resources,
        string mode = null,
        HashSet<string> requested_props = null,
        ConcurrentDictionary<string, Dictionary<string, string>> dead_properties = null)
    {
        var root = new XElement(_ns + "multistatus");
        foreach (var resource in resources)
        {
            var response = new XElement(_ns + "response",
                new XElement(_ns + "href", resource.Path.Replace("\\", "/"))
            );

            if (string.Equals(mode, "propname", StringComparison.OrdinalIgnoreCase))
            {
                // RFC 4918 §9.1: propname 只返回属性名，不返回值
                var prop_name_elements = new XElement(_ns + "prop");
                foreach (var name in _all_prop_names)
                {
                    prop_name_elements.Add(new XElement(_ns + name));
                }
                // 也加上 dead properties 的名字
                if (dead_properties != null)
                {
                    var local_path = MakeLockKey(resource.Path);
                    if (dead_properties.TryGetValue(local_path, out var dead))
                    {
                        foreach (var kv in dead)
                        {
                            prop_name_elements.Add(new XElement(XNamespace.None + kv.Key));
                        }
                    }
                }
                response.Add(new XElement(_ns + "propstat",
                    prop_name_elements,
                    new XElement(_ns + "status", "HTTP/1.1 200 OK")
                ));
            }
            else
            {
                // allprop 或 named-prop 模式
                var prop_elements = new List<XElement>();

                AddPropIfRequested(prop_elements, "displayname", resource.Name, requested_props, mode);
                AddPropIfRequested(prop_elements, "resourcetype",
                    resource.IsCollection ? new XElement(_ns + "collection") : null,
                    requested_props, mode, true);

                AddPropIfRequested(prop_elements, "getlastmodified",
                    resource.LastModified.ToString("R"), requested_props, mode);

                if (resource.IsCollection)
                {
                    AddPropIfRequested(prop_elements, "getcontentlength", null, requested_props, mode, true);
                }
                else
                {
                    AddPropIfRequested(prop_elements, "getcontentlength",
                        resource.ContentLength.ToString(), requested_props, mode);
                }

                // getetag: RFC 4918 §15.6
                AddPropIfRequested(prop_elements, "getetag", resource.ETag, requested_props, mode);

                // getcontenttype: RFC 4918 §15.5
                if (!resource.IsCollection)
                {
                    AddPropIfRequested(prop_elements, "getcontenttype",
                        resource.ContentType ?? "application/octet-stream", requested_props, mode);
                }

                // creationdate
                AddPropIfRequested(prop_elements, "creationdate",
                    resource.CreationDate.ToString("O"), requested_props, mode);

                // supportedlock: RFC 4918 §15.4（class 2 必须）
                AddPropIfRequested(prop_elements, "supportedlock",
                    new object[]
                    {
                        new XElement(_ns + "lockentry",
                            new XElement(_ns + "lockscope", new XElement(_ns + "exclusive")),
                            new XElement(_ns + "locktype", new XElement(_ns + "write"))
                        ),
                        new XElement(_ns + "lockentry",
                            new XElement(_ns + "lockscope", new XElement(_ns + "shared")),
                            new XElement(_ns + "locktype", new XElement(_ns + "write"))
                        )
                    },
                    requested_props, mode, true);

                // lockdiscovery: RFC 4918 §15.3（有活跃锁时才包含内容）
                if (!string.IsNullOrEmpty(resource.LockToken)
                    && IsPropRequested("lockdiscovery", requested_props, mode))
                {
                    prop_elements.Add(
                        new XElement(_ns + "lockdiscovery",
                            new XElement(_ns + "activelock",
                                new XElement(_ns + "lockscope", new XElement(_ns + "exclusive")),
                                new XElement(_ns + "locktype", new XElement(_ns + "write")),
                                new XElement(_ns + "depth", "0"),
                                new XElement(_ns + "owner", resource.LockOwner ?? ""),
                                new XElement(_ns + "timeout", "Second-3600"),
                                new XElement(_ns + "locktoken",
                                    new XElement(_ns + "href", resource.LockToken)
                                )
                            )
                        )
                    );
                }

                // dead properties（PROPPATCH set 持久化的自定义属性）
                if (dead_properties != null)
                {
                    var local_path = MakeLockKey(resource.Path);
                    if (dead_properties.TryGetValue(local_path, out var dead))
                    {
                        foreach (var kv in dead)
                        {
                            var prop_name = XNamespace.None + kv.Key;
                            if (IsPropRequested(kv.Key, requested_props, mode))
                            {
                                // dead property 不在 _allPropNames 中，
                                // 所以用 none namespace
                                prop_elements.Add(new XElement(prop_name, kv.Value));
                            }
                        }
                    }
                }

                response.Add(new XElement(_ns + "propstat",
                    new XElement(_ns + "prop", [.. prop_elements]),
                    new XElement(_ns + "status", "HTTP/1.1 200 OK")
                ));
            }

            root.Add(response);
        }

        return new XDocument(root);
    }

    /// <summary>
    /// 根据过滤条件判断是否应包含某属性
    /// </summary>
    private static bool IsPropRequested(string prop_name, HashSet<string> requested_props, string mode)
    {
        if (string.IsNullOrEmpty(mode) || string.Equals(mode, "allprop", StringComparison.OrdinalIgnoreCase))
            return true;
        return requested_props != null && requested_props.Contains(prop_name);
    }

    /// <summary>
    /// 条件添加属性元素
    /// </summary>
    private static void AddPropIfRequested(List<XElement> list, string name, object value,
        HashSet<string> requested_props, string mode, bool allow_empty = false)
    {
        if (!IsPropRequested(name, requested_props, mode))
            return;

        switch (value)
        {
            case null when !allow_empty:
                return;
            case object[] children:
                list.Add(new XElement(_ns + name, children));
                break;
            default:
                list.Add(value == null
                             ? new XElement(_ns + name)
                             : new XElement(_ns + name, value));
                break;
        }
    }

    /// <summary>
    /// 生成锁存储用的 key（与 GetLocalPath 对齐，简化为用路径本身）
    /// </summary>
    private static string MakeLockKey(string path)
    {
        return path.Replace("/", "\\").TrimEnd('\\');
    }
}
