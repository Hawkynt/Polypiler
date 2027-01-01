@EndToEnd @Layer.native
Feature: C++ keeps the fields and the base class of an exception class
  An exception class of the source is a class of C++ with its base class, its fields and its constructors. A handler
  names the exception by a reference, so that its class and its fields are those of what was thrown.

  Scenario Outline: A field is read by the handler of a base class
    Given the C# class body "public class Above : System.Exception { public int Code; public Above(int code) : base(code.ToString()) { this.Code = code; } } public sealed class Below : Above { public int Extra = 3; public Below() : base(77) { } } public static int F(int i) { try { if (i > 1) throw new Below(); throw new Above(i); } catch (Above e) { return e.Code * 100 + e.Message.Length * 10 + (e is Below ? ((Below)e).Extra : 0); } }"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "catch (const Above& e)"
    And the C++ contains "dynamic_cast<const Below*>(&e) != nullptr"
    And the program prints "7723" for 2
    And the program prints "110" for 1

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A handler changes the exception it throws on
    Given the C# class body "public sealed class Above : System.Exception { public int Code; public Above(int code) : base(code.ToString()) { this.Code = code; } } public static int F(int i) { try { try { throw new Above(i); } catch (Above e) { e.Code += 5; throw; } } catch (Above e) { return e.Code; } }"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "catch (Above& e_2)"
    And the program prints "7" for 2
