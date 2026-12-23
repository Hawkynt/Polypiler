using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using NUnit.Framework;
using Polypiler.Core;
using Polypiler.Core.Backends.DosCom;
using Polypiler.Core.BinaryFormats;
using Polypiler.Core.Frontends.Perl;
using Polypiler.Core.IR;
using Polypiler.Core.MachineSemantics.X86.RealMode;
using Polypiler.Core.Recovery.Dos;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.DosCom;

/// <summary>
/// #1652: the declared status of a parameterless <c>i32</c> entry emitted as the five bytes of an 8086
/// DOS COM program, held to the bytes NASM assembles from <c>EXIT.ASM</c> and read back through the COM
/// loader, the typed 8086 decoder and the exit-status recovery; every entry outside the profile refused
/// with <c>PLY3648</c> and no artifact.
/// </summary>
[TestFixture]
public sealed class DosComExitEmitterTests {

  /// <summary>The fixtures of the issue.</summary>
  public static readonly string Fixtures = Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "retro", "x86-16", "exit-emit");

  private static readonly Lazy<IReadOnlyDictionary<int, string>> _nasm = new(() => File.ReadAllLines(Path.Combine(Fixtures, "golden", "nasm-statuses.txt"))
    .Select(line => line.Split(' ', 2))
    .ToDictionary(fields => int.Parse(fields[0], CultureInfo.InvariantCulture), fields => fields[1]));

  private string _scratch = null!;

  [SetUp]
  public void SetUp() => this._scratch = Directory.CreateTempSubdirectory("polypiler-com-emit-").FullName;

  [TearDown]
  public void TearDown() => Directory.Delete(this._scratch, true);

  #region happy path

  /// <summary>Test design "Real Perl import": the pinned Perl input under its contract is the five bytes of <c>PLYRC.COM</c>.</summary>
  [Test]
  public void ThePerlEntry_IsThePinnedExitProgram() {
    var module = Imported(File.ReadAllText(Path.Combine(Fixtures, "RUN.PL")), File.ReadAllText(Path.Combine(Fixtures, "RUN.CONTRACT")));
    var result = DosComExitEmitter.Emit(module, "Run");
    Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Problems));
    var pinned = File.ReadAllBytes(Path.Combine(PrototypeFixture.RepositoryRoot, "tests", "fixtures", "batch", "dos622", "PLYRC.COM"));
    Assert.Multiple(() => {
      Assert.That(Convert.ToHexStringLower(SHA256.HashData(pinned)), Is.EqualTo("ef892afebf7fabb6142f6f024536a9c51bc48f3b2158a060c7ba1eae0dcaa956"));
      Assert.That(result.Value!.Path, Is.EqualTo(DosComExitEmitter.Artifact));
      Assert.That(result.Value.Content, Is.Empty);
      Assert.That(result.Value.BinaryContent, Is.EqualTo(pinned));
      Assert.That(result.Problems, Is.Empty);
    });
  }

  /// <summary>Test design "All byte values" and "Lower and upper boundaries": every status is the bytes NASM assembles and reads back as itself.</summary>
  [Test]
  public void EveryStatus_IsTheNasmProgramAndReadsBack([Range(0, DosComExitEmitter.MaxStatus)] int status) {
    var result = DosComExitEmitter.Emit(Literal(status), "Run");
    Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Problems));
    var bytes = result.Value!.BinaryContent!;
    Assert.Multiple(() => {
      Assert.That(Convert.ToHexString(bytes), Is.EqualTo(_nasm.Value[status].Replace(" ", "", StringComparison.Ordinal)));
      Assert.That(this.ReadBack(bytes), Is.EqualTo(status));
    });
  }

  /// <summary>The typed 8086 decoder reads the emitted exit routine as NASM's disassembler writes it.</summary>
  [Test]
  public void TheDecoder_ReadsTheExitRoutine() {
    var image = this.Loaded(DosComExitEmitter.Program(42));
    var decoder = new X86RealModeDecoder();
    var problems = new DiagnosticBag();
    var move = decoder.Decode(image, 0x100, 0x100, problems)!.Value;
    var exit = decoder.Decode(image, 0x100, 0x103, problems)!.Value;
    Assert.Multiple(() => {
      Assert.That(problems.Items, Is.Empty);
      Assert.That((move.Mnemonic, move.Op1, move.Op2, move.Bytes.Length), Is.EqualTo((X86Mnemonic.Mov, (X86Operand)new X86Operand.Reg16(X86Register16.Ax), (X86Operand)new X86Operand.Imm16(0x4c2a), 3)));
      Assert.That((exit.Mnemonic, exit.Op1, exit.Bytes.Length), Is.EqualTo((X86Mnemonic.Int, (X86Operand)new X86Operand.Imm8(0x21), 2)));
    });
  }

  /// <summary>Emission evaluates nothing: emitting twice gives equal artifacts.</summary>
  [Test]
  public void Emission_IsDeterministic() {
    var first = DosComExitEmitter.Emit(Literal(7), "Run").Value;
    var second = DosComExitEmitter.Emit(Literal(7), "Run").Value;
    Assert.That((first!.Path, first.BinaryContent), Is.EqualTo((second!.Path, second.BinaryContent)));
  }

  #endregion

  #region refusals

  /// <summary>Test design "Out-of-range status": no status is saturated or wrapped.</summary>
  [TestCase(-1, "the status -1 is outside 0 to 255")]
  [TestCase(256, "the status 256 is outside 0 to 255")]
  [TestCase(int.MinValue, "the status -2147483648 is outside 0 to 255")]
  [TestCase(int.MaxValue, "the status 2147483647 is outside 0 to 255")]
  public void AStatusOutsideTheByte_IsRefused(int status, string reason) => Refused(Literal(status), "Run", reason);

  /// <summary>The Perl entry that returns 256 is refused after a correct import.</summary>
  [Test]
  public void ThePerlEntryReturning256_IsRefused()
    => Refused(Imported("use strict; use warnings; sub Run { return 256; }\n", "Run.return: i32\n"), "Run", "the status 256 is outside 0 to 255");

  [Test]
  public void AnAbsentEntry_IsRefused() => Refused(Literal(1), "Main", "the module has no such function");

  [Test]
  public void AnEntryWithAParameter_IsRefused() {
    var x = new IrLocal("x", IrType.I32);
    Refused(Module(new IrFunction("Run", true, IrType.I32, [x], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 1))]))), "Run", "it takes 1 parameter(s)");
  }

  [TestCase("i64")]
  [TestCase("u8")]
  [TestCase("i16")]
  public void ANonI32Result_IsRefused(string name) {
    var type = name switch { "i64" => IrType.I64, "u8" => IrType.U8, _ => IrType.I16 };
    Refused(Module(new IrFunction("Run", true, type, [], [], new IrBlock([new IrReturn(new IrConst(type, 1))]))), "Run", $"it returns {type}, not i32");
  }

  [Test]
  public void AVoidEntry_IsRefused()
    => Refused(Module(new IrFunction("Run", true, IrType.Void, [], [], new IrBlock([new IrReturn(null)]))), "Run", "it returns void, not i32");

  /// <summary>Test design "runtime computation": a status computed at run time is not evaluated during emission.</summary>
  [Test]
  public void AComputedStatus_IsRefused()
    => Refused(Module(Entry(new IrBinary(IrBinaryOp.Add, new IrConst(IrType.I32, 40), new IrConst(IrType.I32, 2)))), "Run", "its body is not one return of a literal");

  /// <summary>Test design "reachable side effect": a call before the return is an operation the profile does not emit.</summary>
  [Test]
  public void ASideEffectBeforeTheReturn_IsRefused() {
    var effect = new IrFunction("Effect", false, IrType.I32, [], [], new IrBlock([new IrReturn(new IrConst(IrType.I32, 0))]));
    var run = new IrFunction("Run", true, IrType.I32, [], [], new IrBlock([new IrExprStmt(new IrCall("Effect", IrType.I32, [])), new IrReturn(new IrConst(IrType.I32, 1))]));
    Refused(new IrModule("m", [effect, run]), "Run", "its body is not one return of a literal");
  }

  [Test]
  public void AModuleInitializer_IsRefused() {
    var init = new IrFunction("init", false, IrType.Void, [], [], new IrBlock([new IrReturn(null)]));
    Refused(new IrModule("m", [init, Entry(new IrConst(IrType.I32, 1))]) { Initializer = "init" }, "Run", "the module initializer 'init' runs before it");
  }

  /// <summary>Test design "Invalid upstream result": an ill-typed literal return keeps the verifier's diagnostic and gives no artifact.</summary>
  [Test]
  public void AnIllTypedReturn_KeepsTheVerifierDiagnostic() {
    var module = Module(Entry(new IrConst(IrType.I64, 42)));
    var expected = IrVerifier.Verify(module);
    var result = DosComExitEmitter.Emit(module, "Run");
    Assert.Multiple(() => {
      Assert.That(expected, Is.Not.Empty);
      Assert.That(result.Value, Is.Null);
      Assert.That(result.Problems, Is.EqualTo(expected));
      Assert.That(result.Problems.Select(problem => problem.Code), Has.None.EqualTo("PLY3648"));
    });
  }

  /// <summary>Test design "Invalid upstream result": a Perl expression the frontend refuses never reaches the emitter.</summary>
  [Test]
  public void AnUnsupportedPerlExpression_KeepsTheFrontendDiagnostic() {
    var imported = PerlFrontend.Import("RUN.PL", "use strict; use warnings; sub Run { my $s = \"abc\"; return $s =~ /b/ ? 1 : 2; }\n", new PerlImportOptions { Contracts = "Run.return: i32\n" });
    Assert.Multiple(() => {
      Assert.That(imported.Module, Is.Null);
      Assert.That(imported.Diagnostics.Select(problem => problem.Code), Has.All.StartWith("PLY17"));
    });
  }

  [Test]
  public void NullArguments_AreRejected() {
    Assert.Throws<ArgumentNullException>(() => DosComExitEmitter.Emit(null!, "Run"));
    Assert.Throws<ArgumentNullException>(() => DosComExitEmitter.Emit(Literal(0), null!));
  }

  [Test]
  public void TheDiagnostic_IsAnUnsupportedConstructError()
    => Assert.That((DosComExitEmitter.Unsupported.Code, DosComExitEmitter.Unsupported.Severity, DosComExitEmitter.Unsupported.ExitCode), Is.EqualTo(("PLY3648", DiagnosticSeverity.Error, ExitCode.UnsupportedConstruct)));

  #endregion

  #region helpers

  /// <summary>Imports a Perl source under a contract through the normal frontend.</summary>
  public static IrModule Imported(string source, string contract) {
    var imported = PerlFrontend.Import("RUN.PL", source, new PerlImportOptions { Contracts = contract });
    Assert.That(imported.Module, Is.Not.Null, string.Join("\n", imported.Diagnostics));
    return imported.Module!;
  }

  private static IrFunction Entry(IrExpr value) => new("Run", true, IrType.I32, [], [], new IrBlock([new IrReturn(value)]));

  private static IrModule Module(IrFunction entry) => new("m", [entry]);

  private static IrModule Literal(int status) => Module(Entry(new IrConst(IrType.I32, status)));

  private static void Refused(IrModule module, string entry, string reason) {
    var result = DosComExitEmitter.Emit(module, entry);
    Assert.That(result.Value, Is.Null);
    var problem = result.Problems.Single();
    Assert.Multiple(() => {
      Assert.That(problem.Code, Is.EqualTo("PLY3648"));
      Assert.That(problem.Message, Does.StartWith($"entry '{entry}': {reason}; "));
    });
  }

  /// <summary>Loads emitted bytes through the COM loader with an explicit manifest and recovers the status they end with.</summary>
  private int ReadBack(byte[] bytes) {
    var manifest = this.Manifest(bytes);
    var recovered = DosComExitRecovery.Recover(manifest);
    Assert.That(recovered.Succeeded, Is.True, string.Join("\n", recovered.Problems));
    return Convert.ToInt32(IrInterpreter.Call(recovered.Value!, DosComExitRecovery.Function, []), CultureInfo.InvariantCulture);
  }

  private BinaryImage Loaded(byte[] bytes) {
    var loaded = ImageBuilder.Load(this.Manifest(bytes));
    Assert.That(loaded.Succeeded, Is.True, string.Join("\n", loaded.Problems));
    return loaded.Value!.Image;
  }

  private BinaryManifest Manifest(byte[] bytes) {
    File.WriteAllBytes(Path.Combine(this._scratch, "PROGRAM.COM"), bytes);
    File.WriteAllText(Path.Combine(this._scratch, "program.json"), $$"""
      { "schemaVersion": 1, "image": { "path": "PROGRAM.COM", "sha256": "{{Convert.ToHexStringLower(SHA256.HashData(bytes))}}" },
        "container": "com", "isa": "i8086", "mode": "real16", "loadAddress": "0x1100",
        "entries": [ { "name": "start", "address": "0x1100", "abi": "dos () -> u8" } ] }
      """);
    var manifest = BinaryManifest.Load(Path.Combine(this._scratch, "program.json"));
    Assert.That(manifest.Succeeded, Is.True, string.Join("\n", manifest.Problems));
    return manifest.Value!;
  }

  #endregion

}
