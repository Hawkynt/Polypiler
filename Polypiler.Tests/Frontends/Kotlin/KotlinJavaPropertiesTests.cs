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
/// <c>java.util.Properties</c> in the Kotlin frontend (#4007): <c>load</c> as the javadoc of
/// <c>Properties.load</c> reads a stream, and <c>stringPropertyNames()</c> in the order the JDK gives it, a
/// new <c>HashMap</c> filled in the order of the <c>ConcurrentHashMap</c> under the properties. Every
/// expected text is what kotlinc 2.4.21 on openjdk 27 printed for the same input; the sequences of keys
/// are some of the 360 random ones the model of the order was checked on (#4007).
/// </summary>
[TestFixture]
public sealed class KotlinJavaPropertiesTests {

  private const string Imported = "import java.util.Properties\nimport java.io.ByteArrayInputStream\n";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  private static string Run(string source) => PrototypeFixture.InterpretedOutcome(Import(source), new PrototypeCall("f", []));

  /// <summary>A function that loads the bytes and shows the properties by sorted key, or the message of the error.</summary>
  private static string Loading(string bytes)
    => Imported + "fun f(): String {\n  val p = Properties()\n  return try {\n    p.load(ByteArrayInputStream(byteArrayOf(" + bytes + ")))\n"
      + "    p.stringPropertyNames().toList().sortedBy { it }.joinToString(\" \") { \"[\" + it + \"]=[\" + p.getProperty(it, \"?\") + \"]\" }\n"
      + "  } catch (e: IllegalArgumentException) {\n    \"IAE \" + e.message\n  }\n}";

  [TestCase("97,61,98,10,99,32,58,32,100,10,101,32,102,10,103,10,32,32,104,61,105,32,32,10", "[a]=[b] [c]=[d] [e]=[f] [g]=[] [h]=[i  ]", TestName = "{m}(plain lines)")]
  [TestCase("35,32,99,10,33,32,100,10,32,32,35,32,101,10,107,61,118,10", "[k]=[v]", TestName = "{m}(comments)")]
  [TestCase("35,32,99,111,109,109,101,110,116,32,92,10,120,61,49,10", "[x]=[1]", TestName = "{m}(comment not continued)")]
  [TestCase("97,61,111,110,101,32,92,10,32,32,32,32,116,119,111,92,10,32,116,104,114,101,101,10", "[a]=[one twothree]", TestName = "{m}(continuation)")]
  [TestCase("97,61,98,92,13,10,32,32,99,13,10,100,61,101,13,101,50,61,102,10", "[a]=[bc] [d]=[e] [e2]=[f]", TestName = "{m}(line ends)")]
  [TestCase("107,92,32,101,121,61,118,92,61,119,10,107,50,92,58,120,58,121,10", "[k ey]=[v=w] [k2:x]=[y]", TestName = "{m}(escaped separators)")]
  [TestCase("116,61,92,116,92,110,92,114,92,102,92,113,92,92,92,117,48,48,52,49,92,117,48,48,101,57,10", "[t]=[\u0009\u000a\u000d\u000cq\\A\u00e9]", TestName = "{m}(escapes)")]
  [TestCase("117,61,92,117,48,48,10", "IAE Malformed \\uxxxx encoding.", TestName = "{m}(short \\u)")]
  [TestCase("117,61,92,117,48,48,122,122,10", "IAE Malformed \\uxxxx encoding.", TestName = "{m}(bad \\u)")]
  [TestCase("97,61,61,98,10,98,61,58,99,10,99,32,58,58,100,10", "[a]=[=b] [b]=[:c] [c]=[:d]", TestName = "{m}(separators twice)")]
  [TestCase("97,61,98,92", "[a]=[b]", TestName = "{m}(backslash at the end)")]
  [TestCase("97,61,49,10,97,61,50,10", "[a]=[2]", TestName = "{m}(repeated key)")]
  [TestCase("10,10,32,32,32,10,9,12,122,61,10", "[z]=[]", TestName = "{m}(blank lines)")]
  [TestCase("120,61,-23,-1,10", "[x]=[\u00e9\u00ff]", TestName = "{m}(ISO-8859-1 bytes)")]
  [TestCase("112,61,113,92,10,35,32,110,111,116,32,97,32,99,111,109,109,101,110,116,10", "[p]=[q# not a comment]", TestName = "{m}(continued hash)")]
  [TestCase("101,61,92,10", "[e]=[]", TestName = "{m}(empty continued value)")]
  [TestCase("92,10,35,99,10,120,61,49,10", "[x]=[1]", TestName = "{m}(comment after a lone backslash)")]
  [TestCase("92,13,10,33,99,10,120,61,49,10", "[x]=[1]", TestName = "{m}(comment after a lone backslash and CRLF)")]
  [TestCase("120,61,49,10,92,10", "[]=[] [x]=[1]", TestName = "{m}(lone backslash as the last line)")]
  [TestCase("120,61,49,10,92", "[]=[] [x]=[1]", TestName = "{m}(lone backslash at the end)")]
  [TestCase("120,61,49,10,92,13,10", "[x]=[1]", TestName = "{m}(lone backslash and CRLF at the end)")]
  [TestCase("120,61,49,10,92,10,32", "[x]=[1]", TestName = "{m}(lone backslash, then a space)")]
  public void Load_ReadsAsTheJdkDoes(string bytes, string expected)
    => Assert.That(Run(Loading(bytes)), Is.EqualTo(expected));

