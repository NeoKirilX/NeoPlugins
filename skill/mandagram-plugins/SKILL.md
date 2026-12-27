---
name: mandagram-plugins
description: >-
  Guides development, building, debugging, and packaging of native C ABI plugins
  (.dll on Windows x64, .so on Linux x86_64) for the MandaGram Telegram desktop
  client using the 53-slot PluginApi SDK (commit 259fc5a38b64a12c85121838278f78ee72541dfb).
  Use this skill whenever the user asks to create, edit, debug, review, or compile
  a MandaGram plugin, use mandagram_plugin.h / mandagram_plugin.hpp / mandagram_plugin.zig,
  hook MandaGram methods or TDLib events, add chat actions, or interact with MandaGram's
  Compose FFI bridge.
---

# MandaGram Native Plugin Development

Official source docs: [mandagram.com/kb/](https://mandagram.com/kb/) · Engine repository: [GrapeS-T/MandaGram](https://github.com/GrapeS-T/MandaGram) · Pinned engine revision: `259fc5a38b64a12c85121838278f78ee72541dfb` (**source matched, not runtime certified**).

## Architecture Overview

- Plugins are native **x86_64 C ABI dynamic libraries**: `.dll` (Windows) or `.so` (Linux), placed directly in `<portable-root>/plugins/` (not subdirectories).
- Loaded via Java **Foreign Function & Memory (FFM) API** (`SymbolLookup`, `Linker`, `Arena`). **Not JNI**: old SDKs with `JNIEnv` or `jni_accessor` are incompatible.
- Filename without extension is the **technical plugin ID**; `PluginMetadata.name` is a separate display name.
- Languages supported by official examples: **C++17**, **Rust (1.85.0+)**, **Zig (0.14.1)**, **D / betterC (LDC 1.40.0)**.
- Bundled headers in this skill:
  - C ABI header (canonical, 53 slots): [mandagram_plugin.h](./resources/mandagram_plugin.h)
  - C++ wrapper (note truncation caveats below): [mandagram_plugin.hpp](./resources/mandagram_plugin.hpp)
  - Zig SDK: [mandagram_plugin.zig](./resources/mandagram_plugin.zig)
- Reference examples: [hello.cpp](./examples/hello.cpp), [plugin.cpp](./examples/plugin.cpp), [chat_counter.cpp](./examples/chat_counter.cpp).

## Required & Optional Exports

```c
// Optional (static memory, NUL-terminated UTF-8 strings; version is plugin version, NOT ABI)
const PluginMetadata* mandagram_plugin_metadata(void);

// Required (return true on success)
bool mandagram_plugin_init(const PluginApi* api);
```

- `PLUGIN_EXPORT` resolves to `__declspec(dllexport)` on Windows and `__attribute__((visibility("default")))` on Linux.
- Register all hooks **synchronously inside `mandagram_plugin_init`**. Registrations from arbitrary threads get owner `global` and are not removed on plugin unload.
- Validate config and preconditions **before** registering callbacks — there is **no `deinit`/`shutdown`**, **no public `unregister`**, and **no transactional rollback** if `init` returns `false` after registering hooks.
- Never let C++ exceptions, Rust panics, or D exceptions cross the C ABI boundary.

## Critical Gotchas & Known Limitations

1. **No sandbox — preview executes code.** Loading a plugin even for metadata preview can execute `mandagram_plugin_metadata` and native constructors. Always test in an isolated `--portable-dir` with no personal account or chats.
2. **ABI table has 53 x64 slots (0–52) and NO version/size negotiation.** Checking non-null pointers does not protect against an older/shorter table. Never reorder fields or pack structs.
3. **Native `After` hook cannot replace normal return values.** `PluginBridge` writes `param.result` without setting JVM `hasResultBeenSet`, so `XposedEngine` returns the original result even if `has_result = 1`. Use `Before` with `return_early = 1` / `has_result = 1` for early return.
4. **C++ wrappers hide buffer truncation.** `mandagram_plugin.hpp` uses fixed buffers (**1024 B** paths, **8192 B** JSON, **2048 B** strings) with no truncation flag. For critical paths or JSON, call the raw C API and treat `n == max_len - 1` as potentially truncated.
5. **Opaque JVM handles (`jobject`, `this_ptr`, `args[i]`, `result`).** These are integer IDs packed into pointer-sized values, not memory addresses or JNI references. Never dereference, free, or persist them across callbacks/threads.
6. **`execute_tdlib_query` is synchronous (`runBlocking`)** with a 7s wait only on `send` futures. Error `408` **does not cancel** the sent request — never blindly retry mutating queries. Do not call it from UI/Compose, update/receive callbacks, or inside `before_send`.
7. **Do not spawn detached worker threads.** There is no `deinit`/`join`/`cancel` protocol; unloading closes the API arena without waiting for threads.
8. **No `Function0` factory for `modifier_clickable`.** `create_composable_lambda` returns `Function2` and `create_scoped_lambda` returns `Function3`. Use `register_chat_action` for native click actions.
9. **`compose_text` ignores `font_size_sp`** in the current `ComposeInvoker`.
10. **Exact JVM descriptor overrides name-only hook lists** — they are not merged.
11. **Returning `null` or `""` from `MessageBeforeSendFn` does NOT cancel sending.** It leaves text unchanged (or sends empty text). Strings starting with `{"@type":` may be parsed as `InputMessageContent`.

## Workflow: Create, Build & Verify a Plugin

1. **Set up an isolated lab directory** outside real user data:
   ```text
   MandaGramPluginLab/
     client/         # MandaGram.exe (Windows) or MandaGram.AppImage (Linux)
     <plugin>/
       include/mandagram_plugin.h
       <plugin>.cpp
       out/
     test-root/
       data/
       plugins/
   ```
2. **Start from the right API tier:** prefer high-level events (`register_chat_action`, `register_message_receive_hook`, `register_message_send_hook`, `register_update_hook`) before internal method hooks or Compose FFI.
3. **Build outside the watched `plugins/` folder:**
   - **Windows x64** (`x64 Native Tools Command Prompt`):
     ```bat
     cl /nologo /std:c++17 /O2 /EHsc /LD /Iinclude /Foout\<name>.obj <name>.cpp /link /OUT:out\<name>.dll /IMPLIB:out\<name>.lib
     ```
   - **Linux x86_64** (`g++` 9+):
     ```bash
     g++ -std=c++17 -shared -fPIC -O2 -Iinclude <name>.cpp -o out/<name>.so
     ```
   - For Rust, Zig, and D build commands, see [examples-and-recipes.md](./references/examples-and-recipes.md).
4. **Install only the compiled binary** (`.dll` or `.so`, never `.obj`/`.lib`/`.exp`) into `test-root/plugins/`, ideally while the client is closed.
5. **Run with explicit `--portable-dir`** (do not rely on the process working directory on Linux):
   - Windows PowerShell: `& C:/MandaGramPluginLab/client/MandaGram.exe "--portable-dir=C:/MandaGramPluginLab/test-root"`
   - Linux: `"$HOME/MandaGramPluginLab/client/MandaGram.AppImage" "--portable-dir=$HOME/MandaGramPluginLab/test-root"`
6. **Verify in `test-root/data/mandagram.log`:**
   - Confirm `portableDir` matches `test-root`.
   - Look for `PluginLoader`/`PluginBridge` lines referencing the plugin's technical filename and your plugin's `log_info` tag.
   - Check that no secrets, tokens, message bodies, or personal IDs are logged.
7. **Recover cleanly on crash/hang:** kill the test process, remove the `.dll`/`.so` from `test-root/plugins/`, relaunch without deleting `data/`.

## Detailed References

Read only the reference file needed for your current task:

- **All 53 `PluginApi` slots (signatures, limits, errors, ownership):** [api-reference.md](./references/api-reference.md)
- **`HookParam` layout, Before/After quirks, TDLib event hooks & JSON bridge:** [hooks-and-events.md](./references/hooks-and-events.md)
- **Compose FFI runtime, modifiers, components & `javap` diagnostics:** [compose-and-ui.md](./references/compose-and-ui.md)
- **Storage/cache/assets, hot-reload shadow copies, Watchdog & Safe Mode:** [storage-lifecycle-debug.md](./references/storage-lifecycle-debug.md)
- **C++/Rust/Zig/D build examples & full `chat_counter` config recipe:** [examples-and-recipes.md](./references/examples-and-recipes.md)
