namespace Polypiler.Core.Frontends.PowerBasic.Lowering;

/// <summary>
/// The helpers of the inline assembler, written in PowerBASIC as <see cref="PbHelpers"/> are. The 8086's
/// registers are those of <c>REG</c> in <c>PLYTREG&amp;</c>: 0 the flags, then AX, BX, CX, DX, SI, DI, BP,
/// DS and ES, and 10 SP, whose stack lies in segment &amp;H9000 of the memory <c>PEEK</c> and <c>POKE</c>
/// see. The flags are the 8086's - CF 1, PF 4, ZF 64, SF 128, OF 2048 - set as the Intel 64 and IA-32
/// Architectures Software Developer's Manual, vol. 2, gives them for each instruction; AF is not kept.
/// </summary>
internal static class PbAsmHelpers {

  public const string Source = """

    ' A register, a word, or its low or high byte (part 1 or 2), unsigned
    FUNCTION PlyAsmGet&(BYVAL r AS LONG, BYVAL part AS LONG)
      IF part = 1 THEN
        PlyAsmGet& = PLYTREG&(r) AND 255
      ELSEIF part = 2 THEN
        PlyAsmGet& = PLYTREG&(r) \ 256
      ELSE
        PlyAsmGet& = PLYTREG&(r)
      END IF
    END FUNCTION

    SUB PlyAsmSet(BYVAL r AS LONG, BYVAL part AS LONG, BYVAL v AS LONG)
      IF part = 1 THEN
        PLYTREG&(r) = (PLYTREG&(r) AND 65280) OR (v AND 255)
      ELSEIF part = 2 THEN
        PLYTREG&(r) = (PLYTREG&(r) AND 255) OR (v AND 255) * 256
      ELSE
        PLYTREG&(r) = v AND 65535
      END IF
    END SUB

    ' A value of 8 or 16 bits as the signed number a variable of that width holds
    FUNCTION PlyAsmSigned&(BYVAL v AS LONG, BYVAL bits AS LONG)
      IF bits = 8 THEN
        v = v AND 255
        IF v > 127 THEN v = v - 256
      ELSE
        v = v AND 65535
        IF v > 32767 THEN v = v - 65536
      END IF
      PlyAsmSigned& = v
    END FUNCTION

    ' A byte or a word of memory at a segment and an offset; segment -1 is the stack's
    FUNCTION PlyAsmPeek&(BYVAL s AS LONG, BYVAL o AS LONG, BYVAL bits AS LONG)
      IF s < 0 THEN s = &H9000
      IF bits = 8 THEN
        PlyAsmPeek& = PLYMEM?(PlyMemAt&(s, o))
      ELSE
        PlyAsmPeek& = PLYMEM?(PlyMemAt&(s, o)) + PLYMEM?(PlyMemAt&(s, o + 1)) * 256
      END IF
    END FUNCTION

    SUB PlyAsmPoke(BYVAL s AS LONG, BYVAL o AS LONG, BYVAL v AS LONG, BYVAL bits AS LONG)
      IF s < 0 THEN s = &H9000
      PLYMEM?(PlyMemAt&(s, o)) = v AND 255
      IF bits = 16 THEN PLYMEM?(PlyMemAt&(s, o + 1)) = (v \ 256) AND 255
    END SUB

    ' The string manager's word handles, as PB-Compiler's portable run time models them (docs/BACKENDS.md,
    ' PortableRuntime.AsmHandles.cs, pin 8e2e3064): handle k, 1 to 255, is the string PLYTHSTR$(k), whose
    ' characters lie in segment &HF000 plus k at offsets that index them, and 0 is the empty string. The
    ' lowering gives each string variable the inline assembler names its k.
    FUNCTION PlyAsmHandle&(BYVAL k AS LONG, BYVAL v AS STRING)
      IF LEN(v) > 0 THEN PlyAsmHandle& = k
    END FUNCTION

    ' The handle whose characters a place in memory is, 0 for conventional memory; error 5 for a place
    ' past the end, as any is of a handle that is no string
    FUNCTION PlyAsmString&(BYVAL s AS LONG, BYVAL o AS LONG, BYVAL bits AS LONG)
      s = s - &HF000&
      IF s < 1 OR s > 255 THEN EXIT FUNCTION
      IF o + bits \ 8 > LEN(PLYTHSTR$(s)) THEN PlyError 5
      PlyAsmString& = s
    END FUNCTION

    ' PlyAsmPeek and PlyAsmPoke of a program that calls the string manager
    FUNCTION PlyAsmPeekS&(BYVAL s AS LONG, BYVAL o AS LONG, BYVAL bits AS LONG)
      DIM h AS LONG
      o = o AND 65535
      h = PlyAsmString&(s, o, bits)
      IF h = 0 THEN
        PlyAsmPeekS& = PlyAsmPeek&(s, o, bits)
      ELSE
        PlyAsmPeekS& = ASC(MID$(PLYTHSTR$(h), o + 1, 1))
        IF bits = 16 THEN PlyAsmPeekS& = PlyAsmPeekS& + ASC(MID$(PLYTHSTR$(h), o + 2, 1)) * 256
      END IF
    END FUNCTION

    SUB PlyAsmPokeS(BYVAL s AS LONG, BYVAL o AS LONG, BYVAL v AS LONG, BYVAL bits AS LONG)
      DIM h AS LONG, t AS STRING
      o = o AND 65535
      h = PlyAsmString&(s, o, bits)
      IF h = 0 THEN
        PlyAsmPoke s, o, v, bits
        EXIT SUB
      END IF
      t = CHR$(v AND 255)
      IF bits = 16 THEN t = t + CHR$((v \ 256) AND 255)
      PLYTHSTR$(h) = LEFT$(PLYTHSTR$(h), o) + t + MID$(PLYTHSTR$(h), o + 1 + LEN(t))
    END SUB

    ' PEEK, POKE, PEEK$ and POKE$ of such a program: DEF SEG's segment may be an INTEGER's negative one
    FUNCTION PlyPeekS%(BYVAL o AS LONG)
      PlyPeekS% = PlyAsmPeekS&(PLYGSEG& AND 65535, o, 8)
    END FUNCTION

    SUB PlyPokeS(BYVAL o AS LONG, BYVAL v AS LONG)
      PlyAsmPokeS PLYGSEG& AND 65535, o, v, 8
    END SUB

    FUNCTION PlyPeekAtS$(BYVAL s AS LONG, BYVAL o AS LONG, BYVAL n AS LONG)
      DIM t AS STRING, i AS LONG
      FOR i = 0 TO n - 1
        t = t + CHR$(PlyAsmPeekS&(s AND 65535, o + i, 8))
      NEXT
      PlyPeekAtS$ = t
    END FUNCTION

    SUB PlyPokeAtS(BYVAL s AS LONG, BYVAL o AS LONG, BYVAL t AS STRING)
      DIM i AS LONG
      FOR i = 1 TO LEN(t)
        PlyAsmPokeS s AND 65535, o + i - 1, ASC(t, i), 8
      NEXT
    END SUB

    ' CALL GetStrLoc (loc <> 0) or GetStrLen: the handle popped, CX the length, and DX:AX the far
    ' pointer at the characters or AX the length; error 5 for a handle that is no string
    SUB PlyAsmStrings(BYVAL loc AS LONG)
      DIM h AS LONG, n AS LONG
      h = PlyAsmPop&
      IF h > 255 THEN PlyError 5
      IF h > 0 THEN
        n = LEN(PLYTHSTR$(h))
        IF n = 0 THEN PlyError 5
      END IF
      PLYTREG&(3) = n
      IF loc THEN
        PLYTREG&(1) = 0
        IF h > 0 THEN PLYTREG&(4) = &HF000& + h ELSE PLYTREG&(4) = 0
      ELSE
        PLYTREG&(1) = n
      END IF
    END SUB

    SUB PlyAsmPush(BYVAL v AS LONG)
      PLYTREG&(10) = (PLYTREG&(10) - 2) AND 65535
      PlyAsmPoke -1, PLYTREG&(10), v, 16
    END SUB

    FUNCTION PlyAsmPop&
      PlyAsmPop& = PlyAsmPeek&(-1, PLYTREG&(10), 16)
      PLYTREG&(10) = (PLYTREG&(10) + 2) AND 65535
    END FUNCTION

    ' The flags of a result: CF and OF as given, ZF, SF and PF from the result; the others kept
    SUB PlyAsmFlags(BYVAL r AS LONG, BYVAL bits AS LONG, BYVAL cf AS LONG, BYVAL vf AS LONG)
      DIM f AS LONG, p AS LONG, i AS LONG, t AS LONG
      f = PLYTREG&(0) AND 63290
      IF cf THEN f = f OR 1
      IF vf THEN f = f OR 2048
      IF bits = 8 THEN r = r AND 255 ELSE r = r AND 65535
      IF r = 0 THEN f = f OR 64
      IF bits = 8 THEN
        IF r AND 128 THEN f = f OR 128
      ELSE
        IF r AND 32768 THEN f = f OR 128
      END IF
      t = r AND 255
      FOR i = 0 TO 7
        p = p + (t AND 1)
        t = t \ 2
      NEXT
      IF (p AND 1) = 0 THEN f = f OR 4
      PLYTREG&(0) = f
    END SUB

    ' An instruction of two operands, or of one with b unused: its result, the flags set.
    ' 0 ADD, 1 ADC, 2 SUB and CMP, 3 SBB, 4 AND and TEST, 5 OR, 6 XOR, 7 INC, 8 DEC, 9 NEG,
    ' 10 SHL, 11 SHR, 12 SAR, 13 ROL, 14 ROR
    FUNCTION PlyAsmOp&(BYVAL op AS LONG, BYVAL a AS LONG, BYVAL b AS LONG, BYVAL bits AS LONG)
      DIM m AS LONG, h AS LONG, r AS LONG, c AS LONG, n AS LONG, i AS LONG, v AS LONG
      IF bits = 8 THEN
        m = 255 : h = 128
      ELSE
        m = 65535 : h = 32768
      END IF
      a = a AND m : b = b AND m
      c = PLYTREG&(0) AND 1
      SELECT CASE op
        CASE 0, 1
          IF op = 0 THEN c = 0
          r = a + b + c
          PlyAsmFlags r, bits, r > m, (a XOR r) AND (b XOR r) AND h
        CASE 2, 3
          IF op = 2 THEN c = 0
          r = a - b - c
          PlyAsmFlags r, bits, a < b + c, (a XOR b) AND (a XOR r) AND h
        CASE 4, 5, 6
          IF op = 4 THEN
            r = a AND b
          ELSEIF op = 5 THEN
            r = a OR b
          ELSE
            r = a XOR b
          END IF
          PlyAsmFlags r, bits, 0, 0
        CASE 7
          r = a + 1
          PlyAsmFlags r, bits, c, (r AND m) = h
        CASE 8
          r = a - 1
          PlyAsmFlags r, bits, c, a = h
        CASE 9
          r = 0 - a
          PlyAsmFlags r, bits, a <> 0, a = h
        CASE ELSE
          n = b AND 31
          r = a
          IF n = 0 THEN
            PlyAsmOp& = a
            EXIT FUNCTION
          END IF
          FOR i = 1 TO n
            SELECT CASE op
              CASE 10
                c = (r AND h) <> 0 : r = (r * 2) AND m
              CASE 11
                c = (r AND 1) <> 0 : r = r \ 2
              CASE 12
                c = (r AND 1) <> 0 : r = (r \ 2) OR (r AND h)
              CASE 13
                c = (r AND h) <> 0 : r = ((r * 2) AND m) OR (c AND 1)
              CASE ELSE
                c = (r AND 1) <> 0 : r = (r \ 2) OR ((c AND 1) * h)
            END SELECT
          NEXT
          SELECT CASE op
            CASE 10, 13
              v = ((r AND h) <> 0) XOR c
            CASE 11
              v = (a AND h) <> 0
            CASE 14
              v = ((r AND h) <> 0) XOR ((r AND (h \ 2)) <> 0)
            CASE ELSE
              v = 0
          END SELECT
          IF op >= 13 THEN
            ' a rotation changes CF and OF alone
            PLYTREG&(0) = (PLYTREG&(0) AND 63486) OR (c AND 1) OR ((v AND 1) * 2048)
          ELSE
            PlyAsmFlags r, bits, c, v
          END IF
      END SELECT
      PlyAsmOp& = r AND m
    END FUNCTION

    ' MUL and IMUL of AL or AX: the product in AX, or in DX:AX; CF and OF set when the high half matters
    SUB PlyAsmMul(BYVAL signed AS LONG, BYVAL v AS LONG, BYVAL bits AS LONG)
      DIM a AS QUAD, p AS QUAD, high AS LONG
      IF bits = 8 THEN
        a = PLYTREG&(1) AND 255 : v = v AND 255
        IF signed THEN
          a = PlyAsmSigned&(a, 8) : v = PlyAsmSigned&(v, 8)
        END IF
        p = a * v
        PLYTREG&(1) = p AND 65535
        IF signed THEN high = (p < -128) OR (p > 127) ELSE high = p > 255
      ELSE
        a = PLYTREG&(1) : v = v AND 65535
        IF signed THEN
          a = PlyAsmSigned&(a, 16) : v = PlyAsmSigned&(v, 16)
        END IF
        p = a * v
        PLYTREG&(1) = p AND 65535
        PLYTREG&(4) = ((p AND 4294967295) \ 65536) AND 65535
        IF signed THEN high = (p < -32768) OR (p > 32767) ELSE high = p > 65535
      END IF
      IF high THEN PLYTREG&(0) = PLYTREG&(0) OR 2049 ELSE PLYTREG&(0) = PLYTREG&(0) AND 63486
    END SUB

    ' DIV and IDIV of AX by a byte or of DX:AX by a word: the quotient and the remainder. A divisor of
    ' zero, or a quotient that does not fit, is the processor's divide error, error 11 here.
    ' HYPOTHESIS: the 8086 raises INT 0 there, and whether PowerBASIC 3.5's run time answers it with
    ' error 11 or leaves it to DOS's "Divide overflow" abort is not established. Error 11 is what
    ' PB-Compiler's lifted targets give (InlineAsmLiftingTests.Run_GivenADivideError_ThenItIsError11);
    ' its DOS run time hooks no INT 0, so its DOS target cannot settle the question.
    SUB PlyAsmDiv(BYVAL signed AS LONG, BYVAL v AS LONG, BYVAL bits AS LONG)
      DIM n AS QUAD, d AS QUAD, q AS QUAD, r AS QUAD
      IF bits = 8 THEN
        n = PLYTREG&(1) : d = v AND 255
        IF signed THEN
          n = PlyAsmSigned&(n, 16) : d = PlyAsmSigned&(d, 8)
        END IF
      ELSE
        n = PLYTREG&(4) * 65536&& + PLYTREG&(1) : d = v AND 65535
        IF signed THEN
          IF n > 2147483647 THEN n = n - 4294967296&&
          d = PlyAsmSigned&(d, 16)
        END IF
      END IF
      IF d = 0 THEN PlyError 11
      q = n \ d
      r = n - q * d
      IF bits = 8 THEN
        IF (signed <> 0 AND (q < -128 OR q > 127)) OR (signed = 0 AND q > 255) THEN PlyError 11
        PLYTREG&(1) = (q AND 255) OR (r AND 255) * 256
      ELSE
        IF (signed <> 0 AND (q < -32768 OR q > 32767)) OR (signed = 0 AND q > 65535) THEN PlyError 11
        PLYTREG&(1) = q AND 65535
        PLYTREG&(4) = r AND 65535
      END IF
    END SUB

    ' CBW and CWD: AL signed into AX, AX signed into DX:AX
    SUB PlyAsmCbw
      PLYTREG&(1) = PlyAsmSigned&(PLYTREG&(1), 8) AND 65535
    END SUB

    SUB PlyAsmCwd
      IF PLYTREG&(1) > 32767 THEN PLYTREG&(4) = 65535 ELSE PLYTREG&(4) = 0
    END SUB

    ' CLC, STC and CMC
    SUB PlyAsmCarry(BYVAL how AS LONG)
      IF how = 0 THEN
        PLYTREG&(0) = PLYTREG&(0) AND 65534
      ELSEIF how = 1 THEN
        PLYTREG&(0) = PLYTREG&(0) OR 1
      ELSE
        PLYTREG&(0) = PLYTREG&(0) XOR 1
      END IF
    END SUB

    ' The condition of a jump: 1 Z, 2 NZ, 3 C, 4 NC, 5 A, 6 BE, 7 L, 8 GE, 9 G, 10 LE, 11 S, 12 NS,
    ' 13 O, 14 NO, 17 CXZ
    FUNCTION PlyAsmCond%(BYVAL c AS LONG)
      DIM f AS LONG, cf AS LONG, zf AS LONG, sf AS LONG, vf AS LONG
      f = PLYTREG&(0)
      cf = (f AND 1) <> 0 : zf = (f AND 64) <> 0 : sf = (f AND 128) <> 0 : vf = (f AND 2048) <> 0
      SELECT CASE c
        CASE 1
          PlyAsmCond% = zf
        CASE 2
          PlyAsmCond% = NOT zf
        CASE 3
          PlyAsmCond% = cf
        CASE 4
          PlyAsmCond% = NOT cf
        CASE 5
          PlyAsmCond% = (NOT cf) AND (NOT zf)
        CASE 6
          PlyAsmCond% = cf OR zf
        CASE 7
          PlyAsmCond% = (sf <> vf)
        CASE 8
          PlyAsmCond% = (sf = vf)
        CASE 9
          PlyAsmCond% = (NOT zf) AND (sf = vf)
        CASE 10
          PlyAsmCond% = zf OR (sf <> vf)
        CASE 11
          PlyAsmCond% = sf
        CASE 12
          PlyAsmCond% = NOT sf
        CASE 13
          PlyAsmCond% = vf
        CASE 14
          PlyAsmCond% = NOT vf
        CASE ELSE
          PlyAsmCond% = (PLYTREG&(3) = 0)
      END SELECT
    END FUNCTION

    ' LOOP, LOOPE and LOOPNE (c 0, 1, 2): CX counted down, then whether to jump; the flags kept
    FUNCTION PlyAsmLoop%(BYVAL c AS LONG)
      PLYTREG&(3) = (PLYTREG&(3) - 1) AND 65535
      IF PLYTREG&(3) <> 0 THEN
        IF c = 0 THEN
          PlyAsmLoop% = -1
        ELSE
          PlyAsmLoop% = PlyAsmCond%(c)
        END IF
      END IF
    END FUNCTION
    """;
}
