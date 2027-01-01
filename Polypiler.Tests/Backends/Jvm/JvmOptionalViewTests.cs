using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using Polypiler.Core.IR;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Views that may be null (#4110, #4256): an optional memory is a reference to the class of its span, null for none, in locals,
/// fields, parameters and results. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JvmOptionalViewTests {

  /// <summary>Every place an optional view is kept or handed over, for a typed array <c>ARRAY</c> of the element <c>ELEMENT</c>.</summary>
  private const string Source = """
    /** @param {ELEMENT[]} b @returns {number} */
    function first(b) { return b[0]; }
    /** @param {ELEMENT[]} b @returns {number} */
    function size(b) { return b === null ? -1 : b.length; }
    /** @param {int32} n @returns {number} */
    export function argument(n) { const m = new ARRAY([n + 1, 2, 3]); if (n > 90) return first(null); return first(m.subarray(n > 50 ? 0 : 1)); }
    /** @param {int32} n @returns {number} */
    export function measured(n) { const m = new ARRAY(5); if (n > 90) return size(null); return size(m.subarray(n)); }
    /** @param {int32} n @returns {number} */
    export function local(n) {
      const a = new ARRAY([10, 20, 30, 40]);
      /** @type {ARRAY} */
      let m = null;
      if (n > 0) m = a.subarray(1, n);
      return m[0] * 10 + m.length;
    }
    /** @param {int32} n @returns {number} */
    export function length(n) {
      const a = new ARRAY(4);
      /** @type {ARRAY} */
      let m = null;
      if (n > 0) m = a.subarray(1, n);
      return m.length;
    }
    /** @param {int32} n @returns {number} */
    export function written(n) {
      const a = new ARRAY([10, 20, 30, 40]);
      /** @type {ARRAY} */
      let m = null;
      if (n > 0) m = a.subarray(n);
      if (m !== null) m[0] = 7;
      return a[1] * 100 + a[3];
    }
    class Holder {
      constructor() {
        /** @type {ARRAY} */
        this.m = null;
      }
      /** @param {ARRAY} s @param {int32} n */
      put(s, n) { this.m = s.subarray(1, n); }
      /** @returns {number} */
      read() { return this.m === null ? -1 : this.m[0] + this.m.length; }
      /** @returns {number} */
      drop() { this.m = null; return this.read(); }
    }
    /** @param {int32} n @returns {number} */
    export function field(n) {
      const h = new Holder();
      if (n > 0) h.put(new ARRAY([10, 20, 30, 40]), n);
      const before = h.read();
      return before * 100 + h.drop();
    }
    """;

  private static readonly string[] _calls = [
    "argument(4)", "argument(60)", "argument(91)", "measured(0)", "measured(5)", "measured(91)", "local(0)", "local(2)", "local(4)",
    "length(0)", "length(1)", "length(4)", "written(0)", "written(1)", "written(3)", "field(0)", "field(2)", "field(4)"
  ];

  private const string Expected = "2 61 throws 5 0 -1 throws 201 203 throws 0 3 2040 740 2007 -101 2099 2299";

  /// <summary>Calls the functions of the module <c>M</c> one after another and joins what they return, or that they throw.</summary>
  private static string Results(IrModule module, string profile, IEnumerable<string> calls) => RunHarness(JvmEmitter.Emit(module, JvmProfile.Parse(profile)), $$"""
    import java.util.function.DoubleSupplier;
    public class Harness {
      static String of(DoubleSupplier call) {
        try { return Long.toString((long) call.getAsDouble()); } catch (RuntimeException e) { return "throws"; }
      }
      public static void main(String[] args) {
        System.out.println(String.join(" ", {{string.Join(", ", calls.Select(call => $"of(() -> M.{call})"))}}));
      }
    }
    """);

  [Test]
  [TestCase("uint8", "Uint8Array", "jvm/21")]
  [TestCase("uint32", "Uint32Array", "jvm/8")]
  [TestCase("float64", "Float64Array", "jvm/17")]
  public void View_ThatMayBeNull_IsWhatNodeHas(string element, string array, string profile) {
    var imported = JavaScriptFrontend.Import("M.mjs", Source.Replace("ELEMENT", element).Replace("ARRAY", array));
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = JvmEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module, JvmProfile.Parse(profile));

    Assert.That(Results(module, profile, _calls), Is.EqualTo(Expected));
  }

  /// <summary>Reflection loads the class of every parameter and result, that of a view no body touches too.</summary>
  [Test]
  public void View_OnlyTheSignatureNames_HasAClass() {
    var view = IrType.Optional(IrType.Memory(IrType.I16));
    var result = IrType.Optional(IrType.Memory(IrType.F32));
    var taken = L("v", view);
    var module = new IrModule("M", [
      Function("Missing", IrType.Bool, [taken], new IrReturn(new IrIsNone(R(taken)))),
      Function("None", result, [], new IrReturn(new IrNone(result)))
    ]);

    var output = RunHarness(JvmEmitter.Emit(module, JvmProfile.Parse("jvm/21")), """
      public class Harness {
        public static void main(String[] args) throws Exception {
          var methods = new java.util.TreeMap<String, java.lang.reflect.Method>();
          for (var method : M.class.getDeclaredMethods()) methods.put(method.getName(), method);
          var missing = methods.get("Missing");
          System.out.println(missing.getParameterTypes()[0].getSimpleName() + " " + missing.invoke(null, (Object) null));
          System.out.println(methods.get("None").getReturnType().getSimpleName() + " " + methods.get("None").invoke(null));
        }
      }
      """);

    Assert.That(output, Is.EqualTo("M$Span_S true\nM$Span_F null"));
  }

}
