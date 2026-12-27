# Hooks, Events & TDLib JSON Bridge

Source revision: `259fc5a38b64a12c85121838278f78ee72541dfb`.

## HookParam Layout (x64, 40 bytes)

```c
typedef struct HookParam {
    void* this_ptr;        // offset 0:  NULL for static methods
    void** args;           // offset 8:  array of opaque JVM handles (primitives are boxed)
    uint32_t args_count;   // offset 16
    uint32_t padding;      // offset 20
    void* result;          // offset 24: opaque JVM handle
    uint8_t return_early;  // offset 32: non-zero skips original in Before
    uint8_t has_result;    // offset 33: non-zero skips original in Before
    uint16_t reserved;     // offset 34
    uint32_t padding2;     // offset 36
} HookParam;
```

- There is **no `env` / `JNIEnv`** field.
- Never modify `args_count`, replace the `args` pointer, or change struct layout.
- Never dereference `this_ptr`, `args[i]`, or `result`, and never cache them past callback return.

## Method Hooks (Before / After)

Instrumentation uses the JDK instrumentation agent + `ClassFileHookTransformer` (Class-File API, **not** ByteBuddy).

- **`class_name`:** dots or slashes.
- **`method_descriptor`:** exact JVM signature (preferred) or `NULL` (match by name). **Exact descriptor lists completely replace name-only lists** — they are not merged.
- **Finding real descriptors:** Kotlin top-level functions compile to `*Kt`, and `suspend`/`Compose` add extra/mangled parameters. Run against the actual client JAR/classes:
  ```bash
  javap -classpath path/to/client.jar -p -s fully.qualified.Owner
  ```
- **Nested dispatch:** nested `Before` dispatch during a method hook is suppressed to prevent recursion.
- **`Before`:** changes to `args[i]` are written back. Setting `return_early != 0` or `has_result != 0` skips the original method. A `NULL` `result` in `Before` is converted to Kotlin `Unit` (not universal JVM `null`).
- **`After`:** observation only. Changes to `args[i]` are **not** written back.
  > **Known engine defect:** after a normal original return, setting `result` and `has_result = 1` in native `After` **does NOT override the returned value**. `PluginBridge.kt:1226–1243` sets `param.result` without setting JVM `hasResultBeenSet`, and `XposedEngine.kt:294` returns the original value. C++ wrapper `HookContext::setResult` does not fix this.
- Return value `0` from `register_hook` only confirms registration — not that the class/method exists, is transformable, or was called. Check `PluginBridge` and `XposedEngine` logs.

## High-Level Event Hooks

```c
typedef bool (*UpdateHookFn)(const char* json, uintptr_t user_data);
typedef const char* (*MessageBeforeSendFn)(int64_t chat_id, const char* text, uintptr_t user_data);
typedef void (*MessageAfterSendFn)(int64_t chat_id, int64_t message_id, uintptr_t user_data);
typedef void (*MessageReceiveFn)(int64_t chat_id, int64_t message_id, const char* text, uintptr_t user_data);
typedef void (*ChatActionClickFn)(int64_t chat_id, uintptr_t user_data);
```

- **`register_update_hook`:** receives serialized `TdApi.Update` JSON. Returning `false` prevents further client handling (other update hooks still execute); does not affect the server.
- **`register_message_send_hook`:**
  - `before_cb` fires for `InputMessageText` in standard send flow (`MessageCommands`).
  - Returning `NULL` or the original pointer leaves text unchanged (**does NOT cancel sending**).
  - Returning a different NUL-terminated UTF-8 string replaces text and **clears formatting entities**.
  - Returning a string starting with exact `{"@type":` may be parsed as structured `InputMessageContent` (falls back to text if parse fails or not `InputMessageContent`).
  - Bridge copies the returned string immediately and never calls `free()`. Valid returns: original `text`, pointer offset inside `text`, or static literal. Never return a stack buffer or unsynchronized shared mutable buffer; `strdup` leaks.
  - `after_cb` receives `(chat_id, message_id)` when the send call returns a `Message` object (not delivery/read receipt).
- **`register_message_receive_hook`:** fired from `ConversationController`. Non-text messages pass `""` (not necessarily caption). Not guaranteed exactly-once.
- **`register_chat_action`:** adds an item (no icon) to the chat header menu. Callback runs on UI thread with the target `chat_id`.

## TDLib JSON Query Rules

`execute_tdlib_query(json_query, out_buf, max_len)` adapts JSON to internal `TdApi` classes (not full `tdjson` compatibility):

- **64-bit IDs:** pass and parse as **JSON numbers** (preserve int64 precision).
- **`byte[]` fields:** **arrays of integers**, not base64.
- Wrong field types can silently fall back to defaults (`0`, `false`, empty) instead of returning an error.
- **Error codes** (still returned with positive byte count!):
  - `400`: invalid JSON or unsupported `TdApi` function.
  - `503`: client inactive (though `getMe` may return cached `currentUser`).
  - `408`: `send` future waited 7s and timed out — **operation is NOT cancelled; never auto-retry mutations!**
  - `500`: caught bridge exception.
  - Other codes: native TDLib errors.
- Always:
  1. Allocate a sufficiently large buffer upfront (re-calling with a bigger buffer **re-executes** the query).
  2. Reject `n < 0` and treat `n == max_len - 1` as truncated.
  3. Parse JSON fully, inspect `@type`, and check for `error` before reading fields.
  4. Never log raw `error.message` or full responses (may contain user data).
- Read-only test payload (when a live non-UI context exists): `{"@type":"getMe"}`.
