// -- Function：MoveFileQo.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：移动/重命名文件请求
//  ---- Author：Lucifer
//  ------ Date：2025/06/12

namespace X.WebDAV.Server.Models.Dtos;

public class MoveFileQo
{
    public string Type { get; set; }
    public string SourcePath { get; set; }
    public string DestPath { get; set; }
}
