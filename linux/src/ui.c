// ============================================================================
//  UI —— 无边框悬浮面板（cairo 自绘，布局与 Windows / macOS 版一致）
//  三档尺寸：紧凑（2×2 瓷砖）/ 标准（进度条）/ 统计图（折线走势）
//  头部：更新频率、主题（深色 / 液态玻璃）、置顶、上/下箭头、100% 刻度
// ============================================================================

#include "monitor.h"
#include <cairo.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#define PADX 15.0
#define BTN 24.0
#define HEADER_H 42.0
#define FOOTER_H 27.0
#define TILE_H 54.0
#define TILE_GAP 8.0
#define CHART_H 34.0

typedef struct { double r, g, b; } RGB;
typedef struct { double x, y, w, h; } Rect;

#define C(r,g,b) ((RGB){ (r)/255.0, (g)/255.0, (b)/255.0 })
#define RECT(x,y,w,h) ((Rect){ (x), (y), (w), (h) })

static const char *metric_names[METRICS] = { "CPU", "内存", "磁盘", "网络" };

// ----------------------------------------------------------------------------
//  全局状态
// ----------------------------------------------------------------------------
static Config g_cfg;
static GtkApplication *g_app;
static GtkWidget *g_win, *g_area;
static GdkCursor *g_cursor_hand, *g_cursor_arrow;

static double g_target[METRICS], g_shown[METRICS];
static int g_avail[METRICS];
static char g_detail[METRICS][160];
static double g_hist[METRICS][HISTORY];
static int g_hist_head[METRICS], g_hist_count[METRICS];

static int h_theme, h_pin, h_freq, h_up, h_down, h_scale;
static int p_theme, p_pin, p_freq, p_up, p_down, p_scale;
static int g_drag, g_moved;
static double g_press_rx, g_press_ry;
static int g_drag_wx0, g_drag_wy0;

static int g_W = 250, g_H = 200;
static char g_chip[128];

static guint g_sampler_id, g_tick_id;

static PangoFontDescription *FD_LABEL, *FD_PCT, *FD_VALUE, *FD_FREQ,
                            *FD_DETAIL, *FD_FOOT, *FD_LIVE;
static cairo_surface_t *g_scratch_surf;
static cairo_t *g_scratch_cr;
static PangoLayout *g_scratch_layout;
static double LH, LH_LABEL, DLH, ROW_H, CHART_ROW_H;

// ----------------------------------------------------------------------------
//  字体与尺寸
// ----------------------------------------------------------------------------
static PangoFontDescription *fd_new(const char *family, PangoWeight w, double pt) {
    PangoFontDescription *d = pango_font_description_new();
    pango_font_description_set_family(d, family);
    pango_font_description_set_weight(d, w);
    pango_font_description_set_size(d, (gint)(pt * PANGO_SCALE + 0.5));
    return d;
}

static double line_h(PangoLayout *l, PangoFontDescription *fd) {
    pango_layout_set_font_description(l, fd);
    pango_layout_set_text(l, "Ag中", -1);
    pango_layout_set_width(l, -1);
    pango_layout_set_ellipsize(l, PANGO_ELLIPSIZE_NONE);
    PangoRectangle ink, log;
    pango_layout_get_pixel_extents(l, &ink, &log);
    return (double)log.height;
}

static void init_fonts(void) {
    FD_LABEL = fd_new("Sans", PANGO_WEIGHT_SEMIBOLD, 9.0);
    FD_PCT = fd_new("Monospace", PANGO_WEIGHT_BOLD, 10.5);
    FD_VALUE = fd_new("Monospace", PANGO_WEIGHT_BOLD, 13.0);
    FD_FREQ = fd_new("Sans", PANGO_WEIGHT_SEMIBOLD, 8.3);
    FD_DETAIL = fd_new("Sans", PANGO_WEIGHT_NORMAL, 7.5);
    FD_FOOT = fd_new("Sans", PANGO_WEIGHT_NORMAL, 7.2);
    FD_LIVE = fd_new("Sans", PANGO_WEIGHT_BOLD, 7.0);

    g_scratch_surf = cairo_image_surface_create(CAIRO_FORMAT_ARGB32, 8, 8);
    g_scratch_cr = cairo_create(g_scratch_surf);
    g_scratch_layout = pango_cairo_create_layout(g_scratch_cr);

    LH_LABEL = line_h(g_scratch_layout, FD_LABEL);
    double lh_pct = line_h(g_scratch_layout, FD_PCT);
    LH = LH_LABEL > lh_pct ? LH_LABEL : lh_pct;
    DLH = line_h(g_scratch_layout, FD_DETAIL);
    ROW_H = 6 + LH + 4 + 5 + 3 + DLH + 6;
    CHART_ROW_H = 4 + LH + 2 + CHART_H + 8;
}

static void measure_size(int mode, int *w, int *h) {
    if (mode <= 0) {
        *w = 250;
        *h = (int)(HEADER_H + 4 + TILE_H * 2 + TILE_GAP + 6);
        return;
    }
    if (mode >= 2) {
        *w = 280;
        *h = (int)(HEADER_H + 2 + CHART_ROW_H * 4 + FOOTER_H);
        return;
    }
    *w = 250;
    *h = (int)(HEADER_H + 2 + ROW_H * 4 + FOOTER_H);
}

static double text_w(const char *s, PangoFontDescription *fd) {
    pango_layout_set_font_description(g_scratch_layout, fd);
    pango_layout_set_text(g_scratch_layout, s, -1);
    pango_layout_set_width(g_scratch_layout, -1);
    pango_layout_set_ellipsize(g_scratch_layout, PANGO_ELLIPSIZE_NONE);
    int w = 0, h = 0;
    pango_layout_get_pixel_size(g_scratch_layout, &w, &h);
    return w;
}

// ----------------------------------------------------------------------------
//  颜色
// ----------------------------------------------------------------------------
static int glass(void) { return g_cfg.theme_mode == THEME_GLASS; }

static RGB text_main(void)  { return glass() ? C(24, 34, 48)   : C(231, 237, 246); }
static RGB text_dim(void)   { return glass() ? C(82, 97, 118)  : C(140, 152, 170); }
static RGB text_faint(void) { return glass() ? C(118, 133, 152) : C(97, 110, 128); }
static RGB accent(void)     { return glass() ? C(28, 110, 246) : C(82, 162, 255); }
static RGB track_color(void){ return glass() ? C(201, 215, 230) : C(31, 41, 55); }
static RGB warn_color(void) { return glass() ? C(226, 55, 74)  : C(255, 94, 109); }
static RGB live_color(void) { return glass() ? C(10, 160, 102) : C(71, 224, 148); }
static RGB hover_tint(void) { return glass() ? C(40, 80, 120)  : C(255, 255, 255); }

