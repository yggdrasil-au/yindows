#include "linux_sys.h"

struct utsname {
    char sysname[65];
    char nodename[65];
    char release[65];
    char version[65];
    char machine[65];
    char domainname[65];
};

struct timespec {
    i64 tv_sec;
    i64 tv_nsec;
};

static int count_primes(int limit) {
    int count = 0;
    for (int n = 2; n <= limit; n++) {
        int is_prime = 1;
        for (int d = 2; d * d <= n; d++) {
            if (n % d == 0) {
                is_prime = 0;
                break;
            }
        }
        if (is_prime) {
            count++;
        }
    }
    return count;
}

void _start(void) {
    write_str("Hello from a REAL Linux x86-64 ELF64 binary!\n");
    write_str("Running inside YggdrasilOS Linux Sandbox!\n");

    struct utsname u;
    if (sys1(SYS_UNAME, (i64)&u) == 0) {
        write_str("uname: ");
        write_str(u.sysname);
        write_str(" ");
        write_str(u.nodename);
        write_str(" ");
        write_str(u.release);
        write_str(" ");
        write_str(u.machine);
        write_str("\n");
    }

    write_str("PID: ");
    write_u64((u64)sys0(SYS_GETPID));
    write_str("\n");

    struct timespec ts;
    ts.tv_sec = 0;
    ts.tv_nsec = 0;
    if (sys2(SYS_CLOCK_GETTIME, 0, (i64)&ts) == 0) {
        write_str("Clock epoch seconds: ");
        write_u64((u64)ts.tv_sec);
        write_str("\n");
    }

    u32 rnd = 0;
    sys3(SYS_GETRANDOM, (i64)&rnd, 4, 0);
    write_str("getrandom(u32): ");
    write_u64((u64)rnd);
    write_str("\n");

    write_str("Primes <= 100: ");
    write_u64((u64)count_primes(100));
    write_str("\n");

    exit_process(0);
}
