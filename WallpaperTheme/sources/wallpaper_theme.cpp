#include "mandagram_plugin.h"
#include "monet_wallpaper_engine_bytes.h"

#include <string>
#include <vector>
#include <mutex>
#include <cstring>
#include <cstdio>
#include <cstdlib>
#include <atomic>
#include <thread>
#include <chrono>
#include <condition_variable>
#include <fstream>
#include <sstream>
#include <sys/stat.h>

#if defined(_WIN32)
  #include <windows.h>
  #include <direct.h>
  #define mkdir_cross(d) _mkdir(d)
#else
  #include <dlfcn.h>
  #include <unistd.h>
  #define mkdir_cross(d) mkdir(d, 0755)
#endif

#include <jni.h>

static const char* TAG = "WallpaperTheme";

static const PluginMetadata s_metadata = {
    "WallpaperTheme",
    "1.2.0",
    "@NeoKirilX & @NeoPlugins",
    "динамическая тема material 3 monet из обоев рабочего стола",
    MANDAGRAM_PLUGIN_API_VERSION,
    1,
    SETTINGS_PROVIDER_DECLARATIVE_JSON,
    0
};

extern "C" PLUGIN_EXPORT const PluginMetadata* mandagram_plugin_metadata(void) {
    return &s_metadata;
}

static const PluginApi* g_api = nullptr;
static jobject g_class_loader = nullptr;
static std::mutex g_loader_mutex;
static std::atomic<bool> g_running{false};
static std::thread g_watcher_thread;
static std::condition_variable g_cv;
static std::mutex g_cv_mutex;
static std::mutex g_sync_mutex;

static std::string g_style = "tonal_spot";
static bool        g_amoled = true;
static bool        g_chroma_boost = true;
static double      g_target_chroma = 55.0;
static double      g_contrast_level = 0.0;
static bool        g_extended_fidelity = false;
static std::string g_theme_mode = "auto";
static std::string g_wallpaper_mode = "auto";
static std::string g_custom_wallpaper_path = "";
static bool        g_custom_color_override = false;
static std::string g_custom_seed_color = "#6750A4";
static bool        g_watcher_enabled = true;
static double      g_check_interval_sec = 3.0;
static bool        g_notify_on_change = true;

