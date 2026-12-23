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
    if (fd < 0 || ioctl(fd, CTLIOCGINFO, &info) < 0) return 1;
    struct sockaddr_ctl address = {
        .sc_len = sizeof(address), .sc_family = AF_SYSTEM,
        .ss_sysaddr = AF_SYS_CONTROL, .sc_id = info.ctl_id, .sc_unit = 0
    };
    if (connect(fd, (struct sockaddr *)&address, sizeof(address)) < 0) return 1;
    char name[IFNAMSIZ] = {0};
    socklen_t length = sizeof(name);
    if (getsockopt(fd, SYSPROTO_CONTROL, UTUN_OPT_IFNAME, name, &length) < 0 ||
        strncmp(name, "utun", 4) != 0) return 1;
    if (!run((char *[]){"/sbin/ifconfig", name, "inet", "198.18.0.1", "198.18.0.2",
                        "netmask", "255.255.255.252", "mtu", mtu, "up", NULL}) ||
        !run((char *[]){"/sbin/ifconfig", name, "inet6", "fdfe:dcba:9876::1",
                        "prefixlen", "126", "alias", NULL})) return 1;

    char control[CMSG_SPACE(sizeof(int))] = {0};
    struct iovec data = {name, sizeof(name)};
    struct msghdr msg = {.msg_iov = &data, .msg_iovlen = 1,
                         .msg_control = control, .msg_controllen = sizeof(control)};
    struct cmsghdr *header = CMSG_FIRSTHDR(&msg);
    header->cmsg_level = SOL_SOCKET;
    header->cmsg_type = SCM_RIGHTS;
    header->cmsg_len = CMSG_LEN(sizeof(int));
    memcpy(CMSG_DATA(header), &fd, sizeof(fd));
    if (sendmsg(peer, &msg, 0) != sizeof(name)) return 1;
    // Wait until the unprivileged Core confirms its listener is ready.
    char ack;
    if (read(peer, &ack, 1) != 1 || ack != 'R') return 1;
    char *routes[] = {"0.0.0.0/1", "128.0.0.0/1", "::/1", "8000::/1"};
    for (int i = 0; !isolated && i < 4; i++) {
        if (!run((char *[]){"/sbin/route", "-n", "add", "-net",
                            i < 2 ? "-inet" : "-inet6", routes[i], "-interface", name, NULL}))
            return 1;
    }
    // Routes are scoped to this transient interface and disappear on last close.
    return write(peer, "A", 1) == 1 ? 0 : 1;
}

int main(int argc, char **argv) {
    int isolated = argc == 5 && strcmp(argv[4], "--isolated") == 0;
    if ((!isolated && argc != 4) || geteuid() != 0 || strncmp(argv[1], "/private/tmp/hiprox-", 20) != 0)
        return 2;
    char *end;
    long mtu = strtol(argv[3], &end, 10);
    if (*end || mtu < 1280 || mtu > 9000 || strspn(argv[3], "0123456789") != strlen(argv[3])) return 2;
    alarm(30);
    struct sockaddr_un addr = {.sun_family = AF_UNIX, .sun_len = sizeof(addr)};
    if (strlcpy(addr.sun_path, argv[1], sizeof(addr.sun_path)) >= sizeof(addr.sun_path)) return 2;
    int peer = socket(AF_UNIX, SOCK_STREAM, 0);
    if (peer < 0 || connect(peer, (struct sockaddr *)&addr, sizeof(addr)) < 0) return 1;
    pid_t pid;
    socklen_t len = sizeof(pid);
    if (getsockopt(peer, SOL_LOCAL, LOCAL_PEERPID, &pid, &len) < 0 ||
        pid <= 1 || pid != atoi(argv[2])) return 1;
    return provision(peer, isolated, argv[3]);
}
