#import <Foundation/Foundation.h>
#import <SystemConfiguration/SystemConfiguration.h>
#include <errno.h>
#include <limits.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>

#ifndef HIPROX_PROXY_LEASE
#define HIPROX_PROXY_LEASE "/Library/PrivilegedHelperTools/com.leemonworks.hiprox.tun.proxy.plist"
#endif

static NSArray<NSArray<NSString *> *> *proxy_groups(void) {
    return @[@[@"HTTPEnable", @"HTTPProxy", @"HTTPPort"], @[@"HTTPSEnable", @"HTTPSProxy", @"HTTPSPort"]];
}

static NSDictionary *proxy_fields(NSDictionary *configuration) {
    NSMutableDictionary *fields = [NSMutableDictionary dictionary];
    for (NSArray *group in proxy_groups()) {
        for (NSString *key in group) {
            if (configuration[key] != nil) fields[key] = configuration[key];
        }
    }
    return fields;
}

static BOOL group_matches(NSDictionary *current, NSDictionary *expected, NSArray *group) {
    if (expected == nil) return NO;
    for (NSString *key in group) {
        id left = current[key], right = expected[key];
        if (left != right && ![left isEqual:right]) return NO;
    }
    return YES;
}

static void set_group(NSMutableDictionary *configuration, NSDictionary *fields, NSArray *group) {
    for (NSString *key in group) {
        if (fields[key] != nil) configuration[key] = fields[key];
        else [configuration removeObjectForKey:key];
    }
}

static void restore_owned_groups(NSMutableDictionary *configuration, NSDictionary *entry) {
    for (NSArray *group in proxy_groups()) {
        if (group_matches(configuration, entry[@"applied"], group) ||
            group_matches(configuration, entry[@"pendingPrevious"], group))
            set_group(configuration, entry[@"before"], group);
    }
}

static NSDictionary *load_lease(NSString *path) {
    struct stat directory, file;
    if (lstat(path.stringByDeletingLastPathComponent.fileSystemRepresentation, &directory) != 0 ||
        !S_ISDIR(directory.st_mode) || directory.st_uid != 0 || (directory.st_mode & 022) != 0) return nil;
    if (lstat(path.fileSystemRepresentation, &file) != 0) return errno == ENOENT ? @{} : nil;
    if (!S_ISREG(file.st_mode) || file.st_uid != 0 || (file.st_mode & 077) != 0 ||
        file.st_size < 0 || file.st_size > 512 * 1024) return nil;
    NSData *data = [NSData dataWithContentsOfFile:path options:0 error:NULL];
    if (data == nil) return nil;
    id value = [NSPropertyListSerialization propertyListWithData:data options:0 format:NULL error:NULL];
    if (![value isKindOfClass:[NSDictionary class]]) return nil;
    for (id key in value) {
        id entry = value[key];
        if (![key isKindOfClass:[NSString class]] || ![entry isKindOfClass:[NSDictionary class]] ||
            ![entry[@"before"] isKindOfClass:[NSDictionary class]] ||
            ![entry[@"applied"] isKindOfClass:[NSDictionary class]] ||
            (entry[@"pendingPrevious"] != nil && ![entry[@"pendingPrevious"] isKindOfClass:[NSDictionary class]]))
            return nil;
    }
    return value;
}

static BOOL save_lease(NSString *path, NSDictionary *entries) {
    if (entries.count == 0) return unlink(path.fileSystemRepresentation) == 0 || errno == ENOENT;
    __attribute__((objc_precise_lifetime)) NSData *data = [NSPropertyListSerialization dataWithPropertyList:entries
        format:NSPropertyListBinaryFormat_v1_0 options:0 error:NULL];
    if (data == nil || data.length > 512 * 1024) return NO;
    char temp[PATH_MAX];
    NSString *templatePath = [path stringByAppendingString:@".XXXXXXXX"];
    if (strlcpy(temp, templatePath.fileSystemRepresentation, sizeof(temp)) >= sizeof(temp)) return NO;
    int fd = mkstemp(temp);
    if (fd < 0) return NO;
    const char *bytes = data.bytes;
    size_t remaining = data.length;
    while (remaining != 0) {
        ssize_t written = write(fd, bytes, remaining);
        if (written < 0 && errno == EINTR) continue;
        if (written <= 0) break;
        bytes += written;
        remaining -= (size_t)written;
    }
    BOOL saved = remaining == 0 && fsync(fd) == 0;
    if (close(fd) != 0) saved = NO;
    if (saved) saved = rename(temp, path.fileSystemRepresentation) == 0;
    if (!saved) (void)unlink(temp);
    return saved;
}

static BOOL replace_proxies(NSArray<NSDictionary *> *changes, NSString *which) {
    for (NSDictionary *change in changes) {
        SCNetworkProtocolRef protocol = (__bridge SCNetworkProtocolRef)change[@"protocol"];
        if (!SCNetworkProtocolSetConfiguration(protocol, (__bridge CFDictionaryRef)change[which])) return NO;
    }
    return YES;
}

