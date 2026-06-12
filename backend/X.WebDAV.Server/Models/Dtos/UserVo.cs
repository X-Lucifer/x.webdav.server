// -- Function：UserVo.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：用户列表项
//  ---- Author：Lucifer
//  ------ Date：2025/06/12

namespace X.WebDAV.Server.Models.Dtos;

public class UserVo
{
    public string Id { get; set; }
    public string UserName { get; set; }
    public string CreateTime { get; set; }
}
