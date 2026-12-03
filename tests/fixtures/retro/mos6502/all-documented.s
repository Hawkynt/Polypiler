; all-documented: every documented NMOS 6502 opcode once, in opcode order, operands $12 and $3456;
; branches carry the offset $12. Assembled by ca65 V2.18; the bytes are tests/fixtures/retro/mos6502/all-documented.bin.
        .setcpu "6502"
        .org    $C000
        brk
        ora     ($12,x)
        ora     $12
        asl     $12
        php
        ora     #$12
        asl     a
        ora     $3456
        asl     $3456
        bpl     *+2+$12
        ora     ($12),y
        ora     $12,x
        asl     $12,x
        clc
        ora     $3456,y
        ora     $3456,x
        asl     $3456,x
        jsr     $3456
        and     ($12,x)
        bit     $12
        and     $12
        rol     $12
        plp
        and     #$12
        rol     a
        bit     $3456
        and     $3456
        rol     $3456
        bmi     *+2+$12
        and     ($12),y
        and     $12,x
        rol     $12,x
        sec
        and     $3456,y
        and     $3456,x
        rol     $3456,x
        rti
        eor     ($12,x)
        eor     $12
        lsr     $12
        pha
        eor     #$12
        lsr     a
        jmp     $3456
        eor     $3456
        lsr     $3456
        bvc     *+2+$12
        eor     ($12),y
        eor     $12,x
        lsr     $12,x
        cli
        eor     $3456,y
        eor     $3456,x
        lsr     $3456,x
        rts
        adc     ($12,x)
        adc     $12
        ror     $12
        pla
        adc     #$12
        ror     a
        jmp     ($3456)
        adc     $3456
        ror     $3456
        bvs     *+2+$12
        adc     ($12),y
        adc     $12,x
        ror     $12,x
        sei
        adc     $3456,y
        adc     $3456,x
        ror     $3456,x
        sta     ($12,x)
        sty     $12
        sta     $12
        stx     $12
        dey
        txa
        sty     $3456
        sta     $3456
        stx     $3456
        bcc     *+2+$12
        sta     ($12),y
        sty     $12,x
        sta     $12,x
        stx     $12,y
        tya
        sta     $3456,y
        txs
        sta     $3456,x
        ldy     #$12
        lda     ($12,x)
        ldx     #$12
        ldy     $12
        lda     $12
        ldx     $12
        tay
        lda     #$12
        tax
        ldy     $3456
        lda     $3456
        ldx     $3456
        bcs     *+2+$12
        lda     ($12),y
        ldy     $12,x
        lda     $12,x
        ldx     $12,y
        clv
        lda     $3456,y
        tsx
        ldy     $3456,x
        lda     $3456,x
        ldx     $3456,y
        cpy     #$12
        cmp     ($12,x)
        cpy     $12
        cmp     $12
        dec     $12
        iny
        cmp     #$12
        dex
        cpy     $3456
        cmp     $3456
        dec     $3456
        bne     *+2+$12
        cmp     ($12),y
        cmp     $12,x
        dec     $12,x
        cld
        cmp     $3456,y
        cmp     $3456,x
        dec     $3456,x
        cpx     #$12
        sbc     ($12,x)
        cpx     $12
        sbc     $12
        inc     $12
        inx
        sbc     #$12
        nop
        cpx     $3456
        sbc     $3456
        inc     $3456
        beq     *+2+$12
        sbc     ($12),y
        sbc     $12,x
        inc     $12,x
        sed
        sbc     $3456,y
        sbc     $3456,x
        inc     $3456,x