static BOOL transact(SCPreferencesRef prefs, NSString *path, NSInteger port) {
    NSDictionary *old = load_lease(path);
    if (old == nil) return NO;
    if (port == 0 && old.count == 0) return YES;

    NSArray *services;
    if (port != 0) {
        SCNetworkSetRef current = SCNetworkSetCopyCurrent(prefs);
        if (current == NULL) return NO;
        services = CFBridgingRelease(SCNetworkSetCopyServices(current));
        CFRelease(current);
    } else {
        services = CFBridgingRelease(SCNetworkServiceCopyAll(prefs));
    }
    if (services == nil) return NO;

    NSDictionary *desired = @{@"HTTPEnable": @1, @"HTTPProxy": @"127.0.0.1", @"HTTPPort": @(port),
        @"HTTPSEnable": @1, @"HTTPSProxy": @"127.0.0.1", @"HTTPSPort": @(port)};
    NSMutableDictionary *pending = [old mutableCopy], *final = [old mutableCopy];
    NSMutableArray *changes = [NSMutableArray array];
    BOOL found = NO;
    for (id object in services) {
        SCNetworkServiceRef service = (__bridge SCNetworkServiceRef)object;
        NSString *identifier = (__bridge NSString *)SCNetworkServiceGetServiceID(service);
        if (identifier == nil) continue;
        NSDictionary *entry = old[identifier];
        if (port != 0 ? !SCNetworkServiceGetEnabled(service) : entry == nil) continue;
        SCNetworkProtocolRef protocol = SCNetworkServiceCopyProtocol(service, kSCNetworkProtocolTypeProxies);
        if (protocol == NULL) continue;
        id protocolOwner = CFBridgingRelease(protocol);
        NSDictionary *current = [(__bridge NSDictionary *)SCNetworkProtocolGetConfiguration(protocol) copy] ?: @{};
        NSDictionary *fields = proxy_fields(current);
        NSMutableDictionary *next = [current mutableCopy];
        if (port != 0) {
            found = YES;
            for (NSString *automatic in @[@"ProxyAutoConfigEnable", @"ProxyAutoDiscoveryEnable"]) {
                id setting = current[automatic];
                if (setting != nil && (![setting isKindOfClass:NSNumber.class] || [setting intValue] != 0)) return NO;
            }
            if (entry != nil && ![fields isEqual:entry[@"applied"]] &&
                ![fields isEqual:entry[@"pendingPrevious"]]) return NO;
            if ([fields isEqual:desired]) continue;
            NSMutableDictionary *record = [@{@"before": entry[@"before"] ?: fields,
                                               @"applied": desired} mutableCopy];
            final[identifier] = [record copy];
            if (entry != nil) record[@"pendingPrevious"] = fields;
            pending[identifier] = record;
            [next addEntriesFromDictionary:desired];
        } else {
            restore_owned_groups(next, entry);
        }
        if (![next isEqual:current])
            [changes addObject:@{@"protocol": protocolOwner, @"before": current, @"after": next}];
    }
    if (port != 0 && !found) return NO;
    if (port != 0 && changes.count == 0) return YES;
    if (!replace_proxies(changes, @"after")) return NO;
    if (port != 0 && !save_lease(path, pending)) return NO;
    if (changes.count != 0 && !SCPreferencesCommitChanges(prefs)) {
        if (port != 0) (void)save_lease(path, old);
        return NO;
    }
    // A previous restore may have committed but failed to apply. Retry apply even with no writes.
    if (!SCPreferencesApplyChanges(prefs)) {
        if (port != 0 && replace_proxies(changes, @"before") &&
            SCPreferencesCommitChanges(prefs) && SCPreferencesApplyChanges(prefs))
            (void)save_lease(path, old);
        return NO;
    }
    if (port == 0) return save_lease(path, @{});
    // The pending journal can already recover either observed value if publication is interrupted.
    (void)save_lease(path, final);
    return YES;
}

int hiprox_proxy_validate(void) {
    @autoreleasepool {
        NSDictionary *before = @{@"HTTPEnable": @0, @"HTTPSProxy": @"original.example",
                                 @"HTTPSPort": @443, @"HTTPSEnable": @0};
        NSDictionary *applied = @{@"HTTPEnable": @1, @"HTTPProxy": @"127.0.0.1", @"HTTPPort": @7890,
                                  @"HTTPSProxy": @"127.0.0.1", @"HTTPSPort": @7890, @"HTTPSEnable": @1};
        NSMutableDictionary *current = [applied mutableCopy];
        current[@"HTTPPort"] = @4567; // A different tool took over HTTP independently.
        current[@"SOCKSEnable"] = @1;
        restore_owned_groups(current, @{@"before": before, @"applied": applied});
        if (![current isEqual:@{@"HTTPEnable": @1, @"HTTPProxy": @"127.0.0.1", @"HTTPPort": @4567,
                                @"HTTPSProxy": @"original.example", @"HTTPSPort": @443, @"HTTPSEnable": @0,
                                @"SOCKSEnable": @1}]) return 1;
        NSMutableDictionary *next = [applied mutableCopy];
        next[@"HTTPPort"] = next[@"HTTPSPort"] = @8900;
        current = [applied mutableCopy]; // The interrupted update did not commit.
        restore_owned_groups(current, @{@"before": before, @"applied": next, @"pendingPrevious": applied});
        return [current isEqual:before] ? 0 : 1;
    }
}

// A zero port restores only the system proxy tuples previously recorded by this service.
int hiprox_proxy_change(int port) {
    if (geteuid() != 0 || (port != 0 && (port < 1024 || port > 65535))) return 1;
    @autoreleasepool {
        umask(077);
        SCPreferencesRef prefs = SCPreferencesCreate(NULL, CFSTR("HiProx Network Service"), NULL);
        if (prefs == NULL) return 1;
        BOOL success = NO;
        if (SCPreferencesLock(prefs, true)) {
            success = transact(prefs, @HIPROX_PROXY_LEASE, port);
            SCPreferencesUnlock(prefs);
        }
        CFRelease(prefs);
        return success ? 0 : 1;
    }
}
