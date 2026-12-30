#nullable enable
using System;
using System.Collections.Generic;
using System.Text;

namespace Yggdrasil.AssetSeeder;

/// <summary>
/// Pure C# WebAssembly 1.0 binary encoder producing real, spec-compliant sample .wasm
/// executables (hello.wasm, sysinfo.wasm, bounce.wasm) with zero external compiler dependencies.
/// </summary>
public static class WasmSampleBuilder {
    private const byte TypeI32 = 0x7F;
    private const byte BlockVoid = 0x40;

    private sealed class ByteBuf {
        private readonly List<byte> _data = new();

        public int Length => _data.Count;
        public ByteBuf B(byte value) { _data.Add(value); return this; }
        public ByteBuf Bytes(byte[] values) { _data.AddRange(values); return this; }
        public ByteBuf U32(uint value) {
            while (true) {
                byte b = (byte)(value & 0x7Fu);
                value >>= 7;
                if (value != 0) {
                    _data.Add((byte)(b | 0x80u));
                } else {
                    _data.Add(b);
                    return this;
                }
            }
        }
        public ByteBuf I32(int value) {
            bool more = true;
            while (more) {
                byte b = (byte)(value & 0x7F);
                value >>= 7;
                if ((value == 0 && (b & 0x40) == 0) || (value == -1 && (b & 0x40) != 0)) {
                    more = false;
                } else {
                    b |= 0x80;
                }
                _data.Add(b);
            }
            return this;
        }
        public ByteBuf Str(string s) {
            byte[] utf8 = Encoding.UTF8.GetBytes(s);
            U32((uint)utf8.Length);
            _data.AddRange(utf8);
            return this;
        }
        public ByteBuf Section(byte id, ByteBuf content) {
            B(id);
            byte[] payload = content.ToArray();
            U32((uint)payload.Length);
            _data.AddRange(payload);
            return this;
        }
        public ByteBuf FuncType(byte[] paramsArr, byte[] resultsArr) {
            B(0x60);
            U32((uint)paramsArr.Length);
            for (int i = 0; i < paramsArr.Length; i++) {
                B(paramsArr[i]);
            }
            U32((uint)resultsArr.Length);
            for (int i = 0; i < resultsArr.Length; i++) {
                B(resultsArr[i]);
            }
            return this;
        }
        public ByteBuf ImportFunc(string mod, string field, uint typeIdx) {
            Str(mod);
            Str(field);
            B(0x00);
            U32(typeIdx);
            return this;
        }
        public ByteBuf ExportFunc(string name, uint funcIdx) {
            Str(name);
            B(0x00);
            U32(funcIdx);
            return this;
        }
        public ByteBuf DataSeg(int offset, string utf8Text) {
            byte[] bytes = Encoding.UTF8.GetBytes(utf8Text);
            B(0x00); // memory 0
            B(0x41).I32(offset).B(0x0B); // i32.const offset; end
            U32((uint)bytes.Length);
            _data.AddRange(bytes);
            return this;
        }
        public ByteBuf Body(uint localI32Count, ByteBuf code) {
            ByteBuf body = new();
            if (localI32Count > 0) {
                body.U32(1).U32(localI32Count).B(TypeI32);
            } else {
                body.U32(0);
            }
            byte[] codeBytes = code.ToArray();
            body.Bytes(codeBytes);
            body.B(0x0B); // end function
            byte[] payload = body.ToArray();
            U32((uint)payload.Length);
            Bytes(payload);
            return this;
        }
        public byte[] ToArray() => _data.ToArray();

        // Convenience opcode emitters
        public ByteBuf LocalGet(uint idx) => B(0x20).U32(idx);
        public ByteBuf LocalSet(uint idx) => B(0x21).U32(idx);
        public ByteBuf GlobalGet(uint idx) => B(0x23).U32(idx);
        public ByteBuf GlobalSet(uint idx) => B(0x24).U32(idx);
        public ByteBuf Call(uint idx) => B(0x10).U32(idx);
        public ByteBuf I32Const(int v) => B(0x41).I32(v);
        public ByteBuf Drop() => B(0x1A);
    }