static const char* s_schema_json = R"JSON({
  "schema_version": 1,
  "plugin_id": "monet_wallpaper",
  "title": "Настройки WallpaperTheme",
  "groups": [
    {
      "id": "palette_style",
      "header": "Стиль и палитра Material 3",
      "footer": "Алгоритм генерации палитры Material You из доминантных цветов обоев.",
      "items": [
        {
          "type": "select",
          "key": "style",
          "title": "Алгоритм палитры",
          "subtitle": "Цветовая схема Material Kolor",
          "icon": "palette",
          "default": "tonal_spot",
          "options": [
            { "label": "Tonal Spot (M3 Стандарт)", "value": "tonal_spot" },
            { "label": "Vibrant (Сочный / Яркий)", "value": "vibrant" },
            { "label": "Expressive (Выразительный)", "value": "expressive" },
            { "label": "Fidelity (Точный оттенок обоев)", "value": "fidelity" },
            { "label": "Content (Чистый цвет контента)", "value": "content" },
            { "label": "Rainbow (Радужный спектр)", "value": "rainbow" },
            { "label": "Fruit Salad (Фруктовый салат)", "value": "fruit_salad" },
            { "label": "Monochrome (Монохром / ЧБ)", "value": "monochrome" },
            { "label": "Neutral (Спокойный нейтральный)", "value": "neutral" }
          ]
        },
        {
          "type": "slider",
          "key": "contrast_level",
          "title": "Уровень контрастности",
          "subtitle": "-1.0 мягкий, 0.0 стандарт, +1.0 высокий контраст",
          "icon": "contrast",
          "min": -1.0,
          "max": 1.0,
          "step": 0.1,
          "unit": "",
          "default": 0.0
        },
        {
          "type": "switch",
          "key": "extended_fidelity",
          "title": "Расширенная точность",
          "subtitle": "Сохраняет тонкие цветовые нюансы сложных обоев",
          "icon": "auto_awesome",
          "default": false
        }
      ]
    },
    {
      "id": "display_surfaces",
      "header": "Отображение и фон",
      "items": [
        {
          "type": "switch",
          "key": "amoled",
          "title": "AMOLED чистый черный фон",
          "subtitle": "Глубокий #000000 для темных фонов и поверхностей чата",
          "icon": "dark_mode",
          "default": true
        },
        {
          "type": "segmented",
          "key": "theme_mode",
          "title": "Режим темы",
          "subtitle": "Принудительный темный/светлый режим или следование клиенту",
          "icon": "brightness_medium",
          "default": "auto",
          "options": [
            { "label": "Авто (клиент)", "value": "auto" },
            { "label": "Всегда темная", "value": "dark" },
            { "label": "Всегда светлая", "value": "light" }
          ]
        }
      ]
    },
    {
      "id": "color_boost",
      "header": "Насыщенность и пользовательский цвет",
      "footer": "Позволяет насытить тусклые обои или вручную задать базовый цвет.",
      "items": [
        {
          "type": "switch",
          "key": "chroma_boost",
          "title": "Chroma Boost (Усиление насыщенности)",
          "subtitle": "Автоматически поднимает насыщенность бледных обоев",
          "icon": "flare",
          "default": true
        },
        {
          "type": "slider",
          "key": "target_chroma",
          "title": "Порог насыщенности",
          "subtitle": "Минимальная насыщенность HCT при включенном Chroma Boost",
          "icon": "tune",
          "min": 30.0,
          "max": 120.0,
          "step": 5.0,
          "unit": "",
          "default": 55.0
        },
        {
          "type": "switch",
          "key": "custom_color_override",
          "title": "Использовать свой цвет вместо обоев",
          "subtitle": "Игнорировать рабочий стол и строить палитру из выбранного цвета",
          "icon": "colorize",
          "default": false
        },
        {
          "type": "color",
          "key": "custom_seed_color",
          "title": "Пользовательский цвет",
          "subtitle": "Базовый цвет темы в формате #HEX",
          "icon": "format_color_fill",
          "default": "#6750A4"
        }
      ]
    },
    {
      "id": "wallpaper_source",
      "header": "Источник обоев рабочего стола",
      "footer": "Поддерживает Hyprland, SWWW, SwayBG, WBG, Quickshell, Nitrogen, Feh, KDE, GNOME, Cosmic, XFCE и Windows SPI.",
      "items": [
        {
          "type": "segmented",
          "key": "wallpaper_mode",
          "title": "Режим обнаружения",
          "subtitle": "Автоматический опрос системы или указание конкретного файла",
          "icon": "wallpaper",
          "default": "auto",
          "options": [
            { "label": "Автоопределение", "value": "auto" },
            { "label": "Указать файл", "value": "manual" }
          ]
        },
        {
          "type": "file",
          "key": "custom_wallpaper_path",
          "title": "Файл обоев (ручной режим)",
          "subtitle": "Путь к изображению (JPEG, PNG, WEBP, BMP)",
          "icon": "image",
          "is_directory": false,
          "extensions": ["jpg", "jpeg", "png", "webp", "bmp"],
          "default": ""
        }
      ]
    },
    {
      "id": "watcher",
      "header": "Автоматическое отслеживание",
      "items": [
        {
          "type": "switch",
          "key": "watcher_enabled",
          "title": "Фоновый наблюдатель",
          "subtitle": "Автоматически перекрашивать MandaGram при смене обоев",
          "icon": "sync",
          "default": true
        },
        {
          "type": "slider",
          "key": "check_interval_sec",
          "title": "Интервал проверки обоев",
          "subtitle": "Период опроса файла (в секундах)",
          "icon": "timer",
          "min": 1.0,
          "max": 30.0,
          "step": 1.0,
          "unit": " сек",
          "default": 3.0
        },
        {
          "type": "switch",
          "key": "notify_on_change",
          "title": "Уведомления в интерфейсе",
          "subtitle": "Показывать всплывающее сообщение при смене палитры",
          "icon": "notifications",
          "default": true
        }
      ]
    },
    {
      "id": "actions",
      "header": "Управление и сервис",
      "items": [
        {
          "type": "button_row",
          "buttons": [
            {
              "id": "sync_now",
              "label": "Обновить сейчас",
              "style": "filled",
              "icon": "refresh",
              "action": "sync_theme"
            },
            {
              "id": "reset_btn",
              "label": "Сбросить настройки",
              "style": "outlined",
              "icon": "restart_alt",
              "action": "reset_settings"
            },
            {
              "id": "reload_btn",
              "label": "Перезагрузить плагин",
              "style": "tonal",
              "icon": "sync",
              "action": "plugin_reload"
            },
            {
              "id": "restart_app",
              "label": "Перезапуск MandaGram",
              "style": "destructive",
              "icon": "power_settings_new",
              "action": "system_restart"
            }
          ]
        }
      ]
    }
  ]
})JSON";

extern "C" PLUGIN_EXPORT const char* mandagram_plugin_get_settings_schema(void) {
    return s_schema_json;
}

#if defined(_WIN32)
typedef jint (JNICALL *GetCreatedJavaVMs_t)(JavaVM**, jsize, jsize*);
static JavaVM* get_jvm() {
    HMODULE hJvm = GetModuleHandleA("jvm.dll");
    if (!hJvm) {
        hJvm = LoadLibraryA("jvm.dll");
    }
    if (!hJvm) return nullptr;
    GetCreatedJavaVMs_t fn = (GetCreatedJavaVMs_t)GetProcAddress(hJvm, "JNI_GetCreatedJavaVMs");
    if (!fn) return nullptr;
    JavaVM* vms[2] = {nullptr};
    jsize count = 0;
    if (fn(vms, 2, &count) == 0 && count > 0) {
        return vms[0];
    }
    return nullptr;
}
#else
typedef jint (*GetCreatedJavaVMs_t)(JavaVM**, jsize, jsize*);
static JavaVM* get_jvm() {
    void* handle = dlopen("libjvm.so", RTLD_NOLOAD);
    if (!handle) {
        handle = dlopen("libjvm.so", RTLD_LAZY);
    }
    if (!handle) return nullptr;
    GetCreatedJavaVMs_t fn = (GetCreatedJavaVMs_t)dlsym(handle, "JNI_GetCreatedJavaVMs");
    if (!fn) return nullptr;
    JavaVM* vms[2] = {nullptr};
    jsize count = 0;
    if (fn(vms, 2, &count) == 0 && count > 0) {
        return vms[0];
    }
    return nullptr;
}
#endif

