using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Batch;
using Polypiler.Core.Backends.Cpp;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.Go;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Backends.Kotlin;
using Polypiler.Core.Backends.Msil;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.PowerBasic;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Backends.VBScript;
using Polypiler.Core.Backends.VisualBasic;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.IR;

/// <summary>
/// The digests of the host in the backends (#2993): the C# backend writes them over
/// <c>System.Security.Cryptography.IncrementalHash</c> from .NET Framework 4.8 and .NET Standard 2.0 on
/// and refuses them below; every other backend refuses a module that hashes, naming the function.
/// </summary>
[TestFixture]
public sealed class HostDigestBackendTests {

  private static IrExpr I(int value) => new IrConst(IrType.I32, value);

  /// <summary>A module whose <c>Run(m, offset, length)</c> is the SHA-256 of a range of <c>m</c>.</summary>
  private static IrModule Hashing() {
    var digest = new IrLocal("digest", IrHostDigests.DigestType);
    var bytes = new IrLocal("m", IrType.Array(IrType.U8));
    var offset = new IrLocal("offset", IrType.I32);
    var length = new IrLocal("length", IrType.I32);
    return new IrModule("Hashing", [new IrFunction("Run", true, IrType.Array(IrType.U8), [bytes, offset, length], [digest], new IrBlock([
      new IrDeclare(digest, new IrHost(IrHostOp.DigestNew, IrHostDigests.DigestType, [new IrStrConst("SHA-256")])),
      new IrExprStmt(IrHost.Of(IrHostOp.DigestUpdate, new IrLocalRef(digest), new IrLocalRef(bytes), new IrLocalRef(offset), new IrLocalRef(length))),
      new IrReturn(IrHost.Of(IrHostOp.DigestFinish, new IrLocalRef(digest)))
    ]))]);
  }

  private static IEnumerable<CSharpProfile> Writing => CSharpProfile.All.Where(profile => profile.Rank >= CSharpProfile.Net48.Rank);

  private static IEnumerable<CSharpProfile> Refusing => CSharpProfile.All.Where(profile => profile.Rank < CSharpProfile.Net48.Rank);

  [TestCaseSource(nameof(Writing))]
  public void CSharp_FromNet48_WritesTheDigestsItsCompilerAccepts(CSharpProfile profile) {
    Assert.That(CSharpEmitter.Check(Hashing(), profile), Is.Empty);
    var text = CSharpEmitter.Emit(Hashing(), profile).Single().Content;
    Assert.Multiple(() => {
      Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
      Assert.That(text, Does.Contain("IncrementalHash.CreateHash(global::System.Security.Cryptography.HashAlgorithmName.SHA256)"));
    });
  }

  [TestCaseSource(nameof(Refusing))]
  public void CSharp_BelowNet48_RefusesEachOperation(CSharpProfile profile)
    => Assert.That(CSharpEmitter.Check(Hashing(), profile).Select(problem => problem.Message), Is.EquivalentTo(new[] { "HostDigestNew", "HostDigestUpdate", "HostDigestFinish" }
      .Select(name => $"host operation '{name}' cannot be expressed in profile '{profile.Name}': it has no digest")));

  private static byte[] Text(string text) => Encoding.ASCII.GetBytes(text);

  // The range of "xabcx" inside, empty, and outside it, which throws as the interpreter traps.
  [TestCase(1, 3, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
  [TestCase(5, 0, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
  [TestCase(-1, 2, "IndexOutOfRangeException")]
  [TestCase(1, -1, "IndexOutOfRangeException")]
  [TestCase(3, 3, "IndexOutOfRangeException")]
  public void CSharp_HashesAsTheInterpreter(int offset, int length, string expected) {
    var method = GeneratedCSharp.Compile(CSharpEmitter.Emit(Hashing(), CSharpProfile.Net100).Single().Content, false).Method("Run");
    string Outcome(Func<object?> run) {
      try {
        return Convert.ToHexStringLower((byte[])run()!);
      } catch (System.Reflection.TargetInvocationException thrown) {
        return thrown.InnerException!.GetType().Name;
      } catch (IrTrapException) {
        return "IndexOutOfRangeException";
      }
    }

    Assert.Multiple(() => {
      Assert.That(Outcome(() => method.Invoke(null, [Text("xabcx"), offset, length])), Is.EqualTo(expected));
      Assert.That(Outcome(() => IrInterpreter.Instantiate(Hashing()).Call("Run", [Text("xabcx"), offset, length])), Is.EqualTo(expected));
    });
  }

  /// <summary>The refusals of each backend but C#, each message with its cause.</summary>
  private static IEnumerable<TestCaseData> Others() {
    static TestCaseData Of(string name, Func<IrModule, IReadOnlyList<Diagnostic>> check) => new TestCaseData(check) { TestName = $"{{m}}({name})" };
    yield return Of("Batch", module => BatchEmitter.Check(module));
    yield return Of("DosBatch", module => DosBatchEmitter.Check(module));
    yield return Of("Cpp", module => CppEmitter.Check(module));
    yield return Of("Go", module => GoEmitter.Check(module, GoProfile.Default));
    yield return Of("JavaScript", module => JavaScriptEmitter.Check(module, JavaScriptProfile.Default));
    yield return Of("Jvm", module => JvmEmitter.Check(module));
    yield return Of("Kotlin", module => KotlinEmitter.Check(module, KotlinProfile.Default));
    yield return Of("Msil", module => MsilEmitter.Check(module));
    yield return Of("Perl", module => PerlEmitter.Check(module));
    yield return Of("PowerBasic", module => PowerBasicEmitter.Check(module, PowerBasicProfile.Default));
    yield return Of("Python", module => PythonEmitter.Check(module, PythonProfile.Default));
    yield return Of("Rust", module => RustEmitter.Check(module, RustProfile.Default));
    yield return Of("VBScript", module => VBScriptEmitter.Check(module));
    yield return Of("VisualBasic", module => VisualBasicEmitter.Check(module, VisualBasicProfile.Default));
  }

  [TestCaseSource(nameof(Others))]
  public void EveryOtherBackend_RefusesTheFunctionThatHashes(Func<IrModule, IReadOnlyList<Diagnostic>> check)
    => Assert.That(check(Hashing()).Select(problem => problem.Message + " " + problem.Cause), Has.Some.Contains("a digest").And.Some.Contains("Run"));

}
