// -- Function：FileContentVo.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：文件内容返回
//  ---- Author：Lucifer
//  ------ Date：2025/06/12

namespace X.WebDAV.Server.Models.Dtos;

public class FileContentVo
{
    public string Content { get; set; }
    public string ContentType { get; set; }
    public string Name { get; set; }
}
