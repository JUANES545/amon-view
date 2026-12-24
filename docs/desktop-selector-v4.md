# Desktop selector v4

The Windows 11 x64 production provider has the following capabilities. The build and offscreen inspection host reported Windows build 26200. This is a source/ABI inventory, not a live desktop test.

| Action | Authority in this build |
|---|---|
| List and highlight current | A consistent ordered GUID list containing the active GUID. No visible rail when unavailable. |
| Switch | One adjacent desktop, from a current Overview snapshot and eligible foreground, followed by readback. |
| Move and follow | An explicit drop on another picture or a destination from the selected window's move menu. No adjacency restriction. |
| Carry a preview | Hold a normal window preview, switch one neighbor at a time, then release on the original display's grid. Only the final release can move the window. |
| Reorder | One verified `MoveDesktop` call for an existing GUID. The active desktop and the relative order of all other desktops must stay the same. |
| Create | The right `+` requests one desktop through the existing Windows shortcut. Windows chooses the insertion point. |
| Create at the far left | The optional left `+` requires a verified shell and a matching ordered list. The new GUID must be first and active, with all prior GUIDs in their original order. |
| Rename | Local SQLite alias only. Never writes Explorer settings, renames Windows desktops or touches their windows. |
| Close | With a verified shell and at least two desktops, remove the requested GUID and send its windows to its immediate left neighbor, or its right neighbor for the first desktop. |

## Left insertion and targeted closure

