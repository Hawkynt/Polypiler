using System.Linq;
using NUnit.Framework;
using Polypiler.Core.IR;
using Polypiler.Prototype.Testing;

namespace Polypiler.Tests.Frontends.CSharp;

/// <summary>Tuples with a text, an object or a collection (#4108), held against the C# compiler's build of the same source.</summary>
[TestFixture]
public sealed class CSharpHeldTupleTests {

  private static string Source(string members) => $"using System; using System.Collections.Generic; public static class Snippet {{ {members} }}";

  /// <summary>Test design 1 to 8: what makes, hands on, reads and takes apart such a tuple gives the values of .NET.</summary>
  [TestCase("static (string Name, int Size) Of(int n) => (\"n\" + n, n * 2); public static string F(int n) { var t = Of(n); return t.Name + t.Size; }", TestName = "Result_NamedElements")]
  [TestCase("static (string, int) Of(int n) => (\"n\" + n, n); public static string F(int n) { var t = Of(n); return t.Item2 + t.Item1; }", TestName = "Result_ItemElements")]
  [TestCase("static (string Name, byte[] Data) Of(int n) => (\"a\", new byte[] { (byte)n, 7 }); public static int F(int n) { var (name, data) = Of(n); data[1] += 1; return name.Length + data[0] * data[1]; }", TestName = "Deconstruction_NewVariables")]
  [TestCase("static (string, int) Of(int n) => (\"ab\", n); public static int F(int n) { string s; int k; (s, k) = Of(n); (_, n) = Of(k + 1); return s.Length + k + n; }", TestName = "Deconstruction_KnownVariablesAndDiscards")]
  [TestCase("public static int F(int n) { var l = new List<(string Name, int Size)>(); for (var i = 0; i < n; ++i) l.Add((\"x\" + i, i * i)); var sum = 0; foreach (var (name, size) in l) sum += name.Length * size; foreach (var e in l) sum += e.Size; return sum + l.Count; }", TestName = "List_AddAndBothLoops")]
  [TestCase("public static int F(int n) { var l = new List<(string, int)> { (\"q\", 1), (\"rs\", n) }; return l[1].Item1.Length + l[1].Item2; }", TestName = "List_Initializer")]
  [TestCase("public static int F(int n) { var d = new Dictionary<int, (string Name, int At)>(); d[1] = (\"one\", n); d[2] = (\"two\", 5); if (d.TryGetValue(n, out var e)) return e.At + e.Name.Length; return -1; }", TestName = "Dictionary_ValueFound")]
  [TestCase("static int Take((string Name, long Size) t) => t.Name.Length + (int)t.Size; public static int F(int n) => Take((\"abc\", n)) + Take(n > 2 ? (\"a\", 1) : (\"ab\", 2));", TestName = "Argument_ConvertedElementsAndAChoice")]
  [TestCase("static (string, int) Of(int n) => (\"ab\", n); public static long F(int n) { (string, long) wide = Of(n); return wide.Item2 + wide.Item1.Length; }", TestName = "Conversion_OfATuple")]
  [TestCase("static (string, List<int>) Of(int n) { var l = new List<int>(); l.Add(n); return (\"k\", l); } public static int F(int n) { var a = Of(n); var b = a; b.Item2.Add(4); return a.Item2.Count + a.Item2[0]; }", TestName = "Copy_SharesTheList")]
  [TestCase("static (int Id, (string Name, int Size) Inner) Of(int n) => (n, (\"in\", n + 1)); public static int F(int n) { var t = Of(n); return t.Id + t.Inner.Name.Length * t.Inner.Size; }", TestName = "Nested_InATupleThatHoldsIt")]
  [TestCase("static int _at; static int Next() => ++_at; public static string F(int n) { _at = n; var t = (Next() + \"a\", Next()); return t.Item1 + t.Item2; }", TestName = "Elements_FromTheLeft")]
  [TestCase("static int Take((string, int) t) => t.Item1.Length + t.Item2; public static int F(int n) { byte[] d = { 1, 2, 3 }; var at = 0; var t = (\"a\", d[at++] + n); return Take(t) + at; }", TestName = "Elements_WithAStep")]
  [TestCase("static (string Name, int Size) Of(int n) { if (n < 0) return (\"\", 0); return (\"p\", n); } public static int F(int n) { var t = Of(n); t = (t.Name + \"!\", t.Size + 1); return t.Name.Length + t.Size; }", TestName = "Variable_AssignedAnew")]
  [TestCase("static int Sum((string Code, int Value)[] table) { var sum = 0; foreach (var (code, value) in table) sum += code.Length * value; for (var i = 0; i < table.Length; ++i) sum += table[i].Value; return sum; } public static int F(int n) => Sum([(\"01\", n), (\"1\", 2)]) + Sum(new (string, int)[0]) + Sum([]);", TestName = "Array_ArgumentLoopAndIndex")]
  [TestCase("public static int F(int n) { var l = new List<(string, int)> { (\"q\", n) }; var a = l.ToArray(); a[0] = (\"rst\", 5); return l[0].Item2 + a[0].Item1.Length + a[0].Item2; }", TestName = "Array_OfAList")]
  public void Tuples_GiveTheValuesOfDotNet(string members) => CSharpSourceAgreement.Require(Source(members));

