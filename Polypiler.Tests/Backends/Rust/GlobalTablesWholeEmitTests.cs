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
  /// calls one that does - and that may run later too may hold it half made; a call that reaches no table, the values of
  /// hash/echo.js's tables, may run before the fill, and so may a function only the start calls that reads an element, which takes
  /// no copy (#4830).
  /// </summary>
  [TestCase("", "", false, TestName = "ATableTheStartFills_IsATableNobodyWrites")]
  [TestCase("const N = twice(3);\n", "", false, TestName = "ATableAStartFillsAfterACallThatReachesNoTable_IsATableNobodyWrites")]
  [TestCase("const N = probe(0);\n", "", false, TestName = "ATableAStartFillsAfterACallThatReadsAnElement_IsATableNobodyWrites")]
  [TestCase("const N = relay(0);\n", "", false, TestName = "ATableAStartFillsAfterACallThatReachesAnElement_IsATableNobodyWrites")]
  [TestCase("const N = probe(0);\n", "", true, "export ", TestName = "ATableAStartFillsAfterACallThatNamesIt_IsRefused")]
  [TestCase("const N = relay(0);\n", "", true, "export ", TestName = "ATableAStartFillsAfterACallThatReachesIt_IsRefused")]
  [TestCase("", "const H = KD[0] + 1;\n", false, TestName = "ATableAStartReadsAnElementOf_IsATableNobodyWrites")]
  public void ATableTheModulesStartFills(string before, string after, bool refused, string export = "") {
    var source = "const E = [5, 6, 7, 8];\n/** @param {int32} v @returns {int32} */\nfunction twice(v) { return v * 2; }\n"
      + "/** @param {int32} i @returns {number} */\n" + export + "function probe(i) { return i > 0 ? KD[0] : i; }\n"
      + "/** @param {int32} i @returns {number} */\nfunction relay(i) { return probe(i); }\n"
      + "/** @type {uint32[]} */\nconst KD = [0, 0];\n" + before + "KD[0] = E[2];\nKD[1] = E[3];\n" + after
      + "/** @param {uint32[]} x @param {uint32[]} y @returns {number} */\nfunction add(x, y) { return x[0] + y[1]; }\n"
      + "/** @param {int32} k @returns {number} */\nexport function run(k) { /** @type {uint32[]} */ const x = [k, 1]; return add(x, KD); }";
    Assert.That(Problems(source), refused ? Has.Some.Contain(Refusal) : Has.None.Contain(Refusal));
  }

  /// <summary>
  /// A table the module's start fills in a loop, <c>AES_T0[i] = swapped</c> of hash/echo.js (#2811), whose stores the frontend guards
  /// by the table's length: the length is the one it is made with. An element read of the table it fills takes no copy (#4830).
  /// </summary>
  [TestCase("rot(BASE[i])", false, TestName = "ATableTheStartFillsInALoop_IsATableNobodyWrites")]
  [TestCase("i > 0 ? ROT[i - 1] : 1", false, TestName = "ATableTheStartFillsFromItself_IsATableNobodyWrites")]
  [TestCase("i > 0 ? mix(ROT) : 1", true, TestName = "ATableTheStartLendsWhileItFillsIt_IsRefused")]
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

  // A table by its number, or null, as whipPositions of asymmetric/mayo.js.
  private const string Chosen = """
    const A = [1, 2, 3];
    const B = [4, 5];
    /** @param {int32} k @returns {int32[]|null} */
    function pick(k) { switch (k) { case 1: return A; case 2: return B; default: return null; } }
    /** @param {int32[]} t @returns {int32} */
    function last(t) { return t[t.length - 1]; }
    /** @param {int32[]} t */
    function clear(t) { t[0] = 0; }
    /** @param {int32} k @returns {int32} */
    export function run(k) { const t = pick(k); if (!t) return -1; BODY }
    """;

  /// <summary>A table a function returns is only read where every caller only reads the result (#4830).</summary>
  [TestCase("return t[0] + t.length;", false, TestName = "AReturnedTable_WhoseElementsAreRead_IsACopy")]
  [TestCase("return last(t);", false, TestName = "AReturnedTable_HandedToAReader_IsACopy")]
  [TestCase("const u = t; return u[1];", false, TestName = "AReturnedTable_AnotherVariableReads_IsACopy")]
  [TestCase("t[0] = k; return A[0];", true, TestName = "AReturnedTable_Written_IsRefused")]
  [TestCase("t[0]++; return A[0];", true, TestName = "AReturnedTable_Stepped_IsRefused")]
  [TestCase("const u = t; u[0] = k; return A[0];", true, TestName = "AReturnedTable_WrittenThroughAnotherVariable_IsRefused")]
  [TestCase("clear(t); return A[0];", true, TestName = "AReturnedTable_HandedToAWriter_IsRefused")]
  public void ATableAFunctionReturns(string body, bool refused)
    => Assert.That(Problems(Chosen.Replace("BODY", body)), refused ? Is.Not.Empty : Is.Empty);

  /// <summary>A table returned through a second function is followed to who reads that one's result.</summary>
  [TestCase("function again(k) { return pick(k); }", "const t = again(k); return t[1];", false, TestName = "ATableReturnedTwice_Read_IsACopy")]
  [TestCase("function again(k) { return pick(k); }", "const t = again(k); t[1] = 5; return A[1];", true, TestName = "ATableReturnedTwice_Written_IsRefused")]
  public void ATableReturnedOn(string again, string body, bool refused) {
    var source = "const A = [1, 2, 3];\nconst B = [4, 5];\n/** @param {int32} k @returns {int32[]} */\nfunction pick(k) { return k > 0 ? A : B; }\n"
      + "/** @param {int32} k @returns {int32[]} */\n" + again
      + "\n/** @param {int32} k @returns {int32} */\nexport function run(k) { " + body + " }";
    Assert.That(Problems(source), refused ? Is.Not.Empty : Is.Empty);
  }

  /// <summary>Error path: a function whose value is taken may be called by anybody, so its result is not followed.</summary>
  [TestCase("Pick(k)[1]", false)]
  [TestCase("Again(Pick, k)", true)]
  public void ATableAFunctionValueReturns_IsRefused(string read, bool refused) {
    var module = RustCrates.Import("private static readonly int[] A = { 1, 2, 3 }; private static readonly int[] B = { 4, 5 }; private static int[] Pick(int k) => k > 0 ? A : B; "
      + (refused ? "private static int Again(System.Func<int, int[]> f, int k) { var t = f(k); t[0] = k; return t[1]; } " : "") + "public static int F(int k) => " + read + ";");
    Assert.That(Problems(module), refused ? Has.Some.Contain(Refusal) : Is.Empty);
  }

  // Tables a function fills when the module loads, kept in a field, as BuildFieldTables and RainbowField of asymmetric/rainbow.js.
  private const string Built = """
    const SMALL = new Uint8Array(4);
    const LARGE = new Uint8Array(8);
    class Field {
      /** @param {int32} size */
      constructor(size) { /** @type {Uint8Array} */ this.inv = size === 4 ? SMALL : LARGE; }
      /** @param {int32} i @returns {int32} */
      at(i) { return this.inv[i]; }
    }
    /** @param {int32} i */
    function large(i) { LARGE[i] = SMALL[i & 3] + i; }
    EXPORTfunction build() { for (let i = 0; i < 4; ++i) SMALL[i] = i * 3; for (let i = 1; i < 8; ++i) { large(i); if (LARGE[i - 1] === 200) break; } }
    START
    /** @param {int32} size @param {int32} i @returns {int32} */
    export function run(size, i) { RUN return new Field(size).at(i); }
    """;

  /// <summary>
  /// A function only the module's start calls fills its tables as the start itself does (#4830): complete before anybody takes them,
  /// unless something that takes one runs before the last fill - also in an earlier round of a loop - or the function may run again.
  /// </summary>
  [TestCase("", "build();", "", false, TestName = "TablesAFunctionFillsAtTheStart_AreTablesNobodyWrites")]
  [TestCase("", "build();\nconst F = new Field(4).at(1);", "", false, TestName = "ATableTakenAfterTheLastFill_IsATableNobodyWrites")]
  [TestCase("", "const F = new Field(4);\nbuild();", "return F.at(i);", true, TestName = "ATableTakenBeforeTheFill_IsRefused")]
  [TestCase("", "const F = new Field(4).at(1);\nbuild();", "", true, TestName = "ATableAMethodReadsBeforeTheFill_IsRefused")]
  [TestCase("", "let n = 0;\nfor (let i = 0; i < 2; ++i) { build(); n += new Field(4).at(1); }", "", true, TestName = "ATableTakenInALoopThatFillsIt_IsRefused")]
  [TestCase("", "build();", "build();", true, TestName = "AFillingFunctionCalledAgain_IsRefused")]
  [TestCase("", "build();\nconst F = new Field(4);\nF.inv[1] = 9;", "", true, TestName = "ATableTheStartWritesThroughAFieldAfterTheFill_IsRefused")]
  [TestCase("export ", "build();", "", true, TestName = "AFillingFunctionSomebodyElseMayCall_ThatReadsWhatItFills_IsRefused")]
  [TestCase("", "build();\nlarge(3);", "", false, TestName = "TwoFillsInARow_AreOneStart")]
  [TestCase("", "build();", "large(i);", true, TestName = "AFunctionOfTheFillCalledAgain_IsRefused")]
  public void TablesAFunctionOfTheStartFills(string export, string start, string run, bool refused)
    => Assert.That(Problems(Built.Replace("EXPORT", export).Replace("START", start).Replace("RUN", run)), refused ? Has.Some.Contain(Refusal) : Is.Empty);

  /// <summary>
  /// A public function that fills a table at the start may be called once more by anybody (#4830): it is a part of the start only where
  /// that gives the same again: it depends on nothing but constants and tables nobody else writes, and reads a table only once it is filled.
  /// </summary>
  [TestCase("T[i] = i * 2;", "", false, TestName = "APublicFill_ThatGivesTheSameAgain_IsAPartOfTheStart")]
  [TestCase("T[i] += 1;", "", true, TestName = "APublicFill_ThatAddsUp_IsRefused")]
  [TestCase("T[i] = S[i] + 1;", "S[0] = k;", true, TestName = "APublicFill_FromATableSomebodyWrites_IsRefused")]
  [TestCase("T[i] = S[i] + 1;", "", false, TestName = "APublicFill_FromATableNobodyWrites_IsAPartOfTheStart")]
  [TestCase("T[i] = S[i] + 1;", "", true, "S[0] = 9;", TestName = "APublicFill_FromATableTheStartWritesAfterIt_IsRefused")]
  [TestCase("T[i] = count;", "count = k;", true, TestName = "APublicFill_FromAVariableOfTheModule_IsRefused")]
  [TestCase("T[i] = i > 0 ? T[i - 1] + 1 : 7;", "", true, TestName = "APublicFill_ThatReadsTheTableItFills_IsRefused")]
  [TestCase("T[i] = i; } for (let i = 0; i < 2; ++i) { U[i] = T[i];", "", false, TestName = "APublicFill_FromATableItFilledBefore_IsAPartOfTheStart")]
  [TestCase("U[i] = T[i]; } for (let i = 0; i < 2; ++i) { T[i] = i;", "", true, TestName = "APublicFill_FromATableItFillsLater_IsRefused")]
  [TestCase("one(i);", "", false, TestName = "APublicFill_ThroughAFunctionOnlyItCalls_IsAPartOfTheStart")]
  [TestCase("one(i);", "one(k & 1);", true, TestName = "APublicFill_ThroughAFunctionSomebodyCalls_IsRefused")]
  [TestCase("T[i] = i;", "T[0] = 9;", true, TestName = "APublicFill_OfATableSomebodyWrites_IsRefused")]
  [TestCase("T[i] = i;", "", true, "T[0] = 9;", TestName = "APublicFill_OfATableTheStartWritesAfterIt_IsRefused")]
  public void APublicFunctionThatFillsATable(string fill, string write, bool refused, string start = "")
    => Assert.That(Problems("const S = new Uint8Array([4, 5]);\nconst T = new Uint8Array(2);\nconst U = new Uint8Array(2);\nlet count = 1;\n" + (fill.StartsWith("one", System.StringComparison.Ordinal) ? "/** @param {int32} i */\nfunction one(i) { T[i] = i + 1; }\n" : "")
      + "export function build() { for (let i = 0; i < 2; ++i) { " + fill + " } }\nbuild();\n" + start + "\n"
      + "/** @param {uint8[]} a @returns {int32} */\nfunction sum(a) { return a[0] + a[1]; }\n/** @param {int32} k @returns {int32} */\nexport function run(k) { " + write + " return sum(T) + S[1] + U[1] + count; }"),
      refused ? Has.Some.Contain(Refusal) : Is.Empty);

}