static RGB metric_color(int i) {
    static const RGB dk[4] = {
        { 82/255.0, 162/255.0, 255/255.0 },
        { 173/255.0, 139/255.0, 255/255.0 },
        { 255/255.0, 179/255.0, 84/255.0 },
        { 70/255.0, 211/255.0, 232/255.0 },
    };
    static const RGB gl[4] = {
        { 28/255.0, 112/255.0, 245/255.0 },
        { 124/255.0, 90/255.0, 234/255.0 },
        { 198/255.0, 126/255.0, 12/255.0 },
        { 6/255.0, 144/255.0, 172/255.0 },
    };
    return glass() ? gl[i] : dk[i];
}

static RGB lighten(RGB c, double f) {
    RGB o = { c.r + (1 - c.r) * f, c.g + (1 - c.g) * f, c.b + (1 - c.b) * f };
    return o;
}

static double corner_radius(void) { return glass() ? 18 : 16; }

// ----------------------------------------------------------------------------
//  几何
// ----------------------------------------------------------------------------
static Rect right_slot(void) {
    return RECT(g_W - PADX - BTN, (HEADER_H - BTN) / 2, BTN, BTN);
}
static Rect prev_slot(Rect r) {
    return RECT(r.x - BTN - 4, r.y, BTN, BTN);
}
static Rect down_rect(void) {
    if (g_cfg.size_mode <= 1) return right_slot();
    return RECT(0, 0, 0, 0);
}
static Rect up_rect(void) {
    if (g_cfg.size_mode == 2) return right_slot();
    if (g_cfg.size_mode == 1) return prev_slot(right_slot());
    return RECT(0, 0, 0, 0);
}
static Rect pin_rect(void) {
    return g_cfg.size_mode == 1 ? prev_slot(prev_slot(right_slot()))
                                : prev_slot(right_slot());
}
static Rect theme_rect(void) { return prev_slot(pin_rect()); }

static int rect_hit(Rect r, double x, double y) {
    return r.w > 0 && x >= r.x && x < r.x + r.w && y >= r.y && y < r.y + r.h;
}

static const char *freq_label(void) {
    static char buf[8];
    if (g_cfg.update_ms < 1000) return "0.5";
    snprintf(buf, sizeof buf, "%d", g_cfg.update_ms / 1000);
    return buf;
}

static Rect freq_rect(void) {
    double x = PADX + 26;
    double tw = text_w(freq_label(), FD_FREQ);
    double w = 3 + 11 + 2 + tw + 3 + 11 + 1;
    double maxw = theme_rect().x - 6 - x;
    if (w > maxw) w = maxw > 28 ? maxw : 28;
    return RECT(x, (HEADER_H - 21) / 2, w, 21);
}

static Rect scale_rect(void) {
    if (g_cfg.size_mode != 2) return RECT(0, 0, 0, 0);
    double w = 38;
    double left = theme_rect().x - w - 4;
    if (left < freq_rect().x + freq_rect().w + 4) return RECT(0, 0, 0, 0);
    return RECT(left, (HEADER_H - 21) / 2, w, 21);
}

// ----------------------------------------------------------------------------
//  绘制工具
// ----------------------------------------------------------------------------
static void set_rgb(cairo_t *cr, RGB c, double a) {
    cairo_set_source_rgba(cr, c.r, c.g, c.b, a);
}

static void round_rect_path(cairo_t *cr, double x, double y, double w, double h, double r) {
    if (r > w / 2) r = w / 2;
    if (r > h / 2) r = h / 2;
    cairo_new_path(cr);
    cairo_arc(cr, x + w - r, y + r, r, -M_PI / 2, 0);
    cairo_arc(cr, x + w - r, y + h - r, r, 0, M_PI / 2);
    cairo_arc(cr, x + r, y + h - r, r, M_PI / 2, M_PI);
    cairo_arc(cr, x + r, y + r, r, M_PI, 3 * M_PI / 2);
    cairo_close_path(cr);
}

static void fill_round(cairo_t *cr, Rect r, double rad, RGB c, double a) {
    round_rect_path(cr, r.x, r.y, r.w, r.h, rad);
    set_rgb(cr, c, a);
    cairo_fill(cr);
}

static void stroke_round(cairo_t *cr, Rect r, double rad, RGB c, double a) {
    round_rect_path(cr, r.x + 0.5, r.y + 0.5, r.w - 1, r.h - 1, rad);
    set_rgb(cr, c, a);
    cairo_set_line_width(cr, 1);
    cairo_stroke(cr);
}

static void line_at(cairo_t *cr, double x1, double y1, double x2, double y2,
                    RGB c, double a) {
    cairo_new_path(cr);
    cairo_move_to(cr, x1, y1);
    cairo_line_to(cr, x2, y2);
    set_rgb(cr, c, a);
    cairo_set_line_width(cr, 1);
    cairo_stroke(cr);
}

static void draw_text(cairo_t *cr, const char *s, PangoFontDescription *fd,
                      RGB c, double a, Rect r, int align, int vcenter) {
    if (!s || !*s || r.w <= 1 || r.h <= 1) return;
    PangoLayout *l = pango_cairo_create_layout(cr);
    pango_layout_set_font_description(l, fd);
    pango_layout_set_text(l, s, -1);
    pango_layout_set_width(l, (int)(r.w * PANGO_SCALE));
    pango_layout_set_height(l, (int)(r.h * PANGO_SCALE));
    pango_layout_set_ellipsize(l, PANGO_ELLIPSIZE_END);
    int pw = 0, ph = 0;
    pango_layout_get_pixel_size(l, &pw, &ph);
    double x = r.x;
    if (align == 1) x = r.x + r.w - pw;
    else if (align == 2) x = r.x + (r.w - pw) / 2;
    double y = vcenter ? r.y + (r.h - ph) / 2 : r.y;
    set_rgb(cr, c, a);
    cairo_move_to(cr, x, y);
    pango_cairo_show_layout(cr, l);
    g_object_unref(l);
}

static void draw_chevron(cairo_t *cr, Rect r, RGB c, double a, int up) {
    double cx = r.x + r.w / 2, cy = r.y + r.h / 2;
    double apex = cy + (up ? -2 : 2);
    double side = cy + (up ? 2 : -2);
    cairo_new_path(cr);
    cairo_move_to(cr, cx - 4, side);
    cairo_line_to(cr, cx, apex);
    cairo_line_to(cr, cx + 4, side);
    set_rgb(cr, c, a);
    cairo_set_line_width(cr, 1.6);
    cairo_set_line_cap(cr, CAIRO_LINE_CAP_ROUND);
    cairo_set_line_join(cr, CAIRO_LINE_JOIN_ROUND);
    cairo_stroke(cr);
}

static void draw_pin_icon(cairo_t *cr, Rect r, RGB c, double a) {
    double cx = r.x + r.w / 2, cy = r.y + r.h / 2;
    fill_round(cr, RECT(cx - 4, cy - 5, 8, 3), 1.5, c, a);
    fill_round(cr, RECT(cx - 1, cy - 2, 2, 7), 1, c, a);
}

