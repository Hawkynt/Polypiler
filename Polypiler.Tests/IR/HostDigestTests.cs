using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core.IR;

namespace Polypiler.Tests.IR;

/// <summary>
/// The digests of the host (#2993): <c>HostDigestNew</c>, <c>HostDigestUpdate</c> and <c>HostDigestFinish</c>
/// run by the interpreter, their types, operands, effects and refusals. The hashes are the test vectors of
/// RFC 1321 and of the NIST examples of FIPS 180-4.
/// </summary>
[TestFixture]
public sealed class HostDigestTests {

  private static IrStrConst S(string text) => new(text);

  private static IrExpr I(int value) => new IrConst(IrType.I32, value);

  private static readonly IrLocal _digest = new("digest", IrHostDigests.DigestType);

  /// <summary>The hash, in lower-case hex, of a digest of the algorithm that is given the messages in turn, each whole.</summary>
  private static string Hash(string algorithm, params byte[][] messages) {
    var statements = new List<IrStmt> { new IrDeclare(_digest, new IrHost(IrHostOp.DigestNew, IrHostDigests.DigestType, [S(algorithm)])) };
    var parameters = messages.Select((_, index) => new IrLocal("m" + index, IrType.Array(IrType.U8))).ToList();
    statements.AddRange(parameters.Select(parameter => (IrStmt)new IrExprStmt(IrHost.Of(IrHostOp.DigestUpdate, new IrLocalRef(_digest), new IrLocalRef(parameter), I(0), new IrArrayLength(new IrLocalRef(parameter))))));
    statements.Add(new IrReturn(IrHost.Of(IrHostOp.DigestFinish, new IrLocalRef(_digest))));
    var module = new IrModule("HostDigest", [new IrFunction("Run", true, IrType.Array(IrType.U8), parameters, [_digest], new IrBlock(statements))]);
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return Convert.ToHexStringLower((byte[])IrInterpreter.Instantiate(module).Call("Run", [.. messages.Cast<object>()])!);
  }

  private static byte[] Text(string text) => Encoding.ASCII.GetBytes(text);

  private const string Long448 = "abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq";