static JNIEnv* get_jni_env(bool* attached_out) {
    if (attached_out) *attached_out = false;
    JavaVM* jvm = get_jvm();
    if (!jvm) return nullptr;
    JNIEnv* env = nullptr;
    jint res = jvm->GetEnv((void**)&env, JNI_VERSION_1_8);
    if (res == JNI_EDETACHED) {
        if (jvm->AttachCurrentThread((void**)&env, nullptr) == 0) {
            if (attached_out) *attached_out = true;
            return env;
        }
        return nullptr;
    }
    if (res == JNI_OK) {
        return env;
    }
    return nullptr;
}

static void detach_jni_env() {
    JavaVM* jvm = get_jvm();
    if (jvm) {
        jvm->DetachCurrentThread();
    }
}

static jclass find_app_class(JNIEnv* env, const char* class_name) {
    if (!env) return nullptr;
    std::string dotted(class_name);
    for (char& c : dotted) {
        if (c == '/') c = '.';
    }
    std::lock_guard<std::mutex> lock(g_loader_mutex);
    if (g_class_loader) {
        jclass clsLoader = env->GetObjectClass(g_class_loader);
        jmethodID midLoadClass = env->GetMethodID(clsLoader, "loadClass", "(Ljava/lang/String;)Ljava/lang/Class;");
        if (midLoadClass) {
            jstring jName = env->NewStringUTF(dotted.c_str());
            jclass cls = (jclass)env->CallObjectMethod(g_class_loader, midLoadClass, jName);
            env->DeleteLocalRef(jName);
            if (!env->ExceptionCheck() && cls) {
                return cls;
            }
            env->ExceptionClear();
        }
    }
    std::string slashed(class_name);
    for (char& c : slashed) {
        if (c == '.') c = '/';
    }
    jclass cls = env->FindClass(slashed.c_str());
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
        return nullptr;
    }
    return cls;
}

static bool file_exists(const std::string& path) {
    if (path.empty()) return false;
    struct stat st;
    return (stat(path.c_str(), &st) == 0 && S_ISREG(st.st_mode));
}

static std::string trim(const std::string& str) {
    size_t first = str.find_first_not_of(" \t\r\n'\"");
    if (first == std::string::npos) return "";
    size_t last = str.find_last_not_of(" \t\r\n'\"");
    return str.substr(first, (last - first + 1));
}

#if !defined(_WIN32)
static std::string expand_home(const std::string& path) {
    if (path.empty()) return path;
    if (path[0] == '~') {
        const char* home = getenv("HOME");
        if (home) return std::string(home) + path.substr(1);
    }
    return path;
}

static std::string clean_uri(const std::string& uri) {
    std::string s = trim(uri);
    if (s.rfind("file://", 0) == 0) {
        s = s.substr(7);
    }
    return expand_home(s);
}

static std::string run_cmd(const char* cmd) {
    FILE* fp = popen(cmd, "r");
    if (!fp) return "";
    char buf[1024];
    std::string out;
    while (fgets(buf, sizeof(buf), fp)) {
        out += buf;
    }
    pclose(fp);
    return trim(out);
}
#endif

