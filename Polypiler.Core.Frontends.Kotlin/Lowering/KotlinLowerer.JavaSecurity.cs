using System;
using System.Collections.Generic;
using System.Linq;
using Polypiler.Core.Frontends.Kotlin.Syntax;
using Polypiler.Core.IR;

namespace Polypiler.Core.Frontends.Kotlin.Lowering;

/// <summary>
/// <c>java.security.MessageDigest</c> (#2993), as the JDK's SUN provider has it for MD5, SHA-1, SHA-256,
/// SHA-384 and SHA-512: a class <c>MessageDigest</c> of the module with the name the program asked for,
/// the length of the hash and a digest of the host (<see cref="IrHostDigests"/>), and functions of the
/// module for <c>update</c>, <c>digest</c> and <c>reset</c>, which check a range as the JDK does: an
/// <c>IllegalArgumentException</c> "Input buffer too short" first, then nothing for no bytes, then an
/// <c>ArrayIndexOutOfBoundsException</c> with the message of <c>Objects.checkFromIndexSize</c>.
/// </summary>
internal sealed partial class KotlinLowerer {

  #region java.security.MessageDigest

  /// <summary>The class of the digests, made at the first use.</summary>
  private Container? _messageDigest;

  /// <summary>
  /// The names <c>MessageDigest.getInstance</c> takes for the algorithms the subset has, without regard
  /// to case as the JDK's provider looks them up, with the algorithm of each: the standard name, the
  /// aliases of the SUN provider and the object identifiers, bare and after <c>OID.</c>.
  /// </summary>
  private static readonly Dictionary<string, string> _digestNames = new(StringComparer.OrdinalIgnoreCase) {
    ["MD5"] = "MD5", ["1.2.840.113549.2.5"] = "MD5", ["OID.1.2.840.113549.2.5"] = "MD5",
    ["SHA-1"] = "SHA-1", ["SHA"] = "SHA-1", ["SHA1"] = "SHA-1", ["1.3.14.3.2.26"] = "SHA-1", ["OID.1.3.14.3.2.26"] = "SHA-1",
    ["SHA-256"] = "SHA-256", ["SHA256"] = "SHA-256", ["2.16.840.1.101.3.4.2.1"] = "SHA-256", ["OID.2.16.840.1.101.3.4.2.1"] = "SHA-256",
    ["SHA-384"] = "SHA-384", ["SHA384"] = "SHA-384", ["2.16.840.1.101.3.4.2.2"] = "SHA-384", ["OID.2.16.840.1.101.3.4.2.2"] = "SHA-384",
    ["SHA-512"] = "SHA-512", ["SHA512"] = "SHA-512", ["2.16.840.1.101.3.4.2.3"] = "SHA-512", ["OID.2.16.840.1.101.3.4.2.3"] = "SHA-512"
  };

  /// <summary>The algorithms of the SUN provider the subset has not, by the start of their names: MD2, SHA-224, SHA-512/224, SHA-512/256 and SHA-3.</summary>
  private static readonly string[] _digestsOutside = ["MD2", "SHA-224", "SHA224", "SHA-512/", "SHA512/", "SHA3-"];

  /// <summary>Whether a type is the class of the digests.</summary>
  private bool IsMessageDigest(IrType type) => this._messageDigest is { } made && type == IrType.Object(made.Type!);

  /// <summary>Whether a simple name stands for the class of <c>java.security</c> of that name: imported by its name or with <c>java.security.*</c>, and no class of the program of the name.</summary>
  private bool ImportsJavaSecurity(string name) => this._imports.Any(import => import == "java.security." + name || import == "java.security.*") && this.TypeNamed(name) is null;

  /// <summary>The type of the name of <c>MessageDigest</c>, or <see langword="null"/>.</summary>
  private IrType? JavaSecurityTypeNamed(KTypeRef type) => type.Arguments.Count > 0 ? null : type.Name switch {
    "java.security.MessageDigest" => this.MessageDigestType(type),
    "MessageDigest" when this.ImportsJavaSecurity("MessageDigest") => this.MessageDigestType(type),
    _ => null
  };

  /// <summary>The class of the digests: the name of the algorithm as the program gave it, the length of the hash and the digest of the host.</summary>
  private Container MessageDigestClass(KNode at) => this._messageDigest ??= this.LibraryClass("MessageDigest", [
    ("algorithm", TypeRef("String"), IrType.String), ("digestLength", TypeRef("Int"), IrType.I32), ("handle", TypeRef("Any"), IrHostDigests.DigestType)
  ], at);

  private IrType MessageDigestType(KNode at) => IrType.Object(this.MessageDigestClass(at).Type!);

  private IrExpr DigestHandle(IrExpr digest) => new IrFieldLoad(digest, this._messageDigest!.Fields[2]);

