using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Domain;
using CodeControl.Insight.Domain.Security;

namespace CodeControl.Insight.Application.Security;

public interface ISession
{
    User? Current { get; }
    bool Can(Permission permission);

    /// <summary>Interrompe o caso de uso se o usuário não tiver a permissão. A interface também oculta a ação, mas a regra vale aqui.</summary>
    void Require(Permission permission);
}

public sealed class SessionService(IUserRepository users, IPasswordHasher hasher, TimeProvider clock) : ISession
{
    private const int MaxFailures = 5;
    private static readonly TimeSpan LockDuration = TimeSpan.FromMinutes(1);
    private readonly Dictionary<string, (int Count, DateTimeOffset LockedUntil)> _failures = new(StringComparer.OrdinalIgnoreCase);

    public User? Current { get; private set; }
    public event Action? Changed;

    public bool Can(Permission permission) => Current is { } user && User.RoleAllows(user.Role, permission);

    public void Require(Permission permission)
    {
        if (!Can(permission)) throw new DomainException("Seu perfil não tem permissão para esta operação.");
    }

    public async Task<bool> HasUsersAsync(CancellationToken ct = default) => (await users.ListAsync(ct)).Count > 0;

    public async Task LoginAsync(string userName, string password, CancellationToken ct = default)
    {
        userName = userName.Trim();
        var now = clock.GetUtcNow();
        if (_failures.TryGetValue(userName, out var failure) && failure.LockedUntil > now)
            throw new DomainException("Muitas tentativas incorretas. Aguarde um minuto e tente novamente.");

        var user = await users.FindByNameAsync(userName, ct);
        // A verificação roda mesmo sem usuário para não revelar, pelo tempo de resposta, quais nomes existem.
        var valid = await Task.Run(() => hasher.Verify(password, user?.PasswordHash ?? ""), ct);
        if (user is null || !user.IsActive || !valid)
        {
            var count = failure.Count + 1;
            _failures[userName] = count >= MaxFailures ? (0, now + LockDuration) : (count, default);
            throw new DomainException("Usuário ou senha incorretos.");
        }

        _failures.Remove(userName);
        user.LastLoginUtc = now.UtcDateTime;
        await users.SaveAsync(user, ct);
        SignIn(user);
    }

    /// <summary>Abre a sessão sem senha. Usado apenas pelo modo demonstração, que tem banco próprio.</summary>
    public void SignIn(User user)
    {
        Current = user;
        Changed?.Invoke();
    }

    public void Logout()
    {
        Current = null;
        Changed?.Invoke();
    }
}

public sealed class UserService(IUserRepository users, IPasswordHasher hasher, SessionService session, IAuditLog audit, TimeProvider clock)
{
    public Task<IReadOnlyList<User>> ListAsync(CancellationToken ct = default) => users.ListAsync(ct);

    /// <summary>Primeiro acesso: cria o administrador. Só é permitido enquanto não existir nenhum usuário.</summary>
    public async Task CreateFirstAdministratorAsync(string displayName, string userName, string password, CancellationToken ct = default)
    {
        if (await session.HasUsersAsync(ct)) throw new DomainException("O administrador já foi criado. Entre com seu usuário.");
        await SaveCoreAsync(new User { CreatedAtUtc = clock.GetUtcNow().UtcDateTime }, displayName, userName, UserRole.Administrator, true, password, ct);
        await session.LoginAsync(userName, password, ct);
    }

    public async Task SaveAsync(User? existing, string displayName, string userName, UserRole role, bool isActive, string? newPassword, CancellationToken ct = default)
    {
        session.Require(Permission.Configure);
        if (existing is not null && (role != UserRole.Administrator || !isActive))
        {
            var others = (await users.ListAsync(ct)).Any(u => u.Id != existing.Id && u is { IsActive: true, Role: UserRole.Administrator });
            if (existing is { Role: UserRole.Administrator, IsActive: true } && !others)
                throw new DomainException("Mantenha pelo menos um administrador ativo.");
        }

        var user = existing ?? new User { CreatedAtUtc = clock.GetUtcNow().UtcDateTime };
        await SaveCoreAsync(user, displayName, userName, role, isActive, newPassword, ct);
        await audit.WriteAsync(existing is null ? "Usuário criado" : "Usuário alterado", $"{user.UserName} ({role})", ct);
    }

    private async Task SaveCoreAsync(User user, string displayName, string userName, UserRole role, bool isActive, string? password, CancellationToken ct)
    {
        displayName = displayName.Trim();
        userName = userName.Trim();
        var errors = new List<FieldError>();
        if (displayName.Length is 0 or > 80) errors.Add(new(nameof(User.DisplayName), "Informe o nome da pessoa."));
        if (userName.Length is < 3 or > 40 || userName.Any(c => !char.IsLetterOrDigit(c) && c is not ('.' or '-' or '_')))
            errors.Add(new(nameof(User.UserName), "Use de 3 a 40 letras, números, ponto, hífen ou sublinhado."));
        if (user.Id == 0 || !string.IsNullOrEmpty(password))
        {
            if (password is null || password.Length < 8) errors.Add(new("Password", "A senha precisa ter pelo menos 8 caracteres."));
        }

        var same = await users.FindByNameAsync(userName, ct);
        if (same is not null && same.Id != user.Id) errors.Add(new(nameof(User.UserName), "Já existe um usuário com este nome de acesso."));
        if (errors.Count > 0) throw new ValidationException(errors);

        user.DisplayName = displayName;
        user.UserName = userName;
        user.Role = role;
        user.IsActive = isActive;
        if (!string.IsNullOrEmpty(password)) user.PasswordHash = await Task.Run(() => hasher.Hash(password), ct);
        await users.SaveAsync(user, ct);
    }
}
