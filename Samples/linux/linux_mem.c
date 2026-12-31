#include "linux_sys.h"

struct iovec {
    const void *iov_base;
    usize iov_len;
};

struct linux_sysinfo {
    i64 uptime;
    u64 loads[3];
    u64 totalram;
    u64 freeram;
    u64 sharedram;
    u64 bufferram;
    u64 totalswap;
    u64 freeswap;
    u16 procs;
    u16 pad;
    u64 totalhigh;
    u64 freehigh;
    u32 mem_unit;
};

void _start(void) {
    // 1. brk expansion
    u64 b0 = (u64)sys1(SYS_BRK, 0);
    u64 b1 = (u64)sys1(SYS_BRK, (i64)(b0 + 4096));
    write_str("brk delta: ");
    write_u64(b1 - b0);
    write_str("\n");

    // 2. mmap + write + munmap
    u64 page = (u64)sys6(SYS_MMAP, 0, 4096, PROT_READ | PROT_WRITE, MAP_PRIVATE | MAP_ANONYMOUS, -1, 0);
    if (page == 0 || (i64)page < 0) {
        write_str("ERROR: mmap failed\n");
        exit_process(2);
    }
    *(u64 *)page = 0x1122334455667788UL;
    write_str("mmap value: ");
    write_hex64(*(u64 *)page);
    write_str("\n");
    sys2(SYS_MUNMAP, (i64)page, 4096);

    // 3. arch_prctl(ARCH_SET_FS / ARCH_GET_FS) + FS segment read
    u64 tls_slot[4] = { 0, 0xCAFEBABE12345678UL, 0, 0 };
    sys2(SYS_ARCH_PRCTL, ARCH_SET_FS, (i64)tls_slot);
    u64 got_fs = 0;
    sys2(SYS_ARCH_PRCTL, ARCH_GET_FS, (i64)&got_fs);
    u64 fs_read = 0;
    __asm__ volatile("movq %%fs:8, %0" : "=r"(fs_read));
    write_str("FS TLS[1]: ");
    write_hex64(fs_read);
    write_str(got_fs == (u64)tls_slot ? " (OK)\n" : " (FAIL)\n");

    // 4. writev scatter-gather
    const char *p1 = "writev: ";
    const char *p2 = "scatter-gather ";
    const char *p3 = "works!\n";
    struct iovec iov[3] = {
        { p1, str_len(p1) },
        { p2, str_len(p2) },
        { p3, str_len(p3) },
    };
    sys3(SYS_WRITEV, 1, (i64)iov, 3);

    // 5. pipe roundtrip
    int pfds[2] = { -1, -1 };
    if (sys1(SYS_PIPE, (i64)pfds) == 0) {
        const char *pm = "pipe-ok";
        sys3(SYS_WRITE, pfds[1], (i64)pm, 7);
        char pbuf[16];
        i64 pn = sys3(SYS_READ, pfds[0], (i64)pbuf, 15);
        if (pn < 0) { pn = 0; }
        pbuf[pn] = 0;
        sys1(SYS_CLOSE, pfds[0]);
        sys1(SYS_CLOSE, pfds[1]);
        write_str("pipe: ");
        write_str(pbuf);
        write_str("\n");
    }

    // 6. sysinfo
    struct linux_sysinfo si;
    if (sys1(SYS_SYSINFO, (i64)&si) == 0) {
        write_str("sysinfo RAM MiB: ");
        write_u64(si.totalram / (1024 * 1024));
        write_str("\n");
    }

    // 7. Scalar SSE2 double arithmetic
    double a = 12.5;
    double b = 3.0;
    double c = (a + b) * 2.0;
    write_str("SSE2 (12.5+3)*2 = ");
    write_u64((u64)(i64)c);
    write_str("\n");

    exit_process(0);
}
