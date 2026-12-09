.code
; camera hook body (runs after the displaced camera code). rdi = camera object. data block address = placeholder
push r10
mov r10, 0DDDDDDDDDDDDDDDDh
inc dword ptr [r10+8]
mov [r10+60h], rdi
cmp byte ptr [r10], 0
je done
mov rax, [r10+0B0h]
test rax, rax
jz done
sub rsp, 70h
movups xmmword ptr [rsp], xmm0
movups xmmword ptr [rsp+10h], xmm1
movups xmmword ptr [rsp+20h], xmm2
movups xmmword ptr [rsp+30h], xmm3
movups xmmword ptr [rsp+40h], xmm4
movups xmmword ptr [rsp+50h], xmm5
movups xmmword ptr [rsp+60h], xmm6
movss xmm0, dword ptr [rdi+30h]
movss xmm1, dword ptr [rdi+38h]
movaps xmm2, xmm0
mulss xmm2, xmm0
movaps xmm5, xmm1
mulss xmm5, xmm1
addss xmm2, xmm5
sqrtss xmm2, xmm2
comiss xmm2, dword ptr [r10+0C0h]
jb restore
movss xmm3, dword ptr [r10+0A0h]
mulss xmm3, dword ptr [r10+0C8h]
movss xmm4, dword ptr [r10+0A8h]
mulss xmm4, dword ptr [r10+0C8h]
movaps xmm5, xmm3
mulss xmm5, xmm1
movaps xmm6, xmm4
mulss xmm6, xmm0
addss xmm5, xmm6
divss xmm5, xmm2
movaps xmm6, xmm4
mulss xmm6, xmm1
mulss xmm3, xmm0
subss xmm6, xmm3
divss xmm6, xmm2
movss xmm0, dword ptr [rax+10h]
addss xmm0, xmm5
movss xmm1, dword ptr [rax+18h]
addss xmm1, xmm6
movss xmm2, dword ptr [rax+14h]
movss xmm5, dword ptr [r10+0A4h]
subss xmm5, dword ptr [r10+0C4h]
mulss xmm5, dword ptr [r10+0CCh]
addss xmm5, dword ptr [r10+0C4h]
addss xmm2, xmm5
addss xmm2, dword ptr [r10+0B8h]
; forward offset along the HORIZONTAL look direction only (pitch does not push the camera into the chest),
; boosted by data+0D8h * max(0, -lookY) so it sits further out the more you look down
movss xmm3, dword ptr [r10+50h]
xorps xmm5, xmm5
subss xmm5, dword ptr [rdi+34h]
xorps xmm6, xmm6
maxss xmm5, xmm6
mulss xmm5, dword ptr [r10+0D8h]
addss xmm3, xmm5
movss xmm6, dword ptr [rdi+30h]
mulss xmm6, dword ptr [rdi+30h]
movss xmm4, dword ptr [rdi+38h]
mulss xmm4, dword ptr [rdi+38h]
addss xmm6, xmm4
sqrtss xmm6, xmm6
divss xmm3, xmm6
movss xmm4, dword ptr [rdi+30h]
mulss xmm4, xmm3
addss xmm0, xmm4
movss xmm4, dword ptr [rdi+38h]
mulss xmm4, xmm3
addss xmm1, xmm4
movss dword ptr [rdi+40h], xmm0
movss dword ptr [rdi+44h], xmm2
movss dword ptr [rdi+48h], xmm1
restore:
movups xmm0, xmmword ptr [rsp]
movups xmm1, xmmword ptr [rsp+10h]
movups xmm2, xmmword ptr [rsp+20h]
movups xmm3, xmmword ptr [rsp+30h]
movups xmm4, xmmword ptr [rsp+40h]
movups xmm5, xmmword ptr [rsp+50h]
movups xmm6, xmmword ptr [rsp+60h]
add rsp, 70h
done:
pop r10
end
