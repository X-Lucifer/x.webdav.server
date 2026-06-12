// -- Function：ISsoConfig.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/10 9:41

namespace X.WebDAV.Server.Models.Dtos;

/// <summary>
/// SsoConfig
/// </summary>
public interface ISsoConfig
{
    /// <summary>
    /// Issuer
    /// </summary>
    public string Issuer { get; set; }

    /// <summary>
    /// Audience
    /// </summary>
    public string Audience { get; set; }
    
    /// <summary>
    /// SigningKey
    /// </summary>
    public string SigningKey { get; set; }
}