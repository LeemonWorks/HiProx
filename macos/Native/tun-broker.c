#include <CoreFoundation/CoreFoundation.h>
#include <Security/Security.h>
#include <launch.h>
#include <mach/message.h>
#include <sys/socket.h>
#include <sys/un.h>
#include <errno.h>
#include <signal.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <unistd.h>

#define BROKER_SOCKET "/var/run/com.leemonworks.hiprox.tun.sock"
#define HEX "0123456789abcdef"

// A rebuild needs a new approval even if the native source did not change.
static const char build_id[] __attribute__((used)) = HIPROX_TUN_BUILD_ID;

enum { install_required = 17, approval_required = 18, proxy_canceled = 19 };

int hiprox_proxy_change(int port);
int hiprox_proxy_validate(void);

int hiprox_tun_once(int argc, char **argv);
int hiprox_tun_connect(char *path, char *pid, char *mtu, int isolated,
                       int (*validate)(int, void *), void *context);

struct approved_core {
    uid_t user;
    SecRequirementRef requirement;
};

static int peer_matches(int socket, uid_t user, SecRequirementRef requirement) {
    uid_t actual;
    gid_t group;
    audit_token_t token;
    socklen_t length = sizeof(token);
    if (getpeereid(socket, &actual, &group) != 0 || actual != user ||
        getsockopt(socket, SOL_LOCAL, LOCAL_PEERTOKEN, &token, &length) != 0 || length != sizeof(token))
        return 0;

    CFDataRef audit = CFDataCreate(NULL, (const UInt8 *)&token, sizeof(token));
    if (audit == NULL) return 0;
    const void *keys[] = {kSecGuestAttributeAudit};
    const void *values[] = {audit};
    CFDictionaryRef attrs = CFDictionaryCreate(NULL, keys, values, 1,
        &kCFTypeDictionaryKeyCallBacks, &kCFTypeDictionaryValueCallBacks);
    SecCodeRef code = NULL;
    int valid = attrs != NULL &&
        SecCodeCopyGuestWithAttributes(NULL, attrs, kSecCSDefaultFlags, &code) == errSecSuccess &&
        SecCodeCheckValidity(code, kSecCSDefaultFlags, requirement) == errSecSuccess;
    if (code != NULL) CFRelease(code);
    if (attrs != NULL) CFRelease(attrs);
    CFRelease(audit);
    return valid;
}

static int verify_core(int socket, void *context) {
    const struct approved_core *core = context;
    return peer_matches(socket, core->user, core->requirement);
}

static SecRequirementRef requirement_from_hash(const char *hash) {
    if (strlen(hash) != 40 || strspn(hash, HEX) != 40) return NULL;
    char expression[60];
    snprintf(expression, sizeof(expression), "cdhash H\"%s\"", hash);
    CFStringRef text = CFStringCreateWithCString(NULL, expression, kCFStringEncodingASCII);
    SecRequirementRef requirement = NULL;
    if (text != NULL) {
        SecRequirementCreateWithString(text, kSecCSDefaultFlags, &requirement);
        CFRelease(text);
    }
    return requirement;
}

static SecRequirementRef own_hash_requirement(void) {
    SecCodeRef own = NULL;
    CFDictionaryRef info = NULL;
    SecRequirementRef requirement = NULL;
    if (SecCodeCopySelf(kSecCSDefaultFlags, &own) == errSecSuccess &&
        SecCodeCopySigningInformation(own, kSecCSSigningInformation, &info) == errSecSuccess) {
        CFDataRef unique = CFDictionaryGetValue(info, kSecCodeInfoUnique);
        if (unique != NULL && CFGetTypeID(unique) == CFDataGetTypeID() && CFDataGetLength(unique) == 20) {
            char hex[41];
            for (size_t i = 0; i < 20; i++) {
                unsigned char value = CFDataGetBytePtr(unique)[i];
                hex[2 * i] = HEX[value >> 4];
                hex[2 * i + 1] = HEX[value & 15];
            }
            hex[40] = '\0';
            requirement = requirement_from_hash(hex);
        }
    }
    if (info != NULL) CFRelease(info);
    if (own != NULL) CFRelease(own);
    return requirement;
}

