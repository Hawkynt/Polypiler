using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.Rust;
using Polypiler.Core.Frontends.Cpp;
using Polypiler.Core.Optimize;

namespace Polypiler.Tests.VolatileAccess;

public sealed partial class VolatileTargetTests {

  // ---------------------------------------------------------------- Rust (#2048)

  private static RustProfile Unsafe => RustProfile.Rust2024.WithUnsafe(true);

  /// <summary>
  /// The scenario and test design rows 1 and 2: the loop of poll reads through ply_volatile_get, send writes twice
  /// through ply_volatile_set, peek reads a read-only view without <c>&amp;mut</c>; the two spelling functions are
  /// the only ones that allow unsafe code, each use is a line of the ledger and the root denies unsafe code.
  /// </summary>
  [Test]
  public void Rust_TheAccesses_AreTheVolatileSpellingFunctions() {
    var module = Imported();
    Assert.That(RustCrates.Check(module, Unsafe), Is.Empty);
    var files = RustCrates.Emit(module, Unsafe, level: OptimizationLevel.None);
    var text = RustCrates.ModuleText(files);
    var root = RustCrates.Text(files, "src/lib.rs");
    // Each unsafe block is one call that fits its line, which rustfmt keeps on it.
    Assert.That(text, Does.Contain("    unsafe { core::ptr::read_volatile(&s[i]) }\n").And.Contain("    unsafe { core::ptr::write_volatile(&mut s[i], v) };\n"), text);
    Assert.That(text.Split("#[allow(unsafe_code)]").Length - 1, Is.EqualTo(2), text);
    Assert.That(text.Split("ply_volatile_set(reg, 0, 4").Length - 1, Is.EqualTo(2), text);
    Assert.That(text, Does.Match(@"while [^\n]*ply_volatile_get\(status, 0\)"), text);
    Assert.That(text, Does.Contain("pub fn peek(status: &[i32]"), text);
    Assert.That(root, Does.Contain("#![deny(unsafe_code)]"));
    Assert.That(root, Does.Contain("//! Unsafe code: ply_volatile_get, for the volatile access in the function 'poll'; the crate passes Miri."));
    Assert.That(root, Does.Contain("//! Unsafe code: ply_volatile_set, for the volatile access in the function 'send'; the crate passes Miri."));
    Assert.That(RustEmitter.UnsafeLedger(RustCrates.Legalized(module, Unsafe), Unsafe).Select(use => (use.Helper, use.Function)),
      Is.EqualTo(new[] { ("ply_volatile_get", "poll"), ("ply_volatile_set", "send"), ("ply_volatile_get", "peek") }));
  }

  /// <summary>Without allowUnsafe a volatile access is refused, as a mutable overlay is (#460), once per function.</summary>
  [Test]
  public void Rust_WithoutUnsafe_RefusesTheVolatileAccess() {
    var problems = RustCrates.Check(Imported());
    Assert.That(problems.Select(problem => $"{problem.Code}: {problem.Message}"), Is.EqualTo(new[] {
      "PLY1567: volatile access in 'poll' requires unsafe Rust; the target profile sets allowUnsafe to false",
      "PLY1567: volatile access in 'send' requires unsafe Rust; the target profile sets allowUnsafe to false",
      "PLY1567: volatile access in 'peek' requires unsafe Rust; the target profile sets allowUnsafe to false"
    }));
  }

  /// <summary>Test design row 5: a plain view needs no unsafe code, and the crate keeps forbid(unsafe_code).</summary>
  [Test]
  public void Rust_APlainView_KeepsForbid() {
    var files = RustCrates.Emit(CppFrontend.Import("plain.cpp", "int f(int* p, int i) { p[i] = 4; return p[i]; }").Module!, Unsafe);
    Assert.That(RustCrates.Text(files, "src/lib.rs"), Does.Contain("#![forbid(unsafe_code)]"));
    Assert.That(RustCrates.ModuleText(files), Does.Not.Contain("unsafe"));
  }

  /// <summary>Under the trap policy result the check is the element's error, handed on from the spelling function.</summary>
  [Test]
  public void Rust_UnderTheResultPolicy_TheCheckIsTheError() {
    var profile = Unsafe.WithTrapPolicy(RustTrapPolicy.Result);
    var text = RustCrates.ModuleText(RustCrates.Emit(Imported(), profile, level: OptimizationLevel.None));
    Assert.That(text, Does.Contain("core::ptr::read_volatile(&*s.get(i).ok_or(").And.Contain("ply_volatile_get(status, 0)?"), text);
  }

  /// <summary>A stored value that reads the view again is bound before the call that borrows the view exclusively.</summary>
  [Test]
  public void Rust_AValueThatReadsTheView_IsBoundFirst() {
    var text = RustCrates.ModuleText(RustCrates.Emit(CppFrontend.Import("bump.cpp", "void bump(volatile int* p, int i) { p[i + 1] = p[i] + 1; }").Module!, Unsafe, level: OptimizationLevel.None));
    Assert.That(text, Does.Match(@"let (\w+) = [^\n]*ply_volatile_get\(p, [^\n]*\n\s*ply_volatile_set\(p, \w+, \1\)"), text);
  }

}
