// -- Function：CreateUserQo.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：创建用户请求
//  ---- Author：Lucifer
//  ------ Date：2025/06/12

namespace X.WebDAV.Server.Models.Dtos;

public class CreateUserQo
{
    public string UserName { get; set; }
    public string Password { get; set; }
}
