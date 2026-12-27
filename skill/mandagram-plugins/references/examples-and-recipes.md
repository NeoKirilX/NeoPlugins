# Examples & Build Commands (C++, Rust, Zig, D)

SDK manifest & archive: [manifest.json](https://mandagram.com/sdk/manifest.json) · [mandagram-plugin-sdk.zip](https://mandagram.com/sdk/mandagram-plugin-sdk.zip) (revision `259fc5a38b64a12c85121838278f78ee72541dfb`).

Bundled C++ examples in this skill:
- [hello.cpp](../examples/hello.cpp) — minimal metadata + `init` + `log_info`.
- [plugin.cpp](../examples/plugin.cpp) — strips exact `.plain ` prefix in `before_send`.
- [chat_counter.cpp](../examples/chat_counter.cpp) — full production-style recipe: config read before registration, lock-free atomic receive counter, `Show receive count` chat action, zero message storage/logging.

---

## C++17

### Windows x64 (x64 Native Tools Command Prompt)

```bat
cl /nologo /std:c++17 /O2 /EHsc /LD /Iinclude /Foout\plugin.obj plugin.cpp /link /OUT:out\plugin.dll /IMPLIB:out\plugin.lib
```

MinGW-w64 x86_64 alternative (do not mix artifacts with MSVC):

```bash
g++ -std=c++17 -O2 -shared -Iinclude plugin.cpp -o out/plugin.dll
```

### Linux x86_64 (GCC 9+)

```bash
g++ -std=c++17 -O2 -fPIC -shared -Iinclude plugin.cpp -o out/plugin.so
```

Install only `.dll` / `.so` (ignore `.obj`, `.lib`, `.exp`). Ensure target VC++ Redistributable x64 (Windows) or compatible glibc/libstdc++ (Linux).

---

## Rust (1.85.0+)

- Targets: `x86_64-pc-windows-msvc` (Windows, with MSVC Build Tools + Windows SDK) or `x86_64-unknown-linux-gnu` (Linux).
- Edition `2021`, crate-type `["cdylib"]`, `#[repr(C)]` full 53-slot table, `extern "C"` callbacks, `usize` for `uintptr_t`.
- Set `panic = "abort"` (prevents unwind across ABI, though panic still terminates the host process).
- Build from `examples/rust/`:
  ```bash
  cargo build --release
  ```
- Output: `target/release/mandagram_plugin_rust.dll` or `target/release/libmandagram_plugin_rust.so`.

---

## Zig (0.14.1)

- Uses bundled [mandagram_plugin.zig](../resources/mandagram_plugin.zig) as a named module (keep `include/` adjacent to `zig/`).
- Callbacks use `callconv(.c)`; strings are sentinel-terminated UTF-8.
- Build from `examples/zig/`:
  ```bash
  zig build -Doptimize=ReleaseSafe
  ```
- Output: `zig-out/bin/sample_plugin.dll` (Windows) or `zig-out/lib/libsample_plugin.so` (Linux).

---

## D / betterC (LDC 1.40.0)

- Uses `extern(C)`, no GC or D runtime. Do not add custom `DllMainCRTStartup`.
- Linux (from `examples/d/`):
  ```bash
  ldc2 -betterC -shared -O -relocation-model=pic mandagram_plugin.d -of=plain_d.so
  ```
- Windows (from `examples/d/` in x64 Native Tools):
  ```bat
  ldc2 -betterC -shared -O mandagram_plugin.d "-of=plain_d.dll"
  ```

---

## Pattern: Safe Config-First Initialization (`chat_counter` Recipe)

1. Read `get_storage_dir("<stable_namespace>", buf, sizeof buf)` using raw C API.
2. Reject `n <= 0 || n >= (int32_t)sizeof(buf) - 1` (treat full buffer as ambiguously truncated).
3. On Windows with UTF-8 paths, use `std::filesystem::u8path` (C++17).
4. Parse strict config (`enabled=1` / `enabled=0`, optional trailing LF/CRLF, max 32 B, default enabled if file missing).
5. Return `false` on config error **before** calling any `register_*` function.
6. Use `std::atomic<unsigned long long>` with `memory_order_relaxed` for simple lock-free counters (`static_assert` lock-free).
7. After calling `register_*`, do **not** return `false` on partial registration failure (no rollback exists — log error and return `true` so already-published function pointers stay mapped, then advise disabling plugin + restarting).
8. Inside `chat_action`, only read the atomic counter, format to a stack buffer, and call `log_info`.
