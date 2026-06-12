// -- Function：IUserService.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/10 10:08

using X.WebDAV.Server.Models;
using X.WebDAV.Server.Models.Dtos;

namespace X.WebDAV.Server.Services;

public interface IUserService
{
    Task<ApiResult<LoginVo>> LoginAsync(LoginQo input);
    Task<ApiResult<bool>> ChangePasswordAsync(Guid userid, ChangePasswordQo input);
    Task<ApiResult<List<UserVo>>> GetAllUsersAsync();
    Task<ApiResult<UserVo>> CreateUserAsync(CreateUserQo input);
    Task<ApiResult<bool>> DeleteUserAsync(Guid userId);
    Task<ApiResult<bool>> ResetPasswordAsync(Guid userId, ResetPasswordQo input);
}