static std::string detect_wallpaper() {
#if defined(_WIN32)
    wchar_t wbuf[MAX_PATH];
    if (SystemParametersInfoW(SPI_GETDESKWALLPAPER, MAX_PATH, wbuf, 0)) {
        char cbuf[MAX_PATH * 4];
        int len = WideCharToMultiByte(CP_UTF8, 0, wbuf, -1, cbuf, sizeof(cbuf), nullptr, nullptr);
        if (len > 0) {
            std::string res(cbuf);
            if (file_exists(res)) return res;
        }
    }
    return "";
#else
    const char* home_env = getenv("HOME");
    std::string home = home_env ? home_env : "";

    std::string custom_conf = home + "/.config/mandagram/wallpaper_theme.conf";
    if (file_exists(custom_conf)) {
        std::ifstream ifs(custom_conf);
        std::string line;
        if (std::getline(ifs, line)) {
            std::string p = clean_uri(line);
            if (file_exists(p)) return p;
        }
    }

    std::string qs_path = home + "/.local/state/quickshell/user/generated/wallpaper/path.txt";
    if (file_exists(qs_path)) {
        std::ifstream ifs(qs_path);
        std::string line;
        if (std::getline(ifs, line)) {
            std::string p = clean_uri(line);
            if (file_exists(p)) return p;
        }
    }

    std::string ii_json = home + "/.config/illogical-impulse/config.json";
    if (file_exists(ii_json)) {
        std::ifstream ifs(ii_json);
        std::string line;
        while (std::getline(ifs, line)) {
            size_t idx = line.find("\"wallpaperPath\":");
            if (idx != std::string::npos) {
                size_t q1 = line.find('"', idx + 16);
                size_t q2 = (q1 != std::string::npos) ? line.find('"', q1 + 1) : std::string::npos;
                if (q1 != std::string::npos && q2 != std::string::npos) {
                    std::string p = clean_uri(line.substr(q1 + 1, q2 - q1 - 1));
                    if (file_exists(p)) return p;
                }
            }
        }
    }

    std::string wal_path = home + "/.cache/wal/wal";
    if (file_exists(wal_path)) {
        std::ifstream ifs(wal_path);
        std::string line;
        if (std::getline(ifs, line)) {
            std::string p = clean_uri(line);
            if (file_exists(p)) return p;
        }
    }

    std::string waypaper_ini = home + "/.config/waypaper/config.ini";
    if (file_exists(waypaper_ini)) {
        std::ifstream ifs(waypaper_ini);
        std::string line;
        while (std::getline(ifs, line)) {
            std::string t = trim(line);
            if (t.rfind("wallpaper", 0) == 0) {
                size_t eq = t.find('=');
                if (eq != std::string::npos) {
                    std::string p = clean_uri(t.substr(eq + 1));
                    if (file_exists(p)) return p;
                }
            }
        }
    }

    std::string swww_out = run_cmd("swww query 2>/dev/null");
    if (!swww_out.empty()) {
        size_t idx = swww_out.find("image: ");
        if (idx != std::string::npos) {
            std::string p = clean_uri(swww_out.substr(idx + 7));
            size_t nl = p.find_first_of("\r\n");
            if (nl != std::string::npos) p = p.substr(0, nl);
            if (file_exists(p)) return p;
        }
    }

    std::string swaybg_out = run_cmd("pgrep -a swaybg 2>/dev/null");
    if (!swaybg_out.empty()) {
        size_t idx = swaybg_out.find("-i ");
        if (idx != std::string::npos) {
            std::string p = clean_uri(swaybg_out.substr(idx + 3));
            size_t sp = p.find(' ');
            if (sp != std::string::npos) p = p.substr(0, sp);
            if (file_exists(p)) return p;
        }
    }

    std::string wbg_out = run_cmd("pgrep -a wbg 2>/dev/null");
    if (!wbg_out.empty()) {
        size_t sp = wbg_out.find(' ');
        if (sp != std::string::npos) {
            std::string p = clean_uri(wbg_out.substr(sp + 1));
            size_t nl = p.find_first_of("\r\n");
            if (nl != std::string::npos) p = p.substr(0, nl);
            if (file_exists(p)) return p;
        }
    }

    std::string hyprpaper_active = run_cmd("hyprctl hyprpaper listactive 2>/dev/null");
    if (!hyprpaper_active.empty()) {
        size_t eq = hyprpaper_active.find('=');
        if (eq != std::string::npos) {
            std::string p = clean_uri(hyprpaper_active.substr(eq + 1));
            size_t nl = p.find_first_of("\r\n");
            if (nl != std::string::npos) p = p.substr(0, nl);
            if (file_exists(p)) return p;
        }
    }

    std::string hyprpaper_conf = home + "/.config/hypr/hyprpaper.conf";
    if (file_exists(hyprpaper_conf)) {
        std::ifstream ifs(hyprpaper_conf);
        std::string line;
        while (std::getline(ifs, line)) {
            std::string t = trim(line);
            if (t.empty() || t[0] == '#') continue;
            size_t eq = t.find('=');
            if (eq != std::string::npos) {
                std::string key = trim(t.substr(0, eq));
                std::string val = trim(t.substr(eq + 1));
                if (key == "path" || key == "preload") {
                    std::string p = clean_uri(val);
                    if (file_exists(p)) return p;
                } else if (key == "wallpaper") {
                    size_t comma = val.find(',');
                    std::string p = (comma != std::string::npos) ? val.substr(comma + 1) : val;
                    p = clean_uri(p);
                    if (file_exists(p)) return p;
                }
            }
        }
    }

    std::string hypr_lock = home + "/.config/hypr/hyprlock.conf";
    if (file_exists(hypr_lock)) {
        std::ifstream ifs(hypr_lock);
        std::string line;
        while (std::getline(ifs, line)) {
            std::string t = trim(line);
            if (t.rfind("path", 0) == 0) {
                size_t eq = t.find('=');
                if (eq != std::string::npos) {
                    std::string p = clean_uri(t.substr(eq + 1));
                    if (file_exists(p)) return p;
                }
            }
        }
    }

    std::string kde_conf = home + "/.config/plasma-org.kde.plasma.desktop-appletsrc";
    if (file_exists(kde_conf)) {
        std::ifstream ifs(kde_conf);
        std::string line;
        while (std::getline(ifs, line)) {
            std::string t = trim(line);
            if (t.rfind("Image=", 0) == 0) {
                std::string p = clean_uri(t.substr(6));
                if (file_exists(p)) return p;
            } else if (t.rfind("usersWallpapers=", 0) == 0) {
                std::string p = clean_uri(t.substr(16));
                if (file_exists(p)) return p;
            }
        }
    }

    std::string cosmic_path = home + "/.config/cosmic/com.system76.CosmicBackground/v1/all";
    if (file_exists(cosmic_path)) {
        std::ifstream ifs(cosmic_path);
        std::string line;
        while (std::getline(ifs, line)) {
            size_t idx = line.find("(source: Path(\"");
            if (idx != std::string::npos) {
                size_t q2 = line.find('"', idx + 15);
                if (q2 != std::string::npos) {
                    std::string p = clean_uri(line.substr(idx + 15, q2 - idx - 15));
                    if (file_exists(p)) return p;
                }
            }
        }
    }

    std::string gnome_dark = run_cmd("gsettings get org.gnome.desktop.background picture-uri-dark 2>/dev/null");
    if (!gnome_dark.empty()) {
        std::string p = clean_uri(gnome_dark);
        if (file_exists(p)) return p;
    }
    std::string gnome_light = run_cmd("gsettings get org.gnome.desktop.background picture-uri 2>/dev/null");
    if (!gnome_light.empty()) {
        std::string p = clean_uri(gnome_light);
        if (file_exists(p)) return p;
    }

    std::string xfce_out = run_cmd("xfconf-query -c xfce4-desktop -p /backdrop/screen0/monitor0/workspace0/last-image 2>/dev/null");
    if (!xfce_out.empty()) {
        std::string p = clean_uri(xfce_out);
        if (file_exists(p)) return p;
    }

    std::string lxqt_conf = home + "/.config/pcmanfm-qt/default/settings.conf";
    if (file_exists(lxqt_conf)) {
        std::ifstream ifs(lxqt_conf);
        std::string line;
        while (std::getline(ifs, line)) {
            std::string t = trim(line);
            if (t.rfind("wallpaper=", 0) == 0) {
                std::string p = clean_uri(t.substr(10));
                if (file_exists(p)) return p;
            }
        }
    }

    std::string fehbg = home + "/.fehbg";
    if (file_exists(fehbg)) {
        std::ifstream ifs(fehbg);
        std::string line;
        while (std::getline(ifs, line)) {
            size_t q1 = line.find('\'');
            size_t q2 = (q1 != std::string::npos) ? line.rfind('\'') : std::string::npos;
            if (q1 != std::string::npos && q2 != std::string::npos && q2 > q1) {
                std::string p = clean_uri(line.substr(q1 + 1, q2 - q1 - 1));
                if (file_exists(p)) return p;
            }
        }
    }

    std::string nitrogen_cfg = home + "/.config/nitrogen/bg-saved.cfg";
    if (file_exists(nitrogen_cfg)) {
        std::ifstream ifs(nitrogen_cfg);
        std::string line;
        while (std::getline(ifs, line)) {
            std::string t = trim(line);
            if (t.rfind("file=", 0) == 0) {
                std::string p = clean_uri(t.substr(5));
                if (file_exists(p)) return p;
            }
        }
    }

    std::string hypr_default_jpg = home + "/.config/hypr/wallpaper.jpg";
    if (file_exists(hypr_default_jpg)) return hypr_default_jpg;

    std::string hypr_default_png = home + "/.config/hypr/wallpaper.png";
    if (file_exists(hypr_default_png)) return hypr_default_png;

    std::string default_bg = home + "/.wallpaper";
    if (file_exists(default_bg)) return default_bg;

    return "";
#endif
}

