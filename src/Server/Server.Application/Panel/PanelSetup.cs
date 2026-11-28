using System.Security.Cryptography;
using System.Text;
using Server.Application.Abstractions.Persistence;

namespace Server.Application.Panel;

/// <summary>
/// The one-time code that creates the first panel administrator. It exists only while there is no account, is new
/// on every start and goes to the server log, so only someone who can read the log sets the panel up.
/// </summary>
public sealed class PanelSetup(IPanelAccountRepository accounts)
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private string? _code;

    /// <summary>A new code when the panel has no account yet, else null.</summary>
    public async Task<string?> PrepareAsync(CancellationToken ct = default)
    {
        if (await accounts.CountAsync(ct) > 0)
        {
            _code = null;
            return null;
        }

        var chars = RandomNumberGenerator.GetItems<char>(Alphabet, 12);
        _code = new string(chars);
        return $"{_code[..4]}-{_code[4..8]}-{_code[8..]}";
    }

    public bool Check(string? code)
    {
        var expected = _code;
        if (expected == null || code == null)
            return false;
        var given = new string(code.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(given), Encoding.ASCII.GetBytes(expected));
    }

    public void Clear() => _code = null;
}