static int valid_endpoint(const char *path) {
    const char prefix[] = "/private/tmp/hiprox-";
    const size_t start = sizeof(prefix) - 1;
    return strncmp(path, prefix, start) == 0 && strspn(path + start, HEX) == 32 &&
        strcmp(path + start + 32, "/tun") == 0;
}

static int proxy_port(const char *text) {
    if (strlen(text) < 4 || strlen(text) > 5 || strspn(text, "0123456789") != strlen(text)) return -1;
    int port = atoi(text);
    return port >= 1024 && port <= 65535 ? port : -1;
}

static int serve(const char *uid_text, const char *core_hash) {
    char *end;
    unsigned long uid = strtoul(uid_text, &end, 10);
    if (geteuid() != 0 || *end != '\0' || uid == 0 || (uid_t)uid != uid) return 1;
    SecRequirementRef client = own_hash_requirement();
    struct approved_core core = {(uid_t)uid, requirement_from_hash(core_hash)};
    if (client == NULL || core.requirement == NULL) return 1;

    int *listeners = NULL;
    size_t count = 0;
    if (launch_activate_socket("TUN", &listeners, &count) != 0 || count != 1) return 1;
    // A separate process handles each request. launchd retains the listening socket.
    alarm(45);
    int connection = accept(listeners[0], NULL, NULL);
    if (connection < 0) return 1;
    if (!peer_matches(connection, core.user, client)) {
        (void)write(connection, "V", 1);
        return 0;
    }
    if (write(connection, "Y", 1) != 1) return 0;
    char message[144];
    size_t used = 0;
    while (used + 1 < sizeof(message) && read(connection, message + used, 1) == 1) {
        if (message[used] == '\0') return 0;
        if (message[used++] == '\n') break;
    }
    int result = 1;
    if (used != 0 && message[used - 1] == '\n') {
        message[used - 1] = '\0';
        if (strcmp(message, "proxy-restore") == 0) {
            result = hiprox_proxy_change(0);
        } else if (strncmp(message, "proxy-set ", 10) == 0) {
            int port = proxy_port(message + 10);
            if (port != -1) result = hiprox_proxy_change(port);
        } else {
            char path[104], pid[12], mtu[5], trailing;
            if (sscanf(message, "%103s %11s %4s %c", path, pid, mtu, &trailing) == 3 && valid_endpoint(path))
                result = hiprox_tun_connect(path, pid, mtu, 0, verify_core, &core);
        }
    }
    (void)write(connection, result == 0 ? "Y" : "F", 1);
    CFRelease(client);
    CFRelease(core.requirement);
    return 0;
}

static int connect_to_broker(void) {
    struct sockaddr_un addr = {.sun_family = AF_UNIX, .sun_len = sizeof(addr)};
    strlcpy(addr.sun_path, BROKER_SOCKET, sizeof(addr.sun_path));
    int connection = socket(AF_UNIX, SOCK_STREAM, 0);
    if (connection < 0) return -1;
    if (connect(connection, (struct sockaddr *)&addr, sizeof(addr)) < 0) {
        int error = errno;
        close(connection);
        return error == ENOENT ? -install_required : -1;
    }
    uid_t owner;
    gid_t group;
    char reply;
    if (getpeereid(connection, &owner, &group) != 0 || owner != 0 || read(connection, &reply, 1) != 1) {
        close(connection);
        return -1;
    }
    if (reply != 'Y') {
        close(connection);
        return reply == 'V' ? -approval_required : -1;
    }
    return connection;
}

