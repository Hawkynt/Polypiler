        .org $C000
        lda #1
        .byte 1,2,3,4,5,6,7,8,9
        .org $C100
lab:    rts
        .res 2
        .word lab
        .byte "hello, world"
