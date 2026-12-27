# PluginApi Reference (All 53 Slots)

Pinned engine revision: `259fc5a38b64a12c85121838278f78ee72541dfb` (x86_64 C ABI, **source matched, not runtime certified**).
Canonical header: [mandagram_plugin.h](../resources/mandagram_plugin.h).

## Global Contract Rules

- **No version/size negotiation, no `deinit`, no public `unregister`, no handle retain/release, no async scheduler.**
- **String input limits:** NUL-terminated UTF-8. Class/method/field/key/plugin names, descriptors, asset names, action ID/label, and avatar path are read in a **1024-byte window** (max 1023 bytes before NUL). Log `tag`: **1024 B**; log `msg`: **4096 B**. JSON, `create_string_utf`, and `compose_text` have no small fixed read limit — NUL termination is critical.
- **Output buffer contract (`out_buf`, `max_len`):** returns **copied byte count excluding NUL**, never required length. Writes NUL when `out_buf != NULL && max_len > 0`. Returns `0` for null buffer or non-positive size; do not pass `> INT32_MAX`. Returns `-1` on wrapper exception. **`n == max_len - 1` indicates possible truncation** (UTF-8/JSON may be split mid-sequence).
- **Handles (`jobject`):** opaque 64-bit integer IDs valid only during the current callback frame. Do not dereference, free, pass to JNI, or store across calls/threads.
- **Errors:** no global `last_error`. Many getters return `null`/`0`/`false` for both valid values and errors; `void` calls report nothing via return value.

---

## Core Engine (Slots 0–8)