static void draw_theme_icon(cairo_t *cr, Rect r, RGB c, double a) {
    double cx = r.x + r.w / 2, cy = r.y + r.h / 2;
    fill_round(cr, RECT(cx - 6, cy - 5, 5, 5), 2.5, c, a);
    fill_round(cr, RECT(cx + 1, cy - 5, 5, 5), 2.5, c, a);
    fill_round(cr, RECT(cx - 3, cy + 1, 5, 5), 2.5, c, a);
}

static void draw_mini_bar(cairo_t *cr, double x, double bottom, double w, double h, RGB c) {
    fill_round(cr, RECT(x, bottom - h, w, h), w / 2, c, 1);
}

// ----------------------------------------------------------------------------
//  数据同步 / 动画
// ----------------------------------------------------------------------------
static void push_hist(int idx, double v) {
    g_hist[idx][g_hist_head[idx]] = v;
    g_hist_head[idx] = (g_hist_head[idx] + 1) % HISTORY;
    if (g_hist_count[idx] < HISTORY) g_hist_count[idx]++;
}

static double hist_at(int idx, int j) {
    int n = g_hist_count[idx];
    int start = (g_hist_head[idx] - n + HISTORY) % HISTORY;
    return g_hist[idx][(start + j) % HISTORY];
}

static void clear_hist(void) {
    for (int i = 0; i < METRICS; i++) {
        g_hist_head[i] = 0;
        g_hist_count[i] = 0;
        for (int j = 0; j < HISTORY; j++) g_hist[i][j] = 0;
    }
}

static void build_detail(const Snapshot *s) {
    snprintf(g_detail[0], sizeof g_detail[0], "%d 个逻辑处理器", s->cpu_threads);
    snprintf(g_detail[1], sizeof g_detail[1], "已用 %.1f / %.1f GB",
             s->ram_used_gb, s->ram_total_gb);
    if (s->disk_available)
        snprintf(g_detail[2], sizeof g_detail[2], "读 %.1f MB/s · 写 %.1f MB/s",
                 s->disk_read_mbps, s->disk_write_mbps);
    else
        snprintf(g_detail[2], sizeof g_detail[2], "磁盘统计不可用");
    if (s->net_available)
        snprintf(g_detail[3], sizeof g_detail[3], "↓ %.1f Mbps   ↑ %.1f Mbps",
                 s->net_down_mbps, s->net_up_mbps);
    else
        snprintf(g_detail[3], sizeof g_detail[3], "无活动网络");
}

static gboolean on_sample(gpointer data) {
    (void)data;
    Snapshot s;
    metrics_sample(&s);
    if (s.ready) {
        g_avail[0] = 1;
        g_target[0] = s.cpu_percent;
        g_avail[1] = 1;
        g_target[1] = s.ram_percent;
        g_avail[2] = s.disk_available;
        g_target[2] = s.disk_percent;
        g_avail[3] = s.net_available;
        g_target[3] = s.net_percent;
        build_detail(&s);
        for (int i = 0; i < METRICS; i++) {
            double v = g_avail[i] ? g_target[i] : 0;
            if (v < 0) v = 0;
            if (v > 100) v = 100;
            push_hist(i, v);
        }
    }
    if (g_area) gtk_widget_queue_draw(g_area);
    return G_SOURCE_CONTINUE;
}

static gboolean on_tick(gpointer data) {
    (void)data;
    for (int i = 0; i < METRICS; i++) {
        double diff = g_target[i] - g_shown[i];
        if (fabs(diff) <= 0.01) continue;
        if (fabs(diff) < 0.3) g_shown[i] = g_target[i];
        else g_shown[i] += diff * 0.28;
    }
    if (g_area) gtk_widget_queue_draw(g_area);
    return G_SOURCE_CONTINUE;
}

// ----------------------------------------------------------------------------
//  主绘制
// ----------------------------------------------------------------------------
static void draw_header(cairo_t *cr);
static void draw_rows(cairo_t *cr);
static void draw_compact(cairo_t *cr);
static void draw_charts(cairo_t *cr);
static void draw_footer(cairo_t *cr);

static gboolean on_draw(GtkWidget *w, cairo_t *cr, gpointer data) {
    (void)data;
    GtkAllocation al;
    gtk_widget_get_allocation(w, &al);
    g_W = al.width;
    g_H = al.height;
    double W = g_W, H = g_H;

    cairo_save(cr);
    round_rect_path(cr, 0.5, 0.5, W - 1, H - 1, corner_radius());
    cairo_clip(cr);

    cairo_pattern_t *gp = cairo_pattern_create_linear(0, 0, 0, H);
    if (glass()) {
        cairo_pattern_add_color_stop_rgb(gp, 0, 252/255.0, 254/255.0, 255/255.0);
        cairo_pattern_add_color_stop_rgb(gp, 1, 219/255.0, 232/255.0, 246/255.0);
    } else {
        cairo_pattern_add_color_stop_rgb(gp, 0, 22/255.0, 29/255.0, 40/255.0);
        cairo_pattern_add_color_stop_rgb(gp, 1, 10/255.0, 14/255.0, 20/255.0);
    }
    cairo_set_source(cr, gp);
    cairo_paint(cr);
    cairo_pattern_destroy(gp);

    if (glass()) {
        double bx = 0.30 * W, by = 0.05 * H;
        double br = fmax(0.55 * W, 0.40 * H);
        cairo_pattern_t *bloom = cairo_pattern_create_radial(bx, by, 0, bx, by, br);
        cairo_pattern_add_color_stop_rgba(bloom, 0, 1, 1, 1, 0.33);
        cairo_pattern_add_color_stop_rgba(bloom, 1, 1, 1, 1, 0);
        cairo_set_source(cr, bloom);
        cairo_paint(cr);
        cairo_pattern_destroy(bloom);

        double tx = 0.90 * W, ty = 0.85 * H;
        double tr = fmax(0.45 * W, 0.40 * H);
        cairo_pattern_t *tint = cairo_pattern_create_radial(tx, ty, 0, tx, ty, tr);
        cairo_pattern_add_color_stop_rgba(tint, 0, 120/255.0, 190/255.0, 1, 0.10);
        cairo_pattern_add_color_stop_rgba(tint, 1, 120/255.0, 190/255.0, 1, 0);
        cairo_set_source(cr, tint);
        cairo_paint(cr);
        cairo_pattern_destroy(tint);
    }
    cairo_restore(cr);

    stroke_round(cr, RECT(0.5, 0.5, W - 1, H - 1), corner_radius(),
                 glass() ? C(255, 255, 255) : C(40, 51, 66),
                 glass() ? 0.8 : 1.0);

    RGB sheen = C(255, 255, 255);
    line_at(cr, 24, 0.5, W - 24, 0.5, sheen, glass() ? 0.92 : 0.06);

    draw_header(cr);
    if (g_cfg.size_mode == 0) draw_compact(cr);
    else if (g_cfg.size_mode >= 2) draw_charts(cr);
    else draw_rows(cr);
    if (g_cfg.size_mode > 0) draw_footer(cr);
    return FALSE;
}

