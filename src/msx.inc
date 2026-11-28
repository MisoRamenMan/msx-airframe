; ---------------------------------------------------------------------------
; MSX BIOS entry points / system variables
; ---------------------------------------------------------------------------
RDSLT   equ 000Ch       ; A=slot, HL=addr -> A=data
WRSLT   equ 0014h       ; A=slot, HL=addr, E=data
ENASLT  equ 0024h       ; A=slot, H=page high byte (40h/80h). Leaves DI.
CHSNS   equ 009Ch       ; Z=no key in buffer
CHGET   equ 009Fh       ; wait key -> A
CHPUT   equ 00A2h       ; print char in A
KILBUF  equ 0156h       ; clear key buffer

JIFFY   equ 0FC9Eh      ; 60/50Hz counter
EXPTBL  equ 0FCC1h      ; 4 bytes: bit7 = primary slot is expanded
SLTTBL  equ 0FCC5h      ; 4 bytes: mirror of secondary slot registers

PPI_A   equ 0A8h        ; primary slot select register
