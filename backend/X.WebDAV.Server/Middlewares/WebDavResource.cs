// -- Function：WebDavResource.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/05 21:02

namespace X.WebDAV.Server.Middlewares;

/// <summary>
/// WebDavResource
/// </summary>
[Serializable]
public class WebDavResource
{
    /// <summary>
    /// 名称
    /// </summary>
    public string Name { get; set; }
    
    /// <summary>
    /// 路径
    /// </summary>
    public string Path { get; set; }
    
    /// <summary>
    /// 是否为目录
    /// </summary>
    public bool IsCollection { get; set; }
    
    /// <summary>
    /// 文件大小
    /// </summary>
    public long ContentLength { get; set; }
    
    /// <summary>
    /// 最后修改时间
    /// </summary>
    public DateTime LastModified { get; set; }

    /// <summary>
    /// ETag (RFC 4918 §15.6)
    /// </summary>
    public string ETag { get; set; }

    /// <summary>
    /// Content-Type (RFC 4918 §15.5)，仅文件
    /// </summary>
    public string ContentType { get; set; }

    /// <summary>
    /// 创建时间
    /// </summary>
    public DateTime CreationDate { get; set; }

    /// <summary>
    /// 锁令牌 (用于 PROPFIND lockdiscovery)
    /// </summary>
    public string LockToken { get; set; }

    /// <summary>
    /// 锁持有者 (用于 PROPFIND lockdiscovery)
    /// </summary>
    public string LockOwner { get; set; }
}