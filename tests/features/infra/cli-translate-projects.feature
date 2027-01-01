@Layer.core
Feature: Translate a C# project

  polypiler translate takes a .csproj, which says itself which files and projects belong to it (#4570).

  Scenario: The type of a referenced project is found
    Given the file "a/A.csproj" with content "<Project Sdk='Microsoft.NET.Sdk'><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include='../b/B.csproj'/></ItemGroup></Project>"
    And the file "a/A.cs" with content "public static class A { public static int F() => B.N; }"
    And the file "b/B.csproj" with content "<Project Sdk='Microsoft.NET.Sdk'><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"
    And the file "b/B.cs" with content "public static class B { public const int N = 7; }"
    When I run "polypiler translate a/A.csproj --from csharp --to go --entry A --output out"
    Then the exit code is 0
    And the file "out/polypiler.manifest.json" contains "b/B.cs"

  Scenario: A class the entry does not need spoils nothing
    Given the file "a/A.csproj" with content "<Project Sdk='Microsoft.NET.Sdk'><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>"
    And the file "a/A.cs" with content "public static class A { public static int F() => 7; }"
    And the file "a/Bad.cs" with content "using Newtonsoft.Json; public static class Bad { public static string F() => JsonConvert.ToString(1); }"
    When I run "polypiler translate a/A.csproj --from csharp --to go --entry A.F --output out"
    Then the exit code is 0

  Scenario: The type of a package is refused with the package
    Given the file "a/A.csproj" with content "<Project Sdk='Microsoft.NET.Sdk'><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><PackageReference Include='Newtonsoft.Json' Version='13.0.3'/></ItemGroup></Project>"
    And the file "a/A.cs" with content "using Newtonsoft.Json; public static class A { public static string F() => JsonConvert.ToString(1); }"
    When I run "polypiler translate a/A.csproj --from csharp --to go --entry A --output out"
    Then the exit code is 3
    And stderr contains "a/A.cs(1,76): error PLY1007"
    And stderr contains "'Newtonsoft.Json'"

  Scenario: A condition that is not understood is not guessed
    Given the file "c/C.csproj" with content "<Project Sdk='Microsoft.NET.Sdk'><PropertyGroup Condition='$([System.IO.File]::Exists(&apos;x&apos;))'/></Project>"
    When I run "polypiler translate c/C.csproj --from csharp --to go --output out"
    Then the exit code is 3
    And stderr contains "condition"
    And the file "out/polypiler.manifest.json" does not exist
