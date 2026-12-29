using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>java.util.Properties</c> (#4007): a class of the module holding the values by key, the keys in the
/// order the JDK's <c>ConcurrentHashMap(8)</c> under a <c>Properties</c> enumerates them, and the number
/// of its bins, so that <c>stringPropertyNames()</c> - a new <c>HashMap</c> filled in that order - comes out
/// in the JVM's order. The table is the JDK's: 16 bins at first, a key appended to the bin of
/// <c>(h ^ h &gt;&gt;&gt; 16) &amp; 0x7fffffff</c>, the table doubled when the count reaches three quarters
/// of it, each bin split by the lastRun rule (the tail that goes one way kept, the nodes before it
/// prepended in turn), a bin of eight or more below 64 bins presized; a bin that would become a tree is
/// not kept and throws a <c>NotSupportedException</c>, as a treeified bucket of a <c>HashMap</c> does.
/// That model was checked against openjdk 27 on 360 random sequences. <c>load</c> reads a stream as the
/// javadoc of <c>Properties.load</c> specifies: ISO-8859-1, natural and logical lines, comments, the
/// separators and the escapes.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region java.util.Properties

  /// <summary>The class of the properties, made at the first use.</summary>
  private Container? _javaProperties;

  /// <summary>The values by key, in the order of insertion; the order is the keys'.</summary>
  private static readonly IrType PropertyValues = IrType.Map(IrType.String, IrType.String, MapOrder.Insertion);

  /// <summary>The keys in the order of the JDK's table.</summary>
  private static readonly IrType PropertyKeys = IrType.List(IrType.String);

  /// <summary>The order of the names <c>stringPropertyNames()</c> gives, a <c>HashMap</c>'s.</summary>
  private static readonly IrType PropertyNames = IrType.Set(IrType.String, MapOrder.JavaHash);

  private const string MalformedEscape = "Malformed \\uxxxx encoding.";

  private bool IsJavaProperties(IrType type) => this._javaProperties is { } made && type == IrType.Object(made.Type!);

  /// <summary>Whether <c>Properties</c> stands for <c>java.util.Properties</c>: imported by its name or with <c>java.util.*</c>, no class of the program of the name, and no other import that gives it, which wins over a star.</summary>
  private bool ImportsJavaProperties() => this._imports.Any(import => import is "java.util.Properties" or "java.util.*") && this.TypeNamed("Properties") is null
    && !this._imports.Any(import => import != "java.util.Properties" && (import.EndsWith(".Properties", StringComparison.Ordinal) || import.EndsWith(" as Properties", StringComparison.Ordinal)));

  /// <summary>The type of <c>java.util.Properties</c> by its full name or its imported one, or <see langword="null"/>.</summary>
  private IrType? JavaPropertiesTypeNamed(KTypeRef type) => type.Arguments.Count > 0 ? null : type.Name switch {
    "java.util.Properties" => this.JavaPropertiesType(type),
    "Properties" when this.ImportsJavaProperties() => this.JavaPropertiesType(type),
    _ => null
  };

  private Container JavaPropertiesClass(KNode at) => this._javaProperties ??= this.LibraryClass("Properties", [
    ("kotlin_values", TypeRef("MutableMap", TypeRef("String"), TypeRef("String")), PropertyValues),
    ("kotlin_keys", TypeRef("MutableList", TypeRef("String")), PropertyKeys),
    ("kotlin_bins", TypeRef("Int"), IrType.I32)
  ], at, ["kotlin_keys", "kotlin_bins"]);

  private IrType JavaPropertiesType(KNode at) => IrType.Object(this.JavaPropertiesClass(at).Type!);

  /// <summary>
  /// The values <c>getProperty(k)</c> gave, a <c>String!</c> in Kotlin: no smart cast proves that one holds a
  /// value, so where Kotlin uses it as its value it is tested, and a missing one throws the
  /// <c>NullPointerException</c> kotlinc's own check does (<see cref="Value"/>).
  /// </summary>
  private readonly HashSet<IrExpr> _unprovenValues = new(ReferenceEqualityComparer.Instance);

  /// <summary><c>p == q</c>: a <c>Properties</c> is a <c>Hashtable</c>, equal to one of the same keys and values.</summary>
  private IrExpr SameProperties(IrExpr left, IrExpr right) => this.Same(this.PropertiesValues(left), this.PropertiesValues(right), PropertyValues);

  private IrExpr PropertiesValues(IrExpr properties) => new IrFieldLoad(properties, this._javaProperties!.Fields[0]);

  private IrExpr PropertiesKeys(IrExpr properties) => new IrFieldLoad(properties, this._javaProperties!.Fields[1]);

  private IrExpr PropertiesBins(IrExpr properties) => new IrFieldLoad(properties, this._javaProperties!.Fields[2]);

  private bool IsJavaPropertiesConstructor(string name) => name == "Properties" && this.Scope.Find(name) is null && this.ImportsJavaProperties();

  /// <summary><c>Properties()</c>: no values, the 16 bins of the table a <c>ConcurrentHashMap(8)</c> starts with.</summary>
  private IrExpr NewJavaProperties(KCall call) {
    if (call.Arguments.Count > 0 || call.Trailing is not null)
      throw Refuse(KotlinFrontend.Function, call, "java.util.Properties with defaults or a capacity is outside the imported subset");

    var type = this.JavaPropertiesType(call);
    return new IrNew(type, this._javaProperties!.Type!.Constructors[0], [
      new IrCollection(IrCollectionOp.MapNew, PropertyValues, []), new IrCollection(IrCollectionOp.ListNew, PropertyKeys, []), Integer(16)
    ]);
  }

  private static KotlinRefusal JavaPropertiesMemberRefused(KNode at, string name)
    => Refuse(KotlinFrontend.Function, at, $"the member '{name}' of java.util.Properties is outside the imported subset");

  /// <summary><c>p.size</c>, or <see langword="null"/> for any other property.</summary>
  private IrExpr? JavaPropertiesProperty(IrExpr receiver, KMember member)
    => member.Name == "size" ? new IrCollection(IrCollectionOp.MapCount, IrType.I32, [this.PropertiesValues(receiver)]) : null;

  /// <summary>The members of a <c>Properties</c> the subset has, or <see langword="null"/> for any other.</summary>
  private IrExpr? JavaPropertiesCall(IrExpr receiver, KMember member, KCall call) {
    var arguments = call.Arguments;
    if (call.Trailing is not null || arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    IrExpr Text(int index) {
      var value = this.Value(this.Expression(arguments[index], IrType.String));
      return value.Type.IsString ? value
        : throw Refuse(KotlinFrontend.Function, arguments[index], $"{member.Name} of a {Spelled(value.Type)} is outside the imported subset: the keys and values of a Properties are strings here");
    }

    var optional = IrType.Optional(IrType.String);
    switch (member.Name, arguments.Count) {
      case ("getProperty", 1 or 2): {
        var properties = this.Once(receiver, "properties");
        var key = this.Once(Text(0), "key");
        var values = this.PropertiesValues(properties);
        var found = new IrCollection(IrCollectionOp.MapContainsKey, IrType.Bool, [values, key]);
        var held = new IrCollection(IrCollectionOp.MapGet, IrType.String, [values, key]);
        // The default is an argument: it is evaluated where the key is there, too.
        if (arguments.Count == 2)
          return new IrConditional(found, held, this.Once(Text(1), "default"));

        var value = new IrConditional(found, new IrSome(held), new IrNone(optional));
        this._unprovenValues.Add(value);
        return value;
      }
      case ("setProperty", 2):
        return new IrCall(this.PropertiesPut(call), optional, [receiver, Text(0), Text(1)]);
      case ("remove", 1):
        return new IrCall(this.PropertiesRemove(call), optional, [receiver, Text(0)]);
      case ("containsKey", 1):
        // A target may test the key before it reads the map, key in values: the receiver is evaluated first.
        return new IrCollection(IrCollectionOp.MapContainsKey, IrType.Bool, [this.PropertiesValues(this.Once(receiver, "properties")), Text(0)]);
      case ("isEmpty", 0):
        return Binary(IrBinaryOp.Equal, new IrCollection(IrCollectionOp.MapCount, IrType.I32, [this.PropertiesValues(receiver)]), Integer(0));
      case ("stringPropertyNames", 0):
        return new IrCall(this.PropertiesNames(call), PropertyNames, [receiver]);
      case ("load", 1): {
        var stream = this.Value(this.Expression(arguments[0], null));
        if (!this.IsInputStream(stream.Type))
          throw Refuse(KotlinFrontend.Function, arguments[0], $"load of a {Spelled(stream.Type)} is outside the imported subset: it reads a java.io.InputStream");

        return new IrCall(this.PropertiesLoad(call), IrType.Void, [receiver, stream]);
      }
      default:
        return null;
    }
  }

  /// <summary>Whether a code unit is the white space of a properties file: a space, a tab or a form feed.</summary>
  private static IrExpr PropertyWhite(IrExpr code)
    => Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.LogicalOr, Binary(IrBinaryOp.Equal, code, Integer(' ')), Binary(IrBinaryOp.Equal, code, Integer('\t'))), Binary(IrBinaryOp.Equal, code, Integer('\f')));

  private static IrExpr Is(IrExpr code, char value) => Binary(IrBinaryOp.Equal, code, Integer(value));

  private static IrExpr Either(IrExpr left, IrExpr right) => Binary(IrBinaryOp.LogicalOr, left, right);

  private static IrExpr Both(IrExpr left, IrExpr right) => Binary(IrBinaryOp.LogicalAnd, left, right);


  private static IrStmt Set(IrLocal local, IrExpr value) => new IrAssign(local, value);

  private static IrStmt Block(params IrStmt[] statements) => new IrBlock(statements);

  private static IrStmt When(IrExpr condition, IrStmt then, IrStmt? otherwise = null)
    => new IrIf(condition, then as IrBlock ?? new IrBlock([then]), otherwise is null ? null : otherwise as IrBlock ?? new IrBlock([otherwise]));

  private static IrExpr CodeUnitText(IrExpr code) => new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnit, IrType.String, [new IrConvert(IrType.U16, code)]);

  /// <summary>The spread hash of a key in a <c>ConcurrentHashMap</c>: <c>(h ^ h &gt;&gt;&gt; 16) &amp; 0x7fffffff</c>.</summary>
  private string PropertiesSpread()
    => this.Helper("java properties spread", IrType.I32, [new IrLocal("key", IrType.String)], parameters => {
      var hash = new IrLocal("hash", IrType.I32);
      return [
        new IrDeclare(hash, new IrCall(this.StringHash(), IrType.I32, [Local(parameters[0])])),
        new IrReturn(Binary(IrBinaryOp.And, Binary(IrBinaryOp.Xor, Local(hash), Binary(IrBinaryOp.ShiftRightLogical, Local(hash), Integer(16))), Integer(0x7fffffff)))
      ];
    });

  private IrExpr Spread(IrExpr key) => new IrCall(this.PropertiesSpread(), IrType.I32, [key]);

  /// <summary>The bin of a key in a table of <paramref name="bins"/> bins.</summary>
  private IrExpr BinOf(IrExpr key, IrExpr bins) => Binary(IrBinaryOp.And, this.Spread(key), Binary(IrBinaryOp.Subtract, bins, Integer(1)));

  /// <summary>The count at which the table doubles, <c>sizeCtl</c>: <c>n - n / 4</c>.</summary>
  private static IrExpr SizeControl(IrExpr bins) => Binary(IrBinaryOp.Subtract, bins, Binary(IrBinaryOp.ShiftRight, bins, Integer(2)));

  /// <summary>
  /// <c>setProperty(k, v)</c>, the <c>putVal</c> of the table: a key already there keeps its place, a new one
  /// goes to the end of its bin; a bin of eight or more before the put presizes the table or, at 64 bins
  /// and more, would become a tree; then the table doubles while the count reaches three quarters.
  /// </summary>
  private string PropertiesPut(KNode at) {
    var type = this.JavaPropertiesType(at);
    var optional = IrType.Optional(IrType.String);
    return this.Helper("java properties put", optional, [new IrLocal("properties", type), new IrLocal("key", IrType.String), new IrLocal("value", IrType.String)], parameters => {
      var (properties, key, value) = (Local(parameters[0]), Local(parameters[1]), Local(parameters[2]));
      var values = this.PropertiesValues(properties);
      var keys = this.PropertiesKeys(properties);
      var (bin, place, inBin, before, index, other, found, previous) = (new IrLocal("bin", IrType.I32), new IrLocal("place", IrType.I32), new IrLocal("in_bin", IrType.I32),
        new IrLocal("before", IrType.I32), new IrLocal("index", IrType.I32), new IrLocal("other", IrType.I32), new IrLocal("found", IrType.Bool), new IrLocal("previous", IrType.String));
      var treeify = new IrExprStmt(new IrCall(this.PropertiesTreeify(at), IrType.Void, [properties]));
      return [
        new IrDeclare(bin, this.BinOf(key, this.PropertiesBins(properties))),
        new IrDeclare(place, Integer(0)),
        new IrDeclare(inBin, Integer(0)),
        new IrDeclare(before, Integer(0)),
        new IrDeclare(found, False),
        new IrDeclare(index, Integer(0)),
        new IrDeclare(other, Integer(0)),
        // The place of the key in its bin, the nodes of the bin and those of the bins before and of its own.
        new IrWhile(Binary(IrBinaryOp.Less, Local(index), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [keys])), new IrBlock([
          Set(other, this.BinOf(new IrCollection(IrCollectionOp.ListGet, IrType.String, [keys, Local(index)]), this.PropertiesBins(properties))),
          When(Binary(IrBinaryOp.Equal, Local(other), Local(bin)), Block(
            Set(inBin, Binary(IrBinaryOp.Add, Local(inBin), Integer(1))),
            When(Both(Not(Local(found)), new IrIntrinsic(IrIntrinsicOp.StrEquals, IrType.Bool, [new IrCollection(IrCollectionOp.ListGet, IrType.String, [keys, Local(index)]), key])),
              Block(Set(found, True), Set(place, Local(inBin)))))),
          When(Binary(IrBinaryOp.LessOrEqual, Local(other), Local(bin)), Set(before, Binary(IrBinaryOp.Add, Local(before), Integer(1)))),
          Increment(index)
        ])),
        When(Local(found), Block(
          new IrDeclare(previous, new IrCollection(IrCollectionOp.MapGet, IrType.String, [values, key])),
          new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [values, key, value])),
          When(Binary(IrBinaryOp.GreaterOrEqual, Local(place), Integer(8)), treeify),
          new IrReturn(new IrSome(Local(previous))))),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [keys, Local(before), key])),
        new IrExprStmt(new IrCollection(IrCollectionOp.MapPut, IrType.Void, [values, key, value])),
        When(Binary(IrBinaryOp.GreaterOrEqual, Local(inBin), Integer(8)), treeify),
        new IrWhile(Binary(IrBinaryOp.GreaterOrEqual, new IrCollection(IrCollectionOp.MapCount, IrType.I32, [values]), SizeControl(this.PropertiesBins(properties))), new IrBlock([
          new IrExprStmt(new IrCall(this.PropertiesTransfer(at), IrType.Void, [properties]))
        ])),
        new IrReturn(new IrNone(optional))
      ];
    });
  }

  /// <summary>
  /// <c>treeifyBin</c>: below 64 bins <c>tryPresize(2n)</c>, which doubles the table until <c>sizeCtl</c>
  /// reaches <c>tableSizeFor(3n + 1)</c>, four times the bins; at 64 and more the bin would become a tree,
  /// whose order is not kept.
  /// </summary>
  private string PropertiesTreeify(KNode at) {
    var type = this.JavaPropertiesType(at);
    return this.Helper("java properties treeify", IrType.Void, [new IrLocal("properties", type)], parameters => {
      var properties = Local(parameters[0]);
      var target = new IrLocal("target", IrType.I32);
      return [
        When(Binary(IrBinaryOp.GreaterOrEqual, this.PropertiesBins(properties), Integer(64)), new IrThrow(this.NewException(IrExceptionClass.NotSupportedException,
          new IrStrConst("A ninth key in one bin of the JVM's ConcurrentHashMap under a Properties makes the bin a tree, whose order is not kept.")))),
        new IrDeclare(target, Binary(IrBinaryOp.Multiply, this.PropertiesBins(properties), Integer(4))),
        new IrWhile(Binary(IrBinaryOp.Greater, Local(target), SizeControl(this.PropertiesBins(properties))), new IrBlock([
          new IrExprStmt(new IrCall(this.PropertiesTransfer(at), IrType.Void, [properties]))
        ])),
        new IrReturn(null)
      ];
    });
  }

  /// <summary>
  /// <c>transfer</c>: the table doubled. Each bin is split by the bit <c>n</c> of the spread hash: the
  /// last run of nodes that go one way stays in order, the nodes before it are prepended one by one to the
  /// list of their side. The low lists are the bins below <c>n</c>, the high ones those above.
  /// </summary>
  private string PropertiesTransfer(KNode at) {
    var type = this.JavaPropertiesType(at);
    return this.Helper("java properties transfer", IrType.Void, [new IrLocal("properties", type)], parameters => {
      var properties = Local(parameters[0]);
      var keys = this.PropertiesKeys(properties);
      var (bins, count, index, start, bin, run, last, back, going, at_, low, high, lowBin, highBin) = (
        new IrLocal("bins", IrType.I32), new IrLocal("count", IrType.I32), new IrLocal("index", IrType.I32), new IrLocal("start", IrType.I32),
        new IrLocal("bin", IrType.I32), new IrLocal("run", IrType.I32), new IrLocal("last", IrType.I32), new IrLocal("back", IrType.I32),
        new IrLocal("going", IrType.Bool), new IrLocal("at", IrType.I32), new IrLocal("low", PropertyKeys), new IrLocal("high", PropertyKeys),
        new IrLocal("low_bin", PropertyKeys), new IrLocal("high_bin", PropertyKeys));
      IrExpr Key(IrExpr position) => new IrCollection(IrCollectionOp.ListGet, IrType.String, [keys, position]);
      IrExpr Side(IrExpr position) => Binary(IrBinaryOp.And, this.Spread(Key(position)), Local(bins));
      IrStmt Append(IrLocal into, IrExpr key) => new IrExprStmt(new IrCollection(IrCollectionOp.ListAdd, IrType.Void, [Local(into), key]));
      IrStmt Prepend(IrLocal into, IrExpr key) => new IrExprStmt(new IrCollection(IrCollectionOp.ListInsert, IrType.Void, [Local(into), Integer(0), key]));
      IrStmt AppendAll(IrLocal into, IrLocal from) => Block(
        Set(at_, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(at_), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [Local(from)])), new IrBlock([
          Append(into, new IrCollection(IrCollectionOp.ListGet, IrType.String, [Local(from), Local(at_)])),
          Increment(at_)
        ])));
      return [
        new IrDeclare(bins, this.PropertiesBins(properties)),
        new IrDeclare(count, new IrCollection(IrCollectionOp.ListCount, IrType.I32, [keys])),
        new IrDeclare(low, new IrCollection(IrCollectionOp.ListNew, PropertyKeys, [])),
        new IrDeclare(high, new IrCollection(IrCollectionOp.ListNew, PropertyKeys, [])),
        new IrDeclare(index, Integer(0)),
        new IrDeclare(start, Integer(0)),
        new IrDeclare(bin, Integer(0)),
        new IrDeclare(run, Integer(0)),
        new IrDeclare(last, Integer(0)),
        new IrDeclare(back, Integer(0)),
        new IrDeclare(going, False),
        new IrDeclare(at_, Integer(0)),
        new IrDeclare(lowBin, new IrCollection(IrCollectionOp.ListNew, PropertyKeys, [])),
        new IrDeclare(highBin, new IrCollection(IrCollectionOp.ListNew, PropertyKeys, [])),
        new IrWhile(Binary(IrBinaryOp.Less, Local(index), Local(count)), new IrBlock([
          // One bin: the run of keys of the same bin from here.
          Set(start, Local(index)),
          Set(bin, this.BinOf(Key(Local(index)), Local(bins))),
          Set(going, True),
          new IrWhile(Local(going), new IrBlock([
            When(Both(Binary(IrBinaryOp.Less, Local(index), Local(count)), new IrConditional(Binary(IrBinaryOp.Less, Local(index), Local(count)),
              Binary(IrBinaryOp.Equal, this.BinOf(Key(Local(index)), Local(bins)), Local(bin)), False)), Increment(index), Set(going, False))
          ])),
          // The last run: the tail of the bin whose keys all go one way.
          Set(run, Side(Binary(IrBinaryOp.Subtract, Local(index), Integer(1)))),
          Set(last, Binary(IrBinaryOp.Subtract, Local(index), Integer(1))),
          Set(back, Binary(IrBinaryOp.Subtract, Local(index), Integer(2))),
          Set(going, True),
          new IrWhile(Local(going), new IrBlock([
            When(Binary(IrBinaryOp.GreaterOrEqual, Local(back), Local(start)),
              When(Binary(IrBinaryOp.Equal, Side(Local(back)), Local(run)), Block(Set(last, Local(back)), Set(back, Binary(IrBinaryOp.Subtract, Local(back), Integer(1)))), Set(going, False)),
              Set(going, False))
          ])),
          Set(lowBin, new IrCollection(IrCollectionOp.ListNew, PropertyKeys, [])),
          Set(highBin, new IrCollection(IrCollectionOp.ListNew, PropertyKeys, [])),
          Set(at_, Local(last)),
          new IrWhile(Binary(IrBinaryOp.Less, Local(at_), Local(index)), new IrBlock([
            When(Binary(IrBinaryOp.Equal, Local(run), Integer(0)), Append(lowBin, Key(Local(at_))), Append(highBin, Key(Local(at_)))),
            Increment(at_)
          ])),
          Set(back, Local(start)),
          new IrWhile(Binary(IrBinaryOp.Less, Local(back), Local(last)), new IrBlock([
            When(Binary(IrBinaryOp.Equal, Side(Local(back)), Integer(0)), Prepend(lowBin, Key(Local(back))), Prepend(highBin, Key(Local(back)))),
            Set(back, Binary(IrBinaryOp.Add, Local(back), Integer(1)))
          ])),
          AppendAll(low, lowBin),
          AppendAll(high, highBin)
        ])),
        AppendAll(low, high),
        new IrFieldStore(properties, this._javaProperties!.Fields[1], Local(low)),
        new IrFieldStore(properties, this._javaProperties!.Fields[2], Binary(IrBinaryOp.Multiply, Local(bins), Integer(2))),
        new IrReturn(null)
      ];
    });
  }

  /// <summary><c>remove(k)</c>: the value and the key taken out, the others keeping their places; the previous value or <see langword="null"/>.</summary>
  private string PropertiesRemove(KNode at) {
    var type = this.JavaPropertiesType(at);
    var optional = IrType.Optional(IrType.String);
    return this.Helper("java properties remove", optional, [new IrLocal("properties", type), new IrLocal("key", IrType.String)], parameters => {
      var (properties, key) = (Local(parameters[0]), Local(parameters[1]));
      var values = this.PropertiesValues(properties);
      var keys = this.PropertiesKeys(properties);
      var previous = new IrLocal("previous", IrType.String);
      return [
        When(Not(new IrCollection(IrCollectionOp.MapContainsKey, IrType.Bool, [values, key])), new IrReturn(new IrNone(optional))),
        new IrDeclare(previous, new IrCollection(IrCollectionOp.MapGet, IrType.String, [values, key])),
        new IrExprStmt(new IrCollection(IrCollectionOp.MapRemove, IrType.Bool, [values, key])),
        new IrExprStmt(new IrCollection(IrCollectionOp.ListRemoveAt, IrType.Void, [keys, new IrCollection(IrCollectionOp.ListIndexOfEquals, IrType.I32, [keys, key])])),
        new IrReturn(new IrSome(Local(previous)))
      ];
    });
  }

  /// <summary><c>stringPropertyNames()</c>: a new <c>HashMap</c>'s keys, put in the order of the table.</summary>
  private string PropertiesNames(KNode at) {
    var type = this.JavaPropertiesType(at);
    return this.Helper("java properties names", PropertyNames, [new IrLocal("properties", type)], parameters => {
      var keys = this.PropertiesKeys(Local(parameters[0]));
      var (names, index) = (new IrLocal("names", PropertyNames), new IrLocal("index", IrType.I32));
      return [
        new IrDeclare(names, new IrCollection(IrCollectionOp.SetNew, PropertyNames, [Integer(16)])),
        new IrDeclare(index, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(index), new IrCollection(IrCollectionOp.ListCount, IrType.I32, [keys])), new IrBlock([
          new IrExprStmt(new IrCollection(IrCollectionOp.SetAdd, IrType.Bool, [Local(names), new IrCollection(IrCollectionOp.ListGet, IrType.String, [keys, Local(index)])])),
          Increment(index)
        ])),
        new IrReturn(Local(names))
      ];
    });
  }

  /// <summary>
  /// <c>load(stream)</c>: the bytes as ISO-8859-1, split into logical lines as <c>LineReader</c> does - white
  /// space at the start of a line dropped, blank and comment lines (<c>#</c>, <c>!</c>) skipped, an odd
  /// backslash before the end of a line joining the next with its leading white space dropped, a final
  /// backslash dropped - and each line put. A line is a new one as long as it is empty, as in the JDK: after
  /// a backslash alone a comment is a comment, and a backslash alone that ends the input, with or without
  /// one line end after it, is a line without a key.
  /// </summary>
  private string PropertiesLoad(KNode at) {
    var type = this.JavaPropertiesType(at);
    var stream = this.InputStreamType(at);
    return this.Helper("java properties load", IrType.Void, [new IrLocal("properties", type), new IrLocal("stream", stream)], parameters => {
      var properties = Local(parameters[0]);
      var (bytes, units, text, index, code, line, skipWhite, comment, joined, escaped, skipFeed, skip) = (
        new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("units", IrType.Array(IrType.U16)), new IrLocal("text", IrType.String),
        new IrLocal("index", IrType.I32), new IrLocal("code", IrType.I32), new IrLocal("line", IrType.String), new IrLocal("skip_white", IrType.Bool),
        new IrLocal("comment", IrType.Bool), new IrLocal("joined", IrType.Bool), new IrLocal("escaped", IrType.Bool),
        new IrLocal("skip_feed", IrType.Bool), new IrLocal("skip", IrType.Bool));
      var c = Local(code);
      var empty = Binary(IrBinaryOp.Equal, TextLength(Local(line)), Integer(0));
      var ending = Either(Is(c, '\n'), Is(c, '\r'));
      IrStmt Put() => new IrExprStmt(new IrCall(this.PropertiesLine(at), IrType.Void, [properties, Local(line)]));
      IrExpr WithoutLast() => new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [Local(line), Integer(0), Binary(IrBinaryOp.Subtract, TextLength(Local(line)), Integer(1))]);
      return [
        new IrDeclare(bytes, new IrCall(this.StreamReadAll(at), IrType.Array(IrType.I8), [Local(parameters[1]), Integer(int.MaxValue)])),
        new IrDeclare(units, new IrNewArray(IrType.Array(IrType.U16), new IrArrayLength(Local(bytes)))),
        new IrDeclare(index, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(index), new IrArrayLength(Local(bytes))), new IrBlock([
          new IrStore(Local(units), Local(index), new IrConvert(IrType.U16, Binary(IrBinaryOp.And, new IrConvert(IrType.I32, new IrArrayLoad(Local(bytes), Local(index))), Integer(0xFF)))),
          Increment(index)
        ])),
        new IrDeclare(text, new IrIntrinsic(IrIntrinsicOp.StrFromCodeUnits, IrType.String, [Local(units)])),
        Set(index, Integer(0)),
        new IrDeclare(code, Integer(0)),
        new IrDeclare(line, new IrStrConst("")),
        new IrDeclare(skipWhite, True),
        new IrDeclare(comment, False),
        new IrDeclare(joined, False),
        new IrDeclare(escaped, False),
        new IrDeclare(skipFeed, False),
        new IrDeclare(skip, False),
        new IrWhile(Binary(IrBinaryOp.Less, Local(index), TextLength(Local(text))), new IrBlock([
          Set(code, CodeAt(Local(text), Local(index))),
          Increment(index),
          // After a line joined at a carriage return, the line feed of its CRLF.
          When(Both(Local(skipFeed), Is(c, '\n')), Set(skipFeed, False), Block(
            Set(skipFeed, False),
            Set(skip, False),
            When(Local(skipWhite),
              When(Either(PropertyWhite(c), Both(Not(Local(joined)), ending)), Set(skip, True), Block(Set(skipWhite, False), Set(joined, False)))),
            When(Not(Local(skip)), Block(
              When(Both(empty, Either(Is(c, '#'), Is(c, '!'))), Set(comment, True)),
              When(Local(comment),
                When(ending, Block(Set(comment, False), Set(skipWhite, True), Set(escaped, False))),
                When(Not(ending),
                  Block(Set(line, Concat(Local(line), CodeUnitText(c))), Set(escaped, new IrConditional(Is(c, '\\'), Not(Local(escaped)), False))),
                  When(empty,
                    Set(skipWhite, True),
                    When(Local(escaped),
                      Block(Set(line, WithoutLast()), Set(skipWhite, True), Set(joined, True), Set(escaped, False), Set(skipFeed, Is(c, '\r')),
                        When(Both(empty, Binary(IrBinaryOp.Equal, Local(index), TextLength(Local(text)))), Put())),
                      Block(Put(), Set(line, new IrStrConst("")), Set(skipWhite, True), Set(joined, False), Set(escaped, False))))))))))
        ])),
        When(Both(Not(Local(comment)), Binary(IrBinaryOp.Greater, TextLength(Local(line)), Integer(0))), Block(
          When(Local(escaped), Set(line, WithoutLast())),
          Put())),
        new IrReturn(null)
      ];
    });
  }

  /// <summary>
  /// One logical line: the key up to the first <c>=</c>, <c>:</c> or white space no backslash escapes, the
  /// white space after it and one <c>=</c> or <c>:</c> skipped, the rest the value; both unescaped and put.
  /// </summary>
  private string PropertiesLine(KNode at) {
    var type = this.JavaPropertiesType(at);
    return this.Helper("java properties line", IrType.Void, [new IrLocal("properties", type), new IrLocal("line", IrType.String)], parameters => {
      var (properties, line) = (Local(parameters[0]), Local(parameters[1]));
      var (limit, keyLength, valueStart, separated, escaped, going, code) = (new IrLocal("limit", IrType.I32), new IrLocal("key_length", IrType.I32),
        new IrLocal("value_start", IrType.I32), new IrLocal("separated", IrType.Bool), new IrLocal("escaped", IrType.Bool), new IrLocal("going", IrType.Bool), new IrLocal("code", IrType.I32));
      var c = Local(code);
      var separator = Either(Is(c, '='), Is(c, ':'));
      IrExpr Part(IrExpr start, IrExpr length) => new IrCall(this.PropertiesUnescaped(), IrType.String, [new IrIntrinsic(IrIntrinsicOp.StrSubstring, IrType.String, [line, start, length])]);
      return [
        new IrDeclare(limit, TextLength(line)),
        new IrDeclare(keyLength, Integer(0)),
        new IrDeclare(valueStart, Local(limit)),
        new IrDeclare(separated, False),
        new IrDeclare(escaped, False),
        new IrDeclare(going, True),
        new IrDeclare(code, Integer(0)),
        new IrWhile(Local(going), new IrBlock([
          When(Binary(IrBinaryOp.Less, Local(keyLength), Local(limit)), Block(
            Set(code, CodeAt(line, Local(keyLength))),
            When(Both(separator, Not(Local(escaped))),
              Block(Set(valueStart, Binary(IrBinaryOp.Add, Local(keyLength), Integer(1))), Set(separated, True), Set(going, False)),
              When(Both(PropertyWhite(c), Not(Local(escaped))),
                Block(Set(valueStart, Binary(IrBinaryOp.Add, Local(keyLength), Integer(1))), Set(going, False)),
                Block(Set(escaped, new IrConditional(Is(c, '\\'), Not(Local(escaped)), False)), Increment(keyLength))))),
            Set(going, False))
        ])),
        Set(going, True),
        new IrWhile(Local(going), new IrBlock([
          When(Binary(IrBinaryOp.Less, Local(valueStart), Local(limit)), Block(
            Set(code, CodeAt(line, Local(valueStart))),
            When(Not(PropertyWhite(c)),
              When(Both(Not(Local(separated)), separator), Block(Set(separated, True), Increment(valueStart)), Set(going, False)),
              Increment(valueStart))),
            Set(going, False))
        ])),
        new IrExprStmt(new IrCall(this.PropertiesPut(at), IrType.Optional(IrType.String), [properties,
          Part(Integer(0), Local(keyLength)), Part(Local(valueStart), Binary(IrBinaryOp.Subtract, Local(limit), Local(valueStart)))])),
        new IrReturn(null)
      ];
    });
  }

  /// <summary>
  /// <c>loadConvert</c>: <c>\t \n \r \f</c> the controls, <c>\uXXXX</c> the code unit, any other escaped
  /// character itself; a <c>\u</c> without four hexadecimal digits the JDK's <c>IllegalArgumentException</c>.
  /// </summary>
  private string PropertiesUnescaped()
    => this.Helper("java properties unescaped", IrType.String, [new IrLocal("text", IrType.String)], parameters => {
      var text = Local(parameters[0]);
      var (result, index, code, value, digits, digit) = (new IrLocal("result", IrType.String), new IrLocal("index", IrType.I32), new IrLocal("code", IrType.I32),
        new IrLocal("value", IrType.I32), new IrLocal("digits", IrType.I32), new IrLocal("digit", IrType.I32));
      var c = Local(code);
      IrStmt Malformed() => new IrThrow(this.NewException(IrExceptionClass.ArgumentException, new IrStrConst(MalformedEscape)));
      IrExpr Within(char first, char last) => Both(Binary(IrBinaryOp.GreaterOrEqual, c, Integer(first)), Binary(IrBinaryOp.LessOrEqual, c, Integer(last)));
      IrStmt Append(IrExpr unit) => Set(result, Concat(Local(result), CodeUnitText(unit)));
      return [
        new IrDeclare(result, new IrStrConst("")),
        new IrDeclare(index, Integer(0)),
        new IrDeclare(code, Integer(0)),
        new IrDeclare(value, Integer(0)),
        new IrDeclare(digits, Integer(0)),
        new IrDeclare(digit, Integer(0)),
        new IrWhile(Binary(IrBinaryOp.Less, Local(index), TextLength(text)), new IrBlock([
          Set(code, CodeAt(text, Local(index))),
          Increment(index),
          When(Both(Is(c, '\\'), Binary(IrBinaryOp.Less, Local(index), TextLength(text))), Block(
            Set(code, CodeAt(text, Local(index))),
            Increment(index),
            When(Is(c, 'u'), Block(
              Set(value, Integer(0)),
              Set(digits, Integer(0)),
              new IrWhile(Binary(IrBinaryOp.Less, Local(digits), Integer(4)), new IrBlock([
                When(Binary(IrBinaryOp.GreaterOrEqual, Local(index), TextLength(text)), Malformed()),
                Set(code, CodeAt(text, Local(index))),
                Increment(index),
                When(Within('0', '9'), Set(digit, Binary(IrBinaryOp.Subtract, c, Integer('0'))),
                  When(Within('a', 'f'), Set(digit, Binary(IrBinaryOp.Subtract, c, Integer('a' - 10))),
                    When(Within('A', 'F'), Set(digit, Binary(IrBinaryOp.Subtract, c, Integer('A' - 10))), Malformed()))),
                Set(value, Binary(IrBinaryOp.Add, Binary(IrBinaryOp.Multiply, Local(value), Integer(16)), Local(digit))),
                Increment(digits)
              ])),
              Append(Local(value))),
              Append(new IrConditional(Is(c, 't'), Integer('\t'), new IrConditional(Is(c, 'r'), Integer('\r'),
                new IrConditional(Is(c, 'n'), Integer('\n'), new IrConditional(Is(c, 'f'), Integer('\f'), c))))))),
            When(Not(Is(c, '\\')), Append(c)))
        ])),
        new IrReturn(Local(result))
      ];
    });

  #endregion
}