static void draw_header(cairo_t *cr) {
    RGB sep = glass() ? C(70, 105, 145) : C(255, 255, 255);
    line_at(cr, PADX, HEADER_H - 0.5, g_W - PADX, HEADER_H - 0.5,
            sep, glass() ? 0.14 : 0.12);

    Rect lr = RECT(PADX, (HEADER_H - 18) / 2, 18, 18);
    if (glass()) {
        fill_round(cr, lr, 5, C(255, 255, 255), 0.47);
        stroke_round(cr, lr, 5, C(255, 255, 255), 0.67);
    } else {
        fill_round(cr, lr, 5, C(30, 40, 55), 1);
    }
    double baseY = lr.y + lr.h - 4;
    draw_mini_bar(cr, lr.x + 4, baseY, 2, 5, metric_color(0));
    draw_mini_bar(cr, lr.x + 8, baseY, 2, 9, metric_color(1));
    draw_mini_bar(cr, lr.x + 12, baseY, 2, 7, metric_color(2));

    // ---- 更新频率选择 ----
    Rect fr = freq_rect();
    double fa = p_freq ? 0.12 : (h_freq ? 0.06 : 0);
    if (fa > 0) fill_round(cr, fr, 6, hover_tint(), fa);
    RGB fc = (h_freq || p_freq) ? text_main() : text_dim();

    Rect icon = RECT(fr.x + 3, fr.y + (fr.h - 11) / 2, 11, 11);
    cairo_new_path(cr);
    cairo_arc(cr, icon.x + icon.w / 2, icon.y + icon.h / 2, icon.w / 2 - 1,
              -60 * M_PI / 180, 240 * M_PI / 180);
    set_rgb(cr, fc, 1);
    cairo_set_line_width(cr, 1.1);
    cairo_stroke(cr);

    Rect caret = RECT(fr.x + fr.w - 12, fr.y, 11, fr.h);
    double ccx = caret.x + caret.w / 2, ccy = caret.y + caret.h / 2;
    cairo_new_path(cr);
    cairo_move_to(cr, ccx - 3, ccy - 1);
    cairo_line_to(cr, ccx + 3, ccy - 1);
    cairo_line_to(cr, ccx, ccy + 2);
    cairo_close_path(cr);
    set_rgb(cr, fc, 1);
    cairo_fill(cr);

    Rect ftr = RECT(icon.x + icon.w + 2, fr.y,
                    caret.x - icon.x - icon.w - 4 > 0 ? caret.x - icon.x - icon.w - 4 : 0,
                    fr.h);
    draw_text(cr, freq_label(), FD_FREQ, fc, 1, ftr, 0, 1);

    // ---- 100% 刻度 ----
    Rect sr = scale_rect();
    if (sr.w > 0) {
        int on = g_cfg.chart_fixed;
        double sa = p_scale ? 0.13 : (h_scale ? 0.09 : (on ? 0.13 : 0));
        if (sa > 0) fill_round(cr, sr, 6, on ? accent() : hover_tint(), sa);
        RGB sc = on ? accent() : ((h_scale || p_scale) ? text_main() : text_dim());
        draw_text(cr, "100%", FD_FREQ, sc, 1, sr, 2, 1);
    }

    // ---- 主题 / 置顶 / 箭头 按钮 ----
    Rect tr = theme_rect();
    double ta = p_theme ? 0.13 : (h_theme ? 0.09 : (glass() ? 0.1 : 0));
    if (ta > 0) fill_round(cr, tr, 6, accent(), ta);

    Rect pr = pin_rect();
    double pa = g_cfg.top_most ? 0.16 : (h_pin ? 0.09 : 0);
    if (p_pin) pa = pa + 0.07 > 0.27 ? 0.27 : pa + 0.07;
    if (pa > 0) fill_round(cr, pr, 6, accent(), pa);

    Rect ur = up_rect();
    if (ur.w > 0 && (h_up || p_up))
        fill_round(cr, ur, 6, hover_tint(), p_up ? 0.12 : 0.06);
    Rect dr = down_rect();
    if (dr.w > 0 && (h_down || p_down))
        fill_round(cr, dr, 6, hover_tint(), p_down ? 0.12 : 0.06);

    RGB tc = (h_theme || p_theme) ? text_main() : (glass() ? accent() : text_dim());
    draw_theme_icon(cr, tr, tc, 1);
    RGB pc = g_cfg.top_most ? accent() : (h_pin ? text_main() : text_dim());
    draw_pin_icon(cr, pr, pc, 1);
    if (ur.w > 0)
        draw_chevron(cr, ur, (h_up || p_up) ? text_main() : text_dim(), 1, 1);
    if (dr.w > 0)
        draw_chevron(cr, dr, (h_down || p_down) ? text_main() : text_dim(), 1, 0);
}

static void draw_rows(cairo_t *cr) {
    double inner = g_W - PADX * 2;
    double y = HEADER_H + 2;
    for (int i = 0; i < METRICS; i++) {
        double lineY = y + 6;
        double barY = lineY + LH + 4;

        double capsuleH = LH - 4 < 12 ? LH - 4 : 12;
        fill_round(cr, RECT(PADX, lineY + (LH - capsuleH) / 2, 3, capsuleH),
                   1.5, metric_color(i), 0.74);

        double textX = PADX + 10;
        double labelW = inner - 10 - 52;
        draw_text(cr, metric_names[i], FD_LABEL, text_main(), 1,
                  RECT(textX, lineY, labelW, LH), 0, 1);

        int has = g_avail[i];
        char pct[16];
        if (has) snprintf(pct, sizeof pct, "%.0f%%", g_shown[i]);
        else snprintf(pct, sizeof pct, "—");
        RGB pctc = !has ? text_faint()
                        : (g_shown[i] >= 90 ? warn_color() : metric_color(i));
        draw_text(cr, pct, FD_PCT, pctc, 1, RECT(PADX, lineY, inner, LH), 1, 1);

        double barH = 5;
        Rect track = RECT(PADX, barY, inner, barH);
        fill_round(cr, track, barH / 2, track_color(), 1);

        double value = has ? g_shown[i] : 0;
        if (value < 0) value = 0;
        if (value > 100) value = 100;
        double fillW = round(inner * value / 100.0);
        if (fillW > 0) {
            if (fillW < barH) fillW = barH;
            if (fillW > inner) fillW = inner;
            RGB fc = (has && g_shown[i] >= 90) ? warn_color() : metric_color(i);
            RGB lc = lighten(fc, glass() ? 0.24 : 0.34);
            Rect fr = RECT(PADX, barY, fillW, barH);
            cairo_save(cr);
            round_rect_path(cr, fr.x, fr.y, fr.w, fr.h, barH / 2);
            cairo_clip(cr);
            cairo_pattern_t *bg = cairo_pattern_create_linear(0, fr.y, 0, fr.y + fr.h);
            cairo_pattern_add_color_stop_rgb(bg, 0, lc.r, lc.g, lc.b);
            cairo_pattern_add_color_stop_rgb(bg, 1, fc.r, fc.g, fc.b);
            cairo_set_source(cr, bg);
            cairo_paint(cr);
            cairo_pattern_destroy(bg);
            cairo_restore(cr);
        }

        double detailY = barY + barH + 3;
        draw_text(cr, g_detail[i], FD_DETAIL, text_dim(), 1,
                  RECT(textX, detailY, inner - 10, DLH + 2), 0, 0);

        y += ROW_H;
    }
}

