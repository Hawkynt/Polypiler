@EndToEnd @Layer.native
Feature: C++ names a constant of an enumeration by its member
  An enum class takes no number, whatever its underlying type. A value without a member is a cast of its number.

  Scenario Outline: Constants of an enumeration over byte in every place that names its type
    Given the C# class body "public enum Level : byte { None = 0, One = 1, Three = 3 } static readonly Level[] Steps = { Level.One, Level.Three }; static Level Of(int n) { if (n > 5) return Level.Three; Level l = Level.One; if (n > 2) l = Level.None; return l; } static int G(int n, Level level) => level switch { Level.One => n, Level.Three => n * 3, _ => 0 }; public static int F(int n) => G(n, Level.Three) * 100 + G(n, Of(n)) * 10 + (int)Steps[n & 1];"
    When it is translated to C++ for "<profile>" and compiled with g++
    Then the C++ contains "g(n, Level::Three)"
    And the C++ contains "return Level::Three;"
    And the C++ contains "l = Level::None;"
    And the C++ contains "ply_c_steps = {Level::One, Level::Three};"
    And the program prints "621" for 2
    And the program prints "2313" for 7

    Examples:
      | profile   |
      | cpp/cpp17 |
      | cpp/cpp20 |
      | cpp/cpp23 |

  Scenario: A value without a member is no member
    Given the C# class body "public enum Level : byte { One = 1 } static int G(int n, Level level) => level == Level.One ? n : (int)level; public static int F(int n) => G(n, (Level)7) * 10 + G(n, Level.One);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "g(n, static_cast<Level>(7u))"
    And the program prints "72" for 2

  Scenario: A number of a byte is no member of an enumeration
    Given the C# class body "public enum Level : byte { One = 1 } static int G(int n, byte b, Level level) => n + b + (int)level; public static int F(int n) => G(n, 1, Level.One);"
    When it is translated to C++ for "cpp/cpp20" and compiled with g++
    Then the C++ contains "g(n, 1u, Level::One)"
    And the program prints "4" for 2
