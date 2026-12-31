#include "linux_sys.h"

#define SYS_GETRUSAGE     98
#define SYS_STATFS        137
#define SYS_PRCTL         157
#define SYS_GETCPU        309
#define SYS_MEMFD_CREATE  319
#define SYS_CLOSE_RANGE   436

#define PR_SET_NAME 15
#define PR_GET_NAME 16

static void cat_virtual(const char *label, const char *path) {
    i64 fd = sys4(SYS_OPENAT, AT_FDCWD, (i64)path, O_RDONLY, 0);
    if (fd < 0) {
        write_str(label);
        write_str(": <err>\n");
        return;
    }
    char buf[200];
    i64 n = sys3(SYS_READ, fd, (i64)buf, 199);
    sys1(SYS_CLOSE, fd);
    if (n < 0) { n = 0; }
    buf[n] = 0;
    write_str(label);
    write_str(":\n");
    write_str(buf);
}

void _start(void) {
    write_str("=== Linux Wave E Syscalls ===\n");

    // prctl PR_SET_NAME / PR_GET_NAME
    sys2(SYS_PRCTL, PR_SET_NAME, (i64)"ygg-ext-test");
    char name[32];
    sys2(SYS_PRCTL, PR_GET_NAME, (i64)name);
    write_str("prctl name: ");
    write_str(name);
    write_str("\n");

    // statfs
    u64 sfs[16];
    for (int i = 0; i < 16; i++) { sfs[i] = 0; }
    if (sys2(SYS_STATFS, (i64)"/", (i64)sfs) == 0) {
        write_str("statfs bsize=");
        write_u64(sfs[1]);
        write_str(" blocks=");
        write_u64(sfs[2]);
        write_str("\n");
    }

    // getcpu
    u32 cpu = 99, node = 99;
    sys3(SYS_GETCPU, (i64)&cpu, (i64)&node, 0);
    write_str("getcpu: cpu=");
    write_u64(cpu);
    write_str(" node=");
    write_u64(node);
    write_str("\n");

    // getrusage
    u8 ru[144];
    write_str("getrusage rc=");
    write_u64((u64)sys2(SYS_GETRUSAGE, 0, (i64)ru));
    write_str("\n");

    // memfd_create + write + read
    i64 mfd = sys2(SYS_MEMFD_CREATE, (i64)"scratch", 0);
    if (mfd >= 0) {
        const char *payload = "memfd-data-ok";
        sys3(SYS_WRITE, mfd, (i64)payload, (i64)str_len(payload));
        char buf[32];
        i64 n = sys3(SYS_READ, mfd, (i64)buf, 31);
        if (n < 0) { n = 0; }
        buf[n] = 0;
        write_str("memfd: ");
        write_str(buf);
        write_str("\n");
        sys3(SYS_CLOSE_RANGE, (i64)mfd, (i64)mfd, 0);
    } else {
        write_str("ERROR: memfd_create failed\n");
        exit_process(2);
    }

    cat_virtual("/etc/os-release", "/etc/os-release");
    cat_virtual("/proc/version", "/proc/version");
    cat_virtual("/proc/meminfo", "/proc/meminfo");

    exit_process(0);
}
