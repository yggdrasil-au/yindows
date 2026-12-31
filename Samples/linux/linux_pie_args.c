#include "linux_sys.h"

#define SYS_PREAD64           17
#define SYS_PWRITE64          18
#define SYS_DUP2              33
#define SYS_FLOCK             73
#define SYS_FTRUNCATE         77
#define SYS_LINK              86
#define SYS_UNLINK            87
#define SYS_PERSONALITY       135
#define SYS_SCHED_GETAFFINITY 204

__attribute__((used)) void app_main(u64 *sp) {
    u64 argc = sp[0];
    char **argv = (char **)(sp + 1);

    write_str("=== Linux Wave G (PIE + argv + sched + flock) ===\n");
    write_str("argc=");
    write_u64(argc);
    write_str("\n");
    for (u64 i = 0; i < argc && i < 8; i++) {
        write_str("argv[");
        write_u64(i);
        write_str("]=");
        write_str(argv[i]);
        write_str("\n");
    }

    // personality
    write_str("personality=");
    write_u64((u64)sys1(SYS_PERSONALITY, 0xFFFFFFFF));
    write_str("\n");

    // sched_getaffinity
    u64 mask = 0;
    i64 rc = sys3(SYS_SCHED_GETAFFINITY, 0, 8, (i64)&mask);
    write_str("sched_affinity rc=");
    write_u64((u64)rc);
    write_str(" mask=");
    write_u64(mask);
    write_str("\n");

    // pwrite64 / pread64 / flock / ftruncate / link / unlink
    sys2(SYS_MKDIR, (i64)"/tmp", 0755);
    i64 fd = sys4(SYS_OPENAT, AT_FDCWD, (i64)"/tmp/pie.txt", O_RDWR | O_CREAT | O_TRUNC, 0644);
    if (fd >= 0) {
        sys2(SYS_FLOCK, fd, 2); // LOCK_EX
        const char *m = "HELLO_PIE_PWRITE!";
        sys4(SYS_PWRITE64, fd, (i64)m, (i64)str_len(m), 0);
        sys2(SYS_FTRUNCATE, fd, 9);
        char buf[32];
        i64 n = sys4(SYS_PREAD64, fd, (i64)buf, 31, 0);
        if (n < 0) { n = 0; }
        buf[n] = 0;
        sys1(SYS_CLOSE, fd);
        write_str("pread_after_trunc=");
        write_str(buf);
        write_str("\n");

        sys2(SYS_LINK, (i64)"/tmp/pie.txt", (i64)"/tmp/pie_hardlink.txt");
        sys1(SYS_UNLINK, (i64)"/tmp/pie.txt");
        write_str("link+unlink=ok\n");
    }

    exit_process(0);
}

__attribute__((naked)) void _start(void) {
    __asm__ volatile(
        "movq %rsp, %rdi\n"
        "andq $-16, %rsp\n"
        "call app_main\n"
    );
}
