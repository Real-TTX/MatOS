using System.Security.Cryptography;
using System.Text;

namespace MatOS.Services.Admin;

/// <summary>
/// The setup code of the first administrator (docs/SERVICES.md "The first administrator"): while no account exists, <c>/admin/setup</c> creates
/// it. The page is on the internet, so it asks for a code only the owner of the server can read: it is in the log of the container, new on every
/// start, kept in memory only and gone once an account exists.
/// </summary>
public sealed class FirstAdmin
{
    // No 0/O and 1/I/L: a person may type it. 20 of 31 characters are 99 bits, far beyond what the limit of the page lets anybody guess.
    private const string Alphabet = "23456789ABCDEFGHJKMNPQRSTUVWXYZ";

    private const int Groups = 5;

    private const int GroupLength = 4;

    private readonly SemaphoreSlim _one = new(1, 1);

    private volatile string? _code;

    /// <summary>The code while an administrator is missing, else null.</summary>
    public string? Code => _code;

    /// <summary>Makes a new code and returns it as it is shown (<c>ABCD-EFGH-…</c>).</summary>
    public string Issue() => _code = string.Join('-', Enumerable.Range(0, Groups).Select(_ => RandomNumberGenerator.GetString(Alphabet, GroupLength)));

    /// <summary>Whether <paramref name="input"/> is the code; the dashes, spaces and the case do not matter.</summary>
    public bool Matches(string? input) =>
        _code is { } code && CryptographicOperations.FixedTimeEquals(Bytes(code), Bytes(input ?? ""));

    /// <summary>
    /// Runs <paramref name="create"/> when the code is right, one at a time, and ends the code when it created the account: of two forms sent at
    /// once only one becomes the administrator.
    /// </summary>
    public async Task<bool> UseAsync(string? input, Func<Task> create, CancellationToken cancellationToken)
    {
        await _one.WaitAsync(cancellationToken);
        try
        {
            if (!Matches(input))
            {
                return false;
            }

            await create();
            _code = null;
            return true;
        }
        finally
        {
            _one.Release();
        }
    }

    private static byte[] Bytes(string value) =>
        Encoding.UTF8.GetBytes(string.Concat(value.Where(char.IsLetterOrDigit)).ToUpperInvariant());
}
