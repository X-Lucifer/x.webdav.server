// -- Function：BatchDeleteQo.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：批量删除请求
//  ---- Author：Lucifer

namespace X.WebDAV.Server.Models.Dtos;

public class BatchDeleteQo
{
    public string Type { get; set; }
    public List<string> Paths { get; set; } = [];
}