    private static ByteBuf BeginModule() {
        return new ByteBuf().Bytes(new byte[] { 0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00 });
    }

    /// <summary>
    /// Console sample: prints greeting, real PID via syscall, and Fibonacci(10) = 55 computed in a Wasm loop.
    /// </summary>
    public static byte[] BuildHelloWasm() {
        ByteBuf m = BeginModule();

        // Types:
        // 0: (i32, i32) -> i32   [stdout_write]
        // 1: () -> i32           [get_pid]
        // 2: (i32) -> ()         [write_u32]
        // 3: () -> ()            [_start]
        ByteBuf types = new ByteBuf().U32(4)
            .FuncType(new[] { TypeI32, TypeI32 }, new[] { TypeI32 })
            .FuncType(Array.Empty<byte>(), new[] { TypeI32 })
            .FuncType(new[] { TypeI32 }, Array.Empty<byte>())
            .FuncType(Array.Empty<byte>(), Array.Empty<byte>());
        m.Section(1, types);

        // Imports: func 0 = stdout_write, func 1 = get_pid
        ByteBuf imports = new ByteBuf().U32(2)
            .ImportFunc("yggdrasil", "stdout_write", 0)
            .ImportFunc("yggdrasil", "get_pid", 1);
        m.Section(2, imports);

        // Functions: func 2 = write_u32 (type 2), func 3 = _start (type 3)
        ByteBuf funcs = new ByteBuf().U32(2).U32(2).U32(3);
        m.Section(3, funcs);

        // Memory: 1 page (min=1, max=2)
        ByteBuf mem = new ByteBuf().U32(1).B(0x01).U32(1).U32(2);
        m.Section(5, mem);

        // Export: _start (func 3)
        ByteBuf exports = new ByteBuf().U32(1).ExportFunc("_start", 3);
        m.Section(7, exports);

        // Func 2: write_u32(val=local0), locals: local1=ptr, local2=len, local3=digit
        ByteBuf writeU32 = new();
        writeU32.I32Const(256).LocalSet(1); // ptr = 256
        writeU32.I32Const(0).LocalSet(2);   // len = 0
        writeU32.LocalGet(0).B(0x45); // i32.eqz
        writeU32.B(0x04).B(BlockVoid); // if val == 0
            writeU32.I32Const(255).I32Const('0').B(0x3A).U32(0).U32(0); // store8(255, '0')
            writeU32.I32Const(255).LocalSet(1);
            writeU32.I32Const(1).LocalSet(2);
        writeU32.B(0x05); // else
            writeU32.B(0x03).B(BlockVoid); // loop
                writeU32.LocalGet(1).I32Const(1).B(0x6B).LocalSet(1); // ptr--
                writeU32.LocalGet(0).I32Const(10).B(0x70).I32Const(48).B(0x6A).LocalSet(3); // digit = '0' + (val %u 10)
                writeU32.LocalGet(1).LocalGet(3).B(0x3A).U32(0).U32(0); // store8(ptr, digit)
                writeU32.LocalGet(0).I32Const(10).B(0x6E).LocalSet(0); // val /=u 10
                writeU32.LocalGet(2).I32Const(1).B(0x6A).LocalSet(2); // len++
                writeU32.LocalGet(0).I32Const(0).B(0x4B); // val >u 0
                writeU32.B(0x0D).U32(0); // br_if loop
            writeU32.B(0x0B); // end loop
        writeU32.B(0x0B); // end if
        writeU32.LocalGet(1).LocalGet(2).Call(0).Drop(); // stdout_write(ptr, len)

        // Func 3: _start(), locals: local0=a, local1=b, local2=tmp, local3=i
        string s1 = "Hello from Yggdrasil WebAssembly!\nPID: ";
        string s2 = "\nFibonacci(10) = ";
        string s3 = "\n";
        ByteBuf start = new();
        start.I32Const(0).I32Const(s1.Length).Call(0).Drop();
        start.Call(1).Call(2); // write_u32(get_pid())
        start.I32Const(64).I32Const(s2.Length).Call(0).Drop();
        start.I32Const(0).LocalSet(0); // a = 0
        start.I32Const(1).LocalSet(1); // b = 1
        start.I32Const(0).LocalSet(3); // i = 0
        start.B(0x03).B(BlockVoid); // loop
            start.LocalGet(0).LocalGet(1).B(0x6A).LocalSet(2); // tmp = a + b
            start.LocalGet(1).LocalSet(0); // a = b
            start.LocalGet(2).LocalSet(1); // b = tmp
            start.LocalGet(3).I32Const(1).B(0x6A).LocalSet(3); // i++
            start.LocalGet(3).I32Const(10).B(0x48); // i <s 10
            start.B(0x0D).U32(0); // br_if loop
        start.B(0x0B); // end loop
        start.LocalGet(0).Call(2); // write_u32(a) -> 55
        start.I32Const(96).I32Const(s3.Length).Call(0).Drop();

        ByteBuf code = new ByteBuf().U32(2)
            .Body(3, writeU32)
            .Body(4, start);
        m.Section(10, code);

        ByteBuf data = new ByteBuf().U32(3)
            .DataSeg(0, s1)
            .DataSeg(64, s2)
            .DataSeg(96, s3);
        m.Section(11, data);

        return m.ToArray();
    }

