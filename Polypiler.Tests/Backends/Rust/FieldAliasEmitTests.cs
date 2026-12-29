using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A variable that names the array a field of an object holds, <c>var s = this._s;</c>, as Rust writes
/// it: the field's cell borrowed for as long as the variable lives, which is sound only where nothing
/// else in the function touches the field after it; where something does but never gives the field another
/// array, the variable is the field, borrowed where each use stands (#2478) - otherwise refused by name.
/// </summary>
[TestFixture]
public sealed class FieldAliasEmitTests {

  private const string Holder = "public sealed class H { private readonly int[] _s = new int[4]; private int _k; ";

  /// <summary>The holder shared: a second variable holds the object, so the class is an <c>Rc</c> of cells.</summary>
  private const string Shared = " } public static class S { public static int F() { var h = new H(); var g = h; return g.G(); } }";

  /// <summary>The holder single-owner (#1393): a plain struct whose array the variable borrows directly.</summary>
  private const string Single = " } public static class S { public static int F() => new H().G(); }";

  private static string Emitted(string members, string user = Shared) => RustCrates.ModuleText(RustCrates.Emit(PrototypeFixture.Import("Snippet.cs", Holder + members + user)));

  private static string[] Problems(string members, string user = Shared)
    => [.. RustCrates.Check(PrototypeFixture.Import("Snippet.cs", Holder + members + user)).Select(problem => problem.Message)];

  [Test]
  public void AliasThatIsWritten_BorrowsTheCellExclusively() {
    var text = Emitted("public int G() { var s = this._s; s[1] = 5; s[2] = s[1] + _k; Fill(s); return s.Length; } static void Fill(int[] a) => a[0] = 1;");
    Assert.That(text, Does.Contain("let mut s = self.s.borrow_mut();"));
    Assert.That(text, Does.Contain("s[1] = 5;"));
    Assert.That(text, Does.Contain("fill(&mut s[..]);"));
    Assert.That(text, Does.Contain("s.len() as i32"));
  }

  [Test]
  public void AliasOnlyRead_BorrowsTheCellShared() {
    var text = Emitted("public int G() { var s = this._s; var sum = 0; foreach (var v in s) sum += v; return sum + Sum(s); } static int Sum(int[] a) => a[0];");
    Assert.That(text, Does.Contain("let s = self.s.borrow();"));
    Assert.That(text, Does.Contain("for &v in &s[..] {"));
    Assert.That(text, Does.Contain("sum(&s[..])"));
  }

  [Test]
  public void AliasOfAFieldThatMayBeNull_HoldsTheGuardOfItsOption() {
    var text = RustCrates.ModuleText(RustCrates.Emit(PrototypeFixture.Import("Snippet.cs", "public sealed class N { private int[] _s; public void Set(int n) { _s = n == 0 ? null : new int[n]; } "
      + "public int G() { var s = this._s; s[0] = 3; return s[0]; } public int R() { var s = this._s; return s[1]; } } "
      + "public static class S { public static int F(int n) { var h = new N(); var g = h; g.Set(n); return g.G() + h.R(); } }")));
    Assert.That(text, Does.Contain("let mut s = self.s.borrow_mut();\n        ply_non_null_mut(&mut s)[0] = 3;"));
    Assert.That(text, Does.Contain("let s = self.s.borrow();\n        ply_non_null(&s)[1]"));
  }

  [Test]
  public void GuardOfAFieldThatMayBeNull_GivenWhereNullIsTaken_IsTheOptionBorrowed() {
    var text = RustCrates.ModuleText(RustCrates.Emit(PrototypeFixture.Import("Snippet.cs", "public sealed class N { private int[] _s; public void Set(int n) { _s = n == 0 ? null : new int[n]; } "
      + "public int T() { var s = this._s; return First(s) + First(s); } static int First(int[] a) => a == null ? -1 : a.Length; } "
      + "public static class S { public static int F(int n) { var h = new N(); var g = h; g.Set(n); return g.T() + h.T(); } }")));
    Assert.That(text, Does.Contain("let s = self.s.borrow();\n        N::first(s.as_deref()).wrapping_add(N::first(s.as_deref()))"));
  }