static void draw_tile(cairo_t *cr, Rect cell, int idx) {
    if (glass()) {
        fill_round(cr, cell, 10, C(255, 255, 255), 0.21);
        stroke_round(cr, cell, 10, C(255, 255, 255), 0.43);
    } else {
        fill_round(cr, cell, 10, C(255, 255, 255), 0.05);
    }

    double x = cell.x + 11;
    double lineY = cell.y + 7;
    double capsuleH = LH_LABEL - 4 < 11 ? LH_LABEL - 4 : 11;
    fill_round(cr, RECT(x, lineY + (LH_LABEL - capsuleH) / 2, 3, capsuleH),
               1.5, metric_color(idx), 0.74);

    draw_text(cr, metric_names[idx], FD_LABEL, text_main(), 1,
              RECT(x + 8, lineY, cell.w - 19, LH_LABEL), 0, 1);

    int has = g_avail[idx];
    char pct[16];
    if (has) snprintf(pct, sizeof pct, "%.0f%%", g_shown[idx]);
    else snprintf(pct, sizeof pct, "—");
    RGB pctc = !has ? text_faint()
                    : (g_shown[idx] >= 90 ? warn_color() : metric_color(idx));
    double valueY = lineY + LH_LABEL + 1;
    double valueH = cell.y + cell.h - 5 - valueY;
    draw_text(cr, pct, FD_VALUE, pctc, 1,
              RECT(x - 1, valueY, cell.w - 19, valueH > 0 ? valueH : 0), 0, 1);
}

static void draw_compact(cairo_t *cr) {
    double inner = g_W - PADX * 2;
    double cellW = (inner - TILE_GAP) / 2;
    double top = HEADER_H + 4;
    for (int i = 0; i < METRICS; i++) {
        Rect cell = RECT(PADX + (i % 2) * (cellW + TILE_GAP),
                         top + (i / 2) * (TILE_H + TILE_GAP),
                         cellW, TILE_H);
        draw_tile(cr, cell, i);
    }
}

static void draw_chart(cairo_t *cr, int idx, Rect rect) {
    int hot = g_avail[idx] && g_shown[idx] >= 90;
    RGB color = hot ? warn_color() : metric_color(idx);

    if (glass()) fill_round(cr, rect, 6, C(255, 255, 255), 0.16);
    else fill_round(cr, rect, 6, C(255, 255, 255), 0.05);
    stroke_round(cr, rect, 6, color, glass() ? 0.35 : 0.29);

    RGB grid = track_color();
    for (int k = 1; k <= 3; k++) {
        double gy = rect.y + rect.h * k / 4.0;
        line_at(cr, rect.x + 4, gy, rect.x + rect.w - 4, gy,
                grid, glass() ? 0.09 : 0.06);
    }

    int count = g_hist_count[idx];
    if (count < 2) return;

    double peak = 0;
    for (int j = 0; j < count; j++) {
        double v = hist_at(idx, j);
        if (v > peak) peak = v;
    }
    double ymax;
    if (g_cfg.chart_fixed) {
        ymax = 100;
    } else {
        ymax = ceil((peak > 1 ? peak : 1) / 10.0) * 10.0;
        if (ymax < 10) ymax = 10;
        if (ymax > 100) ymax = 100;
    }

    double inset = 3;
    double plotH = rect.h - inset * 2;
    double baseY = rect.y + rect.h - inset;
    double step = (rect.w - 8) / (HISTORY - 1);
    double x0 = rect.x + rect.w - 4 - step * (count - 1);

    double px[HISTORY], py[HISTORY];
    for (int j = 0; j < count; j++) {
        double v = hist_at(idx, j);
        if (v < 0) v = 0;
        if (v > ymax) v = ymax;
        px[j] = x0 + step * j;
        py[j] = baseY - v / ymax * plotH;
    }

    cairo_save(cr);
    cairo_new_path(cr);
    cairo_move_to(cr, px[0], py[0]);
    for (int j = 1; j < count; j++) cairo_line_to(cr, px[j], py[j]);
    cairo_line_to(cr, px[count - 1], baseY);
    cairo_line_to(cr, px[0], baseY);
    cairo_close_path(cr);
    cairo_clip(cr);
    cairo_pattern_t *fg = cairo_pattern_create_linear(0, rect.y + inset, 0, rect.y + rect.h);
    cairo_pattern_add_color_stop_rgba(fg, 0, color.r, color.g, color.b,
                                      glass() ? 0.20 : 0.26);
    cairo_pattern_add_color_stop_rgba(fg, 1, color.r, color.g, color.b, 0);
    cairo_set_source(cr, fg);
    cairo_paint(cr);
    cairo_pattern_destroy(fg);
    cairo_restore(cr);

    cairo_new_path(cr);
    cairo_move_to(cr, px[0], py[0]);
    for (int j = 1; j < count; j++) cairo_line_to(cr, px[j], py[j]);
    set_rgb(cr, color, 1);
    cairo_set_line_width(cr, 1.6);
    cairo_set_line_join(cr, CAIRO_LINE_JOIN_ROUND);
    cairo_set_line_cap(cr, CAIRO_LINE_CAP_ROUND);
    cairo_stroke(cr);

    set_rgb(cr, color, 1);
    cairo_new_path(cr);
    cairo_arc(cr, px[count - 1], py[count - 1], 2, 0, 2 * M_PI);
    cairo_fill(cr);
}

static void draw_charts(cairo_t *cr) {
    double inner = g_W - PADX * 2;
    double y = HEADER_H + 2;
    for (int i = 0; i < METRICS; i++) {
        double lineY = y + 4;
        double capsuleH = LH - 4 < 12 ? LH - 4 : 12;
        fill_round(cr, RECT(PADX, lineY + (LH - capsuleH) / 2, 3, capsuleH),
                   1.5, metric_color(i), 0.74);

        double textX = PADX + 10;
        double labelW = inner - 10 - 52;
        draw_text(cr, metric_names[i], FD_LABEL, text_main(), 1,
                  RECT(textX, lineY, labelW, LH), 0, 1);

        double detailX = textX + text_w(metric_names[i], FD_LABEL) + 6;
        double detailW = PADX + inner - 52 - detailX;
        if (detailW > 20) {
            draw_text(cr, g_detail[i], FD_DETAIL, text_dim(), 1,
                      RECT(detailX, lineY, detailW, LH), 0, 1);
        }

        int has = g_avail[i];
        char pct[16];
        if (has) snprintf(pct, sizeof pct, "%.0f%%", g_shown[i]);
        else snprintf(pct, sizeof pct, "—");
        RGB pctc = !has ? text_faint()
                        : (g_shown[i] >= 90 ? warn_color() : metric_color(i));
        draw_text(cr, pct, FD_PCT, pctc, 1, RECT(PADX, lineY, inner, LH), 1, 1);

        Rect chartRect = RECT(PADX, lineY + LH + 2, inner, CHART_H);
        draw_chart(cr, i, chartRect);

        y += CHART_ROW_H;
    }
}

