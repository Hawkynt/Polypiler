// SPDX-License-Identifier: MIT
namespace Polypiler.Core.Backends.CSharp;

/// <summary>
/// The helpers of the IR's dynamic type, which is a C# <c>object</c>: <c>Empty</c> is <c>null</c>,
/// <c>Null</c> is <c>System.DBNull.Value</c>, a currency the <c>decimal</c> of its amount, as COM
/// interop marshals <c>VT_CY</c>, a date the nested <c>VariantDate</c> of its days, and every other tag
/// the boxed .NET value of its payload type, so the tag is the type of the box. An object reference
/// (<c>Object</c>) is itself, none of it the nested <c>VariantBox</c> of the tag 9; a decimal, a
/// sequence, a map, a function, a big integer and JavaScript's <c>undefined</c> are the nested
/// <c>VariantBox</c> of their tag and payload, whatever C# type the payload has. They are C# 2 for .NET
/// Framework 2.0.
/// </summary>
public static class CSharpVariantHelpers {

  /// <summary>The tag of a value: the <c>VARENUM</c> number of the type of its box; an object of no tag's type is an invalid cast.</summary>
  public static CSharpHelper Tag { get; } = new("VariantTag", "int", "object value", [
    "if (value == null) {",
    "  return 0;",
    "}",
    "if (value is global::System.DBNull) {",
    "  return 1;",
    "}",
    "if (value is short) {",
    "  return 2;",
    "}",
    "if (value is int) {",
    "  return 3;",
    "}",
    "if (value is float) {",
    "  return 4;",
    "}",
    "if (value is double) {",
    "  return 5;",
    "}",
    "if (value is decimal) {",
    "  return 6;",
    "}",
    "if (value is VariantDate) {",
    "  return 7;",
    "}",
    "if (value is string) {",
    "  return 8;",
    "}",
    "if (value is bool) {",
    "  return 11;",
    "}",
    "if (value is byte) {",
    "  return 17;",
    "}",
    "if (value is long) {",
    "  return 20;",
    "}",
    "throw new global::System.InvalidCastException();"
  ]);

  /// <summary>
  /// The tag of a value of a module that uses the tags beyond Visual Basic's scalars (#1583): the tag a
  /// <c>VariantBox</c> carries, the tag of a scalar box as <see cref="Tag"/> reads it, and <c>Object</c>
  /// for every other reference.
  /// </summary>
  public static CSharpHelper WideTag { get; } = new("VariantTagWide", "int", "object value", [
    "if (value is VariantBox) {",
    "  return ((VariantBox)value).Tag;",
    "}",
    "if (value == null) {",
    "  return 0;",
    "}",
    "if (value is global::System.DBNull) {",
    "  return 1;",
    "}",
    "if (value is short) {",
    "  return 2;",
    "}",
    "if (value is int) {",
    "  return 3;",
    "}",
    "if (value is float) {",
    "  return 4;",
    "}",
    "if (value is double) {",
    "  return 5;",
    "}",
    "if (value is decimal) {",
    "  return 6;",
    "}",
    "if (value is VariantDate) {",
    "  return 7;",
    "}",
    "if (value is string) {",
    "  return 8;",
    "}",
    "if (value is bool) {",
    "  return 11;",
    "}",
    "if (value is byte) {",
    "  return 17;",
    "}",
    "if (value is long) {",
    "  return 20;",
    "}",
    "if (value is ulong) {",
    "  return 21;",
    "}",
    "return 9;"
  ]);

  /// <summary>The object reference of a value of the tag <c>Object</c>, none for the box of none; an invalid cast for a value of another tag.</summary>
  public static CSharpHelper ObjectPayload { get; } = new("VariantObject", "object", "object value", [
    "if (value is VariantBox && ((VariantBox)value).Tag == 9) {",
    "  return null;",
    "}",
    "if (VariantTagWide(value) != 9) {",
    "  throw new global::System.InvalidCastException();",
    "}",
    "return value;"
  ]);

  /// <summary>The payload of a value boxed in a <c>VariantBox</c> of a tag, which the caller's cast then gives its type; an invalid cast for a value of another tag.</summary>
  public static CSharpHelper BoxedPayload { get; } = new("VariantBoxed", "object", "object value, int tag", [
    "VariantBox box = value as VariantBox;",
    "if (box == null || box.Tag != tag) {",
    "  throw new global::System.InvalidCastException();",
    "}",
    "return box.Value;"
  ]);

  /// <summary>
  /// A value that has a payload, which the caller's cast then unboxes - and which throws the invalid
  /// cast the IR traps with for a box of another type; <c>Empty</c> and <c>Null</c>, which a cast would
  /// let through or throw another exception for, are an invalid cast here.
  /// </summary>
  public static CSharpHelper Payload { get; } = new("VariantPayload", "object", "object value", [
    "if (value == null || value is global::System.DBNull) {",
    "  throw new global::System.InvalidCastException();",
    "}",
    "return value;"
  ]);

}