    /// <summary>
    /// Console sample: reads CLI arg 0 (or default C:\Yindows\install.meta) using fs_read_file syscall.
    /// </summary>
    public static byte[] BuildSysInfoWasm() {
        ByteBuf m = BeginModule();

        // Types:
        // 0: (i32, i32) -> i32             [stdout_write]
        // 1: () -> i32                     [get_arg_count]
        // 2: (i32, i32, i32) -> i32        [get_arg]
        // 3: (i32, i32, i32, i32) -> i32   [fs_read_file]
        // 4: (i32) -> ()                   [write_u32]
        // 5: () -> ()                      [_start]
        ByteBuf types = new ByteBuf().U32(6)
            .FuncType(new[] { TypeI32, TypeI32 }, new[] { TypeI32 })
            .FuncType(Array.Empty<byte>(), new[] { TypeI32 })
            .FuncType(new[] { TypeI32, TypeI32, TypeI32 }, new[] { TypeI32 })
            .FuncType(new[] { TypeI32, TypeI32, TypeI32, TypeI32 }, new[] { TypeI32 })
            .FuncType(new[] { TypeI32 }, Array.Empty<byte>())
            .FuncType(Array.Empty<byte>(), Array.Empty<byte>());
        m.Section(1, types);

        ByteBuf imports = new ByteBuf().U32(4)
            .ImportFunc("yggdrasil", "stdout_write", 0)
            .ImportFunc("yggdrasil", "get_arg_count", 1)
            .ImportFunc("yggdrasil", "get_arg", 2)
            .ImportFunc("yggdrasil", "fs_read_file", 3);
        m.Section(2, imports);

        ByteBuf funcs = new ByteBuf().U32(2).U32(4).U32(5);
        m.Section(3, funcs);

        ByteBuf mem = new ByteBuf().U32(1).B(0x01).U32(1).U32(2);
        m.Section(5, mem);

        ByteBuf exports = new ByteBuf().U32(1).ExportFunc("_start", 5);
        m.Section(7, exports);

        // Func 4: write_u32 (writes backwards ending at 4639)
        ByteBuf writeU32 = new();
        writeU32.I32Const(4640).LocalSet(1);
        writeU32.I32Const(0).LocalSet(2);
        writeU32.LocalGet(0).B(0x45);
        writeU32.B(0x04).B(BlockVoid);
            writeU32.I32Const(4639).I32Const('0').B(0x3A).U32(0).U32(0);
            writeU32.I32Const(4639).LocalSet(1);
            writeU32.I32Const(1).LocalSet(2);
        writeU32.B(0x05);
            writeU32.B(0x03).B(BlockVoid);
                writeU32.LocalGet(1).I32Const(1).B(0x6B).LocalSet(1);
                writeU32.LocalGet(0).I32Const(10).B(0x70).I32Const(48).B(0x6A).LocalSet(3);
                writeU32.LocalGet(1).LocalGet(3).B(0x3A).U32(0).U32(0);
                writeU32.LocalGet(0).I32Const(10).B(0x6E).LocalSet(0);
                writeU32.LocalGet(2).I32Const(1).B(0x6A).LocalSet(2);
                writeU32.LocalGet(0).I32Const(0).B(0x4B);
                writeU32.B(0x0D).U32(0);
            writeU32.B(0x0B);
        writeU32.B(0x0B);
        writeU32.LocalGet(1).LocalGet(2).Call(0).Drop();

        string sHeader = "Yggdrasil WASM File Reader\nArgs: ";
        string sTarget = "\nTarget: ";
        string sSep = "\n--- Contents ---\n";
        string sNl = "\n";
        string sDefaultPath = @"C:\Yindows\install.meta";
        string sErr = "(file not found or unreadable)\n";

        // Func 5: _start(), locals: 0=argc, 1=pathPtr, 2=pathLen, 3=readLen
        ByteBuf start = new();
        start.I32Const(0).I32Const(sHeader.Length).Call(0).Drop();
        start.Call(1).LocalSet(0);
        start.LocalGet(0).Call(4); // write_u32(argc)

        start.I32Const(144).LocalSet(1);
        start.I32Const(sDefaultPath.Length).LocalSet(2);
        start.LocalGet(0).I32Const(0).B(0x4A); // argc > 0
        start.B(0x04).B(BlockVoid);
            start.I32Const(0).I32Const(256).I32Const(255).Call(2).LocalSet(2); // get_arg(0, 256, 255)
            start.LocalGet(2).I32Const(0).B(0x4A);
            start.B(0x04).B(BlockVoid);
                start.I32Const(256).LocalSet(1);
            start.B(0x0B);
        start.B(0x0B);

        start.I32Const(64).I32Const(sTarget.Length).Call(0).Drop();
        start.LocalGet(1).LocalGet(2).Call(0).Drop();
        start.I32Const(96).I32Const(sSep.Length).Call(0).Drop();

        start.LocalGet(1).LocalGet(2).I32Const(512).I32Const(4096).Call(3).LocalSet(3); // fs_read_file
        start.LocalGet(3).I32Const(0).B(0x4E); // readLen >= 0
        start.B(0x04).B(BlockVoid);
            start.I32Const(512).LocalGet(3).Call(0).Drop();
            start.I32Const(128).I32Const(sNl.Length).Call(0).Drop();
        start.B(0x05);
            start.I32Const(192).I32Const(sErr.Length).Call(0).Drop();
        start.B(0x0B);

        ByteBuf code = new ByteBuf().U32(2)
            .Body(3, writeU32)
            .Body(4, start);
        m.Section(10, code);

        ByteBuf data = new ByteBuf().U32(6)
            .DataSeg(0, sHeader)
            .DataSeg(64, sTarget)
            .DataSeg(96, sSep)
            .DataSeg(128, sNl)
            .DataSeg(144, sDefaultPath)
            .DataSeg(192, sErr);
        m.Section(11, data);

        return m.ToArray();
    }

