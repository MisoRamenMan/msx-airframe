; ===========================================================================
;  AIRFRAME.BIN  -  ESERAMair 連携 イラスト表示 (MSX2 / MSX2+)
;
;  PC のアプリ (AirFrame.exe) が ESERAMair の RAM ディスクに置いた AIRFRAME.REQ を
;  2 秒ごとに読み、指定された画像 (.AFI) を表示する。
;  画像は「いま表示していない方の VRAM ページ」に読み込み、読み終えたら垂直帰線期間に
;  画面モード・パレット・表示ページをまとめて切り替える (VRAM 128KB が必要)。
;
;  起動 (Disk BASIC):  CLEAR 200,&HA000 : BLOAD"AIRFRAME.BIN" : DEFUSR=&HA000 : A=USR(0)
;  ESC で BASIC に戻る。
;
;  AIRFRAME.REQ (1 行):  AIRFRAME <番号> SHOW <ファイル名>
;    起動時に残っている依頼は表示しない (覚えておくだけ)。起動後に内容が変わったら表示する。
;  AIRFRAME.STS: 起動時に MSX が書く (例 "AIRFRAME 1 V9958 128K")。アプリが機種を知るため。
;
;  .AFI 形式:
;    +0 "AFI1"  +4 画面モード (5/7/8/10/12)  +5 周辺色 (R#7)  +6 データ長 (16bit)
;    +8 データの 16bit 和  +10 予備  +16 パレット 32 バイト (VDP 形式)  +48 データ
;    データは VRAM のページ先頭から 212 ライン分 (SCREEN 5 = 27136 バイト、他 = 54272 バイト)
;
;  VRAM: G6/G7 (SCREEN 7/8/10-12) では VRAM が 2 つのバンクに交互に割り振られる
;    (論理アドレス L の物理位置 = (L >> 1) + (L の bit0) * 10000h)。CPU からの書き込みにも
;    この割り振りが効くのは「書き込む時点の画面モード」が G6/G7 のときだけ。
;    ページは「枠 0 / 枠 1」の 2 つを交互に使い、どのモードでも物理的に重ならないようにする:
;      枠 n = G4 (SCREEN 5) のページ n (物理 n*8000h-)
;           = G6/G7 のページ n (物理 n*8000h- と 10000h+n*8000h-)
;    R#2 は全モード 1Fh (枠 0) / 3Fh (枠 1)。
;    書き込み方は、今の画面モードと読み込む絵のモードの組み合わせで変える (vram_chunk)。
;  スプライトは使わない (R#8 の SPD=1)。カラー 0 も不透明 (TP=1)。
; ===========================================================================
        include "msx.inc"

BDOS        equ 0F37Dh      ; Disk BASIC からの BDOS 呼び出し口
DISKVE      equ 0F323h      ; ディスクエラー処理ルーチンへのポインタのポインタ
F_OPEN      equ 0Fh
F_CLOSE     equ 10h
F_CREATE    equ 16h
F_SETDTA    equ 1Ah
F_WRBLK     equ 26h
F_RDBLK     equ 27h

MSXVER      equ 002Dh       ; 0=MSX1 1=MSX2 2=MSX2+ 3=turboR
INITXT      equ 006Ch
CALSLT      equ 001Ch
HOKVLD      equ 0FB20h      ; bit0 = 拡張 BIOS (EXTBIO) がある
EXTBIO      equ 0FFCAh
ARG         equ 0F847h      ; UNAPI の名前を置く場所
BEEP        equ 00C0h
MODE        equ 0FAFCh      ; bit2-1: VRAM 00=16K 01=64K 10=128K
RG8SAV      equ 0FFE7h
RG9SAV      equ 0FFE8h
RG23SA      equ 0FFF6h
RG25SA      equ 0FFFAh

VDP_D       equ 98h
VDP_C       equ 99h
VDP_P       equ 9Ah

POLL_FRAMES equ 120         ; AIRFRAME.REQ を見る間隔 (60Hz で 2 秒)
CHUNK       equ 4096        ; 1 回に読む量 (16KB の境目をまたがない大きさ)
HDR_SIZE    equ 48
REQMAX      equ 63
MAX_RETRY   equ 5           ; 読めない・和が合わないときに読み直す回数

IOBUF       equ 0B000h      ; B000h-BFFFh
STACK_TOP   equ 0B000h

        org     0A000h - 7
        output  "build/AIRFRAME.BIN"
        db      0FEh
        dw      0A000h
        dw      prog_end - 1
        dw      entry

entry:  jp      start

; ---------------------------------------------------------------------------
start:
        ld      (save_sp),sp
        ld      sp,STACK_TOP
        ld      hl,(DISKVE)
        ld      (old_diskve),hl
        ld      hl,diskve_ptr
        ld      (DISKVE),hl
        xor     a
        ld      (gfx_on),a
        ld      (lastlen),a
        ld      (retry),a
        ld      a,1
        ld      (next_page),a   ; 最初の絵は枠 1 へ (テキスト画面の VRAM を壊さない)
        ld      (poll_cnt),a

        ld      hl,msg_title
        call    puts
        ld      a,(MSXVER)
        or      a
        jr      nz,.msx2
        ld      hl,msg_msx1
        call    puts
        jp      exit
.msx2:  ld      a,(MODE)
        and     6
        cp      4
        jr      z,.vram_ok
        ld      hl,msg_vram
        call    puts
        jp      exit
.vram_ok:
        call    vdp_detect
        ld      hl,msg_v9938
        ld      a,(vdp_id)
        or      a
        jr      z,.p
        ld      hl,msg_v9958
.p:     call    puts
        call    ip_get          ; ESERAMair の IP アドレス (PC のアプリが eseram.local でつながらないときに使う)
        ld      hl,msg_ip
        call    puts
        ld      hl,ipbuf
        ld      a,(hl)
        or      a
        jr      nz,.ip
        ld      hl,msg_ipname   ; わからない (ESERAMair のファームウェアが v1.4 より前など) ときは名前
.ip:    call    puts
        ld      hl,msg_wait
        call    puts
        call    write_status
        call    read_req        ; 前回の依頼は表示せず、覚えておくだけ (同じ内容なら無視される)
        call    nc,save_last
        xor     a               ; AIRDESK.REQ (ランチャーの依頼) も、起動したときのものは覚えるだけ
        ld      (desk_hold),a
        ld      (desk_quit),a
        ld      (desk_last),a
        inc     a
        ld      (desk_boot),a
        call    desk_poll
        ld      a,POLL_FRAMES
        ld      (poll_cnt),a
        ld      a,(JIFFY)
        ld      (last_jiffy),a

main_loop:
        ei
        halt
        call    check_esc
        jp      z,quit
        ld      a,(last_jiffy)
        ld      c,a
        ld      a,(JIFFY)
        ld      (last_jiffy),a
        sub     c
        jr      z,main_loop
        ld      b,a
        ld      a,(poll_cnt)
        sub     b
        jr      z,.poll
        jr      c,.poll
        ld      (poll_cnt),a
        jr      main_loop
.poll:  ld      a,POLL_FRAMES
        ld      (poll_cnt),a
        call    poll
        call    desk_poll
        ld      a,(desk_quit)   ; PC (AirDesk) から終わらせる依頼があった
        or      a
        jp      nz,quit
        jr      main_loop

quit:
exit:
        ld      a,(gfx_on)
        or      a
        call    nz,gfx_exit
        ld      hl,(old_diskve)
        ld      (DISKVE),hl
        call    KILBUF
        ei
        ld      sp,(save_sp)
        ret

; ESC キー -> Z
check_esc:
        di
        in      a,(0AAh)
        ld      b,a
        and     0F0h
        or      7
        out     (0AAh),a
        in      a,(0A9h)
        ld      c,a
        ld      a,b
        out     (0AAh),a
        ei
        bit     2,c
        ret

; ---------------------------------------------------------------------------
; VDP: S#1 の ID (V9938 = 0, V9958 = 2) -> vdp_id
; ---------------------------------------------------------------------------
vdp_detect:
        di
        ld      a,1
        out     (VDP_C),a
        ld      a,80h + 15
        out     (VDP_C),a
        in      a,(VDP_C)
        ld      b,a
        xor     a
        out     (VDP_C),a
        ld      a,80h + 15
        out     (VDP_C),a
        ei
        ld      a,b
        and     3Eh
        rrca
        ld      (vdp_id),a
        ret

; AIRFRAME.STS に機種を書く (失敗しても続ける)
write_status:
        ld      a,(vdp_id)
        or      a
        jr      z,.v38
        ld      a,'5'
        ld      (sts_vdp + 3),a
.v38:   ld      hl,fn_sts
        call    make_fcb
        ld      de,fcb
        ld      c,F_CREATE
        call    BDOS
        or      a
        ret     nz
        call    fcb_setup
        ld      de,sts_text
        ld      c,F_SETDTA
        call    BDOS
        ld      de,fcb
        ld      hl,sts_end - sts_text
        ld      c,F_WRBLK
        call    BDOS
        jp      fcb_close

; ---------------------------------------------------------------------------
; AIRFRAME.REQ の確認
; ---------------------------------------------------------------------------
poll:
        call    read_req
        ret     c
        ld      a,(lastlen)
        ld      b,a
        ld      a,(reqlen)
        cp      b
        jp      nz,handle_req
        ld      hl,reqbuf
        ld      de,lastreq
.cmp:   ld      a,(de)
        cp      (hl)
        jp      nz,handle_req
        inc     hl
        inc     de
        djnz    .cmp
        ret

; AIRFRAME.REQ を reqbuf へ -> CY=読めない
read_req:
        ld      hl,fn_req
        call    make_fcb
        ld      de,fcb
        ld      c,F_OPEN
        call    BDOS
        or      a
        scf
        ret     nz
        call    fcb_setup
        ld      de,reqbuf
        ld      c,F_SETDTA
        call    BDOS
        ld      de,fcb
        ld      hl,REQMAX
        ld      c,F_RDBLK
        call    BDOS
        ld      (rd_n),hl
        call    fcb_close
        ld      hl,(rd_n)
        ld      a,l
        or      a
        scf
        ret     z
        ld      (reqlen),a
        ld      e,a
        ld      d,0
        ld      hl,reqbuf
        add     hl,de
        ld      (hl),0
        or      a
        ret

; ---------------------------------------------------------------------------
; AIRDESK.REQ (ランチャー AirDesk の依頼) の確認
;   "AIRDESK <番号> QUIT"     -> AIRDESK.STS に "AIRDESK <番号> OK" と書いて終わる (desk_quit)
;   "AIRDESK <番号> HOLD <秒>" -> "HOLD" と答え、その間 AIRDESK.REQ を読まない
;   ほか (RUN など)           -> "BUSY" (アプリが動いていると PC に伝える)
;   起動したときに残っていた依頼と、同じ番号の依頼は無視する
; ---------------------------------------------------------------------------
desk_poll:
        ld      a,(desk_hold)
        or      a
        jr      z,.rd
        dec     a
        ld      (desk_hold),a
        ret
.rd:    call    read_dreq
        ld      hl,desk_boot
        ld      a,(hl)
        ld      (desk_first),a
        ld      (hl),0
        ret     c               ; ファイルがない・読めない
        ld      hl,dreqbuf
        ld      de,str_dmagic
        call    match
        ret     nz
        ld      de,desk_seq     ; 番号を desk_seq へ (8 文字まで)
        ld      b,8
.s:     ld      a,(hl)
        cp      '!'
        jr      c,.se
        ld      (de),a
        inc     hl
        inc     de
        djnz    .s
.se:    xor     a
        ld      (de),a
        push    hl
        ld      hl,desk_seq     ; 前回と同じ番号なら処理済み
        ld      de,desk_last
.c:     ld      a,(de)
        cp      (hl)
        jr      nz,.new
        inc     hl
        inc     de
        or      a
        jr      nz,.c
        pop     hl
        ret
.new:   ld      hl,desk_seq
        ld      de,desk_last
        ld      bc,9
        ldir
        pop     hl
        ld      a,(desk_first)  ; 起動したときに残っていた依頼
        or      a
        ret     nz
        call    skip_sp
        ld      de,str_quit
        call    match
        jr      z,.quit
        ld      de,str_hold
        call    match
        jr      z,.hold
        ld      hl,str_busy
        jr      desk_answer
.quit:  ld      a,1
        ld      (desk_quit),a
        ld      hl,str_ok
        jr      desk_answer
.hold:  call    skip_sp
        ld      de,0            ; 秒数 (10 進)
.d:     ld      a,(hl)
        sub     '0'
        jr      c,.de
        cp      10
        jr      nc,.de
        push    hl
        ld      h,d
        ld      l,e
        add     hl,hl
        add     hl,hl
        add     hl,de
        add     hl,hl           ; x10
        ld      e,a
        ld      d,0
        add     hl,de
        ex      de,hl
        pop     hl
        inc     hl
        jr      .d
.de:    srl     d               ; 2 秒ごとに見るので、回数 = 秒 / 2 + 1 (255 まで)
        rr      e
        inc     de
        ld      a,d
        or      a
        ld      a,e
        jr      z,.h
        ld      a,255
.h:     ld      (desk_hold),a
        ld      hl,str_hold

; HL = 返事 -> AIRDESK.STS に "AIRDESK <番号> <返事>" CR LF
desk_answer:
        push    hl
        ld      hl,str_dmagic
        ld      de,dstsbuf
        call    dstrcpy
        ld      hl,desk_seq
        call    dstrcpy
        ld      a,' '
        ld      (de),a
        inc     de
        pop     hl
        call    dstrcpy
        ex      de,hl
        ld      (hl),13
        inc     hl
        ld      (hl),10
        inc     hl
        ld      de,dstsbuf
        or      a
        sbc     hl,de
        ld      (rd_n),hl       ; 長さ
        ld      hl,fn_dsts
        call    make_fcb
        ld      a,1             ; AIRDESK.* はいつも A: (ESERAMair)。SD カードのフォルダから動いても PC の依頼を読めるように
        ld      (fcb),a
        ld      de,fcb
        ld      c,F_CREATE
        call    BDOS
        or      a
        ret     nz
        call    fcb_setup
        ld      de,dstsbuf
        ld      c,F_SETDTA
        call    BDOS
        ld      de,fcb
        ld      hl,(rd_n)
        ld      c,F_WRBLK
        call    BDOS
        jp      fcb_close

; HL の文字列を DE へ (0 まで)。DE は 0 の位置で返る
dstrcpy:
        ld      a,(hl)
        ld      (de),a
        or      a
        ret     z
        inc     hl
        inc     de
        jr      dstrcpy

; AIRDESK.REQ を dreqbuf へ -> CY=読めない
read_dreq:
        ld      hl,fn_dreq
        call    make_fcb
        ld      a,1             ; AIRDESK.* はいつも A: (ESERAMair)。SD カードのフォルダから動いても PC の依頼を読めるように
        ld      (fcb),a
        ld      de,fcb
        ld      c,F_OPEN
        call    BDOS
        or      a
        scf
        ret     nz
        call    fcb_setup
        ld      de,dreqbuf
        ld      c,F_SETDTA
        call    BDOS
        ld      de,fcb
        ld      hl,REQMAX
        ld      c,F_RDBLK
        call    BDOS
        ld      (rd_n),hl
        call    fcb_close
        ld      hl,(rd_n)
        ld      a,l
        or      a
        scf
        ret     z
        ld      e,a
        ld      d,0
        ld      hl,dreqbuf
        add     hl,de
        ld      (hl),0
        or      a
        ret

handle_req:
        ld      hl,reqbuf
        ld      de,str_magic
        call    match
        jr      nz,.bad
        call    skip_word       ; 番号
        call    skip_sp
        ld      de,str_show
        call    match
        jr      nz,.bad
        call    skip_sp
        ld      de,fnbuf        ; ファイル名 (12 文字まで)
        ld      b,12
.fn:    ld      a,(hl)
        cp      '!'
        jr      c,.fne
        ld      (de),a
        inc     hl
        inc     de
        djnz    .fn
.fne:   xor     a
        ld      (de),a
        ld      a,b
        cp      12
        jr      z,.bad
        call    load_image
        jr      c,.err
        call    flip
        xor     a
        ld      (retry),a
        jp      save_last
.bad:   ld      a,5
.err:   ; A = 1 読み込み/和が合わない 2 ファイルなし 3 形式不正 4 MSX2+ 専用 5 依頼の書式
        ld      (err_code),a
        cp      3
        jr      nc,.final       ; 読み直しても変わらないもの
        ld      a,(retry)       ; 転送途中だったかもしれない: 次の確認で読み直す
        inc     a
        ld      (retry),a
        cp      MAX_RETRY
        ret     c
.final: xor     a
        ld      (retry),a
        call    report_error
        jp      save_last

; 失敗を知らせる。テキスト画面ならメッセージ、絵の表示中はビープ
report_error:
        ld      a,(gfx_on)
        or      a
        jp      nz,BEEP
        ld      hl,fnbuf
        call    puts
        ld      hl,msg_colon
        call    puts
        ld      a,(err_code)
        dec     a
        add     a,a
        ld      e,a
        ld      d,0
        ld      hl,err_msgs
        add     hl,de
        ld      a,(hl)
        inc     hl
        ld      h,(hl)
        ld      l,a
        call    puts
        jp      BEEP

save_last:
        ld      a,(reqlen)
        ld      (lastlen),a
        ld      hl,reqbuf
        ld      de,lastreq
        ld      bc,REQMAX + 1
        ldir
        ret

; ---------------------------------------------------------------------------
; load_image : fnbuf の画像を、表示していない方のページへ読み込む
;   CY=1 失敗 A=1 読み込み/和が合わない, 2 ファイルなし, 3 形式不正, 4 MSX2+ 専用
; ---------------------------------------------------------------------------
load_image:
        ld      hl,fnbuf
        call    make_fcb
        ld      de,fcb
        ld      c,F_OPEN
        call    BDOS
        or      a
        jr      z,.opened
        ld      a,2
        scf
        ret
.opened:
        call    fcb_setup
        ld      de,hdr
        ld      c,F_SETDTA
        call    BDOS
        ld      de,fcb
        ld      hl,HDR_SIZE
        ld      c,F_RDBLK
        call    BDOS
        ld      de,HDR_SIZE
        or      a
        sbc     hl,de
        jp      nz,.rderr
        ld      hl,hdr
        ld      de,str_afi
        call    match
        jp      nz,.badfmt
        ld      a,(hdr + 4)     ; 画面モード -> 期待するデータ長
        ld      de,27136
        cp      5
        jr      z,.lenchk
        ld      de,54272
        cp      7
        jr      z,.lenchk
        cp      8
        jr      z,.lenchk
        cp      10
        jr      z,.yjk
        cp      12
        jp      nz,.badfmt
.yjk:   ld      a,(vdp_id)
        or      a
        jp      z,.need2p
.lenchk:
        ld      hl,(hdr + 6)
        or      a
        sbc     hl,de
        jp      nz,.badfmt
        ld      (ld_left),de
        ld      hl,0
        ld      (ld_sum),hl
        ld      (ld_addr),hl    ; ページ内の位置 (下位 16bit)
        ld      a,(hdr + 4)     ; 書き込み方を決める
        sub     5
        jr      z,.ti
        ld      a,1
.ti:    ld      (tgt_inter),a
        ld      b,a
        ld      a,(cur_inter)
        cp      b
        ld      a,0
        jr      z,.xm
        ld      a,1
        bit     0,b
        jr      nz,.xm
        inc     a
.xm:    ld      (xmode),a
        ld      de,IOBUF
        ld      c,F_SETDTA
        call    BDOS
.rd:    ld      hl,(ld_left)
        ld      a,h
        or      l
        jr      z,.eof
        ld      de,CHUNK
        or      a
        sbc     hl,de
        jr      nc,.full
        ld      de,(ld_left)
.full:  ld      (ld_n),de
        ex      de,hl
        ld      de,fcb
        ld      c,F_RDBLK
        call    BDOS
        ld      de,(ld_n)
        or      a
        sbc     hl,de
        jr      nz,.rderr
        call    sum_chunk
        call    vram_chunk
        ld      hl,(ld_left)
        ld      de,(ld_n)
        or      a
        sbc     hl,de
        ld      (ld_left),hl
        ld      hl,(ld_addr)
        add     hl,de
        ld      (ld_addr),hl
        jr      .rd
.eof:   call    fcb_close
        ld      hl,(ld_sum)
        ld      de,(hdr + 8)
        or      a
        sbc     hl,de
        jr      nz,.sumerr
        ret                     ; CY=0
.rderr: call    fcb_close
.sumerr:
        ld      a,1
        scf
        ret
.badfmt:
        call    fcb_close
        ld      a,3
        scf
        ret
.need2p:
        call    fcb_close
        ld      a,4
        scf
        ret

; IOBUF の ld_n バイトを ld_sum に足す
sum_chunk:
        ld      hl,IOBUF
        ld      bc,(ld_n)
        ld      de,(ld_sum)
.l:     ld      a,(hl)
        add     a,e
        ld      e,a
        jr      nc,.nc
        inc     d
.nc:    inc     hl
        dec     bc
        ld      a,b
        or      c
        jr      nz,.l
        ld      (ld_sum),de
        ret

; IOBUF の ld_n バイトを、枠 next_page の位置 ld_addr (読み込む絵のモードでの位置) へ
;  16KB の境目をまたがないよう CHUNK ごとにアドレスを設定し直す。
;  xmode: 0 = 今と同じ割り振り  1 = 今は G4/テキストで絵は G6/G7  2 = 今は G6/G7 で絵は G4
vram_chunk:
        ld      a,(xmode)
        or      a
        jr      z,.straight
        dec     a
        jr      z,.split
        ; 2: 今は G6/G7、読み込むのは G4 (SCREEN 5)
        ;    物理 P (= 枠*8000h + 位置) に書くには論理 2P。論理 2P+1 は物理 10000h+P
        ;    (同じ枠の裏側) なので、同じバイトを 2 回書いて順に進める
        ld      hl,(ld_addr)
        add     hl,hl
        ld      a,(next_page)
        call    set_waddr
        ld      hl,IOBUF
        ld      de,(ld_n)
        jp      out_double
.split: ; 1: 今は G4 かテキスト、読み込むのは G6/G7
        ;    偶数バイトは物理 枠*8000h + 位置/2、奇数バイトは物理 10000h + 同じ所
        ld      hl,(ld_addr)
        srl     h
        rr      l
        ld      a,(next_page)
        or      a
        jr      z,.s0
        set     7,h
.s0:    push    hl
        xor     a
        call    set_waddr
        ld      hl,IOBUF
        call    .half
        pop     hl
        ld      a,1
        call    set_waddr
        ld      hl,IOBUF + 1
.half:  ld      de,(ld_n)
        srl     d
        rr      e
        jp      out_step2
.straight: ; 0: 今と同じ割り振り
        ld      hl,(ld_addr)
        ld      a,(tgt_inter)
        or      a
        jr      nz,.si
        ld      a,(next_page)   ; G4: 物理 枠*8000h + 位置
        or      a
        jr      z,.go
        set     7,h
        xor     a
        jr      .go
.si:    ld      a,(next_page)   ; G6/G7: 論理 枠*10000h + 位置
.go:    call    set_waddr
        ld      hl,IOBUF
        ld      de,(ld_n)
        jp      out_step1

; VRAM の書き込みアドレスを設定する。A = bit16 (0/1), HL = 下位 16bit
set_waddr:
        add     a,a
        add     a,a
        ld      b,a
        ld      a,h
        rlca
        rlca
        and     3
        or      b
        di
        out     (VDP_C),a
        ld      a,80h + 14
        out     (VDP_C),a
        ld      a,l
        out     (VDP_C),a
        ld      a,h
        and     3Fh
        or      40h
        out     (VDP_C),a
        ei
        ret

; HL から DE バイトを VRAM へ。表示中の画面への書き込みなので、1 バイトごとに間をあける
out_step1:
        ld      a,(hl)
        out     (VDP_D),a
        inc     hl
        dec     de
        ld      a,d
        or      e
        jp      nz,out_step1
        ret

; HL から 1 バイトおきに DE バイト
out_step2:
        ld      a,(hl)
        out     (VDP_D),a
        inc     hl
        inc     hl
        dec     de
        ld      a,d
        or      e
        jp      nz,out_step2
        ret

; HL から DE バイトを、それぞれ 2 回ずつ
out_double:
        ld      a,(hl)
        out     (VDP_D),a
        inc     hl
        dec     de
        ld      b,a
        ld      a,d
        or      e
        ld      a,b
        out     (VDP_D),a
        jp      nz,out_double
        ret

; ---------------------------------------------------------------------------
; flip : 読み込んだページを表示する (垂直帰線期間に、モード・パレット・ページをまとめて)
; ---------------------------------------------------------------------------
flip:
        ld      a,(hdr + 4)
        ld      hl,mode_tab
.find:  cp      (hl)
        jr      z,.got
        inc     hl
        inc     hl
        inc     hl
        inc     hl
        jr      .find
.got:   inc     hl
        ld      b,(hl)          ; R#0
        inc     hl
        ld      c,(hl)          ; R#25
        inc     hl
        ld      a,(next_page)   ; R#2
        or      a
        ld      a,1Fh
        jr      z,.p0
        ld      a,(hl)
.p0:    ld      (r2_val),a
        ld      a,b
        ld      (r0_val),a
        ld      a,c
        ld      (r25_val),a
        ld      a,(RG9SAV)
        and     02h             ; PAL/NTSC は今のまま
        or      80h             ; 212 ライン
        ld      (r9_val),a

        ei
        halt                    ; 垂直帰線期間の始まりまで待つ
        di
        ld      a,(r0_val)
        ld      e,0
        call    wrvdp
        ld      a,2Ah           ; TP=1 (カラー0 不透明), VR=1, SPD=1 (スプライトなし)
        ld      e,8
        call    wrvdp
        ld      a,(r9_val)
        ld      e,9
        call    wrvdp
        ld      a,(vdp_id)
        or      a
        jr      z,.no25
        ld      a,(r25_val)
        ld      e,25
        call    wrvdp
.no25:  xor     a
        ld      e,23            ; 縦スクロールなし
        call    wrvdp
        ld      a,(hdr + 5)
        ld      e,7
        call    wrvdp
        ld      a,(r2_val)
        ld      e,2
        call    wrvdp
        xor     a
        ld      e,16
        call    wrvdp
        ld      hl,hdr + 16
        ld      bc,32 * 256 + VDP_P
        otir
        ld      a,60h           ; 表示オン、垂直帰線割り込みあり
        ld      e,1
        call    wrvdp
        ei
        ld      a,1
        ld      (gfx_on),a
        ld      a,(tgt_inter)
        ld      (cur_inter),a
        ld      a,(next_page)
        xor     1
        ld      (next_page),a
        ret

; VDP レジスタ E に A を書く (DI で呼ぶ)
wrvdp:  out     (VDP_C),a
        ld      a,e
        or      80h
        out     (VDP_C),a
        ret

;               モード, R#0, R#25, R#2 (10000h 側)
mode_tab:       db      5,  06h, 00h, 3Fh
                db      7,  0Ah, 00h, 3Fh
                db      8,  0Eh, 00h, 3Fh
                db      10, 0Eh, 18h, 3Fh       ; YJK + YAE
                db      12, 0Eh, 08h, 3Fh       ; YJK

; BASIC に戻る前に VDP を元に戻す
gfx_exit:
        xor     a
        ld      (cur_inter),a
        di
        ld      a,(vdp_id)
        or      a
        jr      z,.no25
        ld      a,(RG25SA)
        and     0E7h            ; YJK / YAE を切る
        ld      e,25
        call    wrvdp
.no25:  ld      a,(RG8SAV)
        ld      e,8
        call    wrvdp
        ld      a,(RG9SAV)
        ld      e,9
        call    wrvdp
        ld      a,(RG23SA)
        ld      e,23
        call    wrvdp
        xor     a
        ld      e,14
        call    wrvdp
        xor     a               ; wrvdp は A を壊す
        ld      e,16
        call    wrvdp
        ld      hl,pal_default
        ld      bc,32 * 256 + VDP_P
        otir
        ei
        xor     a
        ld      (gfx_on),a
        jp      INITXT

; ---------------------------------------------------------------------------
; FCB
; ---------------------------------------------------------------------------
;  ファイルを開く前と閉じたあとに dos_flush する (ESERAMair のディスクは PC からも書き換わるため)
make_fcb:
        call    dos_flush
        push    hl
        ld      hl,fcb
        ld      (hl),0
        inc     hl
        ld      b,11
        ld      a,' '
.c:     ld      (hl),a
        inc     hl
        djnz    .c
        ld      b,37 - 12
        xor     a
.z:     ld      (hl),a
        inc     hl
        djnz    .z
        pop     hl
        ld      de,fcb + 1
        ld      b,8
.n:     ld      a,(hl)
        or      a
        ret     z
        cp      '.'
        jr      z,.ext
        call    upcase
        ld      (de),a
        inc     de
        inc     hl
        djnz    .n
.skip:  ld      a,(hl)
        or      a
        ret     z
        inc     hl
        cp      '.'
        jr      nz,.skip
        jr      .ext2
.ext:   inc     hl
.ext2:  ld      de,fcb + 9
        ld      b,3
.e:     ld      a,(hl)
        or      a
        ret     z
        call    upcase
        ld      (de),a
        inc     de
        inc     hl
        djnz    .e
        ret

fcb_setup:
        ld      hl,1
        ld      (fcb + 0Eh),hl  ; レコード長 1
        ld      hl,0
        ld      (fcb + 21h),hl  ; ランダムレコード 0
        ld      (fcb + 23h),hl
        ret

fcb_close:
        ld      de,fcb
        ld      c,F_CLOSE
        call    BDOS
        jp      dos_flush

; MSX-DOS2 で動いているとき (SD Mapper などでメモリが増えると Nextor は DOS2 になる) は、DOS2 が覚えている
;  FAT・フォルダ・中身を書き出してから捨てる (_FLUSH B=FFh すべてのドライブ, D=FFh 捨てる)。DOS1 では何もしない。
;  ESERAMair のディスクは PC からも書き換わるので、古い覚えのまま書くと PC が書いたファイルを壊すことがある
;  (2026-12-13 に ERA Launcher で AUTOEXEC.BAS が読めなくなった。ERA Launcher の airdeskq.inc の aq_flush と同じ)
;  A BC DE を壊す
dos_flush:
        ld      a,(dosver)
        or      a
        jr      nz,.k
        ld      b,0             ; DOS1 では B が変わらない
        ld      c,6Fh           ; _DOSVER
        call    BDOS
        ld      a,b
        cp      2
        ld      a,1
        jr      c,.s
        inc     a
.s:     ld      (dosver),a
.k:     cp      2
        ret     nz
        push    hl
        ld      b,0FFh
        ld      d,0FFh
        ld      c,5Fh           ; _FLUSH
        call    BDOS
        pop     hl
        ret
dosver: db      0               ; 0 = まだ調べていない、1 = DOS1、2 = DOS2

upcase: cp      'a'
        ret     c
        cp      'z' + 1
        ret     nc
        sub     20h
        ret

; DE の文字列が HL の先頭と一致 -> Z, HL は一致部分の後ろへ。不一致は NZ, HL そのまま
match:  push    hl
.l:     ld      a,(de)
        or      a
        jr      z,.ok
        cp      (hl)
        jr      nz,.ng
        inc     hl
        inc     de
        jr      .l
.ok:    inc     sp
        inc     sp
        ret
.ng:    pop     hl
        ld      a,1
        or      a
        ret

skip_word:
        ld      a,(hl)
        cp      '!'
        ret     c
        inc     hl
        jr      skip_word

skip_sp:
        ld      a,(hl)
        cp      ' '
        ret     nz
        inc     hl
        jr      skip_sp

; ESERAMair の IP アドレスを TCP/IP UNAPI (ESERAMair の Nextor ドライバ、FW v1.4 から) で調べて ipbuf に
;  "192.168.1.9" の形で入れる。UNAPI がない・ROM でない・エラー・0.0.0.0 なら ipbuf は空のまま
;  (ERA Launcher の ip_get と同じ)
ip_get:
        xor     a
        ld      (ipbuf),a
        ld      a,(HOKVLD)
        rrca
        ret     nc
        call    .name
        xor     a
        ld      b,a
        ld      de,2222h
        call    EXTBIO          ; -> B = 見つかった数
        ld      a,b
        or      a
        ret     z
        call    .name           ; ARG がこわされていてもいいように置き直す
        ld      a,1
        ld      de,2222h
        call    EXTBIO          ; -> A = スロット、B = セグメント (FFh = ROM)、HL = 入口
        ld      (ipent),hl
        ld      c,a
        ld      a,h
        cp      0C0h
        jr      nc,.p3          ; ページ 3 なら直接呼ぶ
        ld      a,b
        inc     a
        ret     nz              ; マッパーの RAM にあるものは呼ばない
        push    hl
        pop     ix
        ld      h,c
        ld      l,0
        push    hl
        pop     iy
        ld      a,2             ; TCPIP_GET_IPINFO
        ld      b,1             ; 自分の IP アドレス
        call    CALSLT
        ei
        jr      .got
.p3:    ld      a,2
        ld      b,1
        call    .jp
.got:   or      a
        ret     nz              ; エラー
        ld      (ipraw),hl      ; L.H.E.D の順
        ld      (ipraw + 2),de
        ld      a,h
        or      l
        or      d
        or      e
        ret     z               ; まだ決まっていない (0.0.0.0)
        ld      hl,ipraw
        ld      de,ipbuf
        ld      b,4
.o:     ld      a,(hl)
        push    hl
        ld      c,0             ; 0 を書くのは、上の桁を書いたあとだけ
        ld      h,100
        call    .dig
        ld      h,10
        call    .dig
        add     a,'0'
        ld      (de),a
        inc     de
        ld      a,'.'
        ld      (de),a
        inc     de
        pop     hl
        inc     hl
        djnz    .o
        dec     de
        ld      a,13            ; 最後の "." を CR LF に
        ld      (de),a
        inc     de
        ld      a,10
        ld      (de),a
        inc     de
        xor     a
        ld      (de),a
        ret
; A を H で割った商を 1 桁書く (上の桁がなく 0 なら書かない) -> A = 余り
.dig:   ld      l,'0'
.d:     cp      h
        jr      c,.w
        sub     h
        inc     l
        jr      .d
.w:     push    af
        ld      a,l
        cp      '0'
        jr      nz,.put
        ld      a,c
        or      a
        jr      z,.skip
        ld      a,l
.put:   ld      (de),a
        inc     de
        ld      c,1
.skip:  pop     af
        ret
.name:  ld      hl,str_tcpip
        ld      de,ARG
        ld      bc,7
        ldir
        ret
.jp:    ld      hl,(ipent)
        jp      (hl)

puts:   ld      a,(hl)
        or      a
        ret     z
        call    CHPUT
        inc     hl
        jr      puts

; ディスクエラーは「無視」で返す (読めなかった内容はデータの和で弾く)
disk_error:
        ld      c,0
        ret
diskve_ptr:
        dw      disk_error

; ---------------------------------------------------------------------------
; データ
; ---------------------------------------------------------------------------
pal_default:                    ; MSX2 の標準パレット (0RRR0BBB, 00000GGG)
        db      00h,0, 00h,0, 11h,6, 33h,7, 17h,1, 27h,3, 51h,1, 27h,6
        db      71h,1, 73h,3, 61h,6, 64h,6, 11h,4, 65h,2, 55h,5, 77h,7

fn_req:         db      "AIRFRAME.REQ", 0
fn_sts:         db      "AIRFRAME.STS", 0
fn_dreq:        db      "AIRDESK.REQ", 0
fn_dsts:        db      "AIRDESK.STS", 0
str_dmagic:     db      "AIRDESK ", 0
str_quit:       db      "QUIT", 0
str_hold:       db      "HOLD", 0
str_busy:       db      "BUSY", 0
str_ok:         db      "OK", 0
str_magic:      db      "AIRFRAME ", 0
str_show:       db      "SHOW", 0
str_afi:        db      "AFI1", 0
sts_text:       db      "AIRFRAME 1 "
sts_vdp:        db      "V9938 128K", 13, 10
sts_end:

msg_title:      db      12, "MSX AirFrame for ESERAM Air", 13, 10, 13, 10, 0
msg_v9938:      db      "VDP: V9938 (MSX2)  SCREEN 5/7/8", 13, 10, 0
msg_v9958:      db      "VDP: V9958 (MSX2+) SCREEN 5/7/8/10/11/12", 13, 10, 0
msg_ip:         db      "ESERAMair: ", 0
msg_ipname:     db      "eseram.local", 13, 10, 0
str_tcpip:      db      "TCP/IP", 0
ipent:          dw      0
ipraw:          ds      4
ipbuf:          ds      18              ; "255.255.255.255" CR LF 0
msg_wait:       db      13, 10, "Waiting for a picture from PC...", 13, 10
                db      "ESC: back to BASIC", 13, 10, 13, 10, 0
msg_msx1:       db      "MSX2 or later is required.", 13, 10, 0
msg_vram:       db      "128KB VRAM is required.", 13, 10, 0
msg_colon:      db      ": ", 0
err_msgs:       dw      e_read, e_nofile, e_format, e_need2p, e_req
e_read:         db      "read error", 13, 10, 0
e_nofile:       db      "file not found", 13, 10, 0
e_format:       db      "bad picture file", 13, 10, 0
e_need2p:       db      "needs MSX2+ (SCREEN 10-12)", 13, 10, 0
e_req:          db      "bad request", 13, 10, 0

; ---- 変数 ----
save_sp:        dw      0
old_diskve:     dw      0
gfx_on:         db      0
vdp_id:         db      0
next_page:      db      1
poll_cnt:       db      1
last_jiffy:     db      0
retry:          db      0
err_code:       db      0
rd_n:           dw      0
reqlen:         db      0
lastlen:        db      0
ld_left:        dw      0
ld_n:           dw      0
ld_sum:         dw      0
ld_addr:        dw      0
tgt_inter:      db      0       ; 読み込む絵が G6/G7 (VRAM が 2 バンクに割り振られる)
cur_inter:      db      0       ; 今の画面が G6/G7
xmode:          db      0
r0_val:         db      0
r2_val:         db      0
r9_val:         db      0
r25_val:        db      0
fnbuf:          ds      13, 0
reqbuf:         ds      REQMAX + 1, 0
lastreq:        ds      REQMAX + 1, 0
hdr:            ds      HDR_SIZE, 0
fcb:            ds      37, 0
desk_boot:      db      1
desk_first:     db      0
desk_hold:      db      0
desk_quit:      db      0
desk_seq:       ds      9, 0
desk_last:      ds      9, 0
dreqbuf:        ds      REQMAX + 1, 0
dstsbuf:        ds      32, 0
prog_end:
        assert  prog_end <= STACK_TOP - 256, "プログラムがスタックに重なる"
        assert  IOBUF + CHUNK <= 0C000h, "Disk BASIC の HIMEM より十分下に収める"
