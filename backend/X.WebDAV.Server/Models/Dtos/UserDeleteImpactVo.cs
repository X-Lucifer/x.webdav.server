namespace X.WebDAV.Server.Models.Dtos;

public class UserDeleteImpactVo
{
    public string UserId { get; set; }
    public string UserName { get; set; }
    public bool HasData { get; set; }
    public int TotalDirectories { get; set; }
    public int TotalFiles { get; set; }
    public long TotalBytes { get; set; }
    public List<UserTenantRootImpactVo> Roots { get; set; } = [];
}

public class UserTenantRootImpactVo
{
    public string Type { get; set; }
    public string Path { get; set; }
    public bool Exists { get; set; }
    public bool IsEmpty { get; set; }
    public int DirectoryCount { get; set; }
    public int FileCount { get; set; }
    public long TotalBytes { get; set; }
}