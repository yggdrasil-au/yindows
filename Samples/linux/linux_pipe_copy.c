#include "linux_sys.h"

#define SYS_SENDFILE        40
#define SYS_MLOCK           149
#define SYS_MUNLOCK         150
#define SYS_FUTEX           202
#define SYS_FADVISE64       221
#define SYS_EVENTFD2        290
#define SYS_SYNCFS          306
#define SYS_RENAMEAT2       316
#define SYS_COPY_FILE_RANGE 326
#define SYS_OPENAT2         437
#define SYS_FACCESSAT2      439

struct open_how {
    u64 flags;
    u64 mode;
    u64 resolve;
};

void _start(void) {
    write_str("=== Linux Wave F Syscalls ===\n");

    sys2(SYS_MKDIR, (i64)"/tmp", 0755);

    // Create source file with openat2
    struct open_how how_w = { O_RDWR | O_CREAT | O_TRUNC, 0644, 0 };
    i64 src_fd = sys4(SYS_OPENAT2, AT_FDCWD, (i64)"/tmp/src.txt", (i64)&how_w, sizeof(how_w));
    if (src_fd < 0) {
        write_str("ERROR: openat2 src failed\n");
        exit_process(2);
    }
    const char *msg = "copied-via-sendfile-and-cfr!";
    sys3(SYS_WRITE, src_fd, (i64)msg, (i64)str_len(msg));
    sys4(SYS_FADVISE64, src_fd, 0, 0, 0);

    // sendfile with explicit offset pointer
    i64 dst_fd = sys4(SYS_OPENAT, AT_FDCWD, (i64)"/tmp/dst1.txt", O_RDWR | O_CREAT | O_TRUNC, 0644);
    i64 off_in = 0;
    i64 sf_n = sys4(SYS_SENDFILE, dst_fd, src_fd, (i64)&off_in, 64);
    sys1(SYS_CLOSE, dst_fd);
    write_str("sendfile bytes=");
    write_u64((u64)sf_n);
    write_str(" new_off=");
    write_u64((u64)off_in);
    write_str("\n");

    // copy_file_range with explicit in/out offsets
    i64 dst2_fd = sys4(SYS_OPENAT, AT_FDCWD, (i64)"/tmp/dst2.txt", O_RDWR | O_CREAT | O_TRUNC, 0644);
    i64 cfr_in = 0, cfr_out = 0;
    i64 cfr_n = sys6(SYS_COPY_FILE_RANGE, src_fd, (i64)&cfr_in, dst2_fd, (i64)&cfr_out, 64, 0);
    sys1(SYS_CLOSE, src_fd);

    char rbuf[64];
    sys3(SYS_LSEEK, dst2_fd, 0, 0);
    i64 got = sys3(SYS_READ, dst2_fd, (i64)rbuf, 63);
    sys1(SYS_CLOSE, dst2_fd);
    if (got < 0) { got = 0; }
    rbuf[got] = 0;
    write_str("cfr bytes=");
    write_u64((u64)cfr_n);
    write_str(" text=");
    write_str(rbuf);
    write_str("\n");

    // renameat2 + faccessat2
    sys4(SYS_RENAMEAT2, AT_FDCWD, (i64)"/tmp/dst1.txt", AT_FDCWD, (i64)"/tmp/dst1_moved.txt");
    i64 acc = sys4(SYS_FACCESSAT2, AT_FDCWD, (i64)"/tmp/dst1_moved.txt", 0, 0);
    write_str("faccessat2 moved rc=");
    write_u64((u64)acc);
    write_str("\n");

    // eventfd2 + write + read
    i64 efd = sys2(SYS_EVENTFD2, 0, 0);
    if (efd >= 0) {
        u64 val = 7;
        sys3(SYS_WRITE, efd, (i64)&val, 8);
        u64 out = 0;
        sys3(SYS_READ, efd, (i64)&out, 8);
        sys1(SYS_CLOSE, efd);
        write_str("eventfd2 val=");
        write_u64(out);
        write_str("\n");
    }

    // mlock/munlock, syncfs, futex
    u64 dummy = 0;
    write_str("mlock=");
    write_u64((u64)sys2(SYS_MLOCK, (i64)&dummy, 8));
    write_str(" syncfs=");
    write_u64((u64)sys1(SYS_SYNCFS, 1));
    write_str(" futex=");
    write_u64((u64)sys4(SYS_FUTEX, (i64)&dummy, 1, 1, 0));
    write_str("\n");
    sys2(SYS_MUNLOCK, (i64)&dummy, 8);

    exit_process(0);
}
