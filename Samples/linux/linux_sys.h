#ifndef YGGDRASIL_LINUX_SYS_H
#define YGGDRASIL_LINUX_SYS_H

typedef unsigned char u8;
typedef unsigned short u16;
typedef unsigned int u32;
typedef unsigned long u64;
typedef long i64;
typedef unsigned long usize;

#define AT_FDCWD (-100)
#define O_RDONLY 0
#define O_WRONLY 1
#define O_RDWR   2
#define O_CREAT  0x40
#define O_TRUNC  0x200
#define O_DIRECTORY 0x10000

#define PROT_READ  1
#define PROT_WRITE 2
#define MAP_PRIVATE   0x02
#define MAP_ANONYMOUS 0x20

#define ARCH_SET_FS 0x1002
#define ARCH_GET_FS 0x1003

#define SYS_READ          0
#define SYS_WRITE         1
#define SYS_CLOSE         3
#define SYS_FSTAT         5
#define SYS_LSEEK         8
#define SYS_MMAP          9
#define SYS_MUNMAP        11
#define SYS_BRK           12
#define SYS_WRITEV        20
#define SYS_PIPE          22
#define SYS_GETPID        39
#define SYS_UNAME         63
#define SYS_GETCWD        79
#define SYS_MKDIR         83
#define SYS_SYSINFO       99
#define SYS_ARCH_PRCTL    158
#define SYS_GETDENTS64    217
#define SYS_CLOCK_GETTIME 228
#define SYS_EXIT_GROUP    231
#define SYS_OPENAT        257
#define SYS_GETRANDOM     318

static inline i64 sys0(i64 nr) {
    i64 ret;
    __asm__ volatile("syscall" : "=a"(ret) : "a"(nr) : "rcx", "r11", "memory");
    return ret;
}

static inline i64 sys1(i64 nr, i64 a1) {
    i64 ret;
    __asm__ volatile("syscall" : "=a"(ret) : "a"(nr), "D"(a1) : "rcx", "r11", "memory");
    return ret;
}

static inline i64 sys2(i64 nr, i64 a1, i64 a2) {
    i64 ret;
    __asm__ volatile("syscall" : "=a"(ret) : "a"(nr), "D"(a1), "S"(a2) : "rcx", "r11", "memory");
    return ret;
}

static inline i64 sys3(i64 nr, i64 a1, i64 a2, i64 a3) {
    i64 ret;
    __asm__ volatile("syscall" : "=a"(ret) : "a"(nr), "D"(a1), "S"(a2), "d"(a3) : "rcx", "r11", "memory");
    return ret;
}

static inline i64 sys4(i64 nr, i64 a1, i64 a2, i64 a3, i64 a4) {
    i64 ret;
    register i64 r10 __asm__("r10") = a4;
    __asm__ volatile("syscall" : "=a"(ret) : "a"(nr), "D"(a1), "S"(a2), "d"(a3), "r"(r10) : "rcx", "r11", "memory");
    return ret;
}

static inline i64 sys6(i64 nr, i64 a1, i64 a2, i64 a3, i64 a4, i64 a5, i64 a6) {
    i64 ret;
    register i64 r10 __asm__("r10") = a4;
    register i64 r8  __asm__("r8")  = a5;
    register i64 r9  __asm__("r9")  = a6;
    __asm__ volatile("syscall"
                     : "=a"(ret)
                     : "a"(nr), "D"(a1), "S"(a2), "d"(a3), "r"(r10), "r"(r8), "r"(r9)
                     : "rcx", "r11", "memory");
    return ret;
}

static inline usize str_len(const char *s) {
    usize n = 0;
    while (s[n] != 0) { n++; }
    return n;
}

static inline void write_str(const char *s) {
    sys3(SYS_WRITE, 1, (i64)s, (i64)str_len(s));
}

static inline void write_u64(u64 v) {
    char buf[24];
    int pos = 24;
    if (v == 0) {
        buf[--pos] = '0';
    } else {
        while (v > 0) {
            buf[--pos] = (char)('0' + (v % 10));
            v /= 10;
        }
    }
    sys3(SYS_WRITE, 1, (i64)&buf[pos], 24 - pos);
}

static inline void write_hex64(u64 v) {
    static const char hex[] = "0123456789ABCDEF";
    char buf[18];
    buf[0] = '0';
    buf[1] = 'x';
    for (int i = 0; i < 16; i++) {
        buf[2 + i] = hex[(v >> ((15 - i) * 4)) & 0xF];
    }
    sys3(SYS_WRITE, 1, (i64)buf, 18);
}

static inline void exit_process(int code) {
    sys1(SYS_EXIT_GROUP, code);
    for (;;) { }
}

#endif
