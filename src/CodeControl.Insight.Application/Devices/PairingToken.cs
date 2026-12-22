using System.Security.Cryptography;
using System.Text;
using CodeControl.Insight.Domain.Devices;

namespace CodeControl.Insight.Application.Devices;

/// <summary>
/// Conteúdo previsto para uma futura etiqueta QR: <c>ccaq:1:{identificador}[:{código}]</c>.
/// O pareamento nunca depende dela: a placa sempre anuncia o próprio identificador pela rede.
/// </summary>
public sealed record PairingToken(string HardwareId, string? Code)
{
    public static bool TryParse(string? text, out PairingToken? token)
    {
        token = null;
        var parts = (text ?? "").Trim().Split(':');
        if (parts.Length is not (3 or 4) || parts[0] != "ccaq" || parts[1] != "1" || !Device.IsValidHardwareId(parts[2])) return false;
        token = new PairingToken(parts[2], parts.Length == 4 && parts[3].Length > 0 ? parts[3] : null);
        return true;
    }

    /// <summary>HMAC-SHA256 que prova o conhecimento do código sem enviá-lo pela rede.</summary>
    public static string Prove(string code, string requestId, string hardwareId, string installationId) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(
            Encoding.UTF8.GetBytes(code.Trim()),
            Encoding.UTF8.GetBytes($"{requestId}|{hardwareId}|{installationId}")));
}
