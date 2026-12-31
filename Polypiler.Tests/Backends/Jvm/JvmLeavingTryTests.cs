using NUnit.Framework;
using Polypiler.Cli;
using Polypiler.Core.Backends.Jvm;
using Polypiler.Core.Frontends.JavaScript;
using static Polypiler.Tests.Backends.Jvm.JvmTestRunner;

namespace Polypiler.Tests.Backends.Jvm;

/// <summary>
/// Control that leaves a try (#4398): its finally block runs once, also where it throws, and what it throws is outside of the
/// try, so no handler of the try takes it. The expected values are node's (22.23.3).
/// </summary>
[TestFixture]
public sealed class JvmLeavingTryTests {

  /// <summary>Every function notes in <c>t[0]</c> what ran; <c>fail</c> throws until it has been called five times.</summary>
  private const string Source = """
    /** @param {number[]} t */
    function fail(t) { t[0]++; if (t[0] % 10 < 5) throw new Error('f'); }
    /** @param {number[]} t @returns {number} */
    function returned(t) { try { return 1; } finally { fail(t); } }
    /** @param {number[]} t @returns {number} */
    function handled(t) { try { return 1; } catch (e) { t[0] += 100; return 2; } finally { fail(t); } }
    /** @param {number[]} t @returns {number} */
    function outside(t) { try { try { return 1; } catch (e) { t[0] += 100; return 2; } } finally { fail(t); } }
    /** @param {number[]} t @returns {number} */
    function nested(t) { try { try { return 1; } finally { t[0] += 10; } } catch (e) { t[0] += 100; return 2; } finally { fail(t); } }
    /** @param {number[]} t @returns {number} */
    function inner(t) { try { try { return 1; } finally { fail(t); } } catch (e) { t[0] += 100; return 2; } finally { t[0] += 1000; } }
    /** @param {number[]} t @returns {number} */
    function caught(t) { try { throw new Error('a'); } catch (e) { t[0] += 10; return 1; } finally { fail(t); } }
    /** @param {number[]} t @returns {number} */
    function left(t) { for (let i = 0; i < 3; ++i) { try { t[0] += 10; if (i === 1) break; if (i === 0) continue; } finally { t[0] += 100; if (i === 1) fail(t); } } return 1; }
    /** @param {number[]} t @returns {number} */
    function twice(t) { for (let i = 0; i < 9; ++i) { try { if (t[0] === 22) return i; t[0] += 10; if (t[0] > 50) throw new Error('b'); } finally { t[0] += 1; } } return 1; }
    /** @param {number[]} t @returns {number} */
    function fine(t) { t[0] = 14; try { return 1; } catch (e) { return 2; } finally { fail(t); } }
    /** @param {int32} k @returns {number} */
    export function f(k) {
      const t = [0];
      let r = 0;
      try {
        r = k === 0 ? returned(t) : k === 1 ? handled(t) : k === 2 ? outside(t) : k === 3 ? nested(t) : k === 4 ? inner(t) : k === 5 ? caught(t) : k === 6 ? left(t) : k === 7 ? twice(t) : fine(t);
      } catch (e) { r = 7; }
      return t[0] * 10 + r;
    }
    """;

  private const string Expected = "17 17 17 117 11012 117 2217 232 151";

  [TestCase("jvm/8")]
  [TestCase("jvm/21")]
  public void Finally_ThatThrowsOnTheWayOut_RunsOnce(string profile) {
    var imported = JavaScriptFrontend.Import("M.mjs", Source);
    Assert.That(imported.Diagnostics, Is.Empty);
    var module = JvmEmitter.Legalize(imported.Module!, () => PrecomputedImplementations.Module, JvmProfile.Parse(profile));

    var output = RunHarness(JvmEmitter.Emit(module, JvmProfile.Parse(profile)), """
      public class Harness {
        public static void main(String[] args) {
          StringBuilder all = new StringBuilder();
          for (int k = 0; k < 9; k++) all.append(' ').append((long) M.f(k));
          System.out.println(all.substring(1));
        }
      }
      """);

    Assert.That(output, Is.EqualTo(Expected));
  }

}
