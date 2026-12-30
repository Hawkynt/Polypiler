using System;
using NUnit.Framework;
using Polypiler.Backends.Testing;
using Polypiler.Core.Backends.CSharp;
using Polypiler.Core.Frontends.Kotlin;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.Kotlin;

/// <summary>
/// A getter of a class declared <c>Char</c> or <c>Char?</c> is a character, as a field declared so is (#4357): in a
/// template, in a concatenation, compared with a character, through an interface it overrides, private, and by its
/// <c>code</c>. The outcomes are those of <c>kotlinc</c> 2.4.21 on Temurin 27.
/// </summary>
[TestFixture]
public sealed class KotlinCharGettersTests {

  private const string Getters = "interface Named { val initial: Char }\n\nclass S(val name: String) : Named {\n    val first: Char get() = name[0]\n    val maybe: Char? get() = if (name.length > 3) name[3] else null\n    override val initial: Char get() = name[name.length - 1]\n    private val hidden: Char get() = name[1]\n    fun both(): String = \"$hidden$first\"\n}\n\nobject Grade {\n    val mark: Char get() = 'B'\n}\n\nfun f(): String {\n    val s = S(\"tone\")\n    val n: Named = S(\"abc\")\n    val joined = \"\" + s.first + s.maybe + S(\"ab\").maybe\n    return \"${s.first} $joined ${s.initial} ${n.initial} ${s.both()} ${s.first == 't'} ${Grade.mark} ${s.first.code}\"\n}\n\n";

  private const string Expected = "t tenull e c ot true B 116";

  private static IrModule Import(string source) {
    var result = KotlinFrontend.Import("Snippet.kt", source);
    return result.Module ?? throw new InvalidOperationException(string.Join(Environment.NewLine, result.Diagnostics));
  }

  [Test]
  public void CharGetters_AreCharacters()
    => Assert.That(PrototypeFixture.InterpretedOutcome(Import(Getters), new PrototypeCall("f", [])), Is.EqualTo(Expected));

  // The text alone, which the C# wrote with the numbers - "116 116101null 101 99 111116 true B" - before.
  [Test]
  public void InCSharp_CharGettersAreWrittenAsCharacters() {
    var text = LegalizedCSharp.Emit(Import(Getters.Replace(" ${s.first.code}", "", StringComparison.Ordinal)), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo("t tenull e c ot true B"));
  }

  [Test]
  public void InCSharp_CharGettersAreCharacters() {
    var text = LegalizedCSharp.Emit(Import(Getters), CSharpProfile.Default)[0].Content;
    Assert.That(GeneratedCSharp.Compile(text, false).Method("f").Invoke(null, []), Is.EqualTo(Expected));
  }
}
