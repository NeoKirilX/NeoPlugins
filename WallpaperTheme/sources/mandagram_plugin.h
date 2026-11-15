#ifndef MANDAGRAM_PLUGIN_H
#define MANDAGRAM_PLUGIN_H

#include <stdint.h>
#include <stdbool.h>

#ifdef _WIN32
  #define PLUGIN_EXPORT __declspec(dllexport)
#else
  #define PLUGIN_EXPORT __attribute__((visibility("default")))
#endif

#define MANDAGRAM_PLUGIN_API_VERSION 1

#ifdef __cplusplus
extern "C" {
#endif

typedef struct HookParam {
    void* this_object;
    void** args;
    int32_t args_count;
    void* result;
    bool has_result;
} HookParam;

typedef void (*HookCallback)(HookParam* param, void* user_data);
typedef void (*ComposableFn)(void* composer, void* user_data);
typedef void (*ScopedComposableFn)(void* scope, void* composer, void* user_data);
typedef void (*UpdateCallback)(const char* update_json, void* user_data);
typedef void (*MessageSendBeforeCallback)(const char* message_json, void* user_data);
typedef void (*MessageSendAfterCallback)(const char* message_json, void* user_data);
typedef void (*MessageReceiveCallback)(const char* message_json, void* user_data);
typedef void (*ChatActionCallback)(void* user_data);
typedef void (*ClickCallback)(void* user_data);

typedef struct PluginMetadata {
    const char* name;
    const char* version;
    const char* author;
    const char* description;
    uint32_t    api_version;
} PluginMetadata;

typedef struct PluginApi {
    int32_t  (*register_hook)(const char* class_name, const char* method_name, const char* descriptor, HookCallback before_cb, HookCallback after_cb);
    void     (*log_info)(const char* tag, const char* msg);
    void     (*log_error)(const char* tag, const char* msg);
    int32_t  (*get_storage_dir)(const char* plugin_name, char* out_buf, int32_t max_len);
    int32_t  (*get_cache_dir)(const char* plugin_name, char* out_buf, int32_t max_len);
    int32_t  (*resolve_asset)(const char* plugin_name, const char* asset_name, char* out_buf, int32_t max_len);
    int64_t  (*get_current_user_id)(void);
    int64_t  (*get_active_chat_id)(void);
    int32_t  (*execute_tdlib_query)(const char* json, char* out_buf, int32_t max_len);

    void*    (*create_composable_lambda)(ComposableFn cb, void* user_data);
    void*    (*create_scoped_lambda)(ScopedComposableFn cb, void* user_data);
    void     (*replace_composable)(HookParam* param, ComposableFn cb, void* user_data);
    void     (*composer_start_group)(void* composer, int32_t key);
    void     (*composer_end_group)(void* composer);
    void*    (*composer_get_remembered)(void* composer);
    void     (*composer_set_remembered)(void* composer, void* val);
    bool     (*composer_is_skipping)(void* composer);

    int32_t  (*register_update_hook)(UpdateCallback cb, void* user_data);
    int32_t  (*register_message_send_hook)(MessageSendBeforeCallback before_cb, MessageSendAfterCallback after_cb, uintptr_t user_data);
    int32_t  (*register_message_receive_hook)(MessageReceiveCallback cb, void* user_data);
    int32_t  (*register_chat_action)(const char* id, const char* label, ChatActionCallback click_cb, void* user_data);

    void*    (*get_object_field)(void* obj, const char* field_name);
    void     (*set_object_field)(void* obj, const char* field_name, void* val);
    int32_t  (*get_int_field)(void* obj, const char* field_name);
    void     (*set_int_field)(void* obj, const char* field_name, int32_t val);
    int64_t  (*get_long_field)(void* obj, const char* field_name);
    void     (*set_long_field)(void* obj, const char* field_name, int64_t val);
    bool     (*get_bool_field)(void* obj, const char* field_name);
    void     (*set_bool_field)(void* obj, const char* field_name, bool val);
    int32_t  (*get_string_utf)(void* jstr, char* out_buf, int32_t max_len);
    void*    (*create_string_utf)(const char* str);
    void*    (*get_attached_field)(void* obj, const char* key);
    void     (*set_attached_field)(void* obj, const char* key, void* val);

    void*    (*get_state_value)(void* mutable_state);
    void     (*set_state_value)(void* mutable_state, void* value);

    void*    (*modifier_empty)(void);
    void*    (*modifier_size)(void* modifier, float width, float height);
    void*    (*modifier_width)(void* modifier, float width);
    void*    (*modifier_height)(void* modifier, float height);
    void*    (*modifier_fill_max_width)(void* modifier);
    void*    (*modifier_fill_max_height)(void* modifier);
    void*    (*modifier_padding)(void* modifier, float start, float top, float end, float bottom);
    void*    (*modifier_background)(void* modifier, uint32_t argb, float shape_corner_radius);
    void*    (*modifier_border)(void* modifier, float width, uint32_t argb, float shape_corner_radius);
    void*    (*modifier_clickable)(void* modifier, ClickCallback on_click, void* user_data);
    void*    (*modifier_weight)(void* modifier, void* row_col_scope, float weight);

    void     (*compose_row)(void* composer, void* modifier, ComposableFn content, void* user_data);
    void     (*compose_column)(void* composer, void* modifier, ComposableFn content, void* user_data);
    void     (*compose_box)(void* composer, void* modifier, ComposableFn content, void* user_data);
    void     (*compose_spacer)(void* composer, void* modifier);
    void     (*compose_text)(void* composer, void* modifier, const char* text, uint32_t color, float font_size, bool is_bold, int32_t max_lines);
    void     (*compose_image)(void* composer, void* modifier, void* image_bitmap);
    void*    (*get_avatar_bitmap)(const char* path);

    int32_t  (*get_setting)(const char* plugin_name, const char* key, char* out_buf, int32_t max_len);
} PluginApi;

PLUGIN_EXPORT const PluginMetadata* mandagram_plugin_metadata(void);
PLUGIN_EXPORT const char* mandagram_plugin_settings(void);
PLUGIN_EXPORT bool mandagram_plugin_init(const PluginApi* api);

#ifdef __cplusplus
}
#endif

#endif
