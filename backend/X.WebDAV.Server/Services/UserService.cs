// -- Function：UserService.cs
//  --- Project：X.WebDAV.Server
//  ---- Remark：
//  ---- Author：Lucifer
//  ------ Date：2025/04/10 10:08

using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.IdentityModel.Tokens;
using X.WebDAV.Server.Models;
using X.WebDAV.Server.Models.Dtos;
using static X.WebDAV.Server.Middlewares.MiddlewareExtensions;

namespace X.WebDAV.Server.Services;

/// <inheritdoc />
public class UserService(
    string connection_string,
    ISsoConfig sso_config,
    ILogger<UserService> logger)
    : IUserService
{
    private static readonly JwtSecurityTokenHandler _token_handler = new();
    /// <inheritdoc />
    public async Task<ApiResult<LoginVo>> LoginAsync(LoginQo input)
    {
        var api = new ApiResult<LoginVo>();
        try
        {
            await using var db = new SqliteConnection(connection_string);
            await db.OpenAsync();
            await using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT Id, UserName, PasswordHash, CreateTime FROM AppUsers WHERE UserName = @name";
            cmd.Parameters.AddWithValue("@name", input.Name);
            await using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
            {
                return api.Error("用户不存在");
            }

            var user = ReadUser(reader);
            var password_hash = Encrypt(input.Password);
            if (!user.PasswordHash.Equals(password_hash, StringComparison.OrdinalIgnoreCase))
            {
                return api.Error("密码不正确");
            }

            var result = new LoginVo
            {
                UserId = user.Id,
                Token = GenerateToken(user)
            };
            return api.Success(result);
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "出现未知错误");
            return api.Error("出现未知错误");
        }
    }

    /// <inheritdoc />
    public async Task<ApiResult<bool>> ChangePasswordAsync(Guid userid, ChangePasswordQo input)
    {
        var api = new ApiResult<bool>();
        try
        {
            await using var db = new SqliteConnection(connection_string);
            await db.OpenAsync();

            await using var query_cmd = db.CreateCommand();
            query_cmd.CommandText = "SELECT Id, UserName, PasswordHash, CreateTime FROM AppUsers WHERE Id = @id";
            query_cmd.Parameters.AddWithValue("@id", userid.ToString());
            await using var reader = await query_cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
            {
                return api.Error("用户不存在");
            }

            var user = ReadUser(reader);
            reader.Close();
            
            var password_hash = Encrypt(input.OldPassword);
            if (!user.PasswordHash.Equals(password_hash, StringComparison.OrdinalIgnoreCase))
            {
                return api.Error("旧密码不正确");
            }

            // update password
            await using var update_cmd = db.CreateCommand();
            update_cmd.CommandText = "UPDATE AppUsers SET PasswordHash = @hash WHERE Id = @id";
            update_cmd.Parameters.AddWithValue("@hash", Encrypt(input.NewPassword));
            update_cmd.Parameters.AddWithValue("@id", userid.ToString());
            var affected = await update_cmd.ExecuteNonQueryAsync();
            return affected > 0 ? api.Success(true) : api.Error("密码修改失败");
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "出现未知错误");
            return api.Error("出现未知错误");
        }
    }

    /// <inheritdoc />
    public async Task<ApiResult<List<UserVo>>> GetAllUsersAsync()
    {
        var api = new ApiResult<List<UserVo>>();
        try
        {
            await using var db = new SqliteConnection(connection_string);
            await db.OpenAsync();
            await using var cmd = db.CreateCommand();
            cmd.CommandText = "SELECT Id, UserName, CreateTime FROM AppUsers ORDER BY CreateTime DESC";
            await using var reader = await cmd.ExecuteReaderAsync();
            var users = new List<UserVo>();
            while (await reader.ReadAsync())
            {
                users.Add(new UserVo
                {
                    Id = reader.GetString(0),
                    UserName = reader.GetString(1),
                    CreateTime = reader.GetString(2)
                });
            }
            return api.Success(users);
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "获取用户列表失败");
            return api.Error("获取用户列表失败");
        }
    }

    /// <inheritdoc />
    public async Task<ApiResult<UserVo>> CreateUserAsync(CreateUserQo input)
    {
        var api = new ApiResult<UserVo>();
        try
        {
            await using var db = new SqliteConnection(connection_string);
            await db.OpenAsync();

            await using var check_cmd = db.CreateCommand();
            check_cmd.CommandText = "SELECT COUNT(1) FROM AppUsers WHERE UserName = @name COLLATE NOCASE";
            check_cmd.Parameters.AddWithValue("@name", input.UserName);
            if ((long)(await check_cmd.ExecuteScalarAsync())! > 0)
                return api.Error("用户名已存在");

            var id = Guid.NewGuid().ToString();
            var now = DateTime.Now.ToString("O");
            await using var insert_cmd = db.CreateCommand();
            insert_cmd.CommandText = "INSERT INTO AppUsers (Id, UserName, PasswordHash, CreateTime) VALUES (@id, @name, @hash, @time)";
            insert_cmd.Parameters.AddWithValue("@id", id);
            insert_cmd.Parameters.AddWithValue("@name", input.UserName);
            insert_cmd.Parameters.AddWithValue("@hash", Encrypt(input.Password));
            insert_cmd.Parameters.AddWithValue("@time", now);
            await insert_cmd.ExecuteNonQueryAsync();

            return api.Success(new UserVo { Id = id, UserName = input.UserName, CreateTime = now });
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "创建用户失败");
            return api.Error("创建用户失败");
        }
    }

    /// <inheritdoc />
    public async Task<ApiResult<bool>> DeleteUserAsync(Guid user_id)
    {
        var api = new ApiResult<bool>();
        try
        {
            await using var db = new SqliteConnection(connection_string);
            await db.OpenAsync();

            await using var count_cmd = db.CreateCommand();
            count_cmd.CommandText = "SELECT COUNT(1) FROM AppUsers";
            if ((long)(await count_cmd.ExecuteScalarAsync())! <= 1)
                return api.Error("不能删除最后一个用户");

            await using var cmd = db.CreateCommand();
            cmd.CommandText = "DELETE FROM AppUsers WHERE Id = @id";
            cmd.Parameters.AddWithValue("@id", user_id.ToString());
            var affected = await cmd.ExecuteNonQueryAsync();
            return affected > 0 ? api.Success(true) : api.Error("用户不存在");
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "删除用户失败");
            return api.Error("删除用户失败");
        }
    }

    /// <inheritdoc />
    public async Task<ApiResult<bool>> ResetPasswordAsync(Guid user_id, ResetPasswordQo input)
    {
        var api = new ApiResult<bool>();
        try
        {
            await using var db = new SqliteConnection(connection_string);
            await db.OpenAsync();

            await using var check_cmd = db.CreateCommand();
            check_cmd.CommandText = "SELECT COUNT(1) FROM AppUsers WHERE Id = @id";
            check_cmd.Parameters.AddWithValue("@id", user_id.ToString());
            if ((long)(await check_cmd.ExecuteScalarAsync())! == 0)
                return api.Error("用户不存在");

            await using var update_cmd = db.CreateCommand();
            update_cmd.CommandText = "UPDATE AppUsers SET PasswordHash = @hash WHERE Id = @id";
            update_cmd.Parameters.AddWithValue("@hash", Encrypt(input.NewPassword));
            update_cmd.Parameters.AddWithValue("@id", user_id.ToString());
            var affected = await update_cmd.ExecuteNonQueryAsync();
            return affected > 0 ? api.Success(true) : api.Error("重置失败");
        }
        catch (Exception e)
        {
            logger.LogCritical(e, "重置密码失败");
            return api.Error("重置密码失败");
        }
    }

    /// <summary>
    /// 生成Token
    /// </summary>
    private string GenerateToken(AppUser user)
    {
        var date = DateTime.Now;
        var expires = date.AddHours(12);
        var key = Encoding.UTF8.GetBytes(sso_config.SigningKey);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Aud, sso_config.Audience),
            new(JwtRegisteredClaimNames.Iss, sso_config.Issuer),
            new(JwtRegisteredClaimNames.Name, user.UserName),
            new("uid", user.Id.ToString())
        };
        var claims_identity = new ClaimsIdentity(claims);
        var token_descriptor = new SecurityTokenDescriptor
        {
            Subject = claims_identity,
            Expires = expires,
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(key), SecurityAlgorithms.HmacSha256Signature)
        };
        var token = _token_handler.CreateToken(token_descriptor);
        return _token_handler.WriteToken(token);
    }

    private static AppUser ReadUser(SqliteDataReader reader)
    {
        return new AppUser
        {
            Id = Guid.Parse(reader.GetString(0)),
            UserName = reader.GetString(1),
            PasswordHash = reader.GetString(2),
            CreateTime = DateTime.Parse(reader.GetString(3))
        };
    }
}
