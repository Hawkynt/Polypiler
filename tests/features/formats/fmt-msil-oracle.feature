@Layer.core @EndToEnd
Feature: MSIL oracle runner on the real CLR

  Scenario: The CLR result for Adler-32 equals the published check value
    Given the fixture assembly built from "Adler32.cs" by dotnet-sdk
    When the CLR oracle evaluates "Fixtures.Adler32::Compute" with the bytes 61 62 63
    Then the output image is "27014d02", the little-endian bytes of the u32 0x024D0127

  Scenario: An escaping exception is recorded by type
    Given the fixture assembly built from "Throws.cs" by dotnet-sdk
    When the CLR oracle evaluates "Fixtures.Throws::Div" with 1 and 0
    Then the trap line is "!divide-by-zero System.DivideByZeroException"

  Scenario: ilverify accepts a compiler-built assembly
    Given the fixture assembly built from "Adler32.cs" by dotnet-sdk
    When ilverify runs over it
    Then the report is verifiable with 0 findings

  Scenario: ilverify rejects a stack underflow
    Given a hand-assembled method "int F()" with the IL bytes 58 2A
    When ilverify runs over it
    Then diagnostic PLY3091 names method "F" and IL offset 0000

  Scenario: An unsupported signature is refused, not guessed
    Given a fixture method "static int F(string s)"
    When the CLR oracle evaluates it
    Then diagnostic PLY3092 names parameter 0 and type "System.String"
    And no result line is produced
