// The privileged side creates a single utun. It never reads a subscription,
// executes a client command or accepts a client-selected route or device name.
#include <sys/socket.h>
#include <sys/kern_control.h>
#include <sys/sys_domain.h>
#include <sys/ioctl.h>
#include <sys/un.h>
#include <sys/wait.h>
#include <net/if.h>
#include <sys/uio.h>
#if __has_include(<net/if_utun.h>)
#include <net/if_utun.h>
#else
#define UTUN_CONTROL_NAME "com.apple.net.utun_control"
#define UTUN_OPT_IFNAME 2
#endif
#include <unistd.h>
#include <errno.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <signal.h>
#include <limits.h>

static int fail(const char *stage) {
    fprintf(stderr, "HIPROX_TUN_STAGE=%s\nHIPROX_TUN_HELPER_EXIT=1\n", stage);
    return 1;
}

static int run(char *const args[]) {
    pid_t child = fork();
    if (child == 0) {
        char *const env[] = {"PATH=/usr/bin:/bin:/usr/sbin:/sbin", NULL};
        execve(args[0], args, env);
        _exit(127);
    }
    int status;
    return child > 0 && waitpid(child, &status, 0) == child &&
           WIFEXITED(status) && WEXITSTATUS(status) == 0;
}

static int provision(int peer, int isolated, char *mtu) {
    int fd = socket(PF_SYSTEM, SOCK_DGRAM, SYSPROTO_CONTROL);
    struct ctl_info info = {0};
    strlcpy(info.ctl_name, UTUN_CONTROL_NAME, sizeof(info.ctl_name));
    if (fd < 0 || ioctl(fd, CTLIOCGINFO, &info) < 0) return fail("utun");
    struct sockaddr_ctl address = {
        .sc_len = sizeof(address), .sc_family = AF_SYSTEM,
        .ss_sysaddr = AF_SYS_CONTROL, .sc_id = info.ctl_id, .sc_unit = 0
    };
    if (connect(fd, (struct sockaddr *)&address, sizeof(address)) < 0) return fail("utun");
    char name[IFNAMSIZ] = {0};
    socklen_t length = sizeof(name);
    if (getsockopt(fd, SYSPROTO_CONTROL, UTUN_OPT_IFNAME, name, &length) < 0 ||
        strncmp(name, "utun", 4) != 0) return fail("utun");
    if (!run((char *[]){"/sbin/ifconfig", name, "inet", "198.18.0.1", "198.18.0.2",
                        "netmask", "255.255.255.252", "mtu", mtu, "up", NULL})) return fail("ipv4-address");
    if (!run((char *[]){"/sbin/ifconfig", name, "inet6", "fdfe:dcba:9876::1",
                        "prefixlen", "126", "alias", NULL})) return fail("ipv6-address");

    char control[CMSG_SPACE(sizeof(int))] = {0};
    struct iovec data = {name, sizeof(name)};
    struct msghdr msg = {.msg_iov = &data, .msg_iovlen = 1,
                         .msg_control = control, .msg_controllen = sizeof(control)};
    struct cmsghdr *header = CMSG_FIRSTHDR(&msg);
    header->cmsg_level = SOL_SOCKET;
    header->cmsg_type = SCM_RIGHTS;
    header->cmsg_len = CMSG_LEN(sizeof(int));
    memcpy(CMSG_DATA(header), &fd, sizeof(fd));
    if (sendmsg(peer, &msg, 0) != sizeof(name)) return fail("handoff");
    // Wait until the unprivileged Core confirms its listener is ready.
    char ack;
    if (read(peer, &ack, 1) != 1 || ack != 'R') return fail("handoff");
    // With IP_BOUND_IF, Darwin can fall back to looking up 0.0.0.0.
    // Leave that key to the physical default route. Only reserved 0/8 is omitted.
    char *const ipv4Routes[] = {
        "1.0.0.0/8", "2.0.0.0/7", "4.0.0.0/6", "8.0.0.0/5",
        "16.0.0.0/4", "32.0.0.0/3", "64.0.0.0/2", "128.0.0.0/1"
    };
    char *const ipv6Routes[] = {"::/1", "8000::/1"};
    for (size_t i = 0; !isolated && i < sizeof(ipv4Routes) / sizeof(*ipv4Routes); i++) {
        if (!run((char *[]){"/sbin/route", "-n", "add", "-net",
                            "-inet", ipv4Routes[i], "-interface", name, NULL}))
            return fail("ipv4-route");
    }
    for (size_t i = 0; !isolated && i < sizeof(ipv6Routes) / sizeof(*ipv6Routes); i++) {
        if (!run((char *[]){"/sbin/route", "-n", "add", "-net",
                            "-inet6", ipv6Routes[i], "-interface", name, NULL}))
            return fail("ipv6-route");
    }
    // Routes are scoped to this transient interface and disappear on last close.
    if (write(peer, "A", 1) != 1) return fail("handoff");
    printf("HIPROX_TUN_HELPER R=received A=sent utun=%s isolated=%d\nHIPROX_TUN_HELPER_EXIT=0\n",
           name, isolated);
    return 0;
}

int hiprox_tun_connect(char *path, char *pid_text, char *mtu, int isolated, int (*validate)(int, void *), void *context) {
    if (geteuid() != 0 || strncmp(path, "/private/tmp/hiprox-", 20) != 0) return fail("arguments");
    char *end;
    long mtu_value = strtol(mtu, &end, 10);
    if (*end || mtu_value < 1280 || mtu_value > 9000 || strspn(mtu, "0123456789") != strlen(mtu))
        return fail("arguments");
    long expected_pid = strtol(pid_text, &end, 10);
    if (*end || expected_pid <= 1 || expected_pid > INT_MAX ||
        strspn(pid_text, "0123456789") != strlen(pid_text)) return fail("arguments");
    alarm(30);
    struct sockaddr_un addr = {.sun_family = AF_UNIX, .sun_len = sizeof(addr)};
    if (strlcpy(addr.sun_path, path, sizeof(addr.sun_path)) >= sizeof(addr.sun_path)) return fail("arguments");
    int peer = socket(AF_UNIX, SOCK_STREAM, 0);
    if (peer < 0 || connect(peer, (struct sockaddr *)&addr, sizeof(addr)) < 0) return fail("peer");
    pid_t pid;
    socklen_t len = sizeof(pid);
    if (getsockopt(peer, SOL_LOCAL, LOCAL_PEERPID, &pid, &len) < 0 || pid != expected_pid ||
        (validate != NULL && !validate(peer, context))) return fail("peer");
    return provision(peer, isolated, mtu);
}

int hiprox_tun_once(int argc, char **argv) {
    int isolated = argc == 5 && strcmp(argv[4], "--isolated") == 0;
    if (!isolated && argc != 4) return fail("arguments");
    return hiprox_tun_connect(argv[1], argv[2], argv[3], isolated, NULL, NULL);
}

#ifndef HIPROX_TUN_BROKER
int main(int argc, char **argv) { return hiprox_tun_once(argc, argv); }
#endif