static std::string get_primary_config_path() {
    if (g_api && g_api->get_storage_dir) {
        char buf[1024] = {0};
        int32_t len = g_api->get_storage_dir("monet_wallpaper", buf, sizeof(buf) - 1);
        if (len > 0) {
            std::string dir(buf);
            return dir + "/config.ini";
        }
    }
    const char* home_env = getenv("HOME");
    std::string home = home_env ? home_env : "";
    return home + "/.config/mandagram/monet_theme.conf";
}

static void parse_ini_stream(std::istream& is) {
    std::string line;
    while (std::getline(is, line)) {
        std::string t = trim(line);
        if (t.empty() || t[0] == '#' || t[0] == ';') continue;
        size_t eq = t.find('=');
        if (eq == std::string::npos) continue;
        std::string k = trim(t.substr(0, eq));
        std::string v = trim(t.substr(eq + 1));

        if (k == "style") g_style = v;
        else if (k == "amoled") g_amoled = (v == "true" || v == "1");
        else if (k == "chroma_boost") g_chroma_boost = (v == "true" || v == "1");
        else if (k == "target_chroma") g_target_chroma = atof(v.c_str());
        else if (k == "contrast_level") g_contrast_level = atof(v.c_str());
        else if (k == "extended_fidelity") g_extended_fidelity = (v == "true" || v == "1");
        else if (k == "theme_mode") g_theme_mode = v;
        else if (k == "wallpaper_mode") g_wallpaper_mode = v;
        else if (k == "custom_wallpaper_path") g_custom_wallpaper_path = v;
        else if (k == "custom_color_override") g_custom_color_override = (v == "true" || v == "1");
        else if (k == "custom_seed_color") g_custom_seed_color = v;
        else if (k == "watcher_enabled") g_watcher_enabled = (v == "true" || v == "1");
        else if (k == "check_interval_sec") g_check_interval_sec = atof(v.c_str());
        else if (k == "notify_on_change") g_notify_on_change = (v == "true" || v == "1");
    }
}

