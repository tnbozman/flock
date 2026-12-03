namespace Flock.Providers.Sdk;

/// <summary>One package version a lockfile pins.</summary>
/// <param name="Name">The name as the ecosystem writes it, such as <c>@types/node</c>.</param>
/// <param name="Version">The exact version.</param>
/// <param name="Integrity">The hash the lockfile records, when it records one flock accepts.</param>
/// <param name="Direct">True when the project asks for it itself, rather than through another package.</param>
/// <param name="Development">True when only development needs it.</param>
public sealed record LockedPackage(string Name, string Version, Integrity? Integrity, bool Direct, bool Development);

/// <summary>The full tree a lockfile pins, and what flock couldn't take from it.</summary>
/// <param name="Packages">Every registry package version, once each.</param>
/// <param name="Skipped">Entries that don't come from the registry (git, local paths, workspaces), with why.</param>
public sealed record Lockfile(IReadOnlyList<LockedPackage> Packages, IReadOnlyList<string> Skipped);

/// <summary>A lockfile the provider can't read. The message says what to do about it.</summary>
public sealed class InvalidLockfileException : Exception
{
    public InvalidLockfileException(string message)
        : base(message)
    {
    }

    public InvalidLockfileException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public InvalidLockfileException()
        : base("The lockfile couldn't be read.")
    {
    }
}
