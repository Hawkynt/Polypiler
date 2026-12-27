using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Backends.JavaScript;
using Polypiler.Core.Backends.Perl;
using Polypiler.Core.Backends.Python;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Core.Optimize;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.JavaScript;

/// <summary>
/// Secure random bytes (#2687): <c>crypto.getRandomValues</c> fills a Uint8Array, or a view of one, from the host operation
/// <see cref="IrHostOp.SecureRandomBytes"/>, and the probes a file runs to find the global object and its Web Crypto object
/// are decided as node decides them. <c>secureRandomBytes</c> is the shape of <c>OpCodes.SecureRandomBytes</c> in the Cipher
/// corpus. The expected values are node's.
/// </summary>
[TestFixture]
public sealed class JavaScriptSecureRandomTests {

  private const string Source = """
    function secureRandomBytes(count) {
      if (count < 0 || Math.floor(count) !== count)
        throw new RangeError('SecureRandomBytes: count must be a non-negative integer');
      const result = new Array(count);
      if (count === 0) return result;
      const root = typeof globalThis !== 'undefined' ? globalThis : global;
      const webCrypto = root && root.crypto && typeof root.crypto.getRandomValues === 'function' ? root.crypto : null;
      let bytes = null;
      if (webCrypto) {
        bytes = new Uint8Array(count);
        for (let offset = 0; offset < count; offset += 65536)
          webCrypto.getRandomValues(bytes.subarray(offset, Math.min(count, offset + 65536)));
      } else if (typeof require === 'function') {
        bytes = require('crypto').randomBytes(count);
      } else {
        throw new Error('no secure random source');
      }
      for (let i = 0; i < count; ++i) result[i] = bytes[i];
      return result;
    }
    export function size(n) { return secureRandomBytes(n).length; }
    export function bytes(n) { const drawn = secureRandomBytes(n); let inside = 0; for (let i = 0; i < drawn.length; ++i) if (drawn[i] >= 0 && drawn[i] <= 255 && Math.floor(drawn[i]) === drawn[i]) ++inside; return inside; }
    export function differ() { const a = secureRandomBytes(32); const b = secureRandomBytes(32); for (let i = 0; i < 32; ++i) if (a[i] !== b[i]) return 1; return 0; }
    export function direct(n) { const b = new Uint8Array(n); crypto.getRandomValues(b); return b.length; }
    export function filled() { return globalThis.crypto.getRandomValues(new Uint8Array(4)).length; }
    export function probes() { return (typeof window === 'undefined' ? 1 : 0) + (typeof self === 'undefined' ? 2 : 0) + (typeof global === 'object' ? 4 : 0) + (typeof globalThis === 'object' ? 8 : 0); }
    """;

  private static IrModule _module = null!;
  private static GeneratedCSharp _compiled = null!;

  [OneTimeSetUp]
  public static void Import() {
    _module = Imported(Source);
    _compiled = GeneratedCSharp.Compile(LegalizedCSharp.Emit(_module, CSharpProfile.Default)[0].Content, false);
  }

