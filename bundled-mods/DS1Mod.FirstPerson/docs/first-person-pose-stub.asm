.code
; pose-loop tail hook body (runs BEFORE the displaced inc r9 / add r10,30h / cmp r9,rbx / jl)
; r9 = bone index, rbx = bone count, rcx = pose object, [rcx+18h] = output array, r10 = byte offset of this bone
push rax
cmp r9, 29h
jne skipall
cmp rbx, 3Dh
jne skipall
mov rax, 0DDDDDDDDDDDDDDDDh
cmp rcx, [rax+78h]
jne skipall
push rdx
push r11
mov rdx, [rcx+18h]
mov r11d, dword ptr [r10+rdx]
mov [rax+0A0h], r11d
mov r11d, dword ptr [r10+rdx+4]
mov [rax+0A4h], r11d
mov r11d, dword ptr [r10+rdx+8]
mov [rax+0A8h], r11d
cmp byte ptr [rax+68h], 0
je nohide
mov dword ptr [r10+rdx+20h], 0
mov dword ptr [r10+rdx+24h], 0
mov dword ptr [r10+rdx+28h], 0
inc dword ptr [rax+70h]
nohide:
pop r11
pop rdx
skipall:
pop rax
end
