namespace X.WebDAV.Server.Middlewares;

public class WebDavHostMiddleware : DavMiddlewareBase
{
    protected override string DavPath => "/webdav";
    protected override string LogLabel => "WebDAV";
    protected override string DefaultContentType => "application/octet-stream";

    public WebDavHostMiddleware(IWebHostEnvironment env, ILogger<WebDavHostMiddleware> logger) : base(env, logger) { }

    #region PROPFIND

    protected override async Task HandlePropFind(HttpContext context, string base_dir, CancellationToken token)
    {
        var is_depth = context.Request.Headers.TryGetValue("Depth", out var depth);
        if (!is_depth || string.IsNullOrWhiteSpace(depth))
            depth = "0";

        if (string.Equals(depth, "infinity", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.CompleteAsync();
            return;
        }

        var path = GetLocalPath(base_dir, context.Request.Path);
        var is_dir = Directory.Exists(path);
        var is_file = File.Exists(path);

        if (!is_dir && !is_file)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.CompleteAsync();
            return;
        }

        var (mode, requested_props) = ParsePropFindBody(context);
        var resources = new List<WebDavResource>();

        if (is_dir)
        {
            var dir_info = new DirectoryInfo(path);
            resources.Add(MakeResource(context.Request.Path, dir_info.Name, true, dir_info.LastWriteTime, 0, path));
            if (depth == "1")
            {
                foreach (var entry in Directory.EnumerateFileSystemEntries(path))
                {
                    if (Directory.Exists(entry))
                    {
                        var info = new DirectoryInfo(entry);
                        resources.Add(MakeResource(context.Request.Path + "/" + info.Name, info.Name, true, info.LastWriteTime, 0, entry));
                    }
                    else if (File.Exists(entry))
                    {
                        var info = new FileInfo(entry);
                        resources.Add(MakeResource(context.Request.Path + "/" + info.Name, info.Name, false, info.LastWriteTime, info.Length, entry));
                    }
                }
            }
        }
        else
        {
            var file_info = new FileInfo(path);
            resources.Add(MakeResource(context.Request.Path, file_info.Name, false, file_info.LastWriteTime, file_info.Length, path));
        }

        var response = WebDavSerializer.SerializeToXml(resources, mode, requested_props, DeadProperties);
        context.Response.ContentType = "application/xml";
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        await context.Response.WriteAsync(response.ToString(), token);
        await context.Response.CompleteAsync();
    }

    #endregion

    #region REPORT

    protected override async Task HandleReport(HttpContext context, string base_dir)
    {
        var path = GetLocalPath(base_dir, context.Request.Path);
        if (!Directory.Exists(path))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var files = Directory.GetFiles(path);
        var resources = (from file in files
                         let info = new FileInfo(file)
                         select new WebDavResource
                         {
                             Path = file.Replace(base_dir, ""),
                             Name = info.Name,
                             ContentLength = info.Length,
                             LastModified = info.LastWriteTime,
                             IsCollection = false
                         }).ToList();

        var response = WebDavSerializer.SerializeToXml(resources);
        context.Response.StatusCode = StatusCodes.Status207MultiStatus;
        context.Response.ContentType = "application/xml";
        await context.Response.WriteAsync(response.ToString());
        await context.Response.CompleteAsync();
    }

    #endregion
}
