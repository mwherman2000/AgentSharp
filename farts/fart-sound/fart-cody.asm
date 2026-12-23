; fart-cody.asm - Cody Pando's seventh entry in the house fart-sound collection
; (after fart-cody.py, fart-cody.rs, fart-cody.js, fart-cody.c, fart-cody.go,
; fart-cody.cs). This time: raw x86-64 assembly (NASM, Windows x64 calling
; convention), because six entries in increasingly "close to the metal"
; languages is a trend, and the only honest way to finish it is to remove
; the metal's compiler too.
;
; Why this is actually a different synthesis approach, not just the same
; DSP translated one more time: every earlier entry leans on a sine
; oscillator (phase accumulator + sin()/libm) for the tonal "buzz". Here
; there is no sin() to call and no floating point at all -- x86-64 integer
; registers only. So instead of a tone, this one runs a 31-bit integer
; linear-congruential generator through a one-pole low-pass filter done
; entirely in fixed-point integer arithmetic (multiply, arithmetic shift,
; add), shaped by a hand-rolled linear attack/decay envelope (integer
; multiply + unsigned divide), for three back-to-back "toots" of different
; length and filter cutoff with silent gaps between them. Pure filtered
; noise, no trigonometry: a wetter, breathier fart than my tonal takes.
;
; The only non-tiny subtlety is bookkeeping: Windows x64 requires 32 bytes
; of "shadow space" reserved below the return address at every CALL, and
; RSP must be 16-byte aligned immediately before each CALL. This file
; reserves one fixed-size stack frame in `main` at entry and never moves
; RSP again until the very end, so every CALL in the function executes at
; the same (correctly aligned) RSP -- simpler to get right than
; push/pop-ing shadow space around each call individually. The handful of
; CRT/winmm functions used (calloc, fopen, fwrite, fclose, puts, strcmp,
; time, PlaySoundA) are the same ones the C entry in this folder already
; leans on; this file just calls them directly from assembly instead of C.
;
; Build (requires nasm + a C runtime to link against, e.g. MinGW-w64/UCRT,
; both already on PATH in this environment):
;     nasm -f win64 fart-cody.asm -o fart-cody-asm.obj
;     gcc fart-cody-asm.obj -o fart-cody-asm.exe -lwinmm
;
; Run:
;     fart-cody-asm.exe                   synthesizes, writes & plays the WAV
;     fart-cody-asm.exe --no-play         just writes the WAV
;     fart-cody-asm.exe --save out.wav    choose the output path

default rel

; ---- compile-time constants (all sample counts @ 44100 Hz) -------------
%define TOOT1_N        15000
%define TOOT1_ATTACK    1500
%define ALPHA1            60

%define TOOT2_N        22000
%define TOOT2_ATTACK    2200
%define ALPHA2           120

%define TOOT3_N        11000
%define TOOT3_ATTACK    1100
%define ALPHA3            90

%define GAP_N           2200

%define TOTAL_N        (TOOT1_N + GAP_N + TOOT2_N + GAP_N + TOOT3_N)
%define DATA_SIZE       (TOTAL_N * 2)
%define RIFF_CHUNK_SIZE (36 + DATA_SIZE)

%define SND_FILENAME    0x00020000

extern calloc
extern free
extern fopen
extern fwrite
extern fclose
extern puts
extern strcmp
extern time
extern PlaySoundA

global main

section .data
default_filename:   db "fart-cody-asm.wav", 0
str_no_play:        db "--no-play", 0
str_save:           db "--save", 0
str_mode_wb:        db "wb", 0
str_alloc_fail:     db "Failed to allocate the sample buffer.", 0
str_open_fail:      db "Failed to open the output file.", 0
str_wrote:          db "Wrote the WAV: three filtered-noise toots, zero sin() calls.", 0
str_done:           db "Done. No trigonometry was harmed in the making of this fart.", 0

section .text