static void draw_footer(cairo_t *cr) {
    double footerY = g_H - FOOTER_H;
    RGB lc = glass() ? C(70, 105, 145) : C(255, 255, 255);
    line_at(cr, PADX, footerY + 0.5, g_W - PADX, footerY + 0.5,
            lc, glass() ? 0.12 : 0.09);

    char text[192];
    if (g_chip[0]) snprintf(text, sizeof text, "CPU %s", g_chip);
    else snprintf(text, sizeof text, "系统性能监控");
    draw_text(cr, text, FD_FOOT, text_faint(), 1,
              RECT(PADX, footerY, g_W - PADX * 2 - 48, FOOTER_H), 0, 1);

    Rect lr = RECT(g_W - PADX - 30, footerY, 30, FOOTER_H);
    RGB lvc = live_color();
    set_rgb(cr, lvc, 1);
    cairo_new_path(cr);
    cairo_arc(cr, lr.x - 8, footerY + FOOTER_H / 2, 2, 0, 2 * M_PI);
    cairo_fill(cr);
    draw_text(cr, "LIVE", FD_LIVE, lvc, 1, lr, 1, 1);
}

// ----------------------------------------------------------------------------
//  动作
// ----------------------------------------------------------------------------
static void restart_sampler(void) {
    if (g_sampler_id) {
        g_source_remove(g_sampler_id);
        g_sampler_id = 0;
    }
    g_sampler_id = g_timeout_add((guint)g_cfg.update_ms, on_sample, NULL);
}

static void clamp_window(int *x, int *y, int w, int h) {
    GdkMonitor *mon = gdk_display_get_primary_monitor(gdk_display_get_default());
    if (!mon) return;
    GdkRectangle wa;
    gdk_monitor_get_workarea(mon, &wa);
    if (*x < wa.x) *x = wa.x;
    if (*y < wa.y) *y = wa.y;
    if (*x + w > wa.x + wa.width) *x = wa.x + wa.width - w;
    if (*y + h > wa.y + wa.height) *y = wa.y + wa.height - h;
    if (*x < wa.x) *x = wa.x;
    if (*y < wa.y) *y = wa.y;
}

static void apply_mode(int mode) {
    if (mode < 0) mode = 0;
    if (mode > 2) mode = 2;
    if (mode != g_cfg.size_mode) {
        g_cfg.size_mode = mode;
        int w, h;
        measure_size(mode, &w, &h);
        int x, y;
        gtk_window_get_position(GTK_WINDOW(g_win), &x, &y);
        clamp_window(&x, &y, w, h);
        g_W = w;
        g_H = h;
        gtk_widget_set_size_request(g_area, w, h);
        gtk_window_resize(GTK_WINDOW(g_win), w, h);
        gtk_window_move(GTK_WINDOW(g_win), x, y);
        g_cfg.positioned = 1;
        g_cfg.x = x;
        g_cfg.y = y;
        config_save(&g_cfg);
    }
    gtk_widget_queue_draw(g_area);
}

static void toggle_theme(void) {
    g_cfg.theme_mode = glass() ? THEME_DARK : THEME_GLASS;
    gtk_widget_set_opacity(g_win, glass() ? 0.82 : 1.0);
    config_save(&g_cfg);
    gtk_widget_queue_draw(g_area);
}

static void toggle_top_most(void) {
    g_cfg.top_most = !g_cfg.top_most;
    gtk_window_set_keep_above(GTK_WINDOW(g_win), g_cfg.top_most);
    config_save(&g_cfg);
    gtk_widget_queue_draw(g_area);
}

static void toggle_chart_fixed(void) {
    g_cfg.chart_fixed = !g_cfg.chart_fixed;
    config_save(&g_cfg);
    gtk_widget_queue_draw(g_area);
}

static void set_update_ms(int ms) {
    if (ms == g_cfg.update_ms) return;
    g_cfg.update_ms = ms;
    restart_sampler();
    clear_hist();
    config_save(&g_cfg);
    gtk_widget_queue_draw(g_area);
}

static void reset_position(void) {
    GdkMonitor *mon = gdk_display_get_primary_monitor(gdk_display_get_default());
    if (!mon) return;
    GdkRectangle wa;
    gdk_monitor_get_workarea(mon, &wa);
    int x = wa.x + 16;
    int y = wa.y + 16;
    gtk_window_move(GTK_WINDOW(g_win), x, y);
    g_cfg.positioned = 1;
    g_cfg.x = x;
    g_cfg.y = y;
    config_save(&g_cfg);
}

static void toggle_visible(void) {
    if (gtk_widget_get_visible(g_win)) {
        gtk_widget_hide(g_win);
    } else {
        gtk_widget_show_all(g_win);
        gtk_window_set_keep_above(GTK_WINDOW(g_win), g_cfg.top_most);
        gtk_widget_queue_draw(g_area);
    }
}

static void menu_quit(void) {
    config_save(&g_cfg);
    if (g_app) g_application_quit(G_APPLICATION(g_app));
}

// ----------------------------------------------------------------------------
//  菜单
// ----------------------------------------------------------------------------
static void menu_toggle_visible(GtkMenuItem *mi, gpointer d) {
    (void)mi; (void)d;
    toggle_visible();
}
static void menu_mode(GtkMenuItem *mi, gpointer d) {
    (void)mi;
    apply_mode(GPOINTER_TO_INT(d));
}
static void menu_toggle_top_most(GtkMenuItem *mi, gpointer d) {
    (void)mi; (void)d;
    toggle_top_most();
}
static void menu_reset_position(GtkMenuItem *mi, gpointer d) {
    (void)mi; (void)d;
    reset_position();
}
static void menu_quit_clicked(GtkMenuItem *mi, gpointer d) {
    (void)mi; (void)d;
    menu_quit();
}
static void menu_set_freq(GtkMenuItem *mi, gpointer d) {
    (void)mi;
    set_update_ms(GPOINTER_TO_INT(d));
}

static void menu_destroy_on_done(GtkMenu *menu, gpointer d) {
    (void)d;
    gtk_widget_destroy(GTK_WIDGET(menu));
}

static GtkWidget *menu_item(const char *label, GCallback cb, gpointer data, int check, int active) {
    GtkWidget *it = check ? gtk_check_menu_item_new_with_label(label)
                          : gtk_menu_item_new_with_label(label);
    if (check) gtk_check_menu_item_set_active(GTK_CHECK_MENU_ITEM(it), active);
    if (cb) g_signal_connect(it, "activate", cb, data);
    return it;
}

