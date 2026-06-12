// -- Function：LoginQo.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/10 9:56

namespace X.WebDAV.Server.Models.Dtos;

/// <summary>
/// 登录
/// </summary>
public class LoginQo
{
    /// <summary>
    /// 账号
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// 密码
    /// </summary>
    public string Password { get; set; }
}