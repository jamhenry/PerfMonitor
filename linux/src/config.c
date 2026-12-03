// ============================================================================
//  Config —— 设置保存在 ~/.config/PerfMonitor/Monitor.ini（XDG）
// ============================================================================

#include "monitor.h"
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <strings.h>

static char g_dir[512];

const char *config_dir(void) {
    if (g_dir[0]) return g_dir;
    const char *xdg = getenv("XDG_CONFIG_HOME");
    if (xdg && xdg[0]) {
        snprintf(g_dir, sizeof g_dir, "%s/PerfMonitor", xdg);
    } else {
        const char *home = getenv("HOME");
        snprintf(g_dir, sizeof g_dir, "%s/.config/PerfMonitor", home ? home : ".");
    }
    g_mkdir_with_parents(g_dir, 0755);
    return g_dir;
}

static void config_path(char *buf, size_t n) {
    snprintf(buf, n, "%s/Monitor.ini", config_dir());
}

int config_snap_update_ms(int ms) {
    if (ms <= 750) return 500;
    if (ms <= 1500) return 1000;
    if (ms <= 3500) return 2000;
    return 5000;
}

static int parse_bool(const char *v, int fallback) {
    if (!strcasecmp(v, "1") || !strcasecmp(v, "true") ||
        !strcasecmp(v, "yes") || !strcasecmp(v, "on")) return 1;
    if (!strcasecmp(v, "0") || !strcasecmp(v, "false") ||
        !strcasecmp(v, "no") || !strcasecmp(v, "off")) return 0;
    return fallback;
}

void config_load(Config *c) {
    memset(c, 0, sizeof *c);
    c->top_most = 1;
    c->size_mode = 1;
    c->update_ms = 1000;
    c->theme_mode = 0;
    c->x = 16;
    c->y = 16;

    char path[600];
    config_path(path, sizeof path);
    FILE *f = fopen(path, "r");
    if (!f) return;

    char line[256];
    int has_x = 0, has_y = 0;
    while (fgets(line, sizeof line, f)) {
        char *p = line;
        while (*p == ' ' || *p == '\t') p++;
        if (!*p || *p == '#' || *p == ';') continue;
        char *eq = strchr(p, '=');
        if (!eq) continue;
        *eq = 0;
        char *k = g_strstrip(p);
        char *v = g_strstrip(eq + 1);
        for (char *q = k; *q; q++) *q = g_ascii_tolower(*q);
        if (!strcmp(k, "topmost")) c->top_most = parse_bool(v, 1);
        else if (!strcmp(k, "sizemode")) {
            int n = atoi(v);
            if (n < 0) n = 0;
            if (n > 2) n = 2;
            c->size_mode = n;
        }
        else if (!strcmp(k, "updatems")) c->update_ms = config_snap_update_ms(atoi(v));
        else if (!strcmp(k, "chartfixed")) c->chart_fixed = parse_bool(v, 0);
        else if (!strcmp(k, "positioned")) c->positioned = parse_bool(v, 0);
        else if (!strcmp(k, "x")) { c->x = atoi(v); has_x = 1; }
        else if (!strcmp(k, "y")) { c->y = atoi(v); has_y = 1; }
        else if (!strcmp(k, "thememode")) {
            int n = atoi(v);
            if (n < 0) n = 0;
            if (n > 1) n = 1;
            c->theme_mode = n;
        }
    }
    fclose(f);
    if (has_x && has_y) c->positioned = 1;
}

void config_save(const Config *c) {
    char path[600];
    config_path(path, sizeof path);
    FILE *f = fopen(path, "w");
    if (!f) return;
    fprintf(f, "# 性能监控设置\n");
    fprintf(f, "TopMost=%d\n", c->top_most);
    fprintf(f, "SizeMode=%d\n", c->size_mode);
    fprintf(f, "UpdateMs=%d\n", c->update_ms);
    fprintf(f, "ChartFixed=%d\n", c->chart_fixed);
    fprintf(f, "Positioned=%d\n", c->positioned);
    fprintf(f, "X=%d\n", c->x);
    fprintf(f, "Y=%d\n", c->y);
    fprintf(f, "ThemeMode=%d\n", c->theme_mode);
    fclose(f);
}
