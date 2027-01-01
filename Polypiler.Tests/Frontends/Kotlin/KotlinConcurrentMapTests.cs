using System;
using System.Linq;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// <c>java.util.concurrent.ConcurrentHashMap</c> whose order nothing reads, and <c>putIfAbsent</c> of
/// every map (#3986). Every expected value is what kotlinc 2.4.21 and its JDK printed for the same
/// snippet.
/// </summary>
[TestFixture]
public sealed class KotlinConcurrentMapTests {

  private const string Imported = "import java.util.concurrent.ConcurrentHashMap\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", []));

  // DemuxerLog's shape: an object with two private maps.
  private const string Log = Imported + "object Log {\n  private val chosen = ConcurrentHashMap<String, String>()\n  fun note(k: String, v: String) { chosen[k] = v }\n  fun of(k: String): String? = chosen[k]\n  private val formats = ConcurrentHashMap<String, String>()\n  fun first(k: String, v: String) { formats.putIfAbsent(k, v) }\n  fun formatOf(k: String): String? = formats[k]\n}\nfun f(): String {\n  Log.note(\"a\", \"x\")\n  Log.note(\"a\", \"y\")\n  Log.first(\"k\", \"1\")\n  Log.first(\"k\", \"2\")\n  return \"${Log.of(\"a\")} ${Log.of(\"b\")} ${Log.formatOf(\"k\")}\"\n}";

  [Test]
  public void AMapOfSingleEntries_IsAMap()
    => Assert.That(Run(Log), Is.EqualTo("y null 1"));

  [TestCase(Imported + "fun f(): String {\n  val m = ConcurrentHashMap<String, Int>()\n  return \"${m.putIfAbsent(\"a\", 1)} ${m.putIfAbsent(\"a\", 2)} ${m[\"a\"]} ${m.size} ${m.containsKey(\"b\")}\"\n}", "null 1 1 1 false", TestName = "{m}(putIfAbsent, get, size)")]
  [TestCase(Imported + "fun f(): String {\n  val m = ConcurrentHashMap<String, Int>()\n  m.putIfAbsent(\"a\", 1)\n  return \"${m.getOrDefault(\"c\", 9)} ${m.remove(\"a\")} ${m.size} ${m.isEmpty()}\"\n}", "9 1 0 true", TestName = "{m}(getOrDefault, remove)")]
  [TestCase("fun f(): String {\n  val m = java.util.concurrent.ConcurrentHashMap<Long, Int>()\n  m[7L] = 3\n  return \"${m[7L]} ${m[8L]}\"\n}", "3 null", TestName = "{m}(full name)")]
  [TestCase("import java.util.concurrent.*\nclass C {\n  private val known: ConcurrentHashMap<String, Int> = ConcurrentHashMap()\n  fun look(k: String): Int {\n    val v = known[k]\n    if (v != null) return v\n    known[k] = 4\n    return 0\n  }\n}\nfun f(): String {\n  val c = C()\n  return \"${c.look(\"x\")} ${c.look(\"x\")}\"\n}", "0 4", TestName = "{m}(declared type, star import)")]
  public void TheMembers_AreTheJdks(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [TestCase("fun f(): String {\n  val h = HashMap<String, Int>()\n  h[\"n\"] = 1\n  return \"${h.putIfAbsent(\"n\", 3)} ${h.putIfAbsent(\"o\", 4)} ${h[\"n\"]} ${h[\"o\"]}\"\n}", "1 null 1 4", TestName = "{m}(of a HashMap)")]
  [TestCase("fun f(): String {\n  val l = mutableMapOf(\"q\" to 1)\n  return \"${l.putIfAbsent(\"q\", 2)} ${l.putIfAbsent(\"r\", 3)} $l\"\n}", "1 null {q=1, r=3}", TestName = "{m}(of another map)")]
  public void PutIfAbsent_StoresWhereNoValueIs(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  // The map's own member wins over a function of the file or of the class around the lambda.
  [TestCase("fun putIfAbsent(k: String, v: Int): Int? = -1\nfun f(): String {\n  val m = buildMap { putIfAbsent(\"b\", 2); putIfAbsent(\"b\", 3) }\n  return \"$m\"\n}", "{b=2}", TestName = "{m}(in buildMap)")]
  [TestCase("class H {\n  fun putIfAbsent(k: String, v: Int): Int? = -1\n  fun g(): String {\n    val m = linkedMapOf(\"a\" to 1)\n    val r = m.run { putIfAbsent(\"a\", 2) }\n    m.apply { putIfAbsent(\"b\", 3) }\n    return \"$r $m\"\n  }\n}\nfun f(): String = H().g()", "1 {a=1, b=3}", TestName = "{m}(in run and apply)")]
  [TestCase("fun putIfAbsent(k: String, v: Int): Int? = -1\nfun MutableMap<String, Int>.first(k: String): Int? = putIfAbsent(k, 1)\nfun f(): String {\n  val m = linkedMapOf(\"a\" to 5)\n  return \"${m.first(\"a\")} ${m.first(\"b\")} $m\"\n}", "5 null {a=5, b=1}", TestName = "{m}(in an extension)")]
  public void PutIfAbsentOfTheReceiver_IsTheMaps(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [Test]
  public void InCSharp_ItIsAMap() {
    var text = LegalizedCSharp.Emit(Import(Log), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("y null 1"));
  }

  [TestCase(Imported + "fun f(): Int {\n  val m = ConcurrentHashMap<String, Int>()\n  m[\"a\"] = 1\n  var s = 0\n  for (k in m.keys) s += m[k]!!\n  return s\n}", "order", TestName = "{m}(a loop over its keys)")]
  [TestCase(Imported + "fun f(): String {\n  val m = ConcurrentHashMap<String, Int>()\n  return \"$m\"\n}", "order", TestName = "{m}(its text)")]
  [TestCase(Imported + "fun f(): Int {\n  val m = ConcurrentHashMap<String, String?>()\n  m.put(\"a\", \"b\")\n  return m.size\n}", "nullable", TestName = "{m}(nullable values)")]
  [TestCase(Imported + "class C {\n  private val m: ConcurrentHashMap<String?, Int> = ConcurrentHashMap()\n  fun n(): Int = m.size\n}\nfun f(): Int = C().n()", "nullable", TestName = "{m}(declared nullable keys)")]
  [TestCase(Imported + "fun f(): Boolean {\n  val m = ConcurrentHashMap<String, Int>()\n  m[\"a\"] = 1\n  return m.contains(1)\n}", "containsValue", TestName = "{m}(contains)")]
  // putIfAbsent(k, d) ?: d there (kotlinc: 5, where a HashMap gives 1).
  [TestCase(Imported + "fun f(): Int {\n  val m = ConcurrentHashMap<String, Int>()\n  return m.getOrPut(\"a\") { m[\"a\"] = 5; 1 }\n}", "getOrPut", TestName = "{m}(getOrPut)")]
  [TestCase(Imported + "class C<V> {\n  private val m = ConcurrentHashMap<String, V>()\n  fun n(): Int = m.size\n}\nfun f(): Int = C<Int?>().n()", "nullable", TestName = "{m}(nullable values by the type argument of a class)")]
  [TestCase(Imported + "fun f(): Int {\n  val m = ConcurrentHashMap<String, Int>(32)\n  return m.size\n}", "capacity", TestName = "{m}(a capacity)")]
  [TestCase(Imported + "fun take(m: ConcurrentHashMap<String, Int>): Int = m.size\nfun f(): Int = 0", "order", TestName = "{m}(a parameter)")]
  [TestCase(Imported + "fun <K, V> ConcurrentHashMap(): String = \"mine\"\nfun f(): String {\n  val m = ConcurrentHashMap<String, Int>()\n  return \"${m.size}\"\n}", "a declaration of the file", TestName = "{m}(a function of the file beside the import)")]
  [TestCase(Imported + "class ConcurrentHashMap\nfun f(): Int {\n  val m = ConcurrentHashMap()\n  return 1\n}", "a declaration of the file", TestName = "{m}(a class of the file beside the import)")]
  public void OutsideTheSubset_IsRefusedByName(string source, string reason) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(string.Join("\n", result.Diagnostics), Does.Contain("ConcurrentHashMap").And.Contain(reason));
    });
  }

  // What the body sees under the name java hides the package.
  [TestCase("class Q { val util = U() }\nclass U { val concurrent = C() }\nclass C { fun <K, V> ConcurrentHashMap(): List<Int> = listOf(1, 2, 3) }\nclass W(val java: Q) {\n  fun g(): Int {\n    val m = java.util.concurrent.ConcurrentHashMap<String, Int>()\n    return m.size\n  }\n}\nfun f(): String = \"${W(Q()).g()}\"", "3", TestName = "{m}(a property of the class)")]
  [TestCase("class Q { val util = U() }\nclass U { val concurrent = C() }\nclass C { fun <K, V> ConcurrentHashMap(): List<Int> = listOf(1, 2, 3) }\nval java = Q()\nfun f(): String {\n  val m = java.util.concurrent.ConcurrentHashMap<String, Int>()\n  return \"${m.size}\"\n}", "3", TestName = "{m}(a property of the file)")]
  [TestCase("class Q { val util = U() }\nclass U { val concurrent = C() }\nclass C { fun <K, V> ConcurrentHashMap(): List<Int> = listOf(1, 2, 3) }\nfun f(): String {\n  val java = Q()\n  val m = java.util.concurrent.ConcurrentHashMap<String, Int>()\n  return \"${m.size}\"\n}", "3", TestName = "{m}(a variable)")]
  [TestCase("object java { val util = U() }\nclass Q { val util = U() }\nclass U { val concurrent = C() }\nclass C { fun <K, V> ConcurrentHashMap(): List<Int> = listOf(1, 2, 3) }\nfun f(): String {\n  val m = java.util.concurrent.ConcurrentHashMap<String, Int>()\n  return \"${m.size}\"\n}", "3", TestName = "{m}(an object)")]
  public void AJavaOfTheProgram_HidesThePackage(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  [TestCase("import java.util.concurrent.*\nfun ConcurrentHashMap(): String = \"mine\"\nfun f(): String {\n  val m = ConcurrentHashMap()\n  return m\n}", "mine", TestName = "{m}(over a star import)")]
  [TestCase("import java.util.concurrent.ConcurrentHashMap\nclass A {\n  fun <K, V> ConcurrentHashMap(): List<Int> = listOf(1, 2, 3)\n  fun g(): Int {\n    val m = ConcurrentHashMap<String, Int>()\n    return m.size\n  }\n}\nfun f(): String = \"${A().g()}\"", "3", TestName = "{m}(a member over the import)")]
  public void ADeclarationOfTheProgram_WinsAsInKotlinc(string source, string expected)
    => Assert.That(Run(source), Is.EqualTo(expected));

  // Without the import the name is no class of the library.
  [Test]
  public void WithoutTheImport_ItIsNotDeclared()
    => Assert.That(KotlinFrontend.Import("Snippet.kt", "fun f(): Int {\n  val m = ConcurrentHashMap<String, Int>()\n  return m.size\n}").Module, Is.Null);
}
