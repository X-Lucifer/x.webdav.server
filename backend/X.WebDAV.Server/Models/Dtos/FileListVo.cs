// -- Function：FileListVo.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：文件列表分页返回
//  ---- Author：Lucifer
//  ------ Date：2025/06/12

namespace X.WebDAV.Server.Models.Dtos;

public class FileListVo
{
    public List<FileEntryVo> Entries { get; set; }
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
}