  /// <summary>
  /// <c>MessageDigest.getInstance(name)</c> by the simple or the qualified name of the class, of a name
  /// known when the program is translated; <see langword="null"/> for any other call.
  /// </summary>
  private IrExpr? JavaSecurityStatic(KMember member, KCall call) {
    var owner = member.Receiver switch {
      KName { Name: var name } when this.Scope.Find(name) is null && this.ImportsJavaSecurity(name) => name,
      KMember { Receiver: KMember { Receiver: KName { Name: "java" }, Name: "security" }, Name: var qualified } when this.Scope.Find("java") is null => qualified,
      _ => null
    };
    if (owner != "MessageDigest")
      return null;

    if (member.Name != "getInstance" || call.Arguments.Count != 1 || call.Trailing is not null || call.Arguments[0] is KNamedArgument or KSpread)
      throw Refuse(KotlinFrontend.Function, call, $"MessageDigest.{member.Name} of {call.Arguments.Count} arguments is outside the imported subset");

    var argument = call.Arguments[0];
    if (argument is not KString { Value: var given })
      throw Refuse(KotlinFrontend.Function, argument, "MessageDigest.getInstance of a name not known when the program is translated is outside the imported subset");

    if (!_digestNames.TryGetValue(given, out var algorithm))
      throw _digestsOutside.Any(prefix => given.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        ? Refuse(KotlinFrontend.Function, argument, $"the digest '{given}' is outside the imported subset, which has MD5, SHA-1, SHA-256, SHA-384 and SHA-512")
        : Refuse(KotlinFrontend.Function, argument, $"MessageDigest.getInstance(\"{given}\") throws the JDK's NoSuchAlgorithmException, which the imported subset does not");

    var type = this.MessageDigestClass(call).Type!;
    return new IrNew(IrType.Object(type), type.Constructors[0], [
      new IrStrConst(given), Integer(IrHostDigests.LengthOf(algorithm)), new IrHost(IrHostOp.DigestNew, IrHostDigests.DigestType, [new IrStrConst(algorithm)])
    ]);
  }

  /// <summary><c>d.algorithm</c> and <c>d.digestLength</c>; <see langword="null"/> for any other property.</summary>
  private IrExpr? MessageDigestProperty(IrExpr receiver, KMember member) => member.Name switch {
    "algorithm" => new IrFieldLoad(receiver, this._messageDigest!.Fields[0]),
    "digestLength" => new IrFieldLoad(receiver, this._messageDigest!.Fields[1]),
    _ => null
  };

  /// <summary>
  /// <c>d.update(b)</c>, <c>d.update(b, offset, length)</c>, <c>d.update(byte)</c>, <c>d.digest()</c>,
  /// <c>d.digest(b)</c>, <c>d.reset()</c> and the getters of the properties, or <see langword="null"/>
  /// for a name it has none of.
  /// </summary>
  private IrExpr? MessageDigestCall(IrExpr receiver, KMember member, KCall call) {
    var arguments = call.Arguments;
    if (call.Trailing is not null || arguments.Any(argument => argument is KNamedArgument or KSpread))
      return null;

    var bytes = IrType.Array(IrType.I8);
    switch (member.Name, arguments.Count) {
      case ("getAlgorithm", 0):
        return new IrFieldLoad(receiver, this._messageDigest!.Fields[0]);
      case ("getDigestLength", 0):
        return new IrFieldLoad(receiver, this._messageDigest!.Fields[1]);
      case ("digest", 0):
        return new IrCall(this.DigestFinished(), bytes, [receiver]);
      case ("digest", 1):
        return new IrCall(this.DigestOf(), bytes, [receiver, this.ByteArrayArgument(arguments[0], "digest")]);
      case ("reset", 0):
        return new IrCall(this.DigestReset(), IrType.Void, [receiver]);
      case ("update", 1): {
        var digest = this.Once(receiver, "digest");
        var value = this.Value(this.Expression(arguments[0], bytes));
        return value.Type == bytes ? new IrCall(this.DigestUpdated(), IrType.Void, [digest, value])
          : value.Type == IrType.I8 ? new IrCall(this.DigestByteUpdated(), IrType.Void, [digest, value])
          : throw Refuse(KotlinFrontend.Function, arguments[0], $"update of a {Spelled(value.Type)}, which is no ByteArray and no Byte, is outside the imported subset");
      }
      case ("update", 3): {
        var digest = this.Once(receiver, "digest");
        var input = this.ByteArrayArgument(arguments[0], "update");
        return new IrCall(this.DigestRangeUpdated(), IrType.Void, [digest, input, this.IntArgument(arguments[1]), this.IntArgument(arguments[2])]);
      }
      default:
        return null;
    }
  }

  private static KotlinRefusal MessageDigestMemberRefused(KNode at, string name)
    => Refuse(KotlinFrontend.Function, at, $"the member '{name}' of java.security.MessageDigest is outside the imported subset");

  private IrLocal DigestParameter() => new("digest", IrType.Object(this._messageDigest!.Type!));

  /// <summary>The bytes of a <c>ByteArray</c> as the host's <c>u8</c>.</summary>
  private IrExpr Unsigned(IrExpr bytes) => new IrCall(this.BytesConverted(IrType.U8), IrType.Array(IrType.U8), [bytes]);

  /// <summary><c>update(b)</c>: every byte of the array hashed.</summary>
  private string DigestUpdated() => this.Helper("java digest update", IrType.Void, [this.DigestParameter(), new IrLocal("bytes", IrType.Array(IrType.I8))], parameters => [
    Ignoring(IrHostOp.DigestUpdate, this.DigestHandle(Local(parameters[0])), this.Unsigned(Local(parameters[1])), Integer(0), new IrArrayLength(Local(parameters[1])))
  ]);

  /// <summary><c>update(b)</c> of a <c>Byte</c>: the one byte hashed.</summary>
  private string DigestByteUpdated() => this.Helper("java digest update byte", IrType.Void, [this.DigestParameter(), new IrLocal("value", IrType.I8)], parameters => {
    var one = new IrLocal("one", IrType.Array(IrType.U8));
    return [
      new IrDeclare(one, new IrNewArray(IrType.Array(IrType.U8), Integer(1))),
      new IrStore(Local(one), Integer(0), new IrConvert(IrType.U8, Local(parameters[1]))),
      Ignoring(IrHostOp.DigestUpdate, this.DigestHandle(Local(parameters[0])), Local(one), Integer(0), Integer(1))
    ];
  });

  /// <summary>
  /// <c>update(b, offset, length)</c> in the JDK's order: "Input buffer too short" where fewer bytes
  /// follow the offset than the length, nothing for a length of 0, the range of
  /// <c>Objects.checkFromIndexSize</c> outside the array, else the bytes of the range hashed.
  /// </summary>
  private string DigestRangeUpdated() => this.Helper("java digest update range", IrType.Void, [
    this.DigestParameter(), new IrLocal("bytes", IrType.Array(IrType.I8)), new IrLocal("offset", IrType.I32), new IrLocal("length", IrType.I32)
  ], parameters => {
    var bytes = Local(parameters[1]);
    var offset = Local(parameters[2]);
    var length = Local(parameters[3]);
    var size = new IrArrayLength(bytes);
    return [
      new IrIf(Binary(IrBinaryOp.Less, Binary(IrBinaryOp.Subtract, size, offset), length), new IrBlock([
        new IrThrow(this.NewException(IrExceptionClass.ArgumentException, "Input buffer too short"))
      ]), null),
      new IrIf(Binary(IrBinaryOp.Equal, length, Integer(0)), new IrBlock([new IrReturn(null)]), null),
      new IrIf(OutsideRange(offset, length, size), new IrBlock([
        new IrThrow(this.NewException(IrExceptionClass.IndexOutOfRangeException,
          Concat(new IrStrConst("Range ["), Decimal(offset), new IrStrConst(", "), Decimal(offset), new IrStrConst(" + "), Decimal(length), new IrStrConst(") out of bounds for length "), Decimal(size))))
      ]), null),
      Ignoring(IrHostOp.DigestUpdate, this.DigestHandle(Local(parameters[0])), this.Unsigned(bytes), offset, length)
    ];
  });

  /// <summary><c>digest()</c>: the hash of the bytes since the last, as a <c>ByteArray</c>, and the digest reset.</summary>
  private string DigestFinished() => this.Helper("java digest finish", IrType.Array(IrType.I8), [this.DigestParameter()], parameters => [
    new IrReturn(new IrCall(this.BytesConverted(IrType.I8), IrType.Array(IrType.I8), [new IrHost(IrHostOp.DigestFinish, IrType.Array(IrType.U8), [this.DigestHandle(Local(parameters[0]))])]))
  ]);

  /// <summary><c>digest(b)</c>: the bytes hashed after those before, then the hash as <c>digest()</c> gives it.</summary>
  private string DigestOf() => this.Helper("java digest of", IrType.Array(IrType.I8), [this.DigestParameter(), new IrLocal("bytes", IrType.Array(IrType.I8))], parameters => [
    new IrExprStmt(new IrCall(this.DigestUpdated(), IrType.Void, [Local(parameters[0]), Local(parameters[1])])),
    new IrReturn(new IrCall(this.DigestFinished(), IrType.Array(IrType.I8), [Local(parameters[0])]))
  ]);

  /// <summary><c>reset()</c>: the bytes since the last hash dropped.</summary>
  private string DigestReset() => this.Helper("java digest reset", IrType.Void, [this.DigestParameter()], parameters => [
    Ignoring(IrHostOp.DigestFinish, this.DigestHandle(Local(parameters[0])))
  ]);

  #endregion

}