static void load_theme_config() {
    if (g_api && g_api->get_setting_string && g_api->get_setting_bool) {
        g_style = g_api->get_setting_string("style", g_style.c_str());
        g_amoled = g_api->get_setting_bool("amoled", g_amoled);
        g_chroma_boost = g_api->get_setting_bool("chroma_boost", g_chroma_boost);
        if (g_api->get_setting_double) {
            g_target_chroma = g_api->get_setting_double("target_chroma", g_target_chroma);
            g_contrast_level = g_api->get_setting_double("contrast_level", g_contrast_level);
            g_check_interval_sec = g_api->get_setting_double("check_interval_sec", g_check_interval_sec);
        }
        g_extended_fidelity = g_api->get_setting_bool("extended_fidelity", g_extended_fidelity);
        g_theme_mode = g_api->get_setting_string("theme_mode", g_theme_mode.c_str());
        g_wallpaper_mode = g_api->get_setting_string("wallpaper_mode", g_wallpaper_mode.c_str());
        g_custom_wallpaper_path = g_api->get_setting_string("custom_wallpaper_path", g_custom_wallpaper_path.c_str());
        g_custom_color_override = g_api->get_setting_bool("custom_color_override", g_custom_color_override);
        g_custom_seed_color = g_api->get_setting_string("custom_seed_color", g_custom_seed_color.c_str());
        g_watcher_enabled = g_api->get_setting_bool("watcher_enabled", g_watcher_enabled);
        g_notify_on_change = g_api->get_setting_bool("notify_on_change", g_notify_on_change);
    }

    std::string primary_path = get_primary_config_path();
    if (file_exists(primary_path)) {
        std::ifstream ifs(primary_path);
        parse_ini_stream(ifs);
    }

    const char* home_env = getenv("HOME");
    std::string home = home_env ? home_env : "";
    std::string fallback_conf = home + "/.config/mandagram/monet_theme.conf";
    if (primary_path != fallback_conf && file_exists(fallback_conf)) {
        std::ifstream ifs(fallback_conf);
        parse_ini_stream(ifs);
    }
}

static void save_theme_config() {
    std::string primary_path = get_primary_config_path();
    size_t last_slash = primary_path.find_last_of("/\\");
    if (last_slash != std::string::npos) {
        std::string dir = primary_path.substr(0, last_slash);
        mkdir_cross(dir.c_str());
    }

    std::ofstream ofs(primary_path);
    if (ofs.is_open()) {
        ofs << "style=" << g_style << "\n";
        ofs << "contrast_level=" << g_contrast_level << "\n";
        ofs << "extended_fidelity=" << (g_extended_fidelity ? "true" : "false") << "\n";
        ofs << "amoled=" << (g_amoled ? "true" : "false") << "\n";
        ofs << "theme_mode=" << g_theme_mode << "\n";
        ofs << "chroma_boost=" << (g_chroma_boost ? "true" : "false") << "\n";
        ofs << "target_chroma=" << g_target_chroma << "\n";
        ofs << "custom_color_override=" << (g_custom_color_override ? "true" : "false") << "\n";
        ofs << "custom_seed_color=" << g_custom_seed_color << "\n";
        ofs << "wallpaper_mode=" << g_wallpaper_mode << "\n";
        ofs << "custom_wallpaper_path=" << g_custom_wallpaper_path << "\n";
        ofs << "watcher_enabled=" << (g_watcher_enabled ? "true" : "false") << "\n";
        ofs << "check_interval_sec=" << g_check_interval_sec << "\n";
        ofs << "notify_on_change=" << (g_notify_on_change ? "true" : "false") << "\n";
    }

    const char* home_env = getenv("HOME");
    if (home_env) {
        std::string fallback_dir = std::string(home_env) + "/.config/mandagram";
        mkdir_cross(fallback_dir.c_str());
        std::string fallback_conf = fallback_dir + "/monet_theme.conf";
        if (primary_path != fallback_conf) {
            std::ofstream fofs(fallback_conf);
            if (fofs.is_open()) {
                fofs << "style=" << g_style << "\n";
                fofs << "amoled=" << (g_amoled ? "true" : "false") << "\n";
                fofs << "chroma_boost=" << (g_chroma_boost ? "true" : "false") << "\n";
            }
        }
    }
}