static int request(char *path, char *pid, char *mtu) {
    if (!valid_endpoint(path) || strspn(pid, "0123456789") != strlen(pid) ||
        strspn(mtu, "0123456789") != strlen(mtu)) return 1;
    // Even an approved native client can be started by other processes in the user session.
    // Require a native confirmation in that client before requesting a route change.
    CFOptionFlags response = kCFUserNotificationCancelResponse;
    SInt32 status = CFUserNotificationDisplayAlert(45, kCFUserNotificationCautionAlertLevel,
        NULL, NULL, NULL, CFSTR("HiProx · 开启 TUN"),
        CFSTR("开启后，HiProx 将接管此 Mac 的 IPv4 和 IPv6 流量。"),
        CFSTR("取消"), CFSTR("开启 TUN"), NULL, &response);
    if (status != 0 || response != kCFUserNotificationAlternateResponse) {
        fputs("HIPROX_TUN_STAGE=confirmation\n", stderr);
        return 1;
    }
    alarm(38);
    int connection = connect_to_broker();
    if (connection < 0) {
        fputs("HIPROX_TUN_STAGE=broker\n", stderr);
        return 1;
    }
    char reply;
    if (dprintf(connection, "%s %s %s\n", path, pid, mtu) < 0 ||
        read(connection, &reply, 1) != 1 || reply != 'Y') {
        fputs("HIPROX_TUN_STAGE=broker\n", stderr);
        return 1;
    }
    puts("HIPROX_TUN_HELPER_EXIT=0");
    return 0;
}

static int request_proxy(int port) {
    alarm(10);
    int connection = connect_to_broker();
    if (connection < 0)
        return connection == -install_required || connection == -approval_required ? -connection : 1;
    if (port != 0) {
        // Do not hold the on-demand service connection open while awaiting user input.
        close(connection);
        alarm(0);
        // The pinned client can be launched by another process in the user's session.
        // Require ordinary confirmation before it can change the proxy destination.
        CFStringRef message = CFStringCreateWithFormat(NULL, NULL,
            CFSTR("将系统 HTTP 和 HTTPS 代理设为本机 HiProx 端口 127.0.0.1:%d。"), port);
        if (message == NULL) return 1;
        CFOptionFlags response = kCFUserNotificationCancelResponse;
        SInt32 status = CFUserNotificationDisplayAlert(30, kCFUserNotificationCautionAlertLevel,
            NULL, NULL, NULL, CFSTR("HiProx · 开启系统代理"), message,
            CFSTR("取消"), CFSTR("使用代理"), NULL, &response);
        CFRelease(message);
        if (status != 0 || response != kCFUserNotificationAlternateResponse) return proxy_canceled;
        alarm(18);
        connection = connect_to_broker();
        if (connection < 0 || dprintf(connection, "proxy-set %d\n", port) < 0) return 1;
    } else {
        alarm(30);
        if (dprintf(connection, "proxy-restore\n") < 0) return 1;
    }
    char reply;
    return read(connection, &reply, 1) == 1 && reply == 'Y' ? 0 : 1;
}

int main(int argc, char **argv) {
    signal(SIGPIPE, SIG_IGN);
    if (argc == 4 && strcmp(argv[1], "--broker-serve") == 0) return serve(argv[2], argv[3]);
    if (argc == 2 && strcmp(argv[1], "--broker-validate-build") == 0) {
        SecRequirementRef own = own_hash_requirement();
        SecCodeRef code = NULL;
        int valid = own != NULL && SecCodeCopySelf(kSecCSDefaultFlags, &code) == errSecSuccess &&
            SecCodeCheckValidity(code, kSecCSDefaultFlags, own) == errSecSuccess;
        if (code != NULL) CFRelease(code);
        if (own != NULL) CFRelease(own);
        return valid ? 0 : 1;
    }
    if (argc == 2 && strcmp(argv[1], "--broker-check") == 0) {
        alarm(5);
        int connection = connect_to_broker();
        if (connection >= 0) {
            close(connection);
            return 0;
        }
        return connection == -install_required || connection == -approval_required ? -connection : 1;
    }
    if (argc == 5 && strcmp(argv[1], "--broker-request") == 0) return request(argv[2], argv[3], argv[4]);
    if (argc == 2 && strcmp(argv[1], "--broker-proxy-validate") == 0) return hiprox_proxy_validate();
    if (argc == 3 && strcmp(argv[1], "--broker-proxy-set") == 0) {
        int port = proxy_port(argv[2]);
        return port == -1 ? 1 : request_proxy(port);
    }
    if (argc == 2 && strcmp(argv[1], "--broker-proxy-restore") == 0) return request_proxy(0);
    if (argc == 2 && strcmp(argv[1], "--proxy-recover-owned") == 0) return hiprox_proxy_change(0);
    return hiprox_tun_once(argc, argv);
}