static void show_freq_menu(GdkEvent *ev) {
    GtkWidget *menu = gtk_menu_new();
    static const char *labels[4] = { "0.5 秒", "1 秒", "2 秒", "5 秒" };
    static const int values[4] = { 500, 1000, 2000, 5000 };
    for (int i = 0; i < 4; i++) {
        GtkWidget *it = menu_item(labels[i], G_CALLBACK(menu_set_freq),
                                  GINT_TO_POINTER(values[i]), 1,
                                  g_cfg.update_ms == values[i]);
        gtk_menu_shell_append(GTK_MENU_SHELL(menu), it);
    }
    gtk_widget_show_all(menu);
    gtk_menu_attach_to_widget(GTK_MENU(menu), g_win, NULL);
    g_signal_connect(menu, "selection-done", G_CALLBACK(menu_destroy_on_done), NULL);
    Rect r = freq_rect();
    GdkRectangle ar = { (int)r.x, (int)r.y, (int)r.w, (int)r.h };
    gtk_menu_popup_at_rect(GTK_MENU(menu), gtk_widget_get_window(g_win), &ar,
                           GDK_GRAVITY_SOUTH_WEST, GDK_GRAVITY_NORTH_WEST, ev);
}

static void show_context_menu(GdkEvent *ev) {
    GtkWidget *menu = gtk_menu_new();

    GtkWidget *vis = menu_item(gtk_widget_get_visible(g_win) ? "隐藏监控" : "显示监控",
                               G_CALLBACK(menu_toggle_visible), NULL, 0, 0);
    gtk_menu_shell_append(GTK_MENU_SHELL(menu), vis);

    gtk_menu_shell_append(GTK_MENU_SHELL(menu), gtk_separator_menu_item_new());

    GtkWidget *modeItem = gtk_menu_item_new_with_label("显示模式");
    GtkWidget *sub = gtk_menu_new();
    static const char *mt[3] = { "紧凑（2×2）", "标准（进度条）", "统计图（折线）" };
    for (int i = 0; i < 3; i++) {
        GtkWidget *it = menu_item(mt[i], G_CALLBACK(menu_mode),
                                  GINT_TO_POINTER(i), 1, g_cfg.size_mode == i);
        gtk_menu_shell_append(GTK_MENU_SHELL(sub), it);
    }
    gtk_menu_item_set_submenu(GTK_MENU_ITEM(modeItem), sub);
    gtk_menu_shell_append(GTK_MENU_SHELL(menu), modeItem);

    GtkWidget *top = menu_item("始终置顶", G_CALLBACK(menu_toggle_top_most),
                               NULL, 1, g_cfg.top_most);
    gtk_menu_shell_append(GTK_MENU_SHELL(menu), top);

    gtk_menu_shell_append(GTK_MENU_SHELL(menu), gtk_separator_menu_item_new());
    GtkWidget *reset = menu_item("重置到屏幕左上角",
                                 G_CALLBACK(menu_reset_position), NULL, 0, 0);
    gtk_menu_shell_append(GTK_MENU_SHELL(menu), reset);
    gtk_menu_shell_append(GTK_MENU_SHELL(menu), gtk_separator_menu_item_new());
    GtkWidget *quit = menu_item("退出", G_CALLBACK(menu_quit_clicked), NULL, 0, 0);
    gtk_menu_shell_append(GTK_MENU_SHELL(menu), quit);

    gtk_widget_show_all(menu);
    gtk_menu_attach_to_widget(GTK_MENU(menu), g_win, NULL);
    g_signal_connect(menu, "selection-done", G_CALLBACK(menu_destroy_on_done), NULL);
    gtk_menu_popup_at_pointer(GTK_MENU(menu), ev);
}

// ----------------------------------------------------------------------------
//  鼠标交互
// ----------------------------------------------------------------------------
static void update_hover(double x, double y) {
    int ht = rect_hit(theme_rect(), x, y);
    int hp = rect_hit(pin_rect(), x, y);
    int hf = rect_hit(freq_rect(), x, y);
    int hu = rect_hit(up_rect(), x, y);
    int hd = rect_hit(down_rect(), x, y);
    int hs = rect_hit(scale_rect(), x, y);
    if (ht != h_theme || hp != h_pin || hf != h_freq ||
        hu != h_up || hd != h_down || hs != h_scale) {
        h_theme = ht;
        h_pin = hp;
        h_freq = hf;
        h_up = hu;
        h_down = hd;
        h_scale = hs;
        gtk_widget_queue_draw(g_area);
    }
    GdkWindow *gw = gtk_widget_get_window(g_win);
    if (gw) {
        if (ht || hp || hf || hu || hd || hs)
            gdk_window_set_cursor(gw, g_cursor_hand);
        else
            gdk_window_set_cursor(gw, g_cursor_arrow);
    }
}

static gboolean on_button_press(GtkWidget *w, GdkEventButton *ev, gpointer d) {
    (void)w; (void)d;
    if (ev->button == 3) {
        show_context_menu((GdkEvent *)ev);
        return TRUE;
    }
    if (ev->button != 1) return FALSE;

    double x = ev->x, y = ev->y;
    g_press_rx = ev->x_root;
    g_press_ry = ev->y_root;
    gtk_window_get_position(GTK_WINDOW(g_win), &g_drag_wx0, &g_drag_wy0);
    g_moved = 0;

    if (rect_hit(theme_rect(), x, y)) p_theme = 1;
    else if (rect_hit(pin_rect(), x, y)) p_pin = 1;
    else if (rect_hit(freq_rect(), x, y)) p_freq = 1;
    else if (rect_hit(up_rect(), x, y)) p_up = 1;
    else if (rect_hit(down_rect(), x, y)) p_down = 1;
    else if (rect_hit(scale_rect(), x, y)) p_scale = 1;
    else g_drag = 1;
    gtk_widget_queue_draw(g_area);
    return TRUE;
}

static gboolean on_motion(GtkWidget *w, GdkEventMotion *ev, gpointer d) {
    (void)w; (void)d;
    if (g_drag && (ev->state & GDK_BUTTON1_MASK)) {
        int dx = (int)(ev->x_root - g_press_rx);
        int dy = (int)(ev->y_root - g_press_ry);
        if (abs(dx) > 2 || abs(dy) > 2) g_moved = 1;
        gtk_window_move(GTK_WINDOW(g_win), g_drag_wx0 + dx, g_drag_wy0 + dy);
        return TRUE;
    }
    update_hover(ev->x, ev->y);
    return TRUE;
}

