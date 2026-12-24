using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Backends.Rust;

/// <summary>
/// A global array used as a whole (#2539), in the shapes of DarkCrypt MDC, Khufu and CryptoPro key wrap:
/// a copy of it or of a part taken under its lock, a list that names it and whose rows are only read, a
/// field given a choice between it and a parameter, and the maker that hands a constructor an array it
/// takes as one that may be null.
/// </summary>
[TestFixture]
public sealed class GlobalTablesWholeEmitTests {

  private const string Refusal = "a global array used as a whole";

  private static string Emitted(string source) => RustCrates.ModuleText(RustCrates.Emit(JavaScriptFrontend.Import("tables.mjs", source).Module!));

  private static string[] Problems(string source) => [.. RustCrates.Check(JavaScriptFrontend.Import("tables.mjs", source).Module!).Select(problem => problem.Message)];

  private static string[] Problems(IrModule module) {
    Assert.That(IrVerifier.Verify(module), Is.Empty);
    return [.. RustCrates.Check(module).Select(problem => problem.Message)];
  }

  /// <summary>A copy by <c>slice()</c> is a snapshot, also of a table the module writes.</summary>
  [Test]
  public void ACopyOfAWrittenGlobal_IsTakenUnderItsLock() {
    var text = Emitted("""
      /** @type {uint32[]} */
      const T = [0x64F9001B, 0xFEDDCDF6, 0x7C8FF1E2, 0x11D71514];
      /** @param {int32} k @returns {uint32} */
      export function run(k) { const K = T.slice(); T[k & 3] = 7; T[1] = K[0]; return K[0] + K[3]; }
      """);
    Assert.That(text, Does.Contain("let k_2: Vec<u32> = ply_with(&T, |t| t.to_vec());"), text);
  }

  private static IrModule Part(IrExpr start) {
    var table = new IrGlobal("T", IrType.Array(IrType.U32), new IrIntrinsic(IrIntrinsicOp.ArrayOf, IrType.Array(IrType.U32), [new IrConst(IrType.U32, 1), new IrConst(IrType.U32, 2), new IrConst(IrType.U32, 3)]));
    var at = new IrGlobal("AT", IrType.I32, new IrConst(IrType.I32, 1));
    var a = new IrLocal("a", IrType.I32);
    var part = new IrIntrinsic(IrIntrinsicOp.ViewToArray, IrType.Array(IrType.U32), [
      new IrIntrinsic(IrIntrinsicOp.ViewOf, IrType.ReadOnlySpan(IrType.U32), [new IrGlobalRef(table), start is IrConst ? new IrBinary(IrBinaryOp.Add, new IrLocalRef(a), start) : new IrGlobalRef(at), new IrConst(IrType.I32, 2)])]);
    // The module writes the table, so that only a part taken under the lock is no refusal.
    var write = new IrFunction("W", true, IrType.Void, [], [], new IrBlock([new IrStore(new IrGlobalRef(table), new IrConst(IrType.I32, 0), new IrConst(IrType.U32, 5))]));
    return new IrModule("Part", [new IrFunction("F", true, IrType.Array(IrType.U32), [a], [], new IrBlock([new IrReturn(part)])), write], []) { Globals = [table, at] };
  }

  [Test]
  public void APartFromAPosition_IsTakenUnderTheLock() {
    var module = Part(new IrConst(IrType.I32, 0));
    Assert.That(Problems(module), Is.Empty);
    var text = RustCrates.ModuleText(RustCrates.Emit(module));
    Assert.That(text, Does.Contain("ply_with(&T, |t| ply_view(t, a.wrapping_add(0), 2).to_vec())"), text);
  }

  /// <summary>A position that reads a global is not evaluated while the table is locked: the part of a written table is refused as before.</summary>
  [Test]
  public void APartWhosePositionReadsAGlobal_IsNotTakenUnderTheLock()
    => Assert.That(Problems(Part(new IrGlobalRef(new IrGlobal("AT", IrType.I32, new IrConst(IrType.I32, 1))))), Has.Some.Contains(Refusal));

