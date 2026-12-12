# Desktop selector v4

The Windows 11 x64 production provider has the following capabilities. The build and offscreen inspection host reported Windows build 26200. This is a source/ABI inventory, not a live desktop test.

| Action | Authority in this build |
|---|---|
| List and highlight current | A consistent ordered GUID list containing the active GUID. No visible rail when unavailable. |
| Switch | One adjacent desktop, from a current Overview snapshot and eligible foreground, followed by readback. |
| Create | One generic `+`. Exactly one new identity must appear with existing order preserved. No promise of a particular insertion point. |
| Rename | Local SQLite alias only. Never writes Explorer settings, renames Windows desktops or touches their windows. |
| Close or create at a specific end | Not supported. No close button, extra `+`, private shell API or switch-to-close workaround. |

Each monitor uses its physical aspect ratio and DIP viewport to compute the frame, caption, fixed creation slot and toolbar reservation. The optional selector yields to search, the Show desktop button and the minimum main content area. A clipped preview has no separate DWM destination. The current card can represent an empty preview only after a complete eligible-window inventory, a matching desktop readback and the normal capture checks. A skipped window-metadata error is not proof of an empty display. Inactive cards have no window cache. Only GUID, landscape number, alias and edit revision persist. The selected outline, keyboard focus and accessible pending state remain independent.

The name editor is a sibling of the image button, not its child. Save checks desktop identity, ordered list, normalized duplicates and the original local revision. The local database transaction is separate from the subsequent Windows request: a rejected switch does not undo a saved alias. An incomplete IME composition or failed save cannot trigger a switch. An external switch is not blocked by an invalid draft. A gesture that cancels editing cannot create a desktop.

The discovery batch distinguishes a deliberately hidden, cloaked or excluded window from a visible HWND whose identity could not be established or was recycled during measurement. Unknown minimized membership also invalidates an empty-list claim. Missing metadata never grants access to pixels.

Public release acceptance remains open for physical multi-monitor DPI, real IME and keyboard/access-key delivery, Narrator announcements, lock/affinity changes with DWM, and Explorer switch/create readback on an authorized Windows session. Synthetic WPF renders and compilation are not evidence of those outcomes. The Show desktop reveal/withdrawal work (UX-11) remains deferred.
