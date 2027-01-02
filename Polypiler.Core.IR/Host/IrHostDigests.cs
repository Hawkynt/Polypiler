using System;
using System.Collections.Generic;
using System.Linq;

namespace Polypiler.Core.IR;

/// <summary>
/// The digests of the host (#2993): the opaque class of a digest, which no module declares, the algorithms
/// a digest is made of, and the functions of a module that hash. A digest hashes the bytes it is given
/// until it is finished, which gives the hash and resets it.
/// </summary>
public static class IrHostDigests {

  static IrHostDigests() {
    Digest = IrHostFiles.Opaque("Digest");
    DigestType = IrType.Object(Digest);
  }

  /// <summary>The class of a digest.</summary>
  public static IrClassType Digest { get; }

  /// <summary>The type of a digest, an object of <see cref="Digest"/>.</summary>
  public static IrType DigestType { get; }

  /// <summary>
  /// The algorithms of <see cref="IrHostOp.DigestNew"/> by the names the JDK gives them: MD5 of RFC 1321
  /// and SHA-1, SHA-256, SHA-384 and SHA-512 of FIPS 180-4, which every JDK and every .NET has.
  /// </summary>
  public static IReadOnlyList<string> Algorithms { get; } = ["MD5", "SHA-1", "SHA-256", "SHA-384", "SHA-512"];

  /// <summary>The length in bytes of the hash of an algorithm of <see cref="Algorithms"/>.</summary>
  /// <param name="algorithm">The algorithm.</param>
  /// <returns>16, 20, 32, 48 or 64.</returns>
  /// <exception cref="ArgumentException">The algorithm is none of <see cref="Algorithms"/>.</exception>
  public static int LengthOf(string algorithm) => algorithm switch {
    "MD5" => 16,
    "SHA-1" => 20,
    "SHA-256" => 32,
    "SHA-384" => 48,
    "SHA-512" => 64,
    _ => throw new ArgumentException($"'{algorithm}' is no algorithm of a digest.", nameof(algorithm))
  };

  /// <summary>Whether an operation is one of the digests.</summary>
  /// <param name="op">The operation.</param>
  /// <returns><see langword="true"/> for <see cref="IrHostOp.DigestNew"/>, <see cref="IrHostOp.DigestUpdate"/> and <see cref="IrHostOp.DigestFinish"/>.</returns>
  public static bool IsDigest(IrHostOp op) => op is IrHostOp.DigestNew or IrHostOp.DigestUpdate or IrHostOp.DigestFinish;

  /// <summary>The functions of a module that use a digest, by name, in the order of the module: what a backend without digests refuses.</summary>
  /// <param name="module">The module.</param>
  /// <returns>The names; empty where the module hashes nothing.</returns>
  public static IReadOnlyList<string> Of(IrModule module) {
    ArgumentNullException.ThrowIfNull(module);
    return [.. module.Functions.Where(function => IrTree.Nodes(function.Body).Any(node => node is IrHost { Op: var op } && IsDigest(op))).Select(function => function.Name)];
  }

}