  private const string Listed = """
    /** @type {uint32[]} */
    const T = [0x64F9001B, 0xFEDDCDF6, 0x7C8FF1E2, 0x11D71514];
    /** @param {uint32[][]} boxes @param {int32} i @returns {uint32} */
    function pick(boxes, i) { return PICK; }
    /** @param {int32} k @returns {uint32} */
    export function run(k) {
      /** @type {uint32[][]} */
      const both = [T, T];
      /** @type {uint32[]} */
      const w = new Array(4);
      for (let i = 0; i < 4; i++) w[i] = pick(both, i + k);
      WRITE
      return w[0] + w[3];
    }
    """;

  // A sum of a row's element and a count is a double in JavaScript, so the other array of the function holds doubles;
  // a sum taken as uint32 keeps it an array of the global's element type, which is written too.
  private const string Doubles = "boxes[i & 1][i & 3] + boxes.length";
  private const string Elements = "(boxes[i & 1][i & 3] + boxes.length) >>> 0";

  private static string Listing(string pick, string write) => Listed.Replace("PICK", pick).Replace("WRITE", write);

  [TestCase(Doubles, TestName = "AListOfAGlobal_WhoseRowsAreOnlyRead_HoldsCopies")]
  [TestCase(Elements, TestName = "AListOfAGlobal_WhoseRowsAreOnlyRead_HoldsCopies_BesideAWrittenArrayOfItsType")]
  public void AListOfAGlobal_WhoseRowsAreOnlyRead_HoldsCopies(string pick) {
    var text = Emitted(Listing(pick, ""));
    Assert.That(text, Does.Contain("vec![ply_with(&T, |t| t.to_vec()), ply_with(&T, |t| t.to_vec())]"), text);
  }

  // A copy of the global in the list would take the write the global never sees (#2609).
  [TestCase(Doubles, "both[0][1] = 5;", TestName = "AListOfAGlobal_WhoseRowIsWritten_IsRefused")]
  [TestCase(Elements, "both[0][1] = 5;", TestName = "AListOfAGlobal_WhoseRowIsWritten_BesideAWrittenArrayOfItsType_IsRefused")]
  [TestCase(Doubles, "both[1][2]++;", TestName = "AListOfAGlobal_WhoseRowIsStepped_IsRefused")]
  [TestCase(Doubles, "both[k & 1][0] += 3;", TestName = "AListOfAGlobal_WhoseRowIsCompounded_IsRefused")]
  [TestCase(Doubles, "both[0].fill(0);", TestName = "AListOfAGlobal_WhoseRowIsFilled_IsRefused")]
  [TestCase(Doubles, "both = [w];", TestName = "AListOfAGlobal_GivenAnotherList_IsRefused")]
  public void AListOfAGlobal_ThatMayWriteIt_IsRefused(string pick, string write)
    => Assert.That(Problems(Listing(pick, write).Replace("const both", "let both")), Has.Some.Contains(Refusal));

  [Test]
  public void AFieldGivenAChoiceOfAGlobal_HoldsACopy_AndTheMakerHandsItOn() {
    var text = Emitted("""
      /** @type {uint8[]} */
      const T = [0x9, 0x6, 0xF3, 0x2];
      class G {
        /** @param {uint8[]|null} s */
        constructor(s) { /** @type {uint8[]} */ this.s = s ? s : T; }
        /** @param {int32} i @returns {uint8} */
        at(i) { return this.s[i & 3]; }
      }
      /** @param {int32} k @returns {uint8} */
      export function run(k) { const g = new G(T); return g.at(k); }
      """);
    Assert.That(text, Does.Contain("Some(ply_with(&T, |t| t.to_vec()))"), text);
    Assert.That(text, Does.Contain("pub fn new(s: &[u8]) -> Rc<Self> {").And.Contain("this.init(Some(s));"), text);
  }

