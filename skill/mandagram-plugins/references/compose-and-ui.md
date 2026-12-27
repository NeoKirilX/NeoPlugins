# Compose UI via C ABI

Source revision: `259fc5a38b64a12c85121838278f78ee72541dfb`.
No runtime-verified native Compose UI panel is claimed for this revision; prefer `register_chat_action` whenever internal UI replacement is not required.

## Core Rules

- Call Compose functions **only inside an active composition** on the composition thread with current-frame handles (never in `init` or background threads).
- Balance every `composer_start_group(composer, key)` with `composer_end_group(composer)`.
- Do not retain `Composer` handles or native pointers inside `composer_set_remembered`.
- Do not execute blocking work, file I/O, or `execute_tdlib_query` inside Compose callbacks.
- Retained JVM lambdas (`create_composable_lambda`, `create_scoped_lambda`) may hold native callback pointers beyond unload — full client restart is safer than hot-reload.

## Replacing a Composable

```c
static void my_ui(jobject composer, uintptr_t user_data) {
    // Use current composer handle only
}

static void on_before(HookParam* param) {
    g_api->replace_composable(param, my_ui, 0);
}
```

- `replace_composable` searches `param->args` for a real `Composer`, opens replaceable group `0x5850434C`, invokes `cb`, closes the group, and sets `return_early`/`has_result` with Kotlin `Unit`.
- Only valid for `Unit`-returning composables.

## Available Groups & Known Gaps

- **Runtime (9–16):** `create_composable_lambda` (`Function2`), `create_scoped_lambda` (`Function3`), `replace_composable`, `composer_start_group`, `composer_end_group`, `composer_get_remembered` (beware internal sentinel!), `composer_set_remembered`, `composer_is_skipping`.
- **Modifiers (35–45):** `empty`, `size`, `width`, `height`, `fill_max_width`, `fill_max_height`, `padding` (start/top/end/bottom), `background` (ARGB + corner dp), `border` (width dp + ARGB + corner dp), `clickable`, `weight`.
- **Components (46–52):** `compose_row`, `compose_column`, `compose_box`, `compose_spacer`, `compose_text`, `compose_image`, `get_avatar_bitmap`.

### Hard Limitations

1. **No `Function0` creator:** `modifier_clickable` requires a JVM `Function0` and cannot use `create_composable_lambda` (`Function2`) or `create_scoped_lambda` (`Function3`).
2. **No `font_size_sp`:** current `ComposeInvoker` ignores `font_size_sp` in `compose_text`. Fallback to `BasicText` also drops Material3 styling.
3. **No generic UI slots or settings schema:** there is no C ABI API for sidebar/bubble/input-panel slots or auto-generated plugin settings forms.
4. **No layout arrangement/alignment params** on `Row`/`Column`/`Box` or `contentScale`/`alignment` on `Image`.
5. **No Compose compiler ABI stability guarantee** across MandaGram releases.
6. **`get_avatar_bitmap` decodes synchronously on cache miss** (cache max 300 entries, scaled to max side `128`).

## Diagnostics

Check client logs for:
- `replace_composable: Composer not found in HookParam arguments!` — hooked method/args mismatch.
- `Error invoking Row/Column/Box/Spacer` — reflection overload mismatch.
- `material3.Text invocation failed` / `basicText invocation failed` / `Image invocation failed` — Compose overload mismatch.
- Verify exact compiled Compose overloads and default masks via `javap -classpath path/to/client.jar -p -s <ClassName>`.
