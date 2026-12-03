; sum8: adds the bytes ($FB),0 .. ($FB),len-1, len at $FD, into A; stores the sum at $FE.
        .setcpu "6502"
        .org    $C000
sum8:   lda     #0
        tay
loop:   clc
        adc     ($fb),y
        iny
        cpy     $fd
        bne     loop
        sta     $fe
        rts
