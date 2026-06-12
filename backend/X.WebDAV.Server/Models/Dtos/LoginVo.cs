// -- Function：LoginVo.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/10 9:56

namespace X.WebDAV.Server.Models.Dtos;

/// <summary>
/// 登录
/// </summary>
public class LoginVo
{
    /// <summary>
    /// 用户id
    /// </summary>
    public Guid UserId { get; set; }
    
    /// <summary>
    /// Token
    /// </summary>
    public string Token { get; set; }
}