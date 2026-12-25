using System.Collections.Generic;
using System.Linq;
using Polypiler.Prototype.Testing;

namespace Polypiler.Backends.Testing;

/// <summary>
/// Handlers of exceptions in the forms Go has for them (#3032): every way out of a <c>try</c>, of its clauses and
/// through a <c>finally</c>, what is thrown by the program, by Go and by a helper, exceptions as values, and what
/// a handler may know of the variables its body writes. The number of a call selects the way.
/// </summary>
internal static class GoExceptionCases {

  /// <summary>The C# source, whose clauses all take any exception.</summary>
  public const string Source = """
    using System;

    public class Log {
      public int Steps;
      public int Left;
      public Log(int k) { try { if (k == 0) return; this.Left = 10 / (k - 1); this.Steps = 1; } catch (Exception) { this.Steps = 2; } finally { this.Steps += 10; } }
      public int Drain(int k) { try { return Check(k); } finally { this.Left = 0; this.Steps += 100; } }
      static int Check(int k) { if (k < 0) throw new InvalidOperationException("negative"); return k; }
    }

    public static class S {
      static string _log = "";

      static int Check(int k) { if (k < 0) throw new Exception("negative " + k); return k * 2; }
      static int Fail(string text) { throw new ArgumentException(text); }
      static byte[] Bytes(int k) { if (k == 0) return null; return new byte[k]; }
      static Exception Made(int k) { if (k == 0) return null; if (k == 1) return new Exception("one"); return new FormatException(); }
      static void Note(string text) { _log += text; }

      public static int Value(int k) { try { return Check(k); } catch (Exception) { return -1; } }
      public static string Message(int k) { try { return "got " + Check(k); } catch (Exception e) { return e.Message; } }
      public static int Ended(int k) { var s = 1; try { s = Check(k); } catch (Exception) { s += 5; } return s; }
      public static int Swallowed(int k) { var s = 1; try { s = Check(k); } catch { } return s; }
      public static int SwallowedReturn(int k) { try { return Check(k); } catch { } return -7; }
      public static int HandlerEnds(int k) { var s = 0; try { return Check(k); } catch (Exception) { s = 4; } return s + 1; }
      public static int Sometimes(int k) { var s = 3; try { if (k > 2) return Check(k); s = Check(k); } catch (Exception) { s = 9; } return s; }
      public static int Divided(int k) { try { return 12 / k; } catch (Exception) { return -1; } }
      public static int Element(int k) { var a = new int[3]; try { a[k] = 5; return a[k]; } catch (Exception) { return -1; } }
      public static int Overflowed(int k) { try { return checked(k + 2147483647); } catch (Exception) { return -1; } }
      public static int Absent(int k) { try { return Bytes(k).Length; } catch (Exception) { return -1; } }

      public static int Broken(int k) { var s = 0; for (var i = 0; i < 6; ++i) { try { if (i == k) break; s += Check(i - 3); } catch (Exception) { s += 100; } } return s; }
      public static int Continued(int k) { var s = 0; for (var i = 0; i < 6; ++i) { try { if (i % 2 == k) continue; s += i; } catch (Exception) { s = -1; } s += 100; } return s; }
      public static int AlwaysContinued(int k) { var s = 0; while (s < 10) { ++s; try { Check(k - s); continue; } catch (Exception) { s += 3; } s += 100; } return s; }
      public static int EveryWay(int k) { var s = 0; for (var i = 0; i < 3; ++i) { try { if (k == 0) return 50 + s; if (k == 1) break; if (k == 2) continue; if (k == 3) Check(-1); s += 1; } catch (Exception) { s += 10; } s += 100; } return s; }
      public static int InnerLoop(int k) { var s = 0; try { for (var i = 0; i < 5; ++i) { if (i == 1) continue; if (i == k) break; s += Check(i); } while (s < 3) { ++s; if (s == k) break; } } catch (Exception) { s = -1; } return s; }
      public static int InnerSwitch(int k) { var s = 0; for (var i = 0; i < 3; ++i) { try { switch (k) { case 0: s += 1; break; case 1: if (i == 1) continue; s += 2; break; case 2: return s + 30; default: Check(-1); break; } s += 10; } catch (Exception) { s += 1000; } } return s; }
      public static int LeftSwitch(int k) { var s = 0; for (var i = 0; i < 3; ++i) { switch (k) { case 0: try { if (i == 1) break; s += Check(i - 1); } catch (Exception) { s += 5; break; } s += 10; break; case 1: try { if (i == 0) continue; s += 7; } finally { s += 1; } break; default: s += 50; break; } s += 100; } return s; }
      public static int Listed(int k) { var l = new System.Collections.Generic.List<int> { 3, 1, 2 }; var s = 0; foreach (var x in l) { try { if (x == k) continue; s += 6 / (x - 2); } catch (Exception) { s += 50; } } return s; }
      public static int HandlerJumps(int k) { var s = 0; for (var i = 0; i < 4; ++i) { try { Check(-i); s += 1; } catch (Exception) { if (k == 0) break; if (k == 1) continue; if (k == 2) return s + 70; } s += 10; } return s; }

      public static int Finally(int k) { _log = ""; var s = k; try { if (k > 1) return s * 2; s = -1; } finally { s += 100; Note("f"); } return s + _log.Length; }
      public static int FinallyLast(int k) { _log = ""; try { Note("a"); return Check(k); } finally { Note("f"); } }
      public static string FinallySeen(int k) { try { FinallyLast(k); } catch (Exception e) { Note(e.Message); } return _log; }
      public static string AllThree(int k) { _log = "t"; try { Note("" + Check(k)); } catch (Exception e) { Note(e.Message); if (k == -2) return _log + "!"; } finally { Note("f"); } return _log; }
      public static string AllThreeLast(int k) { _log = "t"; try { Note("" + Check(k)); return _log; } catch (Exception e) { return _log + e.Message; } finally { Note("f"); } }
      public static string AllThreeAfter(int k) { AllThreeLast(k); return _log; }
      public static string Jumps(int k) { _log = ""; for (var i = 0; i < 4; ++i) { try { if (i == k) break; if (i == 1) continue; Note("n"); } finally { Note("f"); } Note("."); } return _log; }
      public static string Deep(int k) { _log = ""; for (var i = 0; i < 2; ++i) { try { try { if (k == 0) return _log + "r"; if (k == 1) Fail("e"); if (k == 2) break; if (k == 3) continue; Note("n"); } finally { Note("f"); } } catch (Exception e) { Note(e.Message); } Note("."); } return _log; }
      public static string Deeper(int k) { _log = ""; for (var i = 0; i < 2; ++i) { try { Note("a"); try { try { if (k == i) return _log + "r"; if (k == 2) break; if (k == 3) Fail("x"); } finally { Note("1"); } Note("b"); } finally { Note("2"); } Note("c"); } catch (Exception) { Note("h"); } } return _log; }
      public static string Replaced(int k) { try { try { if (k > 0) Fail("first"); } finally { if (k > 1) Fail("second"); } } catch (Exception e) { return e.Message; } return "none"; }
      public static string InHandler(int k) { try { try { Fail("first"); } catch (Exception e) { if (k == 0) throw; if (k == 1) throw new Exception("not " + e.Message); if (k == 2) throw new Exception("kept", e); Note(e.Message); } } catch (Exception e) { return e.Message; } return "handled"; }
      public static string Reassigned(int k) { try { try { Fail("first"); } catch (Exception e) { if (k > 0) e = new Exception("second"); if (k > 1) throw e; throw; } } catch (Exception e) { return e.Message; } return "none"; }
      public static string Filtered(int k) { try { if (k > 0) Fail(k == 1 ? "one" : "two"); return "none"; } catch (Exception e) when (e.Message == "one") { return "first"; } catch (Exception) when (k == 2) { return "second"; } catch (Exception e) { return e.Message; } }
      public static string Declined(int k) { try { try { Fail(k == 0 ? "a" : "b"); } catch (Exception e) when (e.Message == "a") { return "taken"; } } catch (Exception e) { return "outside " + e.Message; } return "none"; }
      public static int Uncaught(int k) { try { return Check(k) / (k - 1); } finally { Note("u"); } }

      public static string Held(int k) { Exception e = null; if (k > 0) e = new Exception("held"); return e == null ? "null" : e.Message; }
      public static string Thrown(int k) { try { throw Made(k); } catch (Exception e) { return k == 0 ? "null" : e.Message; } }
      public static int Default(int k) { try { throw new ArgumentException(); } catch (Exception e) { return e.Message.Length > k ? 1 : 0; } }
      public static int Proven(int k) { var d = Bytes(3); try { d = Bytes(k); return 10 + d.Length; } catch (Exception) { return d == null ? -1 : d.Length; } }
      public static int Closed(int k) { Func<int, int> f = x => { try { if (x > 1) return 10 / (x - 2); } catch (Exception) { return -5; } return x; }; for (var i = 0; i < 2; ++i) { try { if (f(k) < 0) break; } catch (Exception) { return 1; } } return f(k); }
      public static int Logged(int k) { var log = new Log(k); return log.Drain(5) + log.Steps * 10 + log.Left; }
      public static int Drained(int k) { var log = new Log(3); try { log.Drain(k); } catch (Exception) { return log.Steps + log.Left; } return -log.Steps - log.Left; }
    }
    """;

