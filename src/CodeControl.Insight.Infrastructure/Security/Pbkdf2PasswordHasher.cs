using System.Security.Cryptography;
using CodeControl.Insight.Application.Abstractions;

namespace CodeControl.Insight.Infrastructure.Security;

/// <summary>PBKDF2-HMAC-SHA512 com sal aleatório. As iterações ficam no texto, para poderem crescer sem invalidar senhas antigas.</summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    private const string Scheme = "pbkdf2-sha512";
    private const int Iterations = 220_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    // Usado quando o usuário não existe, para que a verificação custe o mesmo tempo.
    private static readonly Lazy<string> Decoy = new(() => new Pbkdf2PasswordHasher().Hash("senha-inexistente"));

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA512, HashBytes);
        return $"{Scheme}${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public bool Verify(string password, string hash)
    {
        var known = hash.Length > 0;
        var parts = (known ? hash : Decoy.Value).Split('$');
        if (parts.Length != 4 || parts[0] != Scheme || !int.TryParse(parts[1], out var iterations)) return false;
        var expected = Convert.FromBase64String(parts[3]);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(parts[2]), iterations, HashAlgorithmName.SHA512, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected) && known;
    }
}
