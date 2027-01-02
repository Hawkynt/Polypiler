using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Go.GoIr;

namespace Polypiler.Tests.Backends.Go;

/// <summary>
/// The digests of the host in Go (#4865): a <c>hash.Hash</c> of Go's own library. What it hashes is run by the Go
/// layer (<c>be-go-digests.feature</c>).
/// </summary>
[TestFixture]
public sealed class DigestEmissionTests {

  private static readonly IrLocal _d = L("d", IrHostDigests.DigestType), _b = L("b", IrType.Array(IrType.U8)), _i = L("i", IrType.I32);

  private static IrFunction New(string algorithm) => Function("f", IrHostDigests.DigestType, [], new IrReturn(IrHost.Of(IrHostOp.DigestNew, new IrStrConst(algorithm))));

  [TestCase("MD5", "md5.New()", "crypto/md5")]
  [TestCase("SHA-1", "sha1.New()", "crypto/sha1")]
  [TestCase("SHA-256", "sha256.New()", "crypto/sha256")]
  [TestCase("SHA-384", "sha512.New384()", "crypto/sha512")]
  [TestCase("SHA-512", "sha512.New()", "crypto/sha512")]
  public void ANewDigest_IsTheOneOfItsPackage(string algorithm, string made, string package)
    => Assert.That(Emit(new IrModule("M", [New(algorithm)])), Does.Contain($"import (\n\t\"{package}\"\n\t\"hash\"\n)").And.Contain($"func F() hash.Hash {{\n\treturn {made}\n}}"));

  [Test]
  public void AnUpdate_IsAHelper_AFinishOneThatResets_AndOneWhoseHashNobodyReadsAReset() {
    var text = Emit(new IrModule("M", [
      Function("update", IrType.Void, [_d, _b, _i], new IrExprStmt(IrHost.Of(IrHostOp.DigestUpdate, R(_d), R(_b), I(0), R(_i))), new IrReturn(null)),
      Function("finish", IrType.Array(IrType.U8), [_d], new IrReturn(IrHost.Of(IrHostOp.DigestFinish, R(_d)))),
      Function("reset", IrType.Void, [_d], new IrExprStmt(IrHost.Of(IrHostOp.DigestFinish, R(_d))), new IrReturn(null))
    ]));
    Assert.That(text, Does.Contain("\tplyDigestUpdate(d, b, 0, i)\n").And.Contain("\treturn plyDigestFinish(d)\n").And.Contain("func Reset(d hash.Hash) {\n\td.Reset()\n}").And.Contain("import \"hash\"\n"));
  }

  /// <summary>The names of the packages are taken where the module has a digest, in an operation, a parameter or a field, and nowhere else.</summary>
  [TestCase("none", "hash")]
  [TestCase("operation", "hash2")]
  [TestCase("parameter", "hash2")]
  [TestCase("field", "hash2")]
  public void AVariableCalledHash_GivesWayToThePackageWhereThereIsADigest(string place, string expected) {
    var global = new IrGlobal("hash", IrType.I32, I(1));
    var holder = new IrClassType("Holder");
    holder.Define([new IrField("digest", IrHostDigests.DigestType, false)]);
    holder.DefineMembers([], [], [], []);
    var module = new IrModule("M", [
      Function("g", IrType.I32, [], new IrReturn(new IrGlobalRef(global))),
      .. place == "operation" ? new[] { New("MD5") } : [],
      .. place == "parameter" ? new[] { Function("h", IrType.Void, [_d], new IrReturn(null)) } : []
    ]) { Globals = [global], Types = place == "field" ? [holder] : [] };
    var text = Emit(module);
    Assert.That(text, Does.Contain($"var {expected} int32 = 1").And.Contain($"return {expected}\n"));
    Assert.That(text.Contains("\"hash\""), Is.EqualTo(place != "none"), text);
  }

  [Test]
  public void EveryOperation_IsWrittenOnEveryProfile()
    => Assert.That(GoProfile.All.SelectMany(each => Problems(GoDigestCases.Module, each.Name)), Is.Empty);

}