  /// <summary>The calls of <see cref="Source"/>, whose outcomes are .NET's.</summary>
  public static IReadOnlyList<PrototypeCall> Calls { get; } = [
    .. from method in new[] {
         "Value", "Message", "Ended", "Swallowed", "SwallowedReturn", "HandlerEnds", "Sometimes", "Divided", "Element", "Overflowed", "Broken", "Continued", "AlwaysContinued", "EveryWay",
         "InnerLoop", "InnerSwitch", "LeftSwitch", "Listed", "HandlerJumps", "Finally", "FinallySeen", "AllThree", "AllThreeLast", "AllThreeAfter", "Jumps", "Deep", "Deeper", "Replaced", "InHandler", "Reassigned",
         "Filtered", "Declined", "Held", "Default", "Closed", "Drained"
       }
       from way in new[] { -2, -1, 0, 1, 2, 3, 4 }
       select new PrototypeCall(method, [way]),
    .. from method in new[] { "Absent", "Thrown", "Proven" } from way in new[] { 0, 1, 2 } select new PrototypeCall(method, [way]),
    .. from way in new[] { 1, 2, 3 } select new PrototypeCall("Uncaught", [way]),
    .. from way in new[] { 0, 1, 2, 3 } select new PrototypeCall("Logged", [way])
  ];