  [Test]
  public void GuardOfAFieldThatMayBeNull_LentAsAnArray_IsCheckedWhereItIsLent() {
    var module = JavaScriptFrontend.Import("guard.mjs", """
      class N {
        /** @param {number} n */
        constructor(n) { /** @type {uint8[]|null} */ this.k = n == 0 ? null : [1, 2, 3, 4]; /** @type {number} */ this.c = 0; }
        /** @returns {number} */
        r() { const s = this.k; this.c = this.c + 1; const t = s.slice(1, 3); return t[0] + s.length + this.c; }
      }
      /** @param {number} n @returns {number} */
      export function f(n) { const a = new N(n); const b = a; b.r(); return a.r(); }
      """).Module!;
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("let s = self.k.borrow();"));
    Assert.That(text, Does.Contain("ply_view(\n            ply_non_null(&s).as_slice(),"));
  }

  [Test]
  public void GuardOfAFieldThatMayBeNull_GivenAway_IsRefused()
    => Assert.That(RustCrates.Check(PrototypeFixture.Import("Snippet.cs", "public sealed class N { private int[] _s; private int[] _t; public void Set(int n) { _s = n == 0 ? null : new int[n]; } "
      + "public int T() { var s = this._s; _t = s; return _t == null ? 0 : 1; } } "
      + "public static class S { public static int F(int n) { var h = new N(); var g = h; g.Set(n); return g.T() + h.T(); } }")).Select(problem => problem.Message),
      Has.Some.Contain("'a variable that names a field's array given away as a whole'"));

  [Test]
  public void FieldWrittenBeforeTheAlias_IsAllowed() {
    var text = Emitted("public int G() { this._k = 2; var s = this._s; return s[0] + _k; }");
    Assert.That(text, Does.Contain("let s = self.s.borrow();"));
  }

  [Test]
  public void AliasOfAPlainStruct_BorrowsTheFieldItself() {
    var written = Emitted("public int G() { var s = this._s; s[1] = 5; s[2] = s[1] + _k; Fill(s); return s.Length; } static void Fill(int[] a) => a[0] = 1;", Single);
    Assert.That(written, Does.Contain("pub fn g(&mut self) -> i32 {\n        let s = &mut self.s;"));
    Assert.That(written, Does.Contain("fill(&mut s[..]);"));
    var read = Emitted("public int G() { var s = this._s; var sum = 0; foreach (var v in s) sum += v; return sum + _k; }", Single);
    Assert.That(read, Does.Contain("pub fn g(&self) -> i32 {\n        let s = &self.s;"));
  }

  /// <summary>
  /// A variable of a plain struct's field while the struct is passed on as a whole to a call that does not replace the
  /// field: read as the field where each use stands, since a borrow for the variable's life would hold the struct (#2891).
  /// </summary>
  [Test]
  public void AliasOfAPlainStruct_WhileItsObjectIsPassedOn_IsTheField()
    => Assert.That(Emitted("public int G() { var s = this._s; s[0] = 1; return Other(this) + s[0]; } static int Other(H h) => h._k;", Single),
      Does.Contain("pub fn g(&mut self) -> i32 {\n        self.s[0] = 1;\n        H::other(self).wrapping_add(self.s[0])\n    }"));

  [TestCase("public int G() => Give()[0]; int[] Give() { var s = this._s; return s; }", "'a variable that names a field's array given away as a whole'")]
  public void FieldTouchedWhileTheAliasLives_IsRefused(string members, string construct = "'a variable that names a field's array where the function touches the field otherwise while it lives'")
    => Assert.That(Problems(members), Has.Some.Contain(construct));

  private const string Apply = " static int Apply(System.Func<int, int> f, int v) => f(v);";

  /// <summary>
  /// A call that calls a function value touches what a function value of the module may (#2897): a lambda, one a field holds,
  /// a method group; none of them touches the field, so the alias borrows it (kdf/pbkdf1.js, whose hash calls a callback).
  /// </summary>
  [TestCase("public int G() { var s = this._s; s[0] = 1; return Apply(y => y + 1, 2) + s[0]; }")]
  [TestCase("private System.Func<int, int> _f = y => y + 1; public int G() { var s = this._s; s[0] = 1; return Apply(_f, 2) + s[0]; }")]
  [TestCase("public int G() { var s = this._s; s[0] = 1; return Apply(Twice, 2) + s[0]; } static int Twice(int y) => y * 2;")]
  public void FunctionValueThatDoesNotTouchTheField_LeavesTheAlias(string members)
    => Assert.That(Emitted(members + Apply), Does.Contain("let mut s = self.s.borrow_mut();"));

  /// <summary>
  /// A function value of the module that touches the field, a lambda a field holds or a method group: the variable never
  /// holds the field's borrow across the call - it is refused, or read as the field where each use stands (#2670).
  /// </summary>
  [TestCase("private System.Func<int, int> _f; public void Set() { _f = y => _s[y]; } public int G() { var s = this._s; s[0] = 1; return Apply(_f, 2) + s[0]; }")]
  [TestCase("public int G() { var s = this._s; s[0] = 1; return Apply(Peek, 2) + s[0]; } int Peek(int y) => _s[y];")]
  public void FunctionValueThatTouchesTheField_HoldsNoBorrowAcrossTheCall(string members) {
    var refused = Problems(members + Apply).Any(problem => problem.Contains("'a variable that names a field's array where the function touches the field otherwise while it lives'", System.StringComparison.Ordinal));
    Assert.That(refused || !Emitted(members + Apply).Contains("let mut s = self.s.borrow_mut();", System.StringComparison.Ordinal), Is.True);
  }

  /// <summary>
  /// The field touched otherwise while the alias lives, but never given another array there (#2478): the alias is the field,
  /// its cell borrowed where each use stands.
  /// </summary>
  [TestCase("public int G() { var s = this._s; s[0] = 1; return _s[0]; }", "    pub fn g(&self) -> i32 {\n        self.s.borrow_mut()[0] = 1;\n        self.s.borrow()[0]\n    }")]
  [TestCase("public int G() { var s = this._s; s[0] = 1; return Read(); } int Read() => _s[0];", "    pub fn g(&self) -> i32 {\n        self.s.borrow_mut()[0] = 1;\n        self.read()\n    }")]
  [TestCase("public int G() { var s = this._s; s[1] = Peek() + 1; s[2] = s[1] * 2; return s[2]; } int Peek() => _s[3] + _k;",
    "        let value = self.peek().wrapping_add(1);\n        self.s.borrow_mut()[1] = value;")]
  public void FieldTouchedWhileTheAliasLives_IsReadAsTheFieldWhereItStands(string members, string expected) {
    Assert.That(Problems(members), Is.Empty);
    Assert.That(Emitted(members), Does.Contain(expected));
  }

  /// <summary>The field read and given another array while the alias lives (#2478): the alias would keep the old one.</summary>
  [TestCase("public int G() { var s = this._s; var k = _s[1]; _s = new int[2]; return s[0] + _s[0] + k; }")]
  public void FieldGivenAnotherArrayWhileTheAliasLives_IsRefused(string members)
    => Assert.That(RustCrates.Check(PrototypeFixture.Import("Snippet.cs", "public sealed class H { private int[] _s = new int[4]; private int _k; " + members + Shared)).Select(problem => problem.Message),
      Has.Some.Contain("'a variable that names a field's array where the function touches the field otherwise while it lives'"));

  /// <summary>
  /// The field given another array by the function before anything else touches it (#2549), also by a method it calls directly that
  /// stores the field first (#4081): the alias takes the old array out of the field; an alias given another array later holds a copy of the field's.
  /// </summary>
  [TestCase("public int G() { var s = this._s; _s = new int[2]; return s[0] + _s[0]; }", "let s = std::mem::take(&mut *self.s.borrow_mut());")]
  [TestCase("public int G() { var s = this._s; Reset(); return s[0]; } void Reset() { _s = new int[2]; }", "let s = std::mem::take(&mut *self.s.borrow_mut());", TestName = "AMethodThatStoresTheFieldFirst_IsTaken")]
  [TestCase("public int G() { var s = this._s; s = new int[2]; return s[0]; }", "let mut s: Vec<i32> = self.s.borrow().clone();")]
  public void FieldGivenAnotherArrayBeforeItIsTouched_IsTakenOrCopied(string members, string expected)
    => Assert.That(RustCrates.ModuleText(RustCrates.Emit(PrototypeFixture.Import("Snippet.cs", "public sealed class H { private int[] _s = new int[4]; private int _k; " + members + Shared))), Does.Contain(expected));

  /// <summary>The borrow of a plain struct's field ends at the alias's last read: the field touched after it is no conflict.</summary>
  [TestCase("public int G() { var s = this._s; s[0] = 1; return _s[0]; }", "let s = &mut self.s;")]
  [TestCase("public int G() { var s = this._s; s[0] = 1; return Read(); } int Read() => _s[0];", "self.read()")]
  public void FieldTouchedAfterThePlainAliasEnds_IsWritten(string members, string expected) {
    Assert.That(Problems(members, Single), Is.Empty);
    Assert.That(Emitted(members, Single), Does.Contain(expected));
  }

}
