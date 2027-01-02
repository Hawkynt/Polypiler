using System.Collections.Generic;
using System.Linq;
using System.Text;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Functions that hash with each algorithm of the host (#4865), and messages with the hashes RFC 1321 and the
/// examples of FIPS 180-4 give for them.
/// </summary>
internal static class GoDigestCases {

  private static readonly IrLocal _digest = new("digest", IrHostDigests.DigestType), _bytes = new("bytes", IrType.Array(IrType.U8)), _offset = new("offset", IrType.I32), _length = new("length", IrType.I32);

  /// <summary>
  /// The module: for each algorithm <c>Hash…(bytes, offset, length)</c>, the hash of a range; <c>Twice(bytes)</c>, the
  /// second of two hashes in turn; and <c>Parts(bytes, offset)</c>, the
  /// bytes hashed in two updates.
  /// </summary>
  public static IrModule Module { get; } = new("Digests", [
    .. IrHostDigests.Algorithms.Select(algorithm => Function("Hash" + Plain(algorithm), algorithm, [_bytes, _offset, _length], Update(R(_offset), R(_length)), Finished)),
    Function("Twice", "SHA-256", [_bytes], Update(I32(0), All), new IrExprStmt(Finish), Finished),
    Function("Parts", "SHA-1", [_bytes, _offset], Update(I32(0), R(_offset)), Update(R(_offset), new IrBinary(IrBinaryOp.Subtract, All, R(_offset))), Finished)
  ]);

  private const string Long = "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq";

  private const string Empty256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

  /// <summary>The calls with the hash of the standard in lower-case hex, or the trap.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Expected)> Vectors { get; } = [
    Whole("MD5", "", "d41d8cd98f00b204e9800998ecf8427e"),
    Whole("MD5", "abc", "900150983cd24fb0d6963f7d28e17f72"),
    Whole("SHA-1", "abc", "a9993e364706816aba3e25717850c26c9cd0d89d"),
    Whole("SHA-1", Long, "84983e441c3bd26ebaae4aa1f95129e5e54670f1"),
    Whole("SHA-256", "", Empty256),
    Whole("SHA-256", "abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"),
    Whole("SHA-256", Long, "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1"),
    Whole("SHA-384", "abc", "cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7"),
    Whole("SHA-512", "abc", "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f"),
    Range(1, 3, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"),
    Range(0, 0, Empty256),
    Range(5, 0, Empty256),
    Range(-1, 2, null),
    Range(1, -1, null),
    Range(3, 3, null),
    Range(6, 0, null),
    Range(1, int.MaxValue, null),
    (new("Twice", [Bytes("abc")]), Empty256),
    (new("Parts", [Bytes(Long), 0]), "84983e441c3bd26ebaae4aa1f95129e5e54670f1"),
    (new("Parts", [Bytes(Long), 17]), "84983e441c3bd26ebaae4aa1f95129e5e54670f1")
  ];

  private static (PrototypeCall, string) Whole(string algorithm, string message, string hash) => (new("Hash" + Plain(algorithm), [Bytes(message), 0, message.Length]), hash);

  private static (PrototypeCall, string) Range(int offset, int length, string? hash) => (new("HashSHA256", [Bytes("xabcx"), offset, length]), hash ?? PrototypeFixture.Trap(IrTrap.IndexOutOfRange));

  private static byte[] Bytes(string text) => Encoding.ASCII.GetBytes(text);

  private static string Plain(string algorithm) => algorithm.Replace("-", "");

  private static IrLocalRef R(IrLocal local) => new(local);

  private static IrConst I32(int value) => new(IrType.I32, value);

  private static IrArrayLength All => new(R(_bytes));

  private static IrHost Finish => IrHost.Of(IrHostOp.DigestFinish, R(_digest));

  private static IrReturn Finished => new(Finish);

  private static IrExprStmt Update(IrExpr offset, IrExpr length) => new(IrHost.Of(IrHostOp.DigestUpdate, R(_digest), R(_bytes), offset, length));

  private static IrFunction Function(string name, string algorithm, IReadOnlyList<IrLocal> parameters, params IrStmt[] body)
    => new(name, true, IrType.Array(IrType.U8), parameters, [_digest], new IrBlock([new IrDeclare(_digest, IrHost.Of(IrHostOp.DigestNew, new IrStrConst(algorithm))), .. body]));

}