static int sync_wallpaper_theme() {
    std::lock_guard<std::mutex> lock(g_sync_mutex);
    load_theme_config();

    bool attached = false;
    JNIEnv* env = get_jni_env(&attached);
    if (!env) return 0;

    std::string wp;
    if (g_custom_color_override) {
        wp = "custom_color";
    } else if (g_wallpaper_mode == "manual" && !g_custom_wallpaper_path.empty()) {
        wp = g_custom_wallpaper_path;
    } else {
        wp = detect_wallpaper();
    }

    if (wp.empty()) {
        if (attached) detach_jni_env();
        return 0;
    }

    jclass clsHelper = find_app_class(env, "com.mandagram.plugin.monet.MonetWallpaperEngine");
    if (!clsHelper) {
        if (attached) detach_jni_env();
        return 0;
    }

    jint color = 0;

    jmethodID midFull = env->GetStaticMethodID(
        clsHelper,
        "updateThemeFull",
        "(Ljava/lang/String;Ljava/lang/String;ZZDDZLjava/lang/String;ZLjava/lang/String;)I"
    );
    if (env->ExceptionCheck()) {
        env->ExceptionClear();
    }

    if (midFull) {
        jstring jPath = env->NewStringUTF(wp.c_str());
        jstring jStyle = env->NewStringUTF(g_style.c_str());
        jstring jThemeMode = env->NewStringUTF(g_theme_mode.c_str());
        jstring jCustomColor = env->NewStringUTF(g_custom_seed_color.c_str());

        color = env->CallStaticIntMethod(
            clsHelper,
            midFull,
            jPath,
            jStyle,
            (jboolean)g_amoled,
            (jboolean)g_chroma_boost,
            (jdouble)g_target_chroma,
            (jdouble)g_contrast_level,
            (jboolean)g_extended_fidelity,
            jThemeMode,
            (jboolean)g_custom_color_override,
            jCustomColor
        );

        env->DeleteLocalRef(jPath);
        env->DeleteLocalRef(jStyle);
        env->DeleteLocalRef(jThemeMode);
        env->DeleteLocalRef(jCustomColor);
    } else {
        jmethodID midUpdate = env->GetStaticMethodID(
            clsHelper,
            "updateTheme",
            "(Ljava/lang/String;Ljava/lang/String;ZZ)I"
        );
        if (env->ExceptionCheck()) {
            env->ExceptionClear();
        }

        if (midUpdate) {
            jstring jPath = env->NewStringUTF(wp.c_str());
            jstring jStyle = env->NewStringUTF(g_style.c_str());
            color = env->CallStaticIntMethod(
                clsHelper,
                midUpdate,
                jPath,
                jStyle,
                (jboolean)g_amoled,
                (jboolean)g_chroma_boost
            );
            env->DeleteLocalRef(jPath);
            env->DeleteLocalRef(jStyle);
        }
    }

    if (env->ExceptionCheck()) {
        env->ExceptionClear();
    }
    if (attached) detach_jni_env();

    if (g_api && color != 0) {
        char log_buf[512];
        snprintf(
            log_buf,
            sizeof(log_buf),
            "палитра monet обновлена: стиль=%s amoled=%d contrast=%.1f color=0x%08X источник=%s",
            g_style.c_str(),
            g_amoled ? 1 : 0,
            g_contrast_level,
            (unsigned int)color,
            wp.c_str()
        );
        g_api->log_info(TAG, log_buf);

        if (g_notify_on_change && g_api->show_bulletin) {
            char notify_buf[128];
            snprintf(notify_buf, sizeof(notify_buf), "Тема обновлена (0x%06X, %s)", ((unsigned int)color) & 0xFFFFFF, g_style.c_str());
            g_api->show_bulletin(notify_buf, 0);
        }
    }
    return (int)color;
}

extern "C" PLUGIN_EXPORT void mandagram_plugin_on_setting_changed(const char* key, const char* new_value_json) {
    if (!key || !new_value_json) return;

    std::string val(new_value_json);
    if (val.size() >= 2 && val.front() == '"' && val.back() == '"') {
        val = val.substr(1, val.size() - 2);
    }

    if (strcmp(key, "style") == 0) {
        g_style = val;
    } else if (strcmp(key, "contrast_level") == 0) {
        g_contrast_level = atof(val.c_str());
    } else if (strcmp(key, "extended_fidelity") == 0) {
        g_extended_fidelity = (val == "true" || val == "1");
    } else if (strcmp(key, "amoled") == 0) {
        g_amoled = (val == "true" || val == "1");
    } else if (strcmp(key, "theme_mode") == 0) {
        g_theme_mode = val;
    } else if (strcmp(key, "chroma_boost") == 0) {
        g_chroma_boost = (val == "true" || val == "1");
    } else if (strcmp(key, "target_chroma") == 0) {
        g_target_chroma = atof(val.c_str());
    } else if (strcmp(key, "custom_color_override") == 0) {
        g_custom_color_override = (val == "true" || val == "1");
    } else if (strcmp(key, "custom_seed_color") == 0) {
        g_custom_seed_color = val;
    } else if (strcmp(key, "wallpaper_mode") == 0) {
        g_wallpaper_mode = val;
    } else if (strcmp(key, "custom_wallpaper_path") == 0) {
        g_custom_wallpaper_path = val;
    } else if (strcmp(key, "watcher_enabled") == 0) {
        g_watcher_enabled = (val == "true" || val == "1");
    } else if (strcmp(key, "check_interval_sec") == 0) {
        g_check_interval_sec = atof(val.c_str());
        if (g_check_interval_sec < 1.0) g_check_interval_sec = 1.0;
    } else if (strcmp(key, "notify_on_change") == 0) {
        g_notify_on_change = (val == "true" || val == "1");
    } else if (strcmp(key, "sync_theme") == 0) {
        sync_wallpaper_theme();
        return;
    } else if (strcmp(key, "reset_settings") == 0) {
        mandagram_plugin_on_settings_reset();
        return;
    }

    save_theme_config();
    sync_wallpaper_theme();
}

