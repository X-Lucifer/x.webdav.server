// -- Function：SsoConfig.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/10 9:42

namespace X.WebDAV.Server.Models.Dtos;

/// <inheritdoc />
public class SsoConfig: ISsoConfig
{
    /// <inheritdoc />
    public string Issuer { get; set; }

    /// <inheritdoc />
    public string Audience { get; set; }

    /// <inheritdoc />
    public string SigningKey { get; set; }
}