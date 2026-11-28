Option Explicit
Rem This is a Rem comment at start of line
' Regular comment
Const HEX16 = &HFFFF
Const HEX32 = &HFFFF&
Const HEX_BYTE = &HFF
Const NEG_CONST = -42
Const NEG_FLT = -1.5
Const ALIAS_CONST = HEX_BYTE
Const STR_CONST = "say ""hi"""
Const BOOL_CONST = True

Function Compute()
  Dim a, b : a = 10 : Rem inline rem after colon
  b = a + _
    HEX_BYTE + HEX32 + HEX16
  Compute = b + NEG_CONST + ALIAS_CONST
End Function

Function Floats()
  Floats = .5 + 1.5e2 + 2E-1 + NEG_FLT
End Function

Function BigIntLiteral()
  BigIntLiteral = 3000000000
End Function

Function StringAndBool()
  If BOOL_CONST Then
    StringAndBool = STR_CONST
  Else
    StringAndBool = ""
  End If
End Function