  // The empty message and "abc" of each algorithm; the 448-bit message of FIPS 180-4.
  [TestCase("MD5", "", "d41d8cd98f00b204e9800998ecf8427e")]
  [TestCase("MD5", "abc", "900150983cd24fb0d6963f7d28e17f72")]
  [TestCase("MD5", "message digest", "f96b697d7cb7938d525a2f31aaf161d0")]
  [TestCase("SHA-1", "abc", "a9993e364706816aba3e25717850c26c9cd0d89d")]
  [TestCase("SHA-1", Long448, "84983e441c3bd26ebaae4aa1f95129e5e54670f1")]
  [TestCase("SHA-256", "", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
  [TestCase("SHA-256", "abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
  [TestCase("SHA-256", Long448, "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1")]
  [TestCase("SHA-384", "abc", "cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7")]
  [TestCase("SHA-512", "abc", "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f")]
  public void TheHash_IsTheStandardsVector(string algorithm, string message, string expected)
    => Assert.That(Hash(algorithm, Text(message)), Is.EqualTo(expected));

  // A million 'a' given in a thousand updates hashes as the whole message.
  [Test]
  public void UpdatesInTurn_HashTheirBytesJoined()
    => Assert.That(Hash("SHA-1", [.. Enumerable.Repeat(Text(new string('a', 1000)), 1000)]), Is.EqualTo("34aa973cd4c4daa4f61eeb2bdbad27316534016f"));

  // Two finishes in turn: the second hashes nothing, as the first reset the digest.
  [Test]
  public void AFinish_ResetsTheDigest() {
    var statements = new List<IrStmt> {
      new IrDeclare(_digest, new IrHost(IrHostOp.DigestNew, IrHostDigests.DigestType, [S("SHA-256")])),
      new IrExprStmt(IrHost.Of(IrHostOp.DigestUpdate, new IrLocalRef(_digest), new IrNewArray(IrType.Array(IrType.U8), I(3)), I(0), I(3))),
      new IrExprStmt(IrHost.Of(IrHostOp.DigestFinish, new IrLocalRef(_digest))),
      new IrReturn(IrHost.Of(IrHostOp.DigestFinish, new IrLocalRef(_digest)))
    };
    var module = new IrModule("HostDigest", [new IrFunction("Run", true, IrType.Array(IrType.U8), [], [_digest], new IrBlock(statements))]);
    Assert.That(Convert.ToHexStringLower((byte[])IrInterpreter.Instantiate(module).Call("Run", [])!), Is.EqualTo("e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"));
  }

  /// <summary>The hash of SHA-256 of the range of "xabcx" an update takes; a range outside traps.</summary>
  private static object? Range(int offset, int length) {
    var bytes = new IrLocal("bytes", IrType.Array(IrType.U8));
    var statements = new List<IrStmt> {
      new IrDeclare(_digest, new IrHost(IrHostOp.DigestNew, IrHostDigests.DigestType, [S("SHA-256")])),
      new IrExprStmt(IrHost.Of(IrHostOp.DigestUpdate, new IrLocalRef(_digest), new IrLocalRef(bytes), I(offset), I(length))),
      new IrReturn(IrHost.Of(IrHostOp.DigestFinish, new IrLocalRef(_digest)))
    };
    var module = new IrModule("HostDigest", [new IrFunction("Run", true, IrType.Array(IrType.U8), [bytes], [_digest], new IrBlock(statements))]);
    return IrInterpreter.Instantiate(module).Call("Run", [Text("xabcx")]);
  }

  // The range inside, empty at either end, and up to the end.
  [TestCase(1, 3, "ba7816bf")]
  [TestCase(0, 0, "e3b0c442")]
  [TestCase(5, 0, "e3b0c442")]
  [TestCase(4, 1, "2d711642")]
  public void AnUpdate_HashesItsRange(int offset, int length, string expected)
    => Assert.That(Convert.ToHexStringLower((byte[])Range(offset, length)!)[..8], Is.EqualTo(expected));

  // An offset or a length below 0, a range past the end, an offset past it.
  [TestCase(-1, 0)]
  [TestCase(0, -1)]
  [TestCase(2, 4)]
  [TestCase(6, 0)]
  [TestCase(int.MaxValue, 1)]
  public void AnUpdateOutsideTheArray_Traps(int offset, int length)
    => Assert.That(Assert.Throws<IrTrapException>(() => Range(offset, length))!.Trap, Is.EqualTo(IrTrap.IndexOutOfRange));

  private static IReadOnlyList<string> Problems(params IrStmt[] statements)
    => [.. IrVerifier.Verify(new IrModule("HostDigest", [new IrFunction("Run", true, IrType.Void, [], [_digest], new IrBlock([.. statements, new IrReturn(null)]))])).Select(diagnostic => diagnostic.Message)];

  private static IrStmt Made(string algorithm) => new IrDeclare(_digest, new IrHost(IrHostOp.DigestNew, IrHostDigests.DigestType, [S(algorithm)]));

  [Test]
  public void TheTypes_AreADigestAndTheBytesOfAHash() {
    Assert.Multiple(() => {
      Assert.That(IrHost.Of(IrHostOp.DigestNew, S("MD5")).Type, Is.EqualTo(IrHostDigests.DigestType));
      Assert.That(IrHost.Of(IrHostOp.DigestFinish, new IrLocalRef(_digest)).Type, Is.EqualTo(IrType.Array(IrType.U8)));
      Assert.That(IrHost.Of(IrHostOp.DigestUpdate, new IrLocalRef(_digest), new IrNewArray(IrType.Array(IrType.U8), I(1)), I(0), I(1)).Type, Is.EqualTo(IrType.Void));
    });
  }

  [Test]
  public void TheVerifier_TakesEveryAlgorithm()
    => Assert.That(IrHostDigests.Algorithms.SelectMany(algorithm => Problems(Made(algorithm), new IrExprStmt(IrHost.Of(IrHostOp.DigestFinish, new IrLocalRef(_digest))))), Is.Empty);

  // A name the algorithms lack, one in another case, and a name not known until the program runs.
  [TestCase("SHA-224")]
  [TestCase("sha-256")]
  [TestCase("")]
  public void TheVerifier_RefusesAnotherAlgorithm(string algorithm)
    => Assert.That(Problems(Made(algorithm)), Has.Some.Contains("HostDigestNew of an algorithm but the constants MD5, SHA-1, SHA-256, SHA-384, SHA-512"));

  [Test]
  public void TheVerifier_RefusesAnAlgorithmThatIsNoConstant() {
    var name = new IrLocal("name", IrType.String);
    var module = new IrModule("HostDigest", [new IrFunction("Run", true, IrType.Void, [name], [_digest], new IrBlock([
      new IrDeclare(_digest, new IrHost(IrHostOp.DigestNew, IrHostDigests.DigestType, [new IrLocalRef(name)])), new IrReturn(null)
    ]))]);
    Assert.That(IrVerifier.Verify(module).Select(diagnostic => diagnostic.Message), Has.Some.Contains("HostDigestNew of an algorithm but the constants"));
  }

  [Test]
  public void TheVerifier_RefusesAnUpdateOfTooFewOperands()
    => Assert.That(Problems(Made("MD5"), new IrExprStmt(IrHost.Of(IrHostOp.DigestUpdate, new IrLocalRef(_digest), new IrNewArray(IrType.Array(IrType.U8), I(1))))), Has.Some.Contains("HostDigestUpdate takes 4 operands, not 2"));

  [Test]
  public void TheEffects_AreThoseOfTheDigests() {
    var digests = IrResources.Of(IrResourceKind.Digest);
    var made = IrHostEffects.Of(IrHost.Of(IrHostOp.DigestNew, S("MD5")));
    var updated = IrHostEffects.Of(IrHost.Of(IrHostOp.DigestUpdate, new IrLocalRef(_digest), new IrNewArray(IrType.Array(IrType.U8), I(1)), I(0), I(1)));
    var finished = IrHostEffects.Of(IrHost.Of(IrHostOp.DigestFinish, new IrLocalRef(_digest)));
    Assert.Multiple(() => {
      Assert.That((made.Allocates, made.Reads.Count, made.Writes.Count, made.MayTrap), Is.EqualTo((true, 0, 0, false)));
      Assert.That((updated.Reads.Contains(digests), updated.Writes.Contains(digests), updated.MayTrap, updated.Allocates), Is.EqualTo((true, true, true, false)));
      Assert.That((finished.Reads.Contains(digests), finished.Writes.Contains(digests), finished.MayTrap, finished.Allocates), Is.EqualTo((true, true, false, true)));
    });
  }

  [Test]
  public void TheRefusalOfAProfile_NamesTheDigest()
    => Assert.That(IrHostOperations.Refusal(IrHostOp.DigestNew, "net46"), Is.EqualTo("host operation 'HostDigestNew' cannot be expressed in profile 'net46': it has no digest"));

  // The length of each algorithm's hash, and a name that is none.
  [TestCase("MD5", 16)]
  [TestCase("SHA-1", 20)]
  [TestCase("SHA-256", 32)]
  [TestCase("SHA-384", 48)]
  [TestCase("SHA-512", 64)]
  public void LengthOf_IsTheBytesOfTheHash(string algorithm, int expected)
    => Assert.That(IrHostDigests.LengthOf(algorithm), Is.EqualTo(expected));

  [Test]
  public void LengthOf_RefusesANameThatIsNoAlgorithm()
    => Assert.That(() => IrHostDigests.LengthOf("SHA-224"), Throws.ArgumentException.With.Message.Contains("'SHA-224' is no algorithm of a digest."));

  [Test]
  public void Of_NamesTheFunctionsThatHash() {
    var hashing = new IrFunction("hashing", true, IrType.Void, [], [_digest], new IrBlock([Made("MD5"), new IrReturn(null)]));
    var plain = new IrFunction("plain", true, IrType.Void, [], [], new IrBlock([new IrReturn(null)]));
    Assert.Multiple(() => {
      Assert.That(IrHostDigests.Of(new IrModule("M", [plain, hashing])), Is.EqualTo(new[] { "hashing" }));
      Assert.That(IrHostDigests.Of(new IrModule("M", [plain])), Is.Empty);
      Assert.That(() => IrHostDigests.Of(null!), Throws.ArgumentNullException);
      Assert.That((IrHostDigests.IsDigest(IrHostOp.DigestUpdate), IrHostDigests.IsDigest(IrHostOp.Exists)), Is.EqualTo((true, false)));
    });
  }

}