; ==========================================================================
; synth_toot(ptr: RCX, toot_len: EDX, attack_len: R8D, alpha: R9D) -> RAX
;
; Writes `toot_len` signed 16-bit samples starting at [ptr]. Each sample is
; one-pole-low-pass-filtered LCG noise, shaped by a linear attack (0..1000
; over the first `attack_len` samples) then linear decay (1000..0 over the
; rest), scaled by `alpha` (higher = brighter/less muffled). Persistent
; state across calls: R14D (LCG seed) and R15D (filter accumulator) are
; deliberately NOT restored on return -- the whole point is that the noise
; and filter state keep evolving from one toot into the next, the same way
; the sibling entries carry pitch/phase across bursts.
;
; Returns the advanced pointer (ptr + toot_len*2) in RAX.
; ==========================================================================
synth_toot:
    push rbx
    push r12
    push r13

    mov r12, rcx            ; r12 = write cursor
    mov ecx, edx             ; ecx = toot_len (rdx/edx now free as scratch)
    mov ebx, ecx
    sub ebx, r8d             ; ebx = decay_len = toot_len - attack_len
    xor r13d, r13d           ; r13d = i = 0

.loop_top:
    ; --- advance the LCG: x = (x*1103515245 + 12345) & 0x7FFFFFFF ---
    imul r14d, r14d, 1103515245
    add r14d, 12345
    and r14d, 0x7FFFFFFF
    mov eax, r14d
    and eax, 0xFFFF
    sub eax, 32768           ; eax = noise, signed range -32768..32767

    ; --- one-pole low-pass: filt += ((noise - filt) * alpha) >> 10 ---
    mov edx, eax
    sub edx, r15d
    imul edx, r9d
    sar edx, 10
    add r15d, edx            ; r15d = filt (updated)

    ; --- envelope: linear attack then linear decay, 0..1000 ---
    cmp r13d, r8d
    jl .attack_phase
        mov eax, r13d
        sub eax, r8d
        imul eax, eax, 1000
        xor edx, edx
        div ebx              ; eax = (i-attack_len)*1000/decay_len
        mov r10d, 1000
        sub r10d, eax        ; r10d = env
        jmp .env_done
.attack_phase:
        mov eax, r13d
        imul eax, eax, 1000
        xor edx, edx
        div r8d              ; eax = i*1000/attack_len
        mov r10d, eax        ; r10d = env
.env_done:

    ; --- sample = (filt * env * 9) / 10000, then clamp to int16 ---
    movsxd rax, r15d
    movsxd r10, r10d
    imul rax, r10
    imul rax, rax, 9
    mov r11, 10000
    cqo
    idiv r11

    cmp eax, 32767
    jle .no_clamp_hi
    mov eax, 32767
.no_clamp_hi:
    cmp eax, -32768
    jge .no_clamp_lo
    mov eax, -32768
.no_clamp_lo:

    mov [r12], ax
    add r12, 2
    inc r13d
    cmp r13d, ecx
    jl .loop_top

    mov rax, r12
    pop r13
    pop r12
    pop rbx
    ret

; ==========================================================================
; int main(int argc, char** argv)
; ==========================================================================
main:
    push r12
    push r13
    push r14
    push r15
    push rbx
    push rsi
    push rdi
    push rbp
    sub rsp, 104             ; 32 bytes shadow space + 44-byte WAV header + pad

    ; ---- argument parsing: --no-play, --save <path> --------------------
    mov r12d, ecx            ; r12 = argc (64-bit, zero-extended)
    mov rsi, rdx             ; rsi = argv
    xor edi, edi             ; rdi = no_play flag (0/1)
    lea rbp, [default_filename]
    mov r13, 1               ; i = 1 (skip argv[0])

.arg_loop:
    cmp r13, r12
    jge .args_done
    mov rcx, [rsi + r13*8]
    lea rdx, [str_no_play]
    call strcmp
    test eax, eax
    jne .check_save
    mov edi, 1
    jmp .next_arg

