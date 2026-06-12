// -- Function：LockInfo.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：WebDAV Lock 信息
//  ---- Author：Lucifer
//  ------ Date：2025/04/05 23:23

namespace X.WebDAV.Server.Models;

/// <summary>
/// WebDAV 锁信息
/// </summary>
public class LockInfo
{
    /// <summary>
    /// 锁令牌 (urn:uuid:xxx)
    /// </summary>
    public string Token { get; init; }

    /// <summary>
    /// 锁范围 (exclusive / shared)
    /// </summary>
    public string Scope { get; init; }

    /// <summary>
    /// 锁类型 (write)
    /// </summary>
    public string Type { get; init; }

    /// <summary>
    /// 锁持有者描述
    /// </summary>
    public string Owner { get; init; }

    /// <summary>
    /// 深度
    /// </summary>
    public int Depth { get; init; }

    /// <summary>
    /// 创建时间
    /// </summary>
    public DateTime CreatedAt { get; init; }

    /// <summary>
    /// 过期时间 (UTC null 表示永不过期)
    /// </summary>
    public DateTime? ExpiresAt { get; init; }

    /// <summary>
    /// 是否已过期
    /// </summary>
    public bool IsExpired => ExpiresAt.HasValue && DateTime.UtcNow > ExpiresAt.Value;
}