static gboolean on_button_release(GtkWidget *w, GdkEventButton *ev, gpointer d) {
    (void)w; (void)d;
    if (ev->button != 1) return FALSE;
    double x = ev->x, y = ev->y;

    if (p_theme) {
        p_theme = 0;
        if (rect_hit(theme_rect(), x, y)) toggle_theme();
    } else if (p_pin) {
        p_pin = 0;
        if (rect_hit(pin_rect(), x, y)) toggle_top_most();
    } else if (p_freq) {
        p_freq = 0;
        if (rect_hit(freq_rect(), x, y)) show_freq_menu((GdkEvent *)ev);
    } else if (p_up) {
        p_up = 0;
        if (rect_hit(up_rect(), x, y)) apply_mode(g_cfg.size_mode - 1);
    } else if (p_down) {
        p_down = 0;
        if (rect_hit(down_rect(), x, y)) apply_mode(g_cfg.size_mode + 1);
    } else if (p_scale) {
        p_scale = 0;
        if (rect_hit(scale_rect(), x, y)) toggle_chart_fixed();
    } else if (g_drag) {
        g_drag = 0;
        if (g_moved) {
            int x0, y0;
            gtk_window_get_position(GTK_WINDOW(g_win), &x0, &y0);
            g_cfg.positioned = 1;
            g_cfg.x = x0;
            g_cfg.y = y0;
            config_save(&g_cfg);
        }
    }
    gtk_widget_queue_draw(g_area);
    return TRUE;
}

static gboolean on_leave(GtkWidget *w, GdkEventCrossing *ev, gpointer d) {
    (void)w; (void)ev; (void)d;
    if (!g_drag) {
        h_theme = h_pin = h_freq = h_up = h_down = h_scale = 0;
        p_theme = p_pin = p_freq = p_up = p_down = p_scale = 0;
        GdkWindow *gw = gtk_widget_get_window(g_win);
        if (gw) gdk_window_set_cursor(gw, g_cursor_arrow);
        gtk_widget_queue_draw(g_area);
    }
    return FALSE;
}

static gboolean on_delete(GtkWidget *w, GdkEvent *ev, gpointer d) {
    (void)w; (void)ev; (void)d;
    menu_quit();
    return TRUE;
}

// ----------------------------------------------------------------------------
//  样式 / 窗口
// ----------------------------------------------------------------------------
static void install_css(void) {
    GtkCssProvider *p = gtk_css_provider_new();
    gtk_css_provider_load_from_data(p,
        "window, window.background { background-color: transparent; }", -1, NULL);
    gtk_style_context_add_provider_for_screen(gdk_screen_get_default(),
        GTK_STYLE_PROVIDER(p), GTK_STYLE_PROVIDER_PRIORITY_APPLICATION);
    g_object_unref(p);
}

static void short_chip(const char *in, char *out, size_t cap) {
    char s[256];
    snprintf(s, sizeof s, "%s", in ? in : "");
    const char *subs[2] = { "(R)", "(TM)" };
    for (int i = 0; i < 2; i++) {
        char *p;
        while ((p = strstr(s, subs[i])) != NULL)
            memmove(p, p + strlen(subs[i]), strlen(p + strlen(subs[i])) + 1);
    }
    static const char *pfx[] = { "Apple ", "NVIDIA GeForce ", "NVIDIA ",
        "AMD Radeon ", "AMD ", "Intel Core ", "Intel ", NULL };
    for (int i = 0; pfx[i]; i++) {
        size_t n = strlen(pfx[i]);
        if (!strncmp(s, pfx[i], n)) {
            memmove(s, s + n, strlen(s + n) + 1);
            break;
        }
    }
    char *c = strstr(s, " CPU @");
    if (c) *c = 0;
    c = strstr(s, " Processor");
    if (c) *c = 0;
    c = strstr(s, "-Core");
    if (c) {
        *c = 0;
        char *sp = strrchr(s, ' ');
        if (sp) *sp = 0;
    }
    snprintf(out, cap, "%s", s);
}

void ui_activate(GtkApplication *app) {
    if (g_win) {
        gtk_widget_show_all(g_win);
        gtk_widget_queue_draw(g_area);
        return;
    }
    g_app = app;
    config_load(&g_cfg);

    char raw[128];
    metrics_chip_name(raw, sizeof raw);
    short_chip(raw, g_chip, sizeof g_chip);

    init_fonts();
    install_css();

    measure_size(g_cfg.size_mode, &g_W, &g_H);

    g_win = gtk_window_new(GTK_WINDOW_TOPLEVEL);
    GtkWindow *win = GTK_WINDOW(g_win);
    gtk_window_set_decorated(win, FALSE);
    gtk_window_set_resizable(win, FALSE);
    gtk_window_set_skip_taskbar_hint(win, TRUE);
    gtk_window_set_skip_pager_hint(win, TRUE);
    gtk_window_set_keep_above(win, g_cfg.top_most);
    gtk_window_set_type_hint(win, GDK_WINDOW_TYPE_HINT_UTILITY);
    gtk_window_set_accept_focus(win, FALSE);
    gtk_window_set_focus_on_map(win, FALSE);
    gtk_widget_set_app_paintable(g_win, TRUE);

    GdkScreen *scr = gtk_widget_get_screen(g_win);
    GdkVisual *vis = gdk_screen_get_rgba_visual(scr);
    if (vis) gtk_widget_set_visual(g_win, vis);
    gtk_widget_set_opacity(g_win, glass() ? 0.82 : 1.0);

    g_area = gtk_drawing_area_new();
    gtk_widget_set_size_request(g_area, g_W, g_H);
    gtk_widget_add_events(g_area,
        GDK_BUTTON_PRESS_MASK | GDK_BUTTON_RELEASE_MASK |
        GDK_POINTER_MOTION_MASK | GDK_ENTER_NOTIFY_MASK | GDK_LEAVE_NOTIFY_MASK);
    gtk_container_add(GTK_CONTAINER(g_win), g_area);

    g_signal_connect(g_area, "draw", G_CALLBACK(on_draw), NULL);
    g_signal_connect(g_area, "button-press-event", G_CALLBACK(on_button_press), NULL);
    g_signal_connect(g_area, "button-release-event", G_CALLBACK(on_button_release), NULL);
    g_signal_connect(g_area, "motion-notify-event", G_CALLBACK(on_motion), NULL);
    g_signal_connect(g_area, "leave-notify-event", G_CALLBACK(on_leave), NULL);
    g_signal_connect(g_win, "delete-event", G_CALLBACK(on_delete), NULL);

    g_cursor_hand = gdk_cursor_new_for_display(gdk_display_get_default(), GDK_HAND2);
    g_cursor_arrow = gdk_cursor_new_for_display(gdk_display_get_default(), GDK_LEFT_PTR);

    int x = 16, y = 16;
    if (g_cfg.positioned) {
        x = g_cfg.x;
        y = g_cfg.y;
    }
    clamp_window(&x, &y, g_W, g_H);
    gtk_window_move(win, x, y);

    gtk_application_add_window(app, win);
    gtk_widget_show_all(g_win);

    on_sample(NULL);
    g_sampler_id = g_timeout_add((guint)g_cfg.update_ms, on_sample, NULL);
    g_tick_id = g_timeout_add(33, on_tick, NULL);
}