  /// <summary>Test design 9: fields and static fields that hold such a tuple.</summary>
  [TestCase("public sealed class Box { public (string Name, int Size) Entry; public Box(int n) { this.Entry = (\"box\", n); } } public static class Snippet { public static int F(int n) { var b = new Box(n); b.Entry = (b.Entry.Name + \"es\", b.Entry.Size + 1); return b.Entry.Name.Length + b.Entry.Size; } }", TestName = "Field_GivenByTheConstructor")]
  [TestCase("public sealed class Table { private readonly (string Code, int Value)[] _entries; public Table((string Code, int Value)[] entries) { this._entries = entries; } public int Of(string code) { foreach (var (known, value) in this._entries) if (known == code) return value; return -1; } } public static class Snippet { public static int F(int n) => new Table([(\"0\", n), (\"1\", 4)]).Of(n > 1 ? \"0\" : \"1\"); }", TestName = "Field_AnArrayOfThem")]
  [TestCase("public static class Snippet { private static (string Name, int Size) _last = (\"none\", -1); public static int F(int n) { var before = _last.Name.Length; _last = (\"none\", n); return before + _last.Size; } }", TestName = "StaticField_WithAnInitializer")]
  public void Fields_HoldATuple(string source) => CSharpSourceAgreement.Require(source);

  /// <summary>Test design 10: the class is sealed, with a read-only field per element, and one for every list of types.</summary>
  [Test]
  public void Module_HasOneSealedClassPerListOfTypes() {
    var module = PrototypeFixture.Import("Snippet.cs", Source("static (string Name, int Size) A(int n) => (\"a\", n); static (string Name, int Size) B(int n) => A(n); public static int F(int n) => A(n).Size + B(n).Size;"));
    var held = module.Types.OfType<IrClassType>().Single();
    Assert.Multiple(() => {
      Assert.That(held.Name, Is.EqualTo("Tuple_str_i32"));
      Assert.That(held.IsSealed, Is.True);
      Assert.That(held.Fields.Select(field => (field.Name, field.Type, field.IsReadOnly)), Is.EqualTo(new[] { ("Name", IrType.String, true), ("Size", IrType.I32, true) }));
    });
  }