  /// <summary>Slices of a table nobody writes and a variable given one table or another (#2668, block/darkcrypt-dfc.js, block/darkcrypt-cobra128576.js, hash/fugue.js).</summary>
  [TestCase("const S = [1, 2, 3, 4];\n/** @param {int32} k @returns {number} */\nexport function run(k) { const a = S.slice(0, 3); return a[1] + k; }", TestName = "ASliceAFunctionTakesOfATableNobodyWrites_IsACopy")]
  [TestCase("const S = [1, 2, 3, 4];\nconst H = S.slice(0, 2);\n/** @param {int32} k @returns {number} */\nexport function run(k) { const a = [...H]; a[0] = k; return a[0] + a[1]; }", TestName = "ASliceTheModulesStartTakes_IsACopy")]
  [TestCase("const A = new Uint32Array([1, 2]);\nconst B = new Uint32Array([3, 4]);\n/** @param {int32} k @returns {number} */\nexport function run(k) { /** @type {uint32[]} */ let iv = B; if (k === 1) iv = A; return iv[1]; }", TestName = "AVariableGivenOneTableOrAnother_ReadsACopy")]
  public void ATableNobodyWrites_UsedAsAWhole_IsNotRefused(string source)
    => Assert.That(Problems(source), Has.None.Contain(Refusal));

  /// <summary>A slice of a table the function writes through a view of it, filled or stored into, stays refused.</summary>
  [TestCase("S.subarray(1, 3).fill(9);", TestName = "ASliceOfATableAViewOfWhichIsFilled_IsRefused")]
  [TestCase("const v = S.subarray(1, 3); v[0] = 9;", TestName = "ASliceOfATableAViewOfWhichIsStoredInto_IsRefused")]
  public void ASliceOfATableWrittenThroughAView_IsRefused(string write)
    => Assert.That(Problems("const S = new Uint32Array([1, 2, 3, 4]);\n/** @param {int32} k @returns {number} */\nexport function run(k) { " + write + " const a = S.slice(0, 3); return a[1] + k; }"), Has.Some.Contain(Refusal));

  /// <summary>A copy of a global array into itself runs under its one lock (#2668).</summary>
  [Test]
  public void ACopyOfAGlobalIntoItself_RunsUnderItsLock() {
    var module = PrototypeFixture.Import("Within.cs", PrototypeFixture.Wrap("private static int[] t = { 1, 2, 3, 4 }; public static int F(int k) { System.Array.Copy(t, 2, t, 0, 2); return t[0] + t[1] + k; }"));
    Assert.That(RustCrates.Check(module), Is.Empty);
    Assert.That(RustCrates.ModuleText(RustCrates.Emit(module)), Does.Match(@"ply_with\(&\w+, \|\w+\| ply_copy_within\("));
  }

