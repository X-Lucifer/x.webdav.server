// -- Function：FileEntryVo.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：文件/目录项
//  ---- Author：Lucifer
//  ------ Date：2025/06/12

namespace X.WebDAV.Server.Models.Dtos;

public class FileEntryVo
{
    public string Name { get; set; }
    public bool IsDirectory { get; set; }
    public long Size { get; set; }
    public string LastModified { get; set; }
    public string ContentType { get; set; }
    public bool IsEmpty { get; set; }
}
