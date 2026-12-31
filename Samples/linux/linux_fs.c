#include "linux_sys.h"

struct linux_dirent64 {
    u64 d_ino;
    i64 d_off;
    u16 d_reclen;
    u8  d_type;
    char d_name[];
};

static void read_and_print_virtual(const char *label, const char *path) {
    i64 fd = sys4(SYS_OPENAT, AT_FDCWD, (i64)path, O_RDONLY, 0);
    if (fd < 0) {
        write_str(label);
        write_str(": <failed>\n");
        return;
    }
    char buf[160];
    i64 n = sys3(SYS_READ, fd, (i64)buf, 159);
    sys1(SYS_CLOSE, fd);
    if (n < 0) { n = 0; }
    buf[n] = 0;
    write_str(label);
    write_str(": ");
    write_str(buf);
    if (n == 0 || buf[n - 1] != '\n') {
        write_str("\n");
    }
}

void _start(void) {
    write_str("=== Linux ELF64 Sandbox rootfs I/O ===\n");

    char cwd[128];
    if (sys2(SYS_GETCWD, (i64)cwd, 128) > 0) {
        write_str("getcwd: ");
        write_str(cwd);
        write_str("\n");
    }

    read_and_print_virtual("/etc/hostname", "/etc/hostname");
    read_and_print_virtual("/proc/cpuinfo", "/proc/cpuinfo");

    sys2(SYS_MKDIR, (i64)"/tmp", 0755);
    i64 fd = sys4(SYS_OPENAT, AT_FDCWD, (i64)"/tmp/hello.txt", O_RDWR | O_CREAT | O_TRUNC, 0644);
    if (fd < 0) {
        write_str("ERROR: openat /tmp/hello.txt failed\n");
        exit_process(2);
    }

    const char *msg = "Sandboxed Linux ELF64 file I/O works!\n";
    sys3(SYS_WRITE, fd, (i64)msg, (i64)str_len(msg));

    u8 statbuf[144];
    if (sys2(SYS_FSTAT, fd, (i64)statbuf) == 0) {
        u64 sz = *(u64 *)(statbuf + 0x30);
        write_str("fstat size: ");
        write_u64(sz);
        write_str("\n");
    }

    sys3(SYS_LSEEK, fd, 0, 0);
    char rbuf[128];
    i64 got = sys3(SYS_READ, fd, (i64)rbuf, 127);
    sys1(SYS_CLOSE, fd);
    if (got < 0) { got = 0; }
    rbuf[got] = 0;
    write_str("Read back /tmp/hello.txt: ");
    write_str(rbuf);

    i64 dfd = sys4(SYS_OPENAT, AT_FDCWD, (i64)"/tmp", O_RDONLY | O_DIRECTORY, 0);
    if (dfd >= 0) {
        u8 dbuf[512];
        i64 dlen = sys3(SYS_GETDENTS64, dfd, (i64)dbuf, 512);
        sys1(SYS_CLOSE, dfd);
        i64 pos = 0;
        write_str("getdents64(/tmp): ");
        while (pos < dlen) {
            struct linux_dirent64 *ent = (struct linux_dirent64 *)(dbuf + pos);
            write_str(ent->d_name);
            write_str(" ");
            if (ent->d_reclen == 0) { break; }
            pos += ent->d_reclen;
        }
        write_str("\n");
    }

    // Attempt traversal escape — must remain clamped inside rootfs
    i64 esc = sys4(SYS_OPENAT, AT_FDCWD, (i64)"/../../../Windows/win_escape.txt", O_RDWR | O_CREAT | O_TRUNC, 0644);
    if (esc >= 0) {
        const char *m = "clamped\n";
        sys3(SYS_WRITE, esc, (i64)m, (i64)str_len(m));
        sys1(SYS_CLOSE, esc);
    }

    exit_process(0);
}
