using Iced.Intel;
using static Iced.Intel.AssemblerRegisters;

namespace DS1Mod.Core.Native;

/// <summary>Helpers for generating hook code with <see cref="Assembler"/> instead of hand-assembled hex.</summary>
public static class CodeGen
{
    /// <summary>
    /// Emit a call to a native or <c>[UnmanagedCallersOnly]</c> function that preserves everything the interrupted code can depend
    /// on: flags, rax, rcx, rdx, r8-r11 and xmm0-5. Stack alignment is fixed up and 32 bytes of shadow space are provided.
    /// Safe to emit at any point of a hook body; rbp is saved and restored around the call.
    /// </summary>
    public static void EmitSafeCall(Assembler a, nint function)
    {
        a.pushfq();
        a.push(rax); a.push(rcx); a.push(rdx); a.push(r8); a.push(r9); a.push(r10); a.push(r11);
        a.push(rbp);
        a.mov(rbp, rsp);
        a.sub(rsp, 0x80); // 0x20 shadow space + 6 * 16 bytes for xmm0-5
        a.and(rsp, -16);
        for (int i = 0; i < 6; i++) a.movups(__[rsp + 0x20 + i * 16], Xmm(i));
        a.mov(rax, (ulong)function);
        a.call(rax);
        for (int i = 0; i < 6; i++) a.movups(Xmm(i), __[rsp + 0x20 + i * 16]);
        a.mov(rsp, rbp);
        a.pop(rbp);
        a.pop(r11); a.pop(r10); a.pop(r9); a.pop(r8); a.pop(rdx); a.pop(rcx); a.pop(rax);
        a.popfq();
    }

    /// <summary>
    /// Wrap <paramref name="body"/> so the interrupted code sees the flags and <paramref name="registers"/> unchanged. The body receives a
    /// label placed at the very end of the wrapper: jump to it to leave early (the registers are still restored).
    /// </summary>
    public static void Preserving(Assembler a, Action<Label> body, params AssemblerRegister64[] registers)
    {
        var end = a.CreateLabel();
        a.pushfq();
        foreach (var r in registers) a.push(r);
        body(end);
        a.Label(ref end);
        for (int i = registers.Length - 1; i >= 0; i--) a.pop(registers[i]);
        a.popfq();
    }

    /// <summary>
    /// Wrap <paramref name="body"/> so xmm0..xmm(count-1) are saved on the stack and restored afterwards. The body receives a label
    /// placed just before the restore: jump to it to leave the body early.
    /// </summary>
    public static void XmmSaved(Assembler a, int count, Action<Label> body)
    {
        var restore = a.CreateLabel();
        int bytes = count * 16;
        a.sub(rsp, bytes);
        for (int i = 0; i < count; i++) a.movups(__xmmword_ptr[rsp + i * 16], Xmm(i));
        body(restore);
        a.Label(ref restore);
        for (int i = 0; i < count; i++) a.movups(Xmm(i), __xmmword_ptr[rsp + i * 16]);
        a.add(rsp, bytes);
    }

    /// <summary>Xmm register by index (0-15).</summary>
    public static AssemblerRegisterXMM Xmm(int i) => i switch
    {
        0 => xmm0, 1 => xmm1, 2 => xmm2, 3 => xmm3, 4 => xmm4, 5 => xmm5, 6 => xmm6, 7 => xmm7,
        8 => xmm8, 9 => xmm9, 10 => xmm10, 11 => xmm11, 12 => xmm12, 13 => xmm13, 14 => xmm14, 15 => xmm15,
        _ => throw new ArgumentOutOfRangeException(nameof(i))
    };

    /// <summary>Assemble <paramref name="a"/> for execution at <paramref name="rip"/> and return the machine code.</summary>
    public static byte[] Assemble(Assembler a, ulong rip)
    {
        var ms = new MemoryStream();
        a.Assemble(new StreamCodeWriter(ms), rip);
        return ms.ToArray();
    }

    /// <summary>
    /// Assemble <paramref name="emit"/> into freshly allocated cave memory and return its address. The code is encoded for its final
    /// address, so rip-relative operands and relative branches are correct.
    /// </summary>
    public static nint AssembleToCave(Action<Assembler> emit, out int length)
    {
        var probe = new Assembler(64); emit(probe);
        int size = GameLength(probe) + 16;
        nint addr = CaveAllocator.Allocate(size);
        var real = new Assembler(64); emit(real);
        byte[] code = Assemble(real, (ulong)addr);
        if (code.Length > size) throw new InvalidOperationException("generated code grew between passes");
        System.Runtime.InteropServices.Marshal.Copy(code, 0, addr, code.Length);
        length = code.Length;
        return addr;
    }

    private static int GameLength(Assembler a) => Assemble(a, 0x100000000UL).Length + 64; // generous: the real address can need longer encodings
}
