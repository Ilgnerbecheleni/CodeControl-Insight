namespace CodeControl.Insight.Domain.Security;

public enum UserRole
{
    Viewer,
    Operator,
    Administrator
}

public enum Permission
{
    View,
    AcknowledgeAlarms,
    Configure
}

public sealed class User
{
    public int Id { get; private set; }
    public string UserName { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public UserRole Role { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastLoginUtc { get; set; }

    public static bool RoleAllows(UserRole role, Permission permission) => permission switch
    {
        Permission.View => true,
        Permission.AcknowledgeAlarms => role >= UserRole.Operator,
        _ => role == UserRole.Administrator
    };
}

public sealed class AuditEntry
{
    public long Id { get; private set; }
    public DateTime AtUtc { get; set; }
    public string UserName { get; set; } = "";
    public string Action { get; set; } = "";
    public string Detail { get; set; } = "";
}