extern "C" PLUGIN_EXPORT void mandagram_plugin_on_settings_reset(void) {
    g_style = "tonal_spot";
    g_amoled = true;
    g_chroma_boost = true;
    g_target_chroma = 55.0;
    g_contrast_level = 0.0;
    g_extended_fidelity = false;
    g_theme_mode = "auto";
    g_wallpaper_mode = "auto";
    g_custom_wallpaper_path = "";
    g_custom_color_override = false;
    g_custom_seed_color = "#6750A4";
    g_watcher_enabled = true;
    g_check_interval_sec = 3.0;
    g_notify_on_change = true;

    save_theme_config();
    sync_wallpaper_theme();

    if (g_api && g_api->show_bulletin) {
        g_api->show_bulletin("Настройки темы сброшены", 0);
    }
}

static void watcher_loop() {
    std::string last_path;
    time_t last_mtime = 0;
    while (g_running.load()) {
        {
            std::unique_lock<std::mutex> lk(g_cv_mutex);
            int ms = (int)(g_check_interval_sec * 1000);
            if (ms < 500) ms = 500;
            g_cv.wait_for(lk, std::chrono::milliseconds(ms), []{ return !g_running.load(); });
        }
        if (!g_running.load()) break;
        if (!g_watcher_enabled) continue;
        if (g_custom_color_override) continue;

        std::string cur_path = (g_wallpaper_mode == "manual" && !g_custom_wallpaper_path.empty())
            ? g_custom_wallpaper_path
            : detect_wallpaper();

        if (cur_path.empty()) continue;
        struct stat st;
        if (stat(cur_path.c_str(), &st) != 0) continue;
        if (cur_path != last_path || st.st_mtime != last_mtime) {
            last_path = cur_path;
            last_mtime = st.st_mtime;
            sync_wallpaper_theme();
        }
    }
}

static void stop_watcher() {
    g_running.store(false);
    g_cv.notify_all();
    if (g_watcher_thread.joinable()) {
        g_watcher_thread.join();
    }
}

extern "C" PLUGIN_EXPORT bool mandagram_plugin_init(const PluginApi* api) {
    if (!api) return false;
    g_api = api;

    g_api->log_info(TAG, "инициализация WallpaperTheme v1.2.0");

    load_theme_config();

    bool attached = false;
    JNIEnv* env = get_jni_env(&attached);
    if (!env) {
        g_api->log_error(TAG, "не удалось получить JNI Environment");
        return false;
    }

    jclass clsThread = env->FindClass("java/lang/Thread");
    if (!clsThread) {
        g_api->log_error(TAG, "класс java/lang/Thread не найден");
        if (attached) detach_jni_env();
        return false;
    }
    jmethodID midCurrentThread = env->GetStaticMethodID(clsThread, "currentThread", "()Ljava/lang/Thread;");
    jobject curThread = env->CallStaticObjectMethod(clsThread, midCurrentThread);
    jmethodID midGetContextClassLoader = env->GetMethodID(clsThread, "getContextClassLoader", "()Ljava/lang/ClassLoader;");
    jobject classLoader = env->CallObjectMethod(curThread, midGetContextClassLoader);
    if (!classLoader) {
        g_api->log_error(TAG, "не удалось получить ContextClassLoader");
        if (attached) detach_jni_env();
        return false;
    }

    {
        std::lock_guard<std::mutex> lock(g_loader_mutex);
        if (g_class_loader) {
            env->DeleteGlobalRef(g_class_loader);
        }
        g_class_loader = env->NewGlobalRef(classLoader);
    }

    jclass clsHelper = find_app_class(env, "com.mandagram.plugin.monet.MonetWallpaperEngine");
    if (!clsHelper) {
        clsHelper = env->DefineClass(
            "com/mandagram/plugin/monet/MonetWallpaperEngine",
            g_class_loader,
            (const jbyte*)s_monet_engine_class_bytes,
            (jsize)s_monet_engine_class_bytes_len
        );
        if (env->ExceptionCheck()) {
            env->ExceptionClear();
        }
    }

    if (!clsHelper) {
        g_api->log_error(TAG, "не удалось зарегистрировать MonetWallpaperEngine в JVM");
        if (attached) detach_jni_env();
        return false;
    }

    g_api->log_info(TAG, "MonetWallpaperEngine успешно загружен в JVM");

    sync_wallpaper_theme();

    g_running.store(true);
    g_watcher_thread = std::thread(watcher_loop);

    if (attached) detach_jni_env();

    g_api->log_info(TAG, "WallpaperTheme успешно инициализирован со всеми настройками");
    return true;
}

extern "C" PLUGIN_EXPORT void mandagram_plugin_deinit(void) {
    stop_watcher();
}

#if defined(_WIN32)
BOOL WINAPI DllMain(HINSTANCE hinstDLL, DWORD fdwReason, LPVOID lpReserved) {
    (void)hinstDLL;
    (void)lpReserved;
    if (fdwReason == DLL_PROCESS_DETACH) {
        stop_watcher();
    }
    return TRUE;
}
#else
__attribute__((destructor)) static void wallpaper_theme_on_unload() {
    stop_watcher();
}
#endif