  /// <summary>The JavaScript source: the forms the Cipher files have.</summary>
  public const string Script = """
    class Instance {
      constructor() { this.buffer = [1, 2, 3]; }
      check(k) { if (k > 2) throw new Error('Key ' + k + ' too long'); return k + this.buffer.length; }
      result(k) { try { return this.check(k); } finally { this.buffer = []; } }
      valid(k) { try { this.result(k); return true; } catch (error) { return false; } }
    }
    export function size(k) { const i = new Instance(); let n = 0; try { n = i.result(k | 0); } catch (e) { n = -1; } return n * 10 + i.buffer.length; }
    export function valid(k) { return new Instance().valid(k | 0); }
    export function message(k) { try { return 'size ' + new Instance().check(k | 0); } catch (err) { return err.message; } }
    export function wrapped(k) { try { try { new Instance().check(k | 0); } catch (e) { throw new Error('Failed: ' + e.message); } } catch (error) { return error.message; } return 'fine'; }
    export function again(k) { try { try { new Instance().check(k | 0); } catch (e) { if ((k | 0) > 3) throw e; } } catch (error) { return error.message; } return 'fine'; }
    export function unnamed(k) { try { if ((k | 0) > 1) throw new RangeError(); return 'none'; } catch (e) { return '[' + e.message + ']'; } }
    export function ignored(k) { let n = k | 0; try { n += new Instance().check(n); } catch { /* nothing */ } return n; }
    """;

  /// <summary>Every call of <see cref="Script"/> with the value node 22 gives.</summary>
  public static IReadOnlyList<(PrototypeCall Call, string Value)> ScriptCalls { get; } = [
    (new("size", [0]), "30"), (new("size", [2]), "50"), (new("size", [3]), "-10"), (new("size", [4]), "-10"),
    (new("valid", [0]), "true"), (new("valid", [2]), "true"), (new("valid", [3]), "false"), (new("valid", [4]), "false"),
    (new("message", [0]), "size 3"), (new("message", [2]), "size 5"), (new("message", [3]), "Key 3 too long"), (new("message", [4]), "Key 4 too long"),
    (new("wrapped", [0]), "fine"), (new("wrapped", [2]), "fine"), (new("wrapped", [3]), "Failed: Key 3 too long"), (new("wrapped", [4]), "Failed: Key 4 too long"),
    (new("again", [0]), "fine"), (new("again", [2]), "fine"), (new("again", [3]), "fine"), (new("again", [4]), "Key 4 too long"),
    (new("unnamed", [0]), "none"), (new("unnamed", [2]), "[]"), (new("unnamed", [3]), "[]"), (new("unnamed", [4]), "[]"),
    (new("ignored", [0]), "3"), (new("ignored", [2]), "7"), (new("ignored", [3]), "3"), (new("ignored", [4]), "4")
  ];

}
