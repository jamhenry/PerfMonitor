// ============================================================================
//  性能监控 Linux 版 —— 公共类型与接口
//  模块：CPU / 内存 / 磁盘 / 网络（Linux 无统一 GPU 利用率接口，故无 GPU 行）
// ============================================================================
#pragma once

#include <gtk/gtk.h>
#include <stdint.h>
#include <stddef.h>

#define METRICS 4
#define HISTORY 60

enum { MODE_COMPACT = 0, MODE_BARS = 1, MODE_CHARTS = 2 };
enum { THEME_DARK = 0, THEME_GLASS = 1 };

typedef struct {
    int top_most;
    int size_mode;
    int update_ms;
    int chart_fixed;
    int positioned;
    int x, y;
    int theme_mode;
} Config;

typedef struct {
    int ready;
    double cpu_percent;
    int cpu_threads;
    double ram_percent;
    double ram_used_gb;
    double ram_total_gb;
    int disk_available;
    double disk_percent;
    double disk_read_mbps;
    double disk_write_mbps;
    int net_available;
    double net_percent;
    double net_down_mbps;
    double net_up_mbps;
} Snapshot;

const char *config_dir(void);
int config_snap_update_ms(int ms);
void config_load(Config *c);
void config_save(const Config *c);

void metrics_sample(Snapshot *s);
void metrics_chip_name(char *buf, size_t cap);

void ui_activate(GtkApplication *app);
