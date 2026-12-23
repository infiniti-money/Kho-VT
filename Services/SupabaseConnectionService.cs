using System.Text.Json.Nodes;

namespace HisaWarehouse.Services;

public sealed class SupabaseConnectionService
{
    public sealed record ConnectionResult(
        SupabaseWarehouseClient Client, string UserId, string Role);

    public async Task<ConnectionResult> ConnectAsync(
        SupabaseConnectionSettingsStore.Settings settings,
        string email,
        string password,
        CancellationToken cancellationToken = default)
    {
        var client = new SupabaseWarehouseClient(settings.ProjectUrl, settings.PublishableKey);
        try
        {
            await client.SignInAsync(email, password, cancellationToken);
            var userId = await client.GetCurrentUserIdAsync(cancellationToken);
            JsonObject? membership = await client.GetMembershipAsync(cancellationToken);
            if (membership is null ||
                membership["active"]?.GetValue<bool>() != true)
                throw new UnauthorizedAccessException(
                    "Tài khoản đã đăng nhập nhưng chưa được cấp membership Kho-VT đang hoạt động.");
            var role = membership["role"]?.GetValue<string>() ?? "";
            if (role is not ("owner" or "manager" or "operator" or "viewer"))
                throw new UnauthorizedAccessException("Vai trò Kho-VT không hợp lệ.");
            return new ConnectionResult(client, userId, role);
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }
}
