using System.Security.Cryptography;
using RadioPlayer.Core.Models;

namespace RadioPlayer.Core.Services;

/// <summary>The outcome of one try at the exit code.</summary>
public readonly record struct ExitAttempt(bool Ok, TimeSpan Wait, int TriesLeft)
{
    public bool LockedOut => !Ok && Wait > TimeSpan.Zero;
}

/// <summary>
/// A code (or PIN) kept as a salted PBKDF2 hash, never as text, with wrong guesses slowed down: after
/// <see cref="FreeTries"/> misses in a row the next try has to wait, and the wait grows with every further round of misses.
/// Where the hash is kept is up to the caller (a property of the settings). This class only checks codes.
/// Used by the exit lock (<see cref="ExitLock"/>) and the operator lock (<see cref="OperatorLock"/>).
/// </summary>
public class CodeLock
{
    public const int MinLength = 4;
    private const int Iterations = 100_000;
    private const int HashBytes = 32;

    private readonly Func<string?> _get;
    private readonly Action<string?> _set;
    private int _misses;
    private DateTime _blockedUntil = DateTime.MinValue;

    public CodeLock(Func<string?> get, Action<string?> set, int freeTries = 3)
    {
        _get = get;
        _set = set;
        FreeTries = Math.Max(1, freeTries);
    }

    /// <summary>Wrong tries in a row before a waiting time.</summary>
    public int FreeTries { get; }

    public bool IsEnabled => !string.IsNullOrEmpty(_get());

    /// <summary>Switch the lock on (or change the code). The caller must already have checked the old code.</summary>
    public void SetCode(string code)
    {
        if (code is null || code.Length < MinLength)
            throw new ArgumentException($"The code needs at least {MinLength} characters.", nameof(code));
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Derive(code, salt, Iterations);
        _set($"v1:{Iterations}:{Convert.ToBase64String(salt)}:{Convert.ToBase64String(hash)}");
        _misses = 0;
        _blockedUntil = DateTime.MinValue;
    }

    /// <summary>Switch the lock off. The caller must already have checked the code.</summary>
    public void Clear()
    {
        _set(null);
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
            // (3 free tries:) 30 s after the 3rd miss, 60 s after the 6th, ... never more than 5 minutes
            var wait = TimeSpan.FromSeconds(Math.Min(300, 30 * (_misses / FreeTries)));
            _blockedUntil = t + wait;
            return new ExitAttempt(false, wait, 0);
        }
        return new ExitAttempt(false, TimeSpan.Zero, FreeTries - _misses % FreeTries);
    }

    private bool Matches(string code)
    {
        var parts = (_get() ?? "").Split(':');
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

/// <summary>
/// The "exit code": while it is switched on the player may only be closed after the right code is typed.
/// This class only checks codes; the window decides what to do with the answer (see MainWindow.OnClosing).
/// </summary>
public sealed class ExitLock : CodeLock
{
    public ExitLock(AppSettings settings) : base(() => settings.ExitCodeHash, v => settings.ExitCodeHash = v, freeTries: 3) { }
}