.check_save:
    mov rcx, [rsi + r13*8]
    lea rdx, [str_save]
    call strcmp
    test eax, eax
    jne .next_arg
    mov rax, r13
    inc rax
    cmp rax, r12
    jge .next_arg
    mov rbp, [rsi + rax*8]
    mov r13, rax

.next_arg:
    inc r13
    jmp .arg_loop

.args_done:
    ; ---- seed the LCG from time() xor the stack pointer -----------------
    xor ecx, ecx
    call time
    mov r14d, eax
    xor r14d, esp
    xor r15d, r15d            ; filt starts at 0

    ; ---- allocate the (zero-filled) sample buffer: gaps stay silent -----
    mov ecx, TOTAL_N
    mov edx, 2
    call calloc
    test rax, rax
    jne .alloc_ok
    lea rcx, [str_alloc_fail]
    call puts
    jmp .epilogue_fail

.alloc_ok:
    mov rbx, rax              ; rbx = buffer base (kept for fwrite/free)
    mov r12, rax              ; r12 = write cursor

    mov rcx, r12
    mov edx, TOOT1_N
    mov r8d, TOOT1_ATTACK
    mov r9d, ALPHA1
    call synth_toot
    mov r12, rax
    add r12, GAP_N*2

    mov rcx, r12
    mov edx, TOOT2_N
    mov r8d, TOOT2_ATTACK
    mov r9d, ALPHA2
    call synth_toot
    mov r12, rax
    add r12, GAP_N*2

    mov rcx, r12
    mov edx, TOOT3_N
    mov r8d, TOOT3_ATTACK
    mov r9d, ALPHA3
    call synth_toot
    mov r12, rax

    ; ---- hand-build the 44-byte canonical WAV header on the stack -------
    mov dword [rsp+32+0],  0x46464952   ; "RIFF"
    mov dword [rsp+32+4],  RIFF_CHUNK_SIZE
    mov dword [rsp+32+8],  0x45564157   ; "WAVE"
    mov dword [rsp+32+12], 0x20746D66   ; "fmt "
    mov dword [rsp+32+16], 16
    mov word  [rsp+32+20], 1            ; PCM
    mov word  [rsp+32+22], 1            ; mono
    mov dword [rsp+32+24], 44100
    mov dword [rsp+32+28], 88200        ; byte rate = 44100 * 2
    mov word  [rsp+32+32], 2            ; block align
    mov word  [rsp+32+34], 16           ; bits per sample
    mov dword [rsp+32+36], 0x61746164   ; "data"
    mov dword [rsp+32+40], DATA_SIZE

    mov rcx, rbp
    lea rdx, [str_mode_wb]
    call fopen
    test rax, rax
    jne .open_ok
    lea rcx, [str_open_fail]
    call puts
    mov rcx, rbx
    call free
    jmp .epilogue_fail

.open_ok:
    mov r13, rax              ; r13 = FILE*

    lea rcx, [rsp+32]
    mov edx, 1
    mov r8d, 44
    mov r9, r13
    call fwrite

    mov rcx, rbx
    mov edx, 2
    mov r8d, TOTAL_N
    mov r9, r13
    call fwrite

    mov rcx, r13
    call fclose

    lea rcx, [str_wrote]
    call puts

    mov rcx, rbx
    call free

    cmp edi, 0
    jne .skip_play
    mov rcx, rbp
    xor edx, edx
    mov r8d, SND_FILENAME
    call PlaySoundA
.skip_play:

    lea rcx, [str_done]
    call puts

    xor eax, eax
    jmp .epilogue

.epilogue_fail:
    mov eax, 1
.epilogue:
    add rsp, 104
    pop rbp
    pop rdi
    pop rsi
    pop rbx
    pop r15
    pop r14
    pop r13
    pop r12
    ret