| Slot | Signature | Key Behavior & Caveats |
| --- | --- | --- |
| 0 | `int32_t register_hook(const char* class_name, const char* method_name, const char* method_descriptor, HookBeforeFn before_cb, HookAfterFn after_cb)` | Dots or slashes allowed in `class_name`. `method_descriptor = NULL` matches by name, **but exact descriptor overrides (does not merge with) name-only lists**. Returns `0` on registration (not proof method exists/transforms), `-1` on caught error. Abstract/native methods skipped. **Native `After` cannot override normal return values.** |
| 1 | `void log_info(const char* tag, const char* msg)` | Sends info entry to `AppLogger`. Limits: `tag` 1024 B, `msg` 4096 B. Silent on error. Do not log secrets/tokens/message text/full TDLib JSON. |
| 2 | `void log_error(const char* tag, const char* msg)` | Same limits as `log_info`, error level. Does not disable the plugin or throw. Keep messages short and anonymized. |
| 3 | `int32_t get_storage_dir(const char* plugin_name, char* out_buf, uint32_t max_len)` | Returns absolute `plugins/data/<plugin_name>` path and attempts `mkdir`. Use a stable safe identifier (not user input, not necessarily `metadata.name`). |
| 4 | `int32_t get_cache_dir(const char* plugin_name, char* out_buf, uint32_t max_len)` | Returns absolute `plugins/cache/<plugin_name>` path and attempts `mkdir`. For regenerable files. |
| 5 | `int32_t resolve_asset(const char* plugin_name, const char* asset_name, char* out_buf, uint32_t max_len)` | Strips whitespace and one leading `/` or `\`. Searches: `plugins/assets/<plugin>/`, `plugins/<plugin>/`, `data/cache/` (CWD-relative), `dist/data/cache/` (CWD-relative), raw relative path (CWD-relative). Returns `0` + empty string if missing, `-1` on error. Not traversal-safe. |
| 6 | `int64_t get_current_user_id(void)` | Snapshot of `TelegramService.currentUser` ID or `0`. No network call, no error code. Sensitive data. |
| 7 | `int64_t get_active_chat_id(void)` | Snapshot of active chat ID or `0`. Inside chat action callbacks, prefer the callback's `chat_id` parameter. |
| 8 | `int32_t execute_tdlib_query(const char* json_query, char* out_buf, uint32_t max_len)` | Synchronous bridge (`runBlocking(AppDispatchers.Network)`). Tries sync `execute`, then `send` with **7s** future timeout. IDs are **JSON numbers** (int64), `byte[]` are **number arrays** (not base64). Errors in JSON: `400` bad/unsupported, `503` inactive client, `408` send wait timeout (**does NOT cancel request**), `500` caught exception, or TDLib error. Never call with null buffer to measure size (still executes!). Never call from UI/Compose/update/receive/before-send. |

---

## Low-Level Compose Runtime (Slots 9–16)

Call only inside an active composition on its thread with current-frame handles.

| Slot | Signature | Key Behavior & Caveats |
| --- | --- | --- |
| 9 | `jobject create_composable_lambda(ComposableFn cb, uintptr_t user_data)` | `ComposableFn`: `void (*)(jobject composer, uintptr_t user_data)`. Creates JVM `Function2<Composer, Int, Unit>`. **Not** `Function0` (cannot be used for `clickable`). Callback pointer may be retained by JVM past unload. |
| 10 | `jobject create_scoped_lambda(ScopedComposableFn cb, uintptr_t user_data)` | `ScopedComposableFn`: `void (*)(jobject scope, jobject composer, uintptr_t user_data)`. Creates JVM `Function3<Any?, Composer, Int, Unit>` for `Row`/`Column`/`Box` content. |
| 11 | `void replace_composable(HookParam* param, ComposableFn cb, uintptr_t user_data)` | Use in `Before` on a `Unit`-returning composable. Finds `Composer` in `args`, opens replaceable group `0x5850434C`, runs `cb`, closes group, sets `return_early`/`has_result` with Kotlin `Unit`. Logs `replace_composable: Composer not found in HookParam arguments!` if missing. |
| 12 | `void composer_start_group(jobject composer, int32_t key)` | Calls `startReplaceableGroup(key)`. Must be balanced with `composer_end_group`. |
| 13 | `void composer_end_group(jobject composer)` | Calls `endReplaceableGroup()`. Unbalanced calls corrupt composition. |
| 14 | `jobject composer_get_remembered(jobject composer)` | Reads `rememberedValue()`. New slots may contain an internal Compose sentinel (not `null`); C ABI has no sentinel check. |
| 15 | `void composer_set_remembered(jobject composer, jobject val)` | Calls `updateRememberedValue(val)` (`NULL` allowed). Does not create `MutableState` or retain native memory. |
| 16 | `bool composer_is_skipping(jobject composer)` | Read-only `composer.skipping`. Returns `false` for null/non-Composer. |

---

## High-Level Events (Slots 17–20)

Register synchronously inside `mandagram_plugin_init`. Returns `0` on add (no subscription handle, no unregister).

| Slot | Signature | Key Behavior & Caveats |
| --- | --- | --- |
| 17 | `int32_t register_update_hook(UpdateHookFn cb, uintptr_t user_data)` | `bool (*)(const char* update_json, uintptr_t user_data)`. Return `false` to block further client processing (other hooks still run; does not cancel server event). `update_json` is call-scoped. Do not block or call TDLib synchronously. |
| 18 | `int32_t register_message_send_hook(MessageBeforeSendFn before_cb, MessageAfterSendFn after_cb, uintptr_t user_data)` | `before`: `const char* (*)(int64_t chat_id, const char* text, uintptr_t user_data)`. `after`: `void (*)(int64_t chat_id, int64_t message_id, uintptr_t user_data)`. Either may be `NULL`. `before` runs on `InputMessageText` in standard send path; returning `NULL` or input pointer leaves text unchanged (**does not cancel send**). Replacing text clears formatting entities. Exact prefix `{"@type":` may parse as `InputMessageContent`. Bridge copies returned string immediately (no `free`; never return stack pointer). |
| 19 | `int32_t register_message_receive_hook(MessageReceiveFn cb, uintptr_t user_data)` | `void (*)(int64_t chat_id, int64_t message_id, const char* text, uintptr_t user_data)`. Passes text for `MessageText`, empty string for other types. Notification only — not history, filter, or exactly-once guarantee. |
| 20 | `int32_t register_chat_action(const char* id, const char* label, ChatActionClickFn click_cb, uintptr_t user_data)` | `void (*)(int64_t chat_id, uintptr_t user_data)`. Adds action (no icon) to chat header menu. Both strings copied (1024 B limit). Use namespaced stable `id`. Runs on UI thread — do not block or call `execute_tdlib_query`. Returns `0` or `-1` on caught error. |

---

## Object & Field Reflection, Strings, Attached Fields, State (Slots 21–34)

Direct reflection on live JVM objects. Field/key names `< 1024` B. Getters swallow errors to `null`/`0`/`false`; setters swallow errors to no-op.

| Slot | Signature | Key Behavior & Caveats |
| --- | --- | --- |
| 21 | `jobject get_object_field(jobject obj, const char* field_name)` | Returns object handle or `null` (also on error/missing field). Primitives may be boxed. |
| 22 | `void set_object_field(jobject obj, const char* field_name, jobject val)` | Sets reference field (`NULL` writes JVM `null`). Type must be assignable. |
| 23 | `int32_t get_int_field(jobject obj, const char* field_name)` | Reflection `getInt`. Requires primitive `int`. |
| 24 | `void set_int_field(jobject obj, const char* field_name, int32_t val)` | Reflection `setInt`. |
| 25 | `int64_t get_long_field(jobject obj, const char* field_name)` | Reflection `getLong`. Use for 64-bit chat/message IDs (never `get_int_field`). |
| 26 | `void set_long_field(jobject obj, const char* field_name, int64_t val)` | Reflection `setLong`. |
| 27 | `bool get_bool_field(jobject obj, const char* field_name)` | Reflection `getBoolean`. |
| 28 | `void set_bool_field(jobject obj, const char* field_name, bool val)` | Reflection `setBoolean`. |
| 29 | `int32_t get_string_utf(jobject jstr, char* out_buf, uint32_t max_len)` | Calls `obj.toString()` (not just a `String` cast!). Beware side effects or data exposure on arbitrary objects. Returns copied UTF-8 length or `-1` on exception. |
| 30 | `jobject create_string_utf(const char* str)` | Creates call-scoped JVM `String` handle. Pass `""`, not `NULL`, for empty string. Embedded NUL truncates. |
| 31 | `jobject get_attached_field(jobject obj, const char* key)` | Reads extra value attached via `XposedHelpers` (not a declared JVM field). Namespace keys by plugin name. |
| 32 | `void set_attached_field(jobject obj, const char* key, jobject val)` | Attaches JVM object to `obj`/`key`. Does not accept raw native pointers or provide cleanup callbacks. |
| 33 | `jobject get_state_value(jobject state_obj)` | Reads `.value` of existing Compose `State`. Returns `null` on wrong type/exception. |
| 34 | `void set_state_value(jobject state_obj, jobject val)` | Writes `.value` of existing Compose `MutableState`. No-op on read-only `State`/errors. No thread switch. |

---

## Compose Modifiers (Slots 35–45)

Immutable chains; sizes/padding in **dp**, colors as **`0xAARRGGBB`**. Invalid/null `mod` falls back to empty `Modifier`. Most upcalls do not catch all Compose exceptions.

| Slot | Signature | Key Behavior & Caveats |
| --- | --- | --- |
| 35 | `jobject modifier_empty(void)` | Base empty `Modifier`. |
| 36 | `jobject modifier_size(jobject mod, float width_dp, float height_dp)` | `size(w.dp, h.dp)` (respects parent constraints). |
| 37 | `jobject modifier_width(jobject mod, float width_dp)` | `width(w.dp)`. |
| 38 | `jobject modifier_height(jobject mod, float height_dp)` | `height(h.dp)`. |
| 39 | `jobject modifier_fill_max_width(jobject mod)` | `fillMaxWidth(1f)`. |
| 40 | `jobject modifier_fill_max_height(jobject mod)` | `fillMaxHeight(1f)`. |
| 41 | `jobject modifier_padding(jobject mod, float start_dp, float top_dp, float end_dp, float bottom_dp)` | RTL-aware `start`/`end` padding. Order relative to background/border matters. |
| 42 | `jobject modifier_background(jobject mod, uint32_t argb, float corner_radius_dp)` | `RoundedCornerShape` if radius `> 0`, else `RectangleShape`. Does not clip children. |
| 43 | `jobject modifier_border(jobject mod, float width_dp, uint32_t argb, float corner_radius_dp)` | Border stroke (`> 0` radius rounds corners). |
| 44 | `jobject modifier_clickable(jobject mod, jobject on_click_lambda)` | Requires JVM **`Function0`**. **No factory exists in the 53 slots**; passing `Function2`/`Function3` returns `mod` unchanged. |
| 45 | `jobject modifier_weight(jobject scope, jobject mod, float weight)` | Requires `RowScope` or `ColumnScope` (`BoxScope`/`null` returns `mod` unchanged). Calls `weight(w, fill = true)`. |

---

## Compose Components (Slots 46–52)

Invoked via reflection on compiled Compose methods; no status returned. Missing overloads may silently render nothing.

| Slot | Signature | Key Behavior & Caveats |
| --- | --- | --- |
| 46 | `void compose_row(jobject composer, jobject mod, jobject content_lambda)` | 7-arg `Row` overload. `content_lambda` must be scoped `Function3` (`RowScope`). No arrangement/alignment args. |
| 47 | `void compose_column(jobject composer, jobject mod, jobject content_lambda)` | 7-arg `Column` overload. `content_lambda` must be scoped `Function3` (`ColumnScope`). |
| 48 | `void compose_box(jobject composer, jobject mod, jobject content_lambda)` | 7-arg `Box` if `content_lambda != NULL` (`BoxScope`), 3-arg overload if `NULL`. |
| 49 | `void compose_spacer(jobject composer, jobject mod)` | 3-arg `Spacer`. Set size via `mod`. |
| 50 | `void compose_text(jobject composer, const char* text, jobject mod, uint32_t argb, float font_size_sp, bool is_bold, int32_t max_lines)` | **`font_size_sp` is NOT applied in current `ComposeInvoker`.** Uses heuristic reflection on Material3 `Text`, falling back to `BasicText` (loses styling). |
| 51 | `void compose_image(jobject composer, jobject bitmap, jobject mod)` | `bitmap` must be `ImageBitmap` handle (e.g., from `get_avatar_bitmap`). Uses first `Image`-like overload (`contentDescription = null`). |
| 52 | `jobject get_avatar_bitmap(const char* path)` | Local UTF-8 file path (`< 1024` B), not user ID or URL. `AvatarCacheManager` holds up to 300 items scaled to max side `128`. Synchronous disk decode on cache miss! |
