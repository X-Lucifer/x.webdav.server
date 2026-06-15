// -- Function：ApiResult.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/10 10:02

namespace X.WebDAV.Server;

using System.Text.Json;
using System.Text.Json.Serialization;
using X.WebDAV.Server.Models.Dtos;

/// <summary>
/// 公用响应
/// </summary>
public class ApiResult
{
    /// <summary>
    /// 响应状态码
    /// </summary>
    public int Code { get; set; }

    /// <summary>
    /// 业务状态码
    /// </summary>
    public int SubCode { get; set; }

    /// <summary>
    /// 消息
    /// </summary>
    public string Message { get; set; }

    /// <summary>
    /// 成功响应
    /// </summary>
    public ApiResult Success(string message = "ok", int code = 1, int subcode = 200)
    {
        Code = code;
        SubCode = subcode;
        Message = message;
        return this;
    }

    /// <summary>
    /// 失败响应
    /// </summary>
    public virtual ApiResult Error(string message, int code = -1, int subcode = 500)
    {
        Code = code;
        SubCode = subcode;
        Message = message;
        return this;
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return JsonSerializer.Serialize(this, typeof(ApiResult), AppJsonSerializerContext.Default);
    }
}

/// <inheritdoc />
public class ApiResult<T> : ApiResult
{
    /// <summary>
    /// 数据实体
    /// </summary>
    public T Data { get; set; }

    /// <summary>
    /// 成功响应
    /// </summary>
    public ApiResult<T> Success(T data, string message = "ok", int code = 1, int subcode = 200)
    {
        Data = data;
        Code = code;
        SubCode = subcode;
        Message = message;
        return this;
    }

    /// <inheritdoc />
    public override ApiResult<T> Error(string message, int code = -1, int subcode = 500)
    {
        Code = code;
        SubCode = subcode;
        Message = message;
        return this;
    }

    /// <inheritdoc />
    public override string ToString()
    {
        return JsonSerializer.Serialize(this, GetType(), AppJsonSerializerContext.Default);
    }
}

/// <summary>
/// AOT-compatible JSON serializer context (source generation)
/// </summary>
[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DictionaryKeyPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(ApiResult))]
[JsonSerializable(typeof(ApiResult<LoginVo>))]
[JsonSerializable(typeof(ApiResult<bool>))]
[JsonSerializable(typeof(ApiResult<int>))]
[JsonSerializable(typeof(ApiResult<List<UserVo>>))]
[JsonSerializable(typeof(ApiResult<UserVo>))]
[JsonSerializable(typeof(ApiResult<List<FileEntryVo>>))]
[JsonSerializable(typeof(ApiResult<FileListVo>))]
[JsonSerializable(typeof(ApiResult<FileContentVo>))]
[JsonSerializable(typeof(LoginVo))]
[JsonSerializable(typeof(LoginQo))]
[JsonSerializable(typeof(ChangePasswordQo))]
[JsonSerializable(typeof(UserVo))]
[JsonSerializable(typeof(CreateUserQo))]
[JsonSerializable(typeof(ResetPasswordQo))]
[JsonSerializable(typeof(FileEntryVo))]
[JsonSerializable(typeof(FileContentVo))]
[JsonSerializable(typeof(MoveFileQo))]
[JsonSerializable(typeof(BatchDeleteQo))]
[JsonSerializable(typeof(ApiResult<UserDeleteImpactVo>))]
[JsonSerializable(typeof(UserDeleteImpactVo))]
[JsonSerializable(typeof(UserTenantRootImpactVo))]
public partial class AppJsonSerializerContext : JsonSerializerContext;