using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.IR;
using Polypiler.Core.Recovery.Dos;
using Polypiler.Prototype.Testing;
using Polypiler.Tests.BinaryFormats;

namespace Polypiler.Tests.Recovery;

/// <summary>
/// #1651: the exit status of a DOS COM process, recovered from its immediate moves to <c>AX</c> and its
/// <c>INT 21h</c> function 4Ch to one function <c>exit_status</c>, and every input outside that profile
/// refused with no module.
/// </summary>
[TestFixture]
public sealed class DosComExitRecoveryTests {

  private static readonly string _fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "x86-16", "exit-status");

  [TestCase("ES0", 0)]
  [TestCase("ES1", 1)]
  [TestCase("ES255", 255)]
  [TestCase("ES42", 42)]
  public void APinnedProgram_IsItsStatus(string program, int status) {
    var manifest = BinaryManifest.Load(Path.Combine(_fixtures, program + ".json"));
    Assert.That(manifest.Succeeded, Is.True, string.Join("\n", manifest.Problems));
    var result = DosComExitRecovery.Recover(manifest.Value!);
    Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Problems));
    var module = result.Value!;
    Assert.Multiple(() => {
      Assert.That(module.Name, Is.EqualTo(program.ToLowerInvariant()));
      Assert.That(module.Functions.Select(function => (function.Name, function.IsPublic, function.ReturnType, function.Parameters.Count)),
        Is.EqualTo(new[] { (DosComExitRecovery.Function, true, IrType.I32, 0) }));
      Assert.That(IrVerifier.Verify(module), Is.Empty);
      Assert.That(IrInterpreter.Call(module, DosComExitRecovery.Function, []), Is.EqualTo(status));
    });
  }

  /// <summary>The Python backend writes the recovered module as it is, a function that returns the status.</summary>
  [Test]
  public void TheRecoveredModule_IsWrittenAsPython() {
    var module = DosComExitRecovery.Recover(BinaryManifest.Load(Path.Combine(_fixtures, "ES42.json")).Value!).Value!;
    var text = PythonEmitter.Emit(module).Single().Content;
    Assert.That(text, Does.Contain("def exit_status() -> int:"));
    Assert.That(text, Does.Contain("return 42"));
  }

  [TestCase("b82a4ccd21", 42, TestName = "{m}(Exit)")]
  [TestCase("b8004ccd21", 0, TestName = "{m}(Lowest)")]
  [TestCase("b8ff4ccd21", 255, TestName = "{m}(Highest)")]
  [TestCase("b8ff4cb8014ccd21", 1, TestName = "{m}(LastWriteWins)")]
  [TestCase("b82a4ccd2190", 42, TestName = "{m}(ByteAfterTheExit)")]
  [TestCase("b82a4ccd2166", 42, TestName = "{m}(UndecodableAfterTheExit)")]
  [TestCase("b8804ccd21", 128, TestName = "{m}(StatusIsUnsigned)")]
  public void ABodyOfMoves_EndsWithItsStatus(string bytes, int status) {
    using var scratch = new BinaryTesting();
    var result = DosComExitRecovery.Recover(Manifest(scratch, Convert.FromHexString(bytes)));
    Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Problems));
    Assert.That(IrInterpreter.Call(result.Value!, DosComExitRecovery.Function, []), Is.EqualTo(status));
  }

  [TestCase("cd21", "PLY3647", "0100:0100: INT 21h with no known AX is outside the DOS COM exit-status recovery profile", TestName = "{m}(UnknownService)")]
  [TestCase("b80009cd21", "PLY3647", "0100:0103: INT 21h function 09h is outside", TestName = "{m}(WrongFunction)")]
  [TestCase("b82a4ccd20", "PLY3647", "0100:0103: INT 20h is outside", TestName = "{m}(WrongVector)")]
  [TestCase("b90100c3", "PLY3647", "0100:0100: a move to CX is outside", TestName = "{m}(MoveToAnotherRegister)")]
  [TestCase("b82a4cc3", "PLY3647", "0100:0103: a near return is outside", TestName = "{m}(NearReturn)")]
  [TestCase("66", "PLY3602", "0100:0100: opcode 0x66", TestName = "{m}(UndecodableOpcode)")]
  [TestCase("cd", "PLY3603", "0100:0100: instruction is truncated after 1 byte(s)", TestName = "{m}(TruncatedInterrupt)")]
  [TestCase("b82a4c", "PLY3603", "0100:0103: instruction is truncated after 0 byte(s)", TestName = "{m}(EndBeforeTheExit)")]
  public void AnInstructionOutsideTheProfile_IsRefused(string bytes, string code, string message) {
    using var scratch = new BinaryTesting();
    Refused(DosComExitRecovery.Recover(Manifest(scratch, Convert.FromHexString(bytes))), code, message);
  }

  /// <summary>The segment is the load address's paragraph less the PSP, as DOS would have set it.</summary>
  [Test]
  public void TheSegment_ComesFromTheLoadAddress() {
    using var scratch = new BinaryTesting();
    Refused(DosComExitRecovery.Recover(Manifest(scratch, [0xc3], "0x2000")), "PLY3647", "01F0:0100: a near return");
  }

  [Test]
  public void AMissingImage_IsTheLoadersDiagnostic() {
    using var scratch = new BinaryTesting();
    var manifest = Manifest(scratch, [0xc3]);
    File.Delete(manifest.ResolvedImagePath);
    Refused(DosComExitRecovery.Recover(manifest), "PLY0004", "");
  }

  [Test]
  public void AnImageOutsideTheComProfile_IsTheLoadersDiagnostic() {
    using var scratch = new BinaryTesting();
    Refused(DosComExitRecovery.Recover(Manifest(scratch, [0xb8, 0x2a, 0x4c, 0xcd, 0x21], "0x1108")), "PLY4055", "paragraph");
  }

  [Test]
  public void AnotherContainer_IsRefusedBeforeLoading() {
    using var scratch = new BinaryTesting();
    Refused(DosComExitRecovery.Recover(Manifest(scratch, [0xb8, 0x2a, 0x4c, 0xcd, 0x21], container: "raw")), "PLY4057",
      "manifest states container 'raw' but the DOS COM exit-status recovery states 'com'");
  }

  [Test]
  public void AnEntryElsewhere_IsAContradiction() {
    using var scratch = new BinaryTesting();
    Refused(DosComExitRecovery.Recover(Manifest(scratch, [0xb8, 0x2a, 0x4c, 0xcd, 0x21], entry: "0x1103")), "PLY4057",
      "manifest states entry 'start' '0x00001103' but the DOS COM profile states '0x00001100'");
  }

  [Test]
  public void NoManifest_Throws()
    => Assert.That(() => DosComExitRecovery.Recover(null!), Throws.ArgumentNullException);

  private static BinaryManifest Manifest(BinaryTesting scratch, byte[] bytes, string address = "0x1100", string container = "com", string? entry = null) {
    scratch.Write("PROGRAM.COM", bytes);
    var json = new JsonObject {
      ["schemaVersion"] = 1,
      ["image"] = new JsonObject { ["path"] = "PROGRAM.COM", ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(bytes)) },
      ["container"] = container,
      ["isa"] = "i8086",
      ["mode"] = "real16",
      ["loadAddress"] = address,
      ["entries"] = new JsonArray(new JsonObject { ["name"] = "start", ["address"] = entry ?? address, ["abi"] = "dos () -> u8" })
    };
    var result = BinaryManifest.Load(scratch.Write("program.json", json.ToJsonString()));
    Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Problems));
    return result.Value!;
  }

  private static void Refused(BinaryResult<IrModule> result, string code, string message) {
    Assert.That(result.Value, Is.Null);
    var problem = result.Problems.First();
    Assert.That(problem.Code, Is.EqualTo(code), problem.ToString());
    Assert.That(problem.Message, Does.Contain(message));
  }

}
