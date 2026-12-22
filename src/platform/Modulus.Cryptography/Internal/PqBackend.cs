namespace Modulus.Cryptography.Internal;

/// <summary>Which implementation runs an operation. <see cref="Auto"/> prefers the operating system's.</summary>
internal enum PqBackend
{
    Auto = 0,
    Native = 1,
    BouncyCastle = 2,
}