    /// <summary>
    /// Interactive GUI sample: creates a window, animates a bouncing cyan ball, and teleports on left click.
    /// </summary>
    public static byte[] BuildBounceGuiWasm() {
        ByteBuf m = BeginModule();

        // Types:
        // 0: (i32,i32,i32,i32) -> i32        [window_create]
        // 1: () -> i32                       [window_width/height, input_mouse_*]
        // 2: (i32,i32,i32,i32,i32) -> ()     [gfx_fill_rect]
        // 3: (i32,i32,i32,i32,i32,i32) -> () [gfx_draw_rect, gfx_draw_text]
        // 4: (i32,i32,i32,i32) -> ()         [gfx_fill_circle]
        // 5: () -> ()                        [ygg_init, ygg_render]
        // 6: (i32) -> ()                     [ygg_update(dtMs)]
        ByteBuf types = new ByteBuf().U32(7)
            .FuncType(new[] { TypeI32, TypeI32, TypeI32, TypeI32 }, new[] { TypeI32 })
            .FuncType(Array.Empty<byte>(), new[] { TypeI32 })
            .FuncType(new[] { TypeI32, TypeI32, TypeI32, TypeI32, TypeI32 }, Array.Empty<byte>())
            .FuncType(new[] { TypeI32, TypeI32, TypeI32, TypeI32, TypeI32, TypeI32 }, Array.Empty<byte>())
            .FuncType(new[] { TypeI32, TypeI32, TypeI32, TypeI32 }, Array.Empty<byte>())
            .FuncType(Array.Empty<byte>(), Array.Empty<byte>())
            .FuncType(new[] { TypeI32 }, Array.Empty<byte>());
        m.Section(1, types);

        // Imports 0..9
        ByteBuf imports = new ByteBuf().U32(10)
            .ImportFunc("yggdrasil", "window_create", 0)
            .ImportFunc("yggdrasil", "window_width", 1)
            .ImportFunc("yggdrasil", "window_height", 1)
            .ImportFunc("yggdrasil", "gfx_fill_rect", 2)
            .ImportFunc("yggdrasil", "gfx_draw_rect", 3)
            .ImportFunc("yggdrasil", "gfx_fill_circle", 4)
            .ImportFunc("yggdrasil", "gfx_draw_text", 3)
            .ImportFunc("yggdrasil", "input_mouse_x", 1)
            .ImportFunc("yggdrasil", "input_mouse_y", 1)
            .ImportFunc("yggdrasil", "input_mouse_buttons", 1);
        m.Section(2, imports);

        // Local funcs: 10=ygg_init (5), 11=ygg_update (6), 12=ygg_render (5)
        ByteBuf funcs = new ByteBuf().U32(3).U32(5).U32(6).U32(5);
        m.Section(3, funcs);

        ByteBuf mem = new ByteBuf().U32(1).B(0x01).U32(1).U32(2);
        m.Section(5, mem);

        // Mutable i32 globals: 0=x, 1=y, 2=vx, 3=vy
        ByteBuf globals = new ByteBuf().U32(4)
            .B(TypeI32).B(0x01).B(0x41).I32(120).B(0x0B)
            .B(TypeI32).B(0x01).B(0x41).I32(120).B(0x0B)
            .B(TypeI32).B(0x01).B(0x41).I32(4).B(0x0B)
            .B(TypeI32).B(0x01).B(0x41).I32(3).B(0x0B);
        m.Section(6, globals);

        ByteBuf exports = new ByteBuf().U32(3)
            .ExportFunc("ygg_init", 10)
            .ExportFunc("ygg_update", 11)
            .ExportFunc("ygg_render", 12);
        m.Section(7, exports);

        string title = "WASM Bounce Demo";
        string line1 = "Running WebAssembly 1.0 in Window!";
        string line2 = "Left-click inside to teleport ball";

        // Func 10: ygg_init()
        ByteBuf fInit = new();
        fInit.I32Const(0).I32Const(title.Length).I32Const(520).I32Const(340).Call(0).Drop();

        // Func 11: ygg_update(dtMs=local0), locals: local1=w, local2=h
        ByteBuf fUpdate = new();
        fUpdate.Call(1).LocalSet(1); // w
        fUpdate.Call(2).LocalSet(2); // h

        // Teleport on leftJustPressed (buttons & 2 != 0)
        fUpdate.Call(9).I32Const(2).B(0x71);
        fUpdate.B(0x04).B(BlockVoid);
            fUpdate.Call(7).GlobalSet(0); // x = mouseX
            fUpdate.Call(8).GlobalSet(1); // y = mouseY
        fUpdate.B(0x0B);

        // x += vx; y += vy
        fUpdate.GlobalGet(0).GlobalGet(2).B(0x6A).GlobalSet(0);
        fUpdate.GlobalGet(1).GlobalGet(3).B(0x6A).GlobalSet(1);

        // Bounce X (radius 18)
        fUpdate.GlobalGet(0).I32Const(24).B(0x48);
        fUpdate.B(0x04).B(BlockVoid);
            fUpdate.I32Const(24).GlobalSet(0);
            fUpdate.I32Const(4).GlobalSet(2);
        fUpdate.B(0x0B);
        fUpdate.GlobalGet(0).LocalGet(1).I32Const(24).B(0x6B).B(0x4A);
        fUpdate.B(0x04).B(BlockVoid);
            fUpdate.LocalGet(1).I32Const(24).B(0x6B).GlobalSet(0);
            fUpdate.I32Const(-4).GlobalSet(2);
        fUpdate.B(0x0B);

        // Bounce Y (top 54, bottom h-24)
        fUpdate.GlobalGet(1).I32Const(64).B(0x48);
        fUpdate.B(0x04).B(BlockVoid);
            fUpdate.I32Const(64).GlobalSet(1);
            fUpdate.I32Const(3).GlobalSet(3);
        fUpdate.B(0x0B);
        fUpdate.GlobalGet(1).LocalGet(2).I32Const(24).B(0x6B).B(0x4A);
        fUpdate.B(0x04).B(BlockVoid);
            fUpdate.LocalGet(2).I32Const(24).B(0x6B).GlobalSet(1);
            fUpdate.I32Const(-3).GlobalSet(3);
        fUpdate.B(0x0B);

        // Func 12: ygg_render(), locals: local0=w, local1=h
        ByteBuf fRender = new();
        fRender.Call(1).LocalSet(0);
        fRender.Call(2).LocalSet(1);
        // Background fill
        fRender.I32Const(0).I32Const(0).LocalGet(0).LocalGet(1).I32Const(unchecked((int)0xFF141B29u)).Call(3);
        // Playfield frame
        fRender.I32Const(6).I32Const(44).LocalGet(0).I32Const(12).B(0x6B).LocalGet(1).I32Const(50).B(0x6B).I32Const(unchecked((int)0xFF3A527Au)).I32Const(1).Call(4);
        // Header text
        fRender.I32Const(32).I32Const(line1.Length).I32Const(12).I32Const(8).I32Const(14).I32Const(unchecked((int)0xFFFFFFFFu)).Call(6);
        fRender.I32Const(80).I32Const(line2.Length).I32Const(12).I32Const(26).I32Const(11).I32Const(unchecked((int)0xFF9FB8DCu)).Call(6);
        // Soft shadow ring + bright cyan ball
        fRender.GlobalGet(0).GlobalGet(1).I32Const(21).I32Const(unchecked((int)0xFF0A4A73u)).Call(5);
        fRender.GlobalGet(0).GlobalGet(1).I32Const(17).I32Const(unchecked((int)0xFF2EC4FFu)).Call(5);

        ByteBuf code = new ByteBuf().U32(3)
            .Body(0, fInit)
            .Body(2, fUpdate)
            .Body(2, fRender);
        m.Section(10, code);

        ByteBuf data = new ByteBuf().U32(3)
            .DataSeg(0, title)
            .DataSeg(32, line1)
            .DataSeg(80, line2);
        m.Section(11, data);

        return m.ToArray();
    }
}
