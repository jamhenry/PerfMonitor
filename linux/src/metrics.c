// ============================================================================
//  Metrics —— /proc 采样 CPU / 内存 / 磁盘 / 网络
//  · CPU:   /proc/stat 时钟滴答差分
//  · 内存:  /proc/meminfo（MemTotal - MemAvailable）
//  · 磁盘:  /proc/diskstats 扇区差分，百分比按 500 MB/s 基准
//  · 网络:  /sys/class/net 字节差分，百分比按网卡协商速率
// ============================================================================

#include "monitor.h"
#include <stdio.h>
#include <string.h>
#include <ctype.h>
#include <unistd.h>
#include <dirent.h>

typedef unsigned long long u64;

static u64 prev_cpu_busy, prev_cpu_idle;
static u64 prev_disk_r, prev_disk_w;
static int disk_first = 1;
static double prev_time;

typedef struct { char name[32]; u64 rx, tx; } NetPrev;
static NetPrev prev_net[32];
static int prev_net_n;

static double now_sec(void) { return g_get_monotonic_time() / 1e6; }

static double clamp100(double v) {
    if (v < 0) return 0;
    if (v > 100) return 100;
    return v;
}

// ----------------------------------------------------------------------------
//  CPU
// ----------------------------------------------------------------------------
static void sample_cpu(Snapshot *s) {
    FILE *f = fopen("/proc/stat", "r");
    if (!f) return;
    char line[512];
    unsigned long long user = 0, nice = 0, sys = 0, idle = 0,
                       iow = 0, irq = 0, soft = 0, steal = 0;
    while (fgets(line, sizeof line, f)) {
        if (!strncmp(line, "cpu ", 4)) {
            sscanf(line + 4, "%llu %llu %llu %llu %llu %llu %llu %llu",
                   &user, &nice, &sys, &idle, &iow, &irq, &soft, &steal);
            break;
        }
    }
    fclose(f);

    u64 busy = user + nice + sys + irq + soft + steal;
    u64 idlet = idle + iow;
    if ((prev_cpu_busy || prev_cpu_idle) && busy + idlet > prev_cpu_busy + prev_cpu_idle) {
        u64 db = busy - prev_cpu_busy;
        u64 di = idlet - prev_cpu_idle;
        if (db + di > 0) s->cpu_percent = 100.0 * (double)db / (double)(db + di);
    }
    prev_cpu_busy = busy;
    prev_cpu_idle = idlet;
    s->cpu_threads = (int)sysconf(_SC_NPROCESSORS_ONLN);
}

// ----------------------------------------------------------------------------
//  内存
// ----------------------------------------------------------------------------
static void sample_ram(Snapshot *s) {
    FILE *f = fopen("/proc/meminfo", "r");
    if (!f) return;
    unsigned long long total = 0, avail = 0;
    char line[256], key[64];
    unsigned long long val;
    while (fgets(line, sizeof line, f)) {
        if (sscanf(line, "%63[^:]: %llu kB", key, &val) == 2) {
            if (!strcmp(key, "MemTotal")) total = val;
            else if (!strcmp(key, "MemAvailable")) avail = val;
        }
    }
    fclose(f);
    if (!total) return;
    if (avail > total) avail = total;
    double used_kb = (double)(total - avail);
    s->ram_total_gb = (double)total / 1048576.0;
    s->ram_used_gb = used_kb / 1048576.0;
    s->ram_percent = 100.0 * used_kb / (double)total;
}

// ----------------------------------------------------------------------------
//  磁盘
// ----------------------------------------------------------------------------
static int is_physical_disk(const char *n) {
    if (!strncmp(n, "nvme", 4)) {
        const char *p = n + 4;
        if (!isdigit((unsigned char)*p)) return 0;
        while (isdigit((unsigned char)*p)) p++;
        if (*p != 'n') return 0;
        p++;
        if (!isdigit((unsigned char)*p)) return 0;
        while (isdigit((unsigned char)*p)) p++;
        return *p == 0;
    }
    if (!strncmp(n, "mmcblk", 6)) {
        const char *p = n + 6;
        if (!isdigit((unsigned char)*p)) return 0;
        while (isdigit((unsigned char)*p)) p++;
        return *p == 0;
    }
    if ((n[0] == 's' && n[1] == 'd') ||
        (n[0] == 'v' && n[1] == 'd') ||
        (n[0] == 'h' && n[1] == 'd')) {
        if (!n[2]) return 0;
        for (const char *p = n + 2; *p; p++)
            if (!islower((unsigned char)*p)) return 0;
        return 1;
    }
    return 0;
}

static void sample_disk(Snapshot *s, double dt) {
    FILE *f = fopen("/proc/diskstats", "r");
    if (!f) return;
    char line[512], name[32];
    unsigned long long sr, sw;
    u64 R = 0, W = 0;
    int found = 0;
    while (fgets(line, sizeof line, f)) {
        if (sscanf(line, "%*u %*u %31s %*llu %*llu %llu %*llu %*llu %*llu %llu",
                   name, &sr, &sw) == 3 && is_physical_disk(name)) {
            R += (u64)sr * 512ULL;
            W += (u64)sw * 512ULL;
            found = 1;
        }
    }
    fclose(f);
    if (!found) return;

    s->disk_available = 1;
    if (disk_first) {
        prev_disk_r = R;
        prev_disk_w = W;
        disk_first = 0;
        return;
    }
    u64 dr = R - prev_disk_r;
    u64 dw = W - prev_disk_w;
    prev_disk_r = R;
    prev_disk_w = W;
    s->disk_read_mbps = (double)dr / 1048576.0 / dt;
    s->disk_write_mbps = (double)dw / 1048576.0 / dt;
    // Linux 没有直接带宽占比：读写带宽 / 500 MB/s 折算
    s->disk_percent = clamp100((s->disk_read_mbps + s->disk_write_mbps) * 100.0 / 500.0);
}