  /// <summary>Test design 11 to 15: what would tell the object from a value is refused by name.</summary>
  [TestCase("public static int F(int n) { (string, int) t = default; return t.Item2; }", "the default value of the tuple Tuple_str_i32", TestName = "Refused_DefaultLiteral")]
  [TestCase("public static int F(int n) { var t = default((string, int)); return t.Item2; }", "the default value of the tuple Tuple_str_i32", TestName = "Refused_DefaultExpression")]
  [TestCase("public static int F(int n) { var t = new ValueTuple<string, int>(); return t.Item2; }", "the default value of the tuple Tuple_str_i32", TestName = "Refused_NewWithoutArguments")]
  [TestCase("static T Nothing<T>() => default; public static int F(int n) => Nothing<(string, int)>().Item2;", "the default value of the tuple Tuple_str_i32", TestName = "Refused_DefaultOfATypeParameter")]
  [TestCase("static int G((string, int) t = default) => t.Item2; public static int F(int n) => G();", "the default value of the tuple Tuple_str_i32", TestName = "Refused_DefaultParameter")]
  [TestCase("static (string, int) _t; public static int F(int n) { _t = (\"a\", n); return _t.Item2; }", "the default value of the tuple Tuple_str_i32", TestName = "Refused_StaticFieldWithoutAValue")]
  [TestCase("public static int F(int n) { var d = new Dictionary<int, (string, int)>(); if (!d.TryGetValue(n, out var e)) return e.Item2; return 1; }", "TryGetValue of a tuple with a text or a collection that is read where the key is missing", TestName = "Refused_MissingValueRead")]
  [TestCase("public static bool F(int n) { var a = (\"a\", n); var b = (\"a\", 2); return a == b; }", "EqualsExpression on Tuple_str_i32", TestName = "Refused_Equality")]
  [TestCase("public static bool F(int n) { var a = (\"a\", n); return a.Equals((\"a\", 2)); }", "Equals", TestName = "Refused_EqualsMethod")]
  [TestCase("static bool Same<T>(T a, T b) => EqualityComparer<T>.Default.Equals(a, b); public static bool F(int n) => Same((\"a\", n), (\"a\", 2));", "the tuple Tuple_str_i32, which .NET compares by its elements", TestName = "Refused_EqualityComparer")]
  [TestCase("public static bool F(int n) { var l = new List<(string, int)>(); return l.Contains((\"a\", n)); }", "Contains of the tuple Tuple_str_i32", TestName = "Refused_Contains")]
  [TestCase("public static int F(int n) { var l = new List<(string, int)>(); return l.IndexOf((\"a\", n)); }", "IndexOf of the tuple Tuple_str_i32", TestName = "Refused_IndexOf")]
  [TestCase("public static int F(int n) { var s = new HashSet<(string, int)>(); return s.Count; }", "a key that is the tuple Tuple_str_i32", TestName = "Refused_SetElement")]
  [TestCase("public static int F(int n) { var s = new Dictionary<(string, int), int>(); return s.Count; }", "a key that is the tuple Tuple_str_i32", TestName = "Refused_DictionaryKey")]
  [TestCase("public static int F(int n) { (string, int)? t = null; return t.HasValue ? 1 : 0; }", "a tuple with a text or a collection that may be absent", TestName = "Refused_Optional")]
  [TestCase("public static int F(int n) { var t = (\"a\", n); t.Item2 = 4; return t.Item2; }", "beside a tuple an element of which is written", TestName = "Refused_WrittenElement")]
  [TestCase("public static int F(int n) { var t = new (string, int)[n]; return t.Length; }", "the default value of the tuple Tuple_str_i32", TestName = "Refused_ArrayWithoutElements")]
  [TestCase("public static int F(int n) { var t = new[] { (\"a\", n) }; Array.Clear(t); return t.Length; }", "the default value of the tuple Tuple_str_i32", TestName = "Refused_ArrayCleared")]
  [TestCase("public static int F(int n) { var t = new[] { (\"a\", n) }; Array.Resize(ref t, 3); return t.Length; }", "Array.Resize of (string, int n)[]", TestName = "Refused_ArrayResized")]
  public void Refused_ByName(string members, string named) => CSharpSourceAgreement.RequireRefusal(Source(members), named);

  /// <summary>Test design 16: a field no constructor gives a tuple, and a record that compares one.</summary>
  [TestCase("public sealed class Box { public (string, int) Entry; } public static class Snippet { public static int F(int n) => new Box().Entry.Item2; }", "a field of a tuple with a text or a collection that may have no value, Entry", TestName = "Refused_FieldWithoutAValue")]
  [TestCase("public sealed record Box((string, int) Entry); public static class Snippet { public static int F(int n) => new Box((\"a\", n)).Entry.Item2; }", "in a record, which compares it", TestName = "Refused_FieldOfARecord")]
  [TestCase("public ref struct Walk { public (string, int) Entry; public int At; public Walk(int at) { this.At = at; } } public static class Snippet { public static int F(int n) { var walk = new Walk(n); return walk.At; } }", "the default value of the tuple Tuple_str_i32", TestName = "Refused_FieldOfARefStruct")]
  public void Fields_RefusedByName(string source, string named) => CSharpSourceAgreement.RequireRefusal(source, named);

}