Only the standard production session on a local Windows 11 x64 console at `26200.9711` can offer these actions. The private COM declarations in `VerifiedDesktopActions` follow the pinned [VirtualDesktopAccessor interfaces](https://github.com/Ciantic/VirtualDesktopAccessor/blob/ceb648849dcc5760a7f4ed223308ffe3de0b51c6/src/interfaces.rs) and [MScholtes declarations](https://github.com/MScholtes/VirtualDesktop/blob/a725cbd3cdb9e977678eeaf034a7cc96d2e74bc6/VirtualDesktop11-24H2.cs). These sources describe the ABI, not a compatibility guarantee for later revisions. The public Windows desktop manager cannot perform these operations.

The provider compares the shell's count, ordered GUIDs and current GUID with the stable Rust metadata read before offering the action. Dispatch checks the Explorer generation, foreground owner, key state and cancellation. It calls `CreateDesktop` once, checks the returned identity against the new list, then calls `MoveDesktop` on that object only if it isn't already first. It rechecks order and origin before `SwitchDesktop`. It never calls the switch-and-move-foreground method. Only reads can repeat while metadata settles. A timeout or unexpected result after dispatch is unconfirmed; there is no compensating deletion, shortcut fallback or replay.

For closure the provider resolves both COM objects against the displayed list, checks their GUIDs and rereads the full list before one `RemoveDesktop(target, fallback)` call. It never switches to the target or sends a close command to a window. Confirmation requires exactly the surviving GUIDs in order and the expected active GUID. Closing an inactive desktop keeps the current desktop active. Closing the active one uses the existing Overview handoff to the fallback.

The 28 DIP close button is a sibling of the picture and name. Its accessible name identifies the desktop and its help text names the fallback. Only a fully visible target accepts a close. The current card reserves space beside its DWM surface for the button. All displays share one pending operation and a double-click guard that survives reopening Overview. Editing a name hides close actions on every display.

## Reordering existing desktops

The same production build, console and permission checks apply. With at least two desktops, each picture accepts a drag after the Windows drag threshold. The pointer crosses the original card midpoints, independent of the animation. Only the card viewport scrolls. The strip withdraws its topmost DWM previews before moving WPF cards and restores them after verification. High contrast and reduced motion keep the insertion line without interpolating neighbors.

Right-click a picture or focus it with **F6** and the arrow keys, then use **Shift+F10** or the menu key. **Move left** and **Move right** use the same operation as dropping. Escape, a lost capture or focus, a changed list or display layout, and a release outside the row or in the original slot cancel the gesture.

Both displays share the pending action. The provider resolves the source GUID against the displayed order and rechecks the Overview surfaces, foreground and full list before dispatch. The destination is the final zero-based index after removing the source. Only an exact COM and Explorer readback confirms the move. Overview stays open, follows keyboard focus by GUID and recalculates default names. A mismatch triggers fresh observation, never a retry, corrective switch or automatic rollback.

## Move and follow

The same build, shell and session gates apply. The drag and menu retain the displayed desktop ticket. A drop resolves the picture itself, including non-adjacent pictures that cannot switch by click. Names, close buttons, creation controls and gaps consume the drop without invoking an action. The provider verifies a single top-level application window, identity, integrity, affinity, foreground and source assignment. `IApplicationViewCollection.GetViewForHwnd` must resolve the same view with the selected thumbnail HWND, visible on exactly the source desktop. `CanViewMoveDesktops` must succeed.

`MoveViewToDesktop` runs once. Before calling `SwitchDesktop`, Amon View checks the same view on the destination, its public GUID, shell cloak, source foreground and unchanged list. After the switch, both the active GUID and uncloaked window must match. A timeout never triggers a replay or rollback. The handoff carries only the verified identity into the new enumeration.

The visible strip's full rectangle controls preview size. Every point uses the same image dimensions for that display. Names, gaps, the current picture and creation or close controls never accept a drop. The target lookup uses physical pointer coordinates, not WPF mouse-over state. Only a verified destination gets the solid outline and bar. A separate solid underline identifies keyboard focus. The DWM surface follows the normalized grab point across physical displays. The scale eases for 145 ms, reverses from its current value and stops its timer at rest. High contrast and reduced motion skip interpolation. A viewport change under the pointer cancels the drag.

A quick release keeps the chosen GUID and the original window proof even when hover verification has not finished. The first highlight uses that same proof. Opening the move menu starts the same check before enabling the submenu. Moving the pointer as the menu closes or mouse capture ends cannot replace the selection. Dispatch verifies the original view again, including the window's placement and identity. An empty target needs no window to represent it.

The move waits for a busy preview reader for the same 250 ms budget as the metadata request, then requires a fresh sample. A preview result never authorizes a move. A press during initial loading may use only that opening's verified list. A timed-out worker must drain before another read. Only the initiating button or menu key has a short release grace period. The final input check still requires every button and key up.

Overview reports a failed check in its live status line without opening a dialog. A higher integrity level and an unreadable integrity level produce different messages. Neither permits a move. If a request may have reached Windows, check Task View before trying again.

For local diagnostics, use the optional `MISSIONVIEW_SHORTCUT_TRACE=1` event stream described in [Shortcut diagnostics](guide.md#shortcut-diagnostics). The `move-` stages distinguish an unavailable list, missing focus, a rejected source, a lost capture, card preflight, hop and drop outcomes. They contain no window titles, desktop IDs, pointer positions or key values.

`ShowLiveDesktopCardPreviews` controls the current card. `ShowOtherDesktopPreviews` controls inactive cards independently. Both default to on for new standard profiles and confirmed resets. Existing profiles keep missing fields off. Preview imports never enable inactive previews or interactive icons. Hiding the strip suspends card previews and assigned backgrounds without changing their saved values.

The background inventory runs after opening and uses stacking order and frame bounds. Only `DWM_CLOAKED_SHELL` alone, a matching non-current GUID and unrestricted display affinity qualify for inactive cards. DWM uses a separate click-through surface per visible card. `WS_EX_NOREDIRECTIONBITMAP` does not rule out DirectComposition content. The card requests native thumbnails and skips failed registrations without substituting icons. A missing or incomplete inventory cannot certify an empty desktop. No window images or titles persist.

Each monitor uses its physical aspect ratio and DIP viewport to compute the frame, caption, fixed creation slot and toolbar reservation. The optional selector yields to search, the Show desktop button and the minimum main content area. A clipped preview has no separate DWM destination. The current card can represent an empty preview only after a complete eligible-window inventory, a matching desktop readback and the normal capture checks. A skipped window-metadata error is not proof of an empty display. Inactive cards have no window cache. Only GUID, landscape number, alias and edit revision persist. The selected outline, keyboard focus and accessible pending state remain independent.

The name editor is a sibling of the image button, not its child. Save checks desktop identity, ordered list, normalized duplicates and the original local revision. The local database transaction is separate from the subsequent Windows request: a rejected switch does not undo a saved alias. An incomplete IME composition or failed save cannot trigger a switch. An external switch is not blocked by an invalid draft. A gesture that cancels editing cannot create a desktop.

## Switching while holding a window

The existing [keyboard hook](https://learn.microsoft.com/windows/win32/winmsg/lowlevelkeyboardproc) sees physical strokes before WPF. [Mouse capture](https://learn.microsoft.com/windows/win32/api/winuser/nf-winuser-setcapture) can prevent accelerators from working. Only a captured press with Overview in the foreground can reserve an exact Win+Ctrl+Left/Right stroke. The hook drains its repeats and key-up, then the dispatcher promotes the original Rust press without a pointer threshold. It never registers another shortcut, injects keys or issues a second switch from WPF.

The hook reserves one physical arrow and queues the work. It does not wait for the shell or for the arrow to come up. The native worker accepts that arrow while it belongs to this gesture, including when the mouse comes up first. If Windows still reports the arrow down after physical key-up, only the worker briefly rereads its state. A stuck key or a new unclaimed press fails the check. An injected stroke cannot reserve or release the arrow. Canceling revokes the exception but still drains repeats and the physical key-up.

The gesture pins the source GUID, ordered IDs, Explorer instance, Overview generation, foreground, window identity, placement and COM view. The persistent chrome takes capture before the old grid goes away. Windows can release capture before the foreground becomes null. Only a switch at the native dispatch boundary or an observed arrival at the requested neighbor can recover unclaimed capture. Recovery requires the original verified foreground, confirmed arrival and the button still down. A foreign foreground or competing capture cancels. The independent DWM preview and solid outline use the original grab point and physical coordinates. Each confirmed hop rebuilds the grid without reopening Overview. Membership-only tool windows retain that restriction.

The provider checks the current list and active GUID before one `SwitchDesktop` call. If the requested neighbor is already active, it only verifies the result. One additional physical tap can wait for confirmation. A third outstanding tap, or mouse-up while two hops remain, cancels. A release during one hop waits for its exact readback within 1.2 seconds. The current desktop never serves as a fallback for a failed hop.

The original view must still belong exclusively to the original desktop, with only the shell cloak while inactive. Drop requires the same foreground, topology, session, window bounds, normal placement and view. The provider calls `MoveViewToDesktop` once, without switching, activating or repositioning. It verifies the uncloaked view on the active destination. On an uncertain result, inspect Task View. There is no retry or rollback. The private COM contract does not guarantee that every application or Windows session will allow a move from an inactive desktop.

## Opening and closing

With the strip enabled, ordinary Overview starts one desktop-list read for its eligible displays while preparing the windows. Windows can report a visible, process-owned tool window as current without assigning it a desktop ID. In that case Overview checks all participating host and chrome surfaces and reads Explorer again. Matching metadata can enable the provider's generic **New desktop** button, neighboring image buttons and local name editor. Dispatch requires the originating view to own the foreground, a current session, fresh surface and list checks, one request and readback. A different ID, a stale handle, an access failure or an inconsistent list grants no authority. File drag and App Exposé do not start this preparation.

Membership of Overview alone never proves another window's assignment. With matching desktop reads on both sides of surface verification, the current-only host can display independently verified windows and assigned wallpapers. A confirmed change from this mode hides and cleans the old surfaces. Before reopening, the app checks the same destination list on both sides of a read of the hidden surfaces. It issues no additional move or shortcut. If that check fails, the user can reopen deliberately. Generic creation that leaves the source active needs no handoff.

Card and wallpaper confirmations share one metadata reader and run in sequence after the rail appears. A drag pauses main-window reflow, not privacy checks. Every card uses a static background from its own GUID assignment. Identical assignments share one decode per batch. The large Overview backdrop is independent. A native window region alone does not reliably clip DWM pixels: each thumbnail maps the visible monitor intersection and close-button cutout back to the original source rectangle.

When the rail can appear, the local name and landscape catalog has up to 100 ms to join the first paint. If it is late, confirmed ordinals appear without editable names; a valid result decorates the same tiles.

The card group, excluding the fixed `+`, centers on the monitor when the side controls leave room. Each view commits its toolbar reservation before placing window previews. If the count is unknown, it reserves room for a scroll bar and side controls without predicting a count. A late list, a read failure or a new alias cannot move the windows. If the reserved band cannot accommodate the actual list, the rail stays hidden. Only overflowing cards scroll; the current card starts in view.

On `dd4ce5e`, accepting close cleared the desktop snapshot before hiding search. Hiding search requested layout again while the old tiles still existed. That path could make the strip visible again, this time sized for three desktops. The new path withdraws the tiles before that layout and stages the next viewport while hidden. There is no scale, size or opacity animation on entry or exit. A verified desktop handoff places newly enumerated window previews at their settled positions; it never carries window pixels into the destination.

A poll that finds the native reader busy leaves the verified rail in place. If the read exceeds its deadline or Windows supplies invalid metadata, the rail loses its authority. A switch or creation needs a fresh preflight; it cannot use another consumer's in-flight sample.

For an authorized capture, `MISSIONVIEW_RAILTRACE=1` traces opening, windows ready, validated list, local catalog, first visible rail and first enabled action with monotonic ticks. The trace starts during the accepted opening, not at the hardware key interrupt. It contains no desktop IDs, titles, aliases or paths. The WPF lifecycle and button fixtures cover intermediate visibility, painted card bounds, viewport offset and stale invokes; the native Rust layout fixture covers the production calculation. None of these substitutes for physical frame capture, mixed-DPI hit testing, Narrator or Explorer on the target machine.

The discovery batch distinguishes a deliberately hidden, cloaked or excluded window from a visible HWND whose identity could not be established or was recycled during measurement. Unknown minimized membership also invalidates an empty-list claim. Missing metadata never grants access to pixels.

## Release approval and verification limits

On 2026-12-12, the release owner authorized publication of 1.2.0 after [Windows Delivery passed for the product tree](https://github.com/JUANES545/amon-view/actions/runs/49026449408) at `7b688a80ed0c262f117346d36213fbf01af907b3`.

The following checks remain unverified on physical Windows hardware: placement and hit testing across mixed-DPI displays; IME composition and keyboard/access-key delivery; Narrator announcements and high-contrast rendering; DWM preview privacy across lock/unlock and capture-affinity changes; and Explorer switch/create readback. Neither CI nor release approval certifies these outcomes. The Show desktop reveal/withdrawal work (UX-11) remains deferred.