// ----------------------------------------------------------------------------
//  网络（排除回环 / 容器 / VPN 虚拟接口）
// ----------------------------------------------------------------------------
static int is_virtual_if(const char *n) {
    static const char *pfx[] = { "lo", "veth", "docker", "br-", "virbr", "vnet",
                                 "tun", "tap", "wg", "zt", "tailscale", "dummy",
                                 "cni", "flannel", "cali", "kube", NULL };
    for (int i = 0; pfx[i]; i++)
        if (!strncmp(n, pfx[i], strlen(pfx[i]))) return 1;
    return 0;
}

static int read_u64_file(const char *path, u64 *out) {
    FILE *f = fopen(path, "r");
    if (!f) return 0;
    unsigned long long v = 0;
    int ok = fscanf(f, "%llu", &v) == 1;
    fclose(f);
    if (ok) *out = v;
    return ok;
}

static void sample_net(Snapshot *s, double dt) {
    DIR *d = opendir("/sys/class/net");
    if (!d) return;
    struct dirent *e;
    NetPrev next[32];
    int nn = 0;
    u64 drx = 0, dtx = 0, baud = 0;
    int found = 0;

    while ((e = readdir(d)) != NULL) {
        const char *name = e->d_name;
        if (name[0] == '.' || strlen(name) >= 32 || is_virtual_if(name)) continue;

        char path[512];
        u64 rx = 0, tx = 0;
        snprintf(path, sizeof path, "/sys/class/net/%s/statistics/rx_bytes", name);
        if (!read_u64_file(path, &rx)) continue;
        snprintf(path, sizeof path, "/sys/class/net/%s/statistics/tx_bytes", name);
        if (!read_u64_file(path, &tx)) continue;
        found = 1;

        for (int i = 0; i < prev_net_n; i++) {
            if (!strcmp(prev_net[i].name, name)) {
                drx += rx - prev_net[i].rx;
                dtx += tx - prev_net[i].tx;
                break;
            }
        }
        if (nn < 32) {
            snprintf(next[nn].name, sizeof next[nn].name, "%s", name);
            next[nn].rx = rx;
            next[nn].tx = tx;
            nn++;
        }

        int sp = 0;
        snprintf(path, sizeof path, "/sys/class/net/%s/speed", name);
        FILE *sf = fopen(path, "r");
        if (sf) {
            if (fscanf(sf, "%d", &sp) != 1) sp = 0;
            fclose(sf);
        }
        if (sp > 0) {
            u64 b = (u64)sp * 1000000ULL;
            if (b > baud) baud = b;
        }
    }
    closedir(d);

    if (nn) memcpy(prev_net, next, sizeof(NetPrev) * (size_t)nn);
    prev_net_n = nn;
    s->net_available = found;
    if (!found) return;

    s->net_down_mbps = (double)drx * 8.0 / dt / 1e6;
    s->net_up_mbps = (double)dtx * 8.0 / dt / 1e6;
    if (!baud) baud = 1000000000ULL;
    s->net_percent = clamp100((double)(drx + dtx) * 8.0 * 100.0 / dt / (double)baud);
}

// ----------------------------------------------------------------------------
//  采样入口 / CPU 型号
// ----------------------------------------------------------------------------
void metrics_sample(Snapshot *s) {
    double t = now_sec();
    double dt = prev_time > 0 ? t - prev_time : 0.2;
    if (dt < 0.2) dt = 0.2;
    prev_time = t;

    memset(s, 0, sizeof *s);
    s->ready = 1;
    sample_cpu(s);
    sample_ram(s);
    sample_disk(s, dt);
    sample_net(s, dt);
}

void metrics_chip_name(char *buf, size_t cap) {
    buf[0] = 0;
    FILE *f = fopen("/proc/cpuinfo", "r");
    if (f) {
        char line[256];
        while (fgets(line, sizeof line, f)) {
            if (!strncmp(line, "model name", 10)) {
                char *p = strchr(line, ':');
                if (p) {
                    p++;
                    while (*p == ' ' || *p == '\t') p++;
                    char *nl = strchr(p, '\n');
                    if (nl) *nl = 0;
                    snprintf(buf, cap, "%s", p);
                }
                break;
            }
            if (line[0] == '\n') break;
        }
        fclose(f);
    }
    if (!buf[0]) {
        // ARM 等平台没有 model name，退回设备树型号
        FILE *m = fopen("/sys/firmware/devicetree/base/model", "r");
        if (m) {
            size_t n = fread(buf, 1, cap - 1, m);
            fclose(m);
            if (n) {
                buf[n] = 0;
                for (size_t i = 0; i < n; i++)
                    if (buf[i] == '\n' || buf[i] == 0) buf[i] = 0;
            }
        }
    }
    if (!buf[0]) snprintf(buf, cap, "CPU");
}