  /// <summary>A function that sets ("+key") and removes ("-key") in turn and joins the names.</summary>
  private static string Sequence(string operations)
    => Imported + "fun f(): String {\n  val p = Properties()\n"
      + string.Concat(operations.Split(' ').Select(operation => operation[0] == '+' ? $"  p.setProperty(\"{operation[1..]}\", \"v\")\n" : $"  p.remove(\"{operation[1..]}\")\n"))
      + "  return p.stringPropertyNames().joinToString(\",\")\n}";

  [TestCase("+k378 +b03b1a +1bb0. +AaAa +1bb0. +Aa +k170 +1bb0. +k603 +Aa +z3z1_1 +Aa +k223 +c30a0y +3x. -b03b1a +Aa +Aa +Aa +Aa +k223 +k50 +.c0b1 +0ax", "Aa,k50,0ax,3x.,k170,1bb0.,z3z1_1,k378,k223,AaAa,k603,c30a0y,.c0b1", TestName = "{m}(sequence 0)")]
  [TestCase("+AaBB +Aa +_x1 +BBAa +1y +cyb0a2z +BB +AaBB +k164 +k622 +Aa +BBAa +. +k405 -Aa +k534 +cz_2 +BBBB +k534 +1z0y1cyx +BBAa +0z2 +_33c +2 +BB +_0x0 +_cb2 +_.0 +BBBB +._ +k49 -_.0 +a +k137 +acxy2 +BBBB +ayba2 +BB +k588 +k346 +zzax +k38 +c00caa +bz1y +x.z1x. +333c3b -_0x0 +k782 +k49 +121_10 +k860 +a +Aa +Aa +k373 +33 +k546 +1x3ya +AaBB +BBBB +0a +AaBB +BB -33 +BBBB +k351 +Aa +AaBB +aa22bbx +0xyy +k38 +k665 +b3zx_ +k494 -k665 +Aa +bbyy +AaBB +k5 +k18 +BBBB +AaBB +k575 +.aca_2_. +BB +200 +AaBB +c2y02 +k451 +k494 +BBAa +Aa +0zb1 +x -k534 +cca +AaBB +30b2zzb. +13._ba2 +0013by02 +c2y02 +b +k121 +k642 +xxayxy0 +k402 +AaAa +Aa -k18 +AaBB -1x3ya +k814 +Aa -bz1y +k588 +Aa +BBBB +k346 +2 +BB +33 +AaAa +k530 +Aa +30y__ +k161 +x -k161 +31132.x +k575 +_bcb2 +k839 -a +k869 +k456 +AaBB +yca_ +k346 +BB -1y +121_10 +baac +cxbyx2ab +AaAa +b11z30c +k49 +b3zx_ +..30x.y +k890 +k777 +Aa +BBAa +k914 +BBBB +bx3a3yy +Aa -k869 +BB +AaBB +z_z1b0 +AaBB +k546 -xxayxy0 +k180 -aa22bbx +BBBB +_zay -cca +cca +c_.bbcz. +Aa -BB +BB +BB +z01y0bb +k161 +AaAa +k530 +_03aa.3x -BB +.c0xxbcz +30y__ -BBBB +0a -_03aa.3x +BB -BBBB +AaBB +k570 +k912 +BBBB +BBAa -x +k606 +Aa -BBBB +AaAa +AaAa +BBAa +Aa", "cca,..30x.y,baac,yca_,k38,333c3b,ayba2,k860,.aca_2_.,k782,1z0y1cyx,_bcb2,k622,k588,k346,k546,BBAa,AaBB,AaAa,k814,x.z1x.,c2y02,0z2,k5,13._ba2,.,k180,k49,0a,2,200,k570,k451,k373,k494,k890,k530,k575,k137,k456,k777,Aa,BB,k606,30b2zzb.,cz_2,b11z30c,0013by02,z_z1b0,bx3a3yy,zzax,b3zx_,bbyy,0zb1,k161,c_.bbcz.,k121,k164,_cb2,k642,_x1,z01y0bb,cyb0a2z,k402,_zay,k405,33,k914,b,k839,.c0xxbcz,acxy2,c00caa,_33c,._,k351,31132.x,30y__,121_10,cxbyx2ab,k912,0xyy", TestName = "{m}(sequence 1)")]
  [TestCase("+3.110a. +3.110a. +z", "3.110a.,z", TestName = "{m}(sequence 2)")]
  [TestCase("+Aa +.az. +.az. -.az. +x_ +k167 +k674 +2.ca3cac +yz0xc -.az. +k460 -2.ca3cac +k39 -k674 +Aa -.az. -k167 +k337 +y_ +k768", "Aa,k39,k460,y_,x_,yz0xc,k337,k768", TestName = "{m}(sequence 7)")]
  [TestCase("+AaAaBB +BBAaBB +BBAaAa +BBBBBB +AaBBBB +AaBBAa +AaAaAa +BBBBAa +AaAaBB +BBBBAa +AaAaAa +AaAaAa +AaAaAa", "AaAaBB,BBAaBB,BBAaAa,BBBBBB,AaBBBB,AaBBAa,AaAaAa,BBBBAa", TestName = "{m}(presized 1)")]
  [TestCase("+AaBBBB +BBAaAa +BBAaBB +AaAaBB +k856 +k605 +k576 +k181 +k180 +AaAaAa +AaBBAa +BBBBAa +BBBBBB +AaAaAa +k856 +AaBBBB +AaBBAa +BBBBBB", "AaBBBB,BBAaAa,BBAaBB,AaAaBB,AaAaAa,AaBBAa,BBBBAa,BBBBBB,k605,k181,k180,k576,k856", TestName = "{m}(presized 17)")]
  [TestCase("+BBBBBB +AaBBAa +BBAaAa +AaBBBB +AaAaAa +BBAaBB +AaAaBB +BBBBAa +BBBBAa +BBAaAa +AaAaAa +BBAaBB +AaAaAa", "BBBBBB,AaBBAa,BBAaAa,AaBBBB,AaAaAa,BBAaBB,AaAaBB,BBBBAa", TestName = "{m}(presized 22)")]
  [TestCase("+k693 +k645 +k725 +k183 +k184 +AaAaBB +AaBBAa +BBAaBB +BBBBBB +BBAaAa +AaBBBB +AaAaAa +BBBBAa +k645 +AaBBAa +AaBBAa +BBBBAa +k645", "AaAaBB,AaBBAa,BBAaBB,BBBBBB,BBAaAa,AaBBBB,AaAaAa,BBBBAa,k183,k184,k693,k645,k725", TestName = "{m}(presized 24)")]
  public void TheNames_AreInTheJvmsOrder(string operations, string expected)
    => Assert.That(Run(Sequence(operations)), Is.EqualTo(expected));

