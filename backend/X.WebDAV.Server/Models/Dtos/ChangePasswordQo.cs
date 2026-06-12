// -- Function：ChangePasswordQo.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/10 10:01

namespace X.WebDAV.Server.Models.Dtos;

/// <summary>
/// 修改密码
/// </summary>
public class ChangePasswordQo
{
    /// <summary>
    /// 旧密码
    /// </summary>
    public string OldPassword { get; set; }
    
    /// <summary>
    /// 新密码
    /// </summary>
    public string NewPassword { get; set; }
}