using System.Security.Cryptography;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>The outcome of one try at the exit code.</summary>
public readonly record struct ExitAttempt(bool Ok, TimeSpan Wait, int TriesLeft)
{
    public bool LockedOut => !Ok && Wait > TimeSpan.Zero;
}

/// <summary>
/// The "exit code": while it is switched on the player may only be closed after the right code is typed.
/// The code is stored as a salted PBKDF2 hash in the settings, never as text. Wrong guesses are slowed down:
/// after <see cref="FreeTries"/> in a row the next try has to wait, and the wait grows with every further miss.
/// This class only checks codes; the window decides what to do with the answer (see MainWindow.OnClosing).
/// </summary>
public sealed class ExitLock
{
    public const int MinLength = 4;
    public const int FreeTries = 3;
    private const int Iterations = 100_000;
    private const int HashBytes = 32;

    private readonly AppSettings _settings;
    private int _misses;
    private DateTime _blockedUntil = DateTime.MinValue;

    public ExitLock(AppSettings settings) => _settings = settings;

    public bool IsEnabled => !string.IsNullOrEmpty(_settings.ExitCodeHash);

    /// <summary>Switch the lock on (or change the code). The caller must already have checked the old code.</summary>
    public void SetCode(string code)
    {
        if (code is null || code.Length < MinLength)
            throw new ArgumentException($"The code needs at least {MinLength} characters.", nameof(code));
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Derive(code, salt, Iterations);
        _settings.ExitCodeHash = $"v1:{Iterations}:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}";
        _misses = 0;
        _blockedUntil = DateTime.MinValue;
    }

    /// <summary>Switch the lock off. The caller must already have checked the code.</summary>
    public void Clear()
    {
        _settings.ExitCodeHash = null;
        _misses = 0;
        _blockedUntil = DateTime.MinValue;
    }

    /// <summary>Check a typed code. With no lock set, every code is accepted.</summary>
    public ExitAttempt Verify(string? code, DateTime? now = null)
    {
        var t = now ?? DateTime.Now;
        if (!IsEnabled) return new ExitAttempt(true, TimeSpan.Zero, FreeTries);
        if (t < _blockedUntil) return new ExitAttempt(false, _blockedUntil - t, 0);

        if (Matches(code ?? ""))
        {
            _misses = 0;
            return new ExitAttempt(true, TimeSpan.Zero, FreeTries);
        }

        _misses++;
        if (_misses % FreeTries == 0)
        {
            // 30 s after the 3rd miss, 60 s after the 6th, ... never more than 5 minutes
            var wait = TimeSpan.FromSeconds(Math.Min(300, 30 * (_misses / FreeTries)));
            _blockedUntil = t + wait;
            return new ExitAttempt(false, wait, 0);
        }
        return new ExitAttempt(false, TimeSpan.Zero, FreeTries - _misses % FreeTries);
    }

    private bool Matches(string code)
    {
        var parts = _settings.ExitCodeHash!.Split(':');
        if (parts.Length != 4 || parts[0] != "v1" || !int.TryParse(parts[1], out var iterations)) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Derive(code, salt, iterations);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch (FormatException) { return false; }
    }

    private static byte[] Derive(string code, byte[] salt, int iterations)
        => Rfc2898DeriveBytes.Pbkdf2(code, salt, iterations, HashAlgorithmName.SHA256, HashBytes);
}