  // Eight keys of one hash among many others: at 64 bins the bin would be a tree, whose order is not kept.
  [Test]
  public void ABinThatWouldBeATree_IsNotSupported()
    => Assert.That(() => Run(Sequence("+BBBBAaBB +AaBBBBAa +AaAaAaBB +AaAaBBAa +k886 +k573 +k877 +k946 +k799 +k476 +k462 +k520 +k875 +k601 +k194 +k189 +k823 +k524 +k487 +k644 +k628 +k812 +k190 +k96 +k457 +k310 +k145 +k92 +k551 +k829 +k911 +k710 +k649 +k42 +k609 +k405 +k987 +k463 +k669 +k756 +k630 +k665 +k161 +k638 +k15 +k851 +k541 +k64 +k60 +k36 +k900 +k247 +k614 +k30 +BBBBBBBB +BBAaBBBB +AaBBAaBB +AaAaAaAa +BBBBBBAa +AaBBAaAa +BBBBAaAa +BBAaAaAa +AaAaBBBB +BBAaAaBB +AaBBBBBB +BBAaBBAa +k630 +k829 +BBAaBBAa +k987 +AaAaBBAa")), Throws.Exception.With.Message.Contains("tree"));

  [Test]
  public void TheMembers_AreTheJdks()
    => Assert.That(Run(Imported + "fun f(): String {\n  val p = Properties()\n  return \"${p.isEmpty()} ${p.size} ${p.setProperty(\"a\", \"1\")} ${p.setProperty(\"a\", \"2\")} ${p.getProperty(\"a\")} ${p.getProperty(\"b\")} ${p.getProperty(\"b\", \"d\")} ${p.getProperty(\"a\", \"d\")} ${p.containsKey(\"a\")} ${p.remove(\"a\")} ${p.remove(\"a\")} ${p.size} ${p.isEmpty()}\"\n}"),
      Is.EqualTo("true 0 null 1 2 null d 2 true 2 null 0 true"));

