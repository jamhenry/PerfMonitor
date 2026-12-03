// ============================================================================
//  main —— 应用入口（GtkApplication 自带单实例：重复启动会唤醒已有窗口）
// ============================================================================

#include "monitor.h"
#include <gtk/gtk.h>

static void on_activate(GtkApplication *app, gpointer data) {
    (void)data;
    ui_activate(app);
}

int main(int argc, char **argv) {
    GtkApplication *app =
        gtk_application_new("com.jamhenry.perfmonitor", G_APPLICATION_FLAGS_NONE);
    g_signal_connect(app, "activate", G_CALLBACK(on_activate), NULL);
    int rc = g_application_run(G_APPLICATION(app), argc, argv);
    g_object_unref(app);
    return rc;
}
