namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.OffboardTenantAdmin;

/// <summary>
/// Kịch bản xử lý quyền quản trị khi vô hiệu hóa Quản trị viên Doanh nghiệp (TenantAdmin).
/// Bắt buộc có Quản trị viên kế nhiệm thông qua mời qua Email.
/// </summary>
public enum TenantAdminOffboardScenario
{
    /// <summary>
    /// Mời Quản trị viên mới qua Email (sinh token 48h) hoặc tái bổ nhiệm từ tài khoản unassigned.
    /// </summary>
    InviteNewTenantAdmin = 1
}

/// <summary>
/// Parser chuẩn hóa các alias kịch bản bàn giao TenantAdmin gửi từ Client/UI.
/// </summary>
public static class TenantAdminOffboardScenarioParser
{
    public static bool TryParse(string? input, out TenantAdminOffboardScenario scenario)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            scenario = TenantAdminOffboardScenario.InviteNewTenantAdmin;
            return true;
        }

        var s = input.Trim().ToUpperInvariant();
        switch (s)
        {
            case "INVITENEWTENANTADMIN":
            case "INVITE_NEW_ADMIN":
            case "INVITE_NEW_TENANT_ADMIN":
                scenario = TenantAdminOffboardScenario.InviteNewTenantAdmin;
                return true;

            default:
                scenario = default;
                return false;
        }
    }
}
