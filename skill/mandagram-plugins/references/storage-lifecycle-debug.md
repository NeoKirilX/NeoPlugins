# Storage, Hot-Reload, Watchdog & Troubleshooting

## Plugin Directories (under `<portable-root>`)

- `plugins/` — top-level scanned folder for `.dll` (Windows) / `.so` (Linux). Subdirectories are not scanned.
- `plugins/data/<name>/` — persistent data (`get_storage_dir`). Not deleted on normal reload.
- `plugins/cache/<name>/` — regenerable cache (`get_cache_dir`).
- `plugins/assets/<name>/` — primary asset folder checked first by `resolve_asset`.
- `plugins/.cache/` — internal **shadow copies** (`<name>_<timestamp>.<ext>`). Never store plugin data here; cleaned on startup and unload.
- `plugins/.crash_flag` — Watchdog marker written before `init` and removed after.
- `plugins/.disabled_plugins` — persisted disabled plugin names.
- `data/mandagram.log` — primary log file.
- `data/bugs.jsonl` (and `bugs.jsonl.bak`) — structured TDLib error log (2 MiB limit per file).

**Always use `get_storage_dir`/`get_cache_dir` rather than relative paths.** On Linux, the AppImage launcher's CWD may stay next to the AppImage even with `--portable-dir`.

### Checking Path Truncation

C++ wrappers (`mandagram_plugin.hpp`) allocate only **1024 bytes** and silently hide truncation. Use the raw C API and reject `n == sizeof(buf) - 1`:

```c
char path[4096];
int32_t n = api->get_storage_dir("my_plugin", path, sizeof path);
if (n > 0 && n < (int32_t)sizeof(path) - 1) {
    // Safe to use path
}
```

Note: `resolve_asset` checks `plugins/assets/<name>/` and `plugins/<name>/` relative to `pluginsDir`, but fallback paths (`data/cache/`, `dist/data/cache/`, raw relative path) resolve relative to the process CWD. Place assets in `plugins/assets/<name>/` for predictable behavior.

## Configuration / Settings

There is **no settings schema export** or auto-generated UI form in the 53-slot C ABI. Store and parse your own config file inside `get_storage_dir(...)` **before** registering hooks (see [chat_counter.cpp](../examples/chat_counter.cpp)).

## Hot-Reload Mechanics

- `PluginLoader` watches top-level `plugins/` via `WatchService`: create → load, modify → unload/load, delete → unload. Hidden files skipped.
- Delay before create/modify: **150 ms** (not a build-completion check or debounce guarantee). UI installs suppress watcher events for the same name for **2 seconds**.
- Shadow copies in `plugins/.cache/` allow replacing a loaded DLL on Windows when copying succeeds (falls back to original path if copy fails).
- **Order:** old instance is unloaded before attempting to load the new one — **no automatic rollback** on failure. Disabled plugins stay disabled when overwritten.
- **Lifecycle:**
  1. Load via `SymbolLookup`/`Arena`, read optional metadata.
  2. Build `PluginApi` table, call `mandagram_plugin_init` synchronously under the plugin's technical name scope.
  3. On `true`, keep `Arena` alive until unload.
  4. On `unload`, remove extensions owned by that plugin name from `HookRegistry` and method hooks, then close `Arena`.
- **No `deinit`, no wait for active callbacks or threads.** For plugins with retained Compose lambdas or ABI changes, restart the client instead of hot-reloading.

## Watchdog & Safe Mode

`PluginWatchdog` is accounting/recovery on next launch — **not** a sandbox or native execution timer (there is no 2500 ms kill switch):

- Writes `plugins/.crash_flag` before `init`, deletes after. If left behind at next startup, sets Safe Mode, adds that plugin to `.disabled_plugins`, and removes the flag.
- `recordError`: after **5** counted errors, disables/unloads the plugin and updates `.disabled_plugins`. Successful `init` resets the counter.
- Segfaults, access violations, memory corruption, and infinite loops can still crash or freeze the entire process.
- Safe Mode flag does not unconditionally block all other plugins; `PluginLoader` checks disabled names individually.
- In UI (**Settings → Plugins**): *Reset* clears Watchdog state (does not restart or reload code), *Reload all plugins*, *Clear shadow copy cache*, *Open plugins folder*.

## Troubleshooting Checklist

| Symptom | Likely Cause & Fix |
| --- | --- |
| Plugin does not load | Wrong OS/arch (must be x86_64), missing runtime deps (VC++ Redist x64 / glibc), missing `extern "C"` export on `mandagram_plugin_init`, file in a subfolder instead of `plugins/`, or plugin listed in `.disabled_plugins`. |
| `After` doesn't change return value | Known engine defect (`hasResultBeenSet` not forwarded). Use `Before` with `return_early = 1` / `has_result = 1`. |
| Name-only hook never fires | An exact descriptor hook exists for that call and overrides the name-only list. Verify descriptor via `javap -p -s`. |
| Truncated JSON or path | `n == max_len - 1`, or using C++ wrapper fixed buffers (1024/8192/2048). Switch to C API with larger buffer (never retry mutating TDLib queries). |
| TDLib returns error `408` | Send wait hit 7s; request was **not cancelled**. Do not blindly retry mutations. |
| `.plain ` did not cancel send | `NULL` and `""` never cancel sending; strings starting with `{"@type":` may parse as `InputMessageContent`. |
| Client hangs / crashes on launch | Kill test process, remove `.dll`/`.so` from `plugins/`, relaunch without deleting `data/`, inspect anonymized `data/mandagram.log`. |