  // The argument of the default is evaluated whether the key is there or not, after the key.
  [Test]
  public void GetProperty_EvaluatesItsDefaultAlways()
    => Assert.That(Run(Imported + "fun f(): String {\n  val p = Properties()\n  var log = \"\"\n  fun side(s: String): String {\n    log += s\n    return s\n  }\n  p.setProperty(\"a\", \"1\")\n"
        + "  val x = p.getProperty(side(\"a\"), side(\"d\")) + p.getProperty(side(\"b\"), side(\"e\"))\n  return x + log\n}"),
      Is.EqualTo("1eadbe"));

  // A Properties is a Hashtable: equal to another of the same keys and values, also in a list and a data class.
  [Test]
  public void Equality_ComparesTheContents()
    => Assert.That(Run(Imported + "data class D(val p: Properties)\nfun f(): String {\n  val p = Properties()\n  val q = Properties()\n  val empty = p == q\n  p.setProperty(\"a\", \"b\")\n  val apart = p == q\n"
        + "  q.setProperty(\"a\", \"b\")\n  return \"$empty $apart ${p == q} ${p != q} ${p === q} ${listOf(p).contains(q)} ${listOf(p).indexOf(q)} ${D(p) == D(q)}\"\n}"),
      Is.EqualTo("true false true false false true 0 true"));