  private static IrModule Imported(string source) {
    var result = JavaScriptFrontend.Import("secure.mjs", source);
    Assert.That(result.Diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error), Is.Empty, string.Join("; ", result.Diagnostics));
    Assert.That(IrVerifier.Verify(result.Module!), Is.Empty);
    return result.Module!;
  }

  private static FixedHost Host() => new([], new Dictionary<string, string>());

  private static object? Interpret(string function, params object[] arguments) => IrInterpreter.InstantiateHosted(_module, Host()).Call(function, arguments);

  private static object? Compiled(string function, params object[] arguments) {
    try {
      return _compiled.Method(function).Invoke(null, arguments);
    } catch (TargetInvocationException thrown) {
      throw thrown.InnerException!;
    }
  }

  private static int SecureDraws(IrModule module)
    => module.Functions.SelectMany(function => IrTree.Nodes(function.Body)).OfType<IrHost>().Count(operation => operation.Op == IrHostOp.SecureRandomBytes);

  /// <summary>
  /// Happy path and boundaries: as many bytes as asked, none and one, the 65536 bytes of one fill and the one more that takes a
  /// second, each a whole number from 0 to 255; two draws differ.
  /// </summary>
  [TestCase("size", 0.0, 0.0)]
  [TestCase("size", 1.0, 1.0)]
  [TestCase("size", 65536.0, 65536.0)]
  [TestCase("size", 65537.0, 65537.0)]
  [TestCase("size", 70000.0, 70000.0)]
  [TestCase("bytes", 300.0, 300.0)]
  [TestCase("direct", 65536.0, 65536.0)]
  [TestCase("differ", null, 1.0)]
  [TestCase("filled", null, 4.0)]
  [TestCase("probes", null, 15.0)]
  public void SecureBytes_AreNodes(string function, double? argument, double expected) {
    object[] given = argument is { } value ? [value] : [];
    Assert.That(System.Convert.ToDouble(Interpret(function, given)), Is.EqualTo(expected));
    Assert.That(System.Convert.ToDouble(Compiled(function, given)), Is.EqualTo(expected));
  }

  /// <summary>Error paths: a negative or fractional count throws the RangeError of the function, more than 65536 bytes at once the QuotaExceededError of Web Crypto.</summary>
  [TestCase("size", -1.0, "count must be a non-negative integer")]
  [TestCase("size", 1.5, "count must be a non-negative integer")]
  [TestCase("direct", 65537.0, "QuotaExceededError")]
  public void ABadCount_Throws(string function, double argument, string message) {
    Assert.That(() => Interpret(function, argument), Throws.Exception.With.Message.Contains(message));
    Assert.That(() => Compiled(function, argument), Throws.Exception.With.Message.Contains(message));
  }

  /// <summary>The probes leave no read of the global object: only the draws of the host, one in the helper and two in the direct calls.</summary>
  [Test]
  public void TheProbes_LeaveTheDraws()
    => Assert.That(SecureDraws(_module), Is.EqualTo(3));

  /// <summary>The operation: a u8[] of one i32 operand, which reads and moves the random source and is never free of effects.</summary>
  [Test]
  public void TheOperation_IsAnEffectfulArrayOfBytes() {
    var draw = new IrHost(IrHostOp.SecureRandomBytes, IrType.Array(IrType.U8), [new IrConst(IrType.I32, 4L)]);
    Assert.That((IrHostOperations.TypeOf(IrHostOp.SecureRandomBytes), IrHostOperations.OperandsOf(IrHostOp.SecureRandomBytes).Single(), IrHostOperations.Name(IrHostOp.SecureRandomBytes)),
      Is.EqualTo((IrType.Array(IrType.U8), IrType.I32, "HostSecureRandomBytes")));
    Assert.That(IrHostOperations.Problem(draw), Is.Null);
    Assert.That(IrPurity.IsSideEffectFreeNode(draw), Is.False);
    var effects = IrHostEffects.Of(draw);
    Assert.That((effects.Reads.Single(), effects.Writes.Single()), Is.EqualTo((IrResources.Of(IrResourceKind.Random), IrResources.Of(IrResourceKind.Random))));
  }

  /// <summary>Error paths of the verifier: no operand, an operand of another type, and another type of the result.</summary>
  [Test]
  public void TheVerifier_RefusesAWrongDraw() {
    Assert.That(IrHostOperations.Problem(new IrHost(IrHostOp.SecureRandomBytes, IrType.Array(IrType.U8), [])), Does.Contain("HostSecureRandomBytes takes 1 operands, not 0"));
    Assert.That(IrHostOperations.Problem(new IrHost(IrHostOp.SecureRandomBytes, IrType.Array(IrType.U8), [new IrConst(IrType.F64, 1)])), Does.Contain("HostSecureRandomBytes of a f64, expected a i32"));
    Assert.That(IrHostOperations.Problem(new IrHost(IrHostOp.SecureRandomBytes, IrType.Array(IrType.I32), [new IrConst(IrType.I32, 1L)])), Does.Contain("HostSecureRandomBytes has the type i32[], expected u8[]"));
  }

  /// <summary>Boundaries of the interpreter: no bytes, and a negative count, which traps as the length of an array does.</summary>
  [Test]
  public void TheInterpreter_DrawsNoneOrTraps() {
    static IrModule Drawing(long count) => new("M", [new IrFunction("f", true, IrType.I32, [], [],
      new IrBlock([new IrReturn(new IrArrayLength(new IrHost(IrHostOp.SecureRandomBytes, IrType.Array(IrType.U8), [new IrConst(IrType.I32, count)])))]))]);
    Assert.That(IrInterpreter.InstantiateHosted(Drawing(0), Host()).Call("f", []), Is.EqualTo(0));
    Assert.That(() => IrInterpreter.InstantiateHosted(Drawing(-1), Host()).Call("f", []), Throws.InstanceOf<IrTrapException>().With.Property(nameof(IrTrapException.Trap)).EqualTo(IrTrap.IntegerOverflow));
  }

  /// <summary>The module format keeps the draws, and the optimizer drops none of them.</summary>
  [Test]
  public void TheFormatAndTheOptimizer_KeepEveryDraw() {
    Assert.That(SecureDraws(IrModuleFormat.Read(IrModuleFormat.Write(_module))), Is.EqualTo(3));
    Assert.That(SecureDraws(Optimizer.Run(_module, new OptimizerOptions()).Module), Is.EqualTo(3));
  }

  /// <summary>Error path: a typed array of other elements than bytes is refused by name.</summary>
  [Test]
  public void WordsToFill_AreRefused() {
    var result = JavaScriptFrontend.Import("words.mjs", "export function f() { const w = new Uint32Array(2); crypto.getRandomValues(w); return w.length; }");
    Assert.That(result.Module, Is.Null);
    Assert.That(string.Join("\n", result.Diagnostics), Does.Contain("crypto.getRandomValues of"));
  }

  /// <summary>Equivalence classes: a file's own binding of crypto, window or root is no probe of the host, and keeps what it says.</summary>
  [TestCase("class C { getRandomValues(a) { a[0] = 7; return a; } }\nexport function f() { const crypto = new C(); const b = new Uint8Array(2); crypto.getRandomValues(b); return b[0]; }", 7.0)]
  [TestCase("export function f() { const window = 3; return typeof window === 'number' ? 1 : 0; }", 1.0)]
  [TestCase("function g(root) { return root + 1; }\nexport function f() { const root = globalThis; return g(2) + (typeof root === 'object' ? 10 : 0); }", 13.0)]
  public void AFilesOwnBinding_IsNoProbe(string source, double expected) {
    var module = Imported(source);
    Assert.That(SecureDraws(module), Is.Zero);
    Assert.That(System.Convert.ToDouble(IrInterpreter.InstantiateHosted(module, Host()).Call("f", [])), Is.EqualTo(expected));
  }

  private const string Probes = """
    export function not() { return !globalThis ? 1 : 2; }
    export function or() { return typeof (globalThis || 5) === 'object' ? 1 : 0; }
    export function and() { return typeof (globalThis && globalThis.crypto) === 'object' ? 1 : 0; }
    export function nullish() { return typeof (globalThis ?? 3) === 'object' ? 1 : 0; }
    export function falseFirst() { return (typeof window === 'object' && typeof self === 'object') ? 1 : 0; }
    export function falseOr() { return (typeof window === 'object' || typeof global === 'object') ? 1 : 0; }
    export function otherwise() { return typeof window !== 'undefined' ? 1 : 2; }
    export function noElse() { let n = 1; if (typeof window === 'object') n = 5; return n; }
    export function withElse() { let n = 1; if (typeof self === 'object') n = 5; else n = 7; return n; }
    export function loose() { return (typeof global == 'object' ? 1 : 0) + (typeof global != 'object' ? 2 : 0); }
    export function element() { const a = [1, 2]; return a[1] + (typeof window === 'undefined' ? 0 : 1); }
    export function property() { const o = { root: 3, crypto: 0 }; const root = globalThis; if (o.crypto) return 9; return o.root + (typeof root === 'object' ? 10 : 0); }
    export function named() { const c = globalThis.crypto; const b = new Uint8Array(3); c.getRandomValues(b); return b.length; }
    export function method() { const o = { getRandomValues: 1 }; return typeof window === 'undefined' ? o.getRandomValues : 0; }
    """;

  /// <summary>
  /// Equivalence classes of the folding: a negation, ||, &amp;&amp; and ?? of the host's objects and of decided tests, a ?: and an
  /// if without and with an else whose test is false, the loose comparisons, an element and a property of the file next to a
  /// probe, a constant naming the crypto object, and a property getRandomValues of the file's own object.
  /// </summary>
  [TestCase("not", 2.0)]
  [TestCase("or", 1.0)]
  [TestCase("and", 1.0)]
  [TestCase("nullish", 1.0)]
  [TestCase("falseFirst", 0.0)]
  [TestCase("falseOr", 1.0)]
  [TestCase("otherwise", 2.0)]
  [TestCase("noElse", 1.0)]
  [TestCase("withElse", 7.0)]
  [TestCase("loose", 1.0)]
  [TestCase("element", 2.0)]
  [TestCase("property", 13.0)]
  [TestCase("named", 3.0)]
  [TestCase("method", 1.0)]
  public void TheProbes_FoldAsNodeDecidesThem(string function, double expected) {
    var module = Imported(Probes);
    Assert.That(System.Convert.ToDouble(IrInterpreter.InstantiateHosted(module, Host()).Call(function, [])), Is.EqualTo(expected));
  }

  /// <summary>Error path: a constant of the global object whose name a later block declares again stays a read of the global object, which is refused.</summary>
  [Test]
  public void AConstantDeclaredAgain_StaysARead() {
    var result = JavaScriptFrontend.Import("again.mjs", "export function f() { const root = globalThis; { const root = 4; } return typeof root === 'object' ? 1 : 0; }");
    Assert.That(result.Module, Is.Null);
    Assert.That(string.Join("\n", result.Diagnostics), Does.Contain("globalThis"));
  }

  /// <summary>A draw the backends write: the number of bytes of <c>n</c> secure ones.</summary>
  private static IrModule DrawOnly() {
    var count = new IrLocal("n", IrType.I32);
    return new IrModule("M", [new IrFunction("f", true, IrType.I32, [count], [],
      new IrBlock([new IrReturn(new IrArrayLength(new IrHost(IrHostOp.SecureRandomBytes, IrType.Array(IrType.U8), [new IrLocalRef(count)])))]))]);
  }

  /// <summary>JavaScript draws from node's crypto: a Uint8Array where the profile has one, an Array otherwise.</summary>
  [TestCase("es5", "Array.prototype.slice.call(bytes)")]
  [TestCase("es2022", "new Uint8Array(bytes)")]
  public void JavaScript_DrawsFromNodesCrypto(string level, string made) {
    var profile = JavaScriptProfile.Parse(level, "cjs", null);
    Assert.That(LegalizedJavaScript.Check(DrawOnly(), profile), Is.Empty);
    var text = LegalizedJavaScript.Emit(DrawOnly(), profile).Single().Content;
    Assert.That(text, Does.Contain("process.getBuiltinModule(\"crypto\").randomBytes(count)").And.Contain(made));
    Assert.That(GeneratedJavaScript.Problems(text, profile), Is.Empty, text);
  }

  /// <summary>Python, Perl and Rust read the system's source: os.urandom, /dev/urandom, without a crate.</summary>
  [Test]
  public void OtherBackends_ReadTheSystemsSource() {
    Assert.That(PythonEmitter.Check(DrawOnly(), PythonProfile.Default), Is.Empty);
    Assert.That(PythonEmitter.Emit(DrawOnly()).Single().Content, Does.Contain("import os").And.Contain("os.urandom(_ply_length(count))"));
    Assert.That(PerlEmitter.Check(DrawOnly()), Is.Empty);
    Assert.That(PerlEmitter.Emit(DrawOnly()).Single().Content, Does.Contain("sub _ply_host_secure").And.Contain("/dev/urandom"));
    Assert.That(RustEmitter.Check(DrawOnly(), RustProfile.Default), Is.Empty);
    Assert.That(string.Join("\n", RustEmitter.Emit(DrawOnly(), RustProfile.Default).Select(file => file.Content)), Does.Contain("std::fs::File::open(\"/dev/urandom\")").And.Contain("read_exact"));
  }

  private static IEnumerable<CSharpProfile> CSharpProfiles => [CSharpProfile.Net20, CSharpProfile.Net100];

  /// <summary>Boundaries of the profiles: the oldest and the newest compiler accept the draw.</summary>
  [TestCaseSource(nameof(CSharpProfiles))]
  [Category("Slow")]
  public void CSharp_TheOldestAndNewestProfile_AcceptTheDraw(CSharpProfile profile) {
    var text = LegalizedCSharp.Emit(DrawOnly(), profile)[0].Content;
    Assert.That(text, Does.Contain("RandomNumberGenerator.Create().GetBytes(bytes)"));
    Assert.That(GeneratedCSharp.ComplaintsFor(text, profile.Name, profile.LanguageVersionName), Is.Empty, text);
  }

}