  /// <summary>
  /// A table the module's start fills, <c>KD[0] = E[64]</c> of block/darkcrypt-dfc.js (#2668), handed to a function that reads it:
  /// a table nobody writes after. A start that calls a function that may reach the table before the fill - one that names it, or
  /// calls one that does - or names the table otherwise, may hold it half made; a call that reaches no table, the values of
  /// hash/echo.js's tables, may run before the fill.
  /// </summary>
  [TestCase("", "", false, TestName = "ATableTheStartFills_IsATableNobodyWrites")]
  [TestCase("const N = twice(3);\n", "", false, TestName = "ATableAStartFillsAfterACallThatReachesNoTable_IsATableNobodyWrites")]
  [TestCase("const N = probe(0);\n", "", true, TestName = "ATableAStartFillsAfterACallThatNamesIt_IsRefused")]
  [TestCase("const N = relay(0);\n", "", true, TestName = "ATableAStartFillsAfterACallThatReachesIt_IsRefused")]
  [TestCase("", "const H = KD[0] + 1;\n", true, TestName = "ATableAStartNamesOtherwise_IsRefused")]
  public void ATableTheModulesStartFills(string before, string after, bool refused) {
    var source = "const E = [5, 6, 7, 8];\n/** @param {int32} v @returns {int32} */\nfunction twice(v) { return v * 2; }\n"
      + "/** @param {int32} i @returns {number} */\nfunction probe(i) { return i > 0 ? KD[0] : i; }\n"
      + "/** @param {int32} i @returns {number} */\nfunction relay(i) { return probe(i); }\n"
      + "/** @type {uint32[]} */\nconst KD = [0, 0];\n" + before + "KD[0] = E[2];\nKD[1] = E[3];\n" + after
      + "/** @param {uint32[]} x @param {uint32[]} y @returns {number} */\nfunction add(x, y) { return x[0] + y[1]; }\n"
      + "/** @param {int32} k @returns {number} */\nexport function run(k) { /** @type {uint32[]} */ const x = [k, 1]; return add(x, KD); }";
    Assert.That(Problems(source), refused ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal));
  }

  /// <summary>
  /// A table the module's start fills in a loop, <c>AES_T0[i] = swapped</c> of hash/echo.js (#2811), whose stores the frontend guards
  /// by the table's length: the length is the one it is made with. A loop that reads an element of the table it fills is refused.
  /// </summary>
  [TestCase("rot(BASE[i])", false, TestName = "ATableTheStartFillsInALoop_IsATableNobodyWrites")]
  [TestCase("i > 0 ? ROT[i - 1] : 1", true, TestName = "ATableTheStartFillsFromItself_IsRefused")]
  public void ATableTheStartFillsInALoop(string value, bool refused) {
    var source = "const BASE = [3, 5, 7, 9];\n/** @type {uint32[]} */\nconst ROT = new Uint32Array(4);\n"
      + $"for (let i = 0; i < 4; ++i) ROT[i] = {value};\n"
      + "/** @param {number} v @returns {number} */\nfunction rot(v) { return ((v << 1) | (v >>> 31)) >>> 0; }\n"
      + "/** @param {uint32[]} t @returns {number} */\nfunction mix(t) { return t[1] + t[3]; }\n"
      + "/** @param {int32} k @returns {number} */\nexport function tables(k) { return mix(ROT) + k; }";
    Assert.That(Problems(source), refused ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal));
  }

  /// <summary>
  /// A table the module's start fills whole, <c>PAD.fill(0)</c> of block/darkcrypt-ideanxt.js (#2668): a table nobody writes; and a
  /// global array a function fills whole, the scratch buffer kdf/argon2.js clears, filled under its lock, a value that reads it
  /// evaluated first.
  /// </summary>
  [Test]
  public void AGlobalFilledWhole() {
    const string table = "/** @type {uint8[]} */\nconst PAD = new Array(4);\nPAD.fill(0);\n"
      + "/** @param {uint8[]} x @returns {number} */\nfunction first(x) { return x[0] + x.length; }\n"
      + "/** @param {int32} k @returns {number} */\nexport function run(k) { return first(PAD) + k; }";
    Assert.That(Problems(table), Has.None.Contain(Refusal), "the start's fill is a fill");
    const string buffer = "/** @type {uint32[]} */\nconst BUF = new Uint32Array(4);\n"
      + "/** @param {int32} k @returns {number} */\nexport function run(k) { BUF[1] = k; const s = BUF[1]; BUF.fill(0); return s + BUF[1]; }\n"
      + "/** @param {int32} k @returns {number} */\nexport function put(k) { BUF.fill(BUF[0] + (k >>> 0)); return BUF[3]; }";
    var text = Emitted(buffer);
    Assert.That(text, Does.Contain("buf.fill(0)"));
    Assert.That(text, Does.Contain("let value = "));
    Assert.That(text, Does.Contain("buf.fill(value)"));
  }

}