  [Test]
  public void Equality_InCSharp_KeepsTheHashOfADataClass() {
    var source = Imported + "data class D(val n: Int, val p: Properties)\nfun f(): Boolean = D(1, Properties()) == D(1, Properties())";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.True);
  }

  // getProperty is String! in Kotlin: a missing key is null where a String? goes, a NullPointerException where a String does.
  [TestCase("val s: String = p.getProperty(\"z\")\n    s", "npe", TestName = "{m}(a variable)")]
  [TestCase("take(p.getProperty(\"z\"))", "npe", TestName = "{m}(a parameter)")]
  [TestCase("\"\" + p.getProperty(\"z\").length", "npe", TestName = "{m}(a receiver)")]
  [TestCase("\"\" + (p.getProperty(\"z\") == \"b\") + (p.getProperty(\"a\") == \"1\")", "falsetrue", TestName = "{m}(an equality)")]
  [TestCase("val s: String = p.getProperty(\"a\")\n    s", "1", TestName = "{m}(a key that is there)")]
  [TestCase("val s: String? = p.getProperty(\"z\")\n    s ?: \"none\"", "none", TestName = "{m}(a nullable variable)")]
  public void AMissingValue_WhereAStringGoes(string value, string expected) {
    var source = Imported + "fun take(s: String): String = s\nfun f(): String {\n  val p = Properties()\n  p.setProperty(\"a\", \"1\")\n  return try {\n    " + value + "\n  } catch (e: NullPointerException) {\n    \"npe\"\n  }\n}";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.Multiple(() => {
      Assert.That(Run(source), Is.EqualTo(expected));
      Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(expected));
    });
  }

  [Test]
  public void ByItsFullName_ItIsTheSame()
    => Assert.That(Run("fun f(): String {\n  val q = java.util.Properties()\n  q.setProperty(\"k\", \"v\")\n  return \"${q.size} ${q.stringPropertyNames()}\"\n}"), Is.EqualTo("1 [k]"));

  [Test]
  public void InCSharp_TheLoadAndTheOrderAreTheJdks() {
    var source = Imported + "fun f(): String {\n  val p = Properties()\n  p.load(ByteArrayInputStream(byteArrayOf(97, 61, 98, 92, 10, 32, 32, 99, 10, 66, 66, 61, 49, 10, 65, 97, 58, 50, 10)))\n  return p.stringPropertyNames().joinToString(\",\") { it + \"=\" + p.getProperty(it, \"?\") }\n}";
    var text = LegalizedCSharp.Emit(Import(source), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("BB=1,Aa=2,a=bc"));
  }

  [TestCase(Imported + "fun f(): Unit = Properties().store(java.io.ByteArrayOutputStream(), \"c\")", "store", TestName = "{m}(store)")]
  [TestCase(Imported + "fun f(): Int = Properties().keys().toList().size", "keys", TestName = "{m}(keys)")]
  [TestCase(Imported + "fun f(): Int = Properties(Properties()).size", "defaults", TestName = "{m}(defaults)")]
  [TestCase(Imported + "fun f(): Int = Properties().hashCode()", "hashCode", TestName = "{m}(another member)")]
  [TestCase(Imported + "fun f(): Int = Properties().stringPropertyNames(1).size", "stringPropertyNames", TestName = "{m}(arguments)")]
  [TestCase(Imported + "fun f() {\n  Properties().setProperty(\"a\", 1)\n}", "strings", TestName = "{m}(a value that is no String)")]
  [TestCase(Imported + "fun f(): Unit = Properties().load(\"a=b\")", "InputStream", TestName = "{m}(load of no stream)")]
  [TestCase(Imported + "fun f(): Int = Properties().entries", "entries", TestName = "{m}(a property)")]
  [TestCase(Imported + "fun f(): Int = setOf(Properties(), Properties()).size", "Set", TestName = "{m}(an element of a set)")]
  [TestCase(Imported + "fun f(): Int = hashMapOf(Properties() to 1).size", "Map", TestName = "{m}(a key of a map)")]
  public void OutsideTheSubset_IsRefusedByName(string source, string name) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    Assert.Multiple(() => {
      Assert.That(result.Module, Is.Null);
      Assert.That(string.Join("\n", result.Diagnostics), Does.Contain(name));
    });
  }
}
