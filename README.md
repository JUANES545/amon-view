# Amon View

<img src="assets/branding/amon-view.png" alt="Amon View logo" width="64" height="64">

A Mission Control-style overview for Windows. See your open windows across displays, preview them, and switch to the one you need.

## Get started

Requires **Windows 11 x64, version 24H2 (build 26100) or later**. Download `MissionView-<version>-Setup.exe` from [published releases](https://github.com/JUANES545/missionview/releases), run it, then open **Amon View** from Start. Setup includes the .NET desktop runtime.

**Version 1.2.0** uses the Rust engine with the existing WPF host and preserves your installation and saved shortcut. The desktop selector lets you name desktops locally, switch to a neighbor and create a desktop with `+`. See the [release approval and remaining Windows checks](docs/desktop-selector-v4.md#release-approval-and-verification-limits).

Press `F13` to open Overview on a new profile. Click a window to switch to it, or press `Escape` to return. Updating keeps your saved shortcut. To switch to F13 without resetting your preferences, choose **Settings → Shortcuts → Use F13**.

### Optional administrator session (local candidate)

Use **`MissionView-1.2.17-Protected-Setup.exe`** for both standard and administrator sessions. It installs for all users and includes the x64 desktop runtime. You can leave the regular edition installed. You don't need to update it. The candidate is unsigned. Check its SHA-256 against the matching `SHA256SUMS.txt` before running Setup.

1. Right-click the Amon View tray icon and choose **Quit** in all Windows sessions. Closing Settings isn't enough. Leave **Start with Windows** as it is. Both editions share one instance and `%LOCALAPPDATA%\MissionView\settings.json`.
2. Run the protected installer directly. Leave Protected 1.2.14 or 1.2.2 in place. Setup accepts a clean installation or an exact match for a verified installation, including permissions, files and uninstall records. If a file is busy, close the app using it and retry. For any other mismatch, stop. Don't delete files or change permissions.
3. Open **Amon View (Protected)** from Start in standard mode. Check **Updates & About → v1.2.17**. If the regular edition already starts when you sign in, choose **General → Use Protected at sign-in** and confirm. This option only appears for the exact registered default per-user command. It starts Protected in **standard mode** and leaves the shared profile alone. To switch back, turn off **Start with Windows** in Protected, quit it, then turn the setting on in the regular edition.
4. Choose **Settings → General → Restart as administrator…**. For a manual launch, first quit any running copy. Right-click **Amon View (Protected)** in Start or `%ProgramFiles%\Amon View Protected\MissionView.exe` and choose **Run as administrator**. Don't add arguments to the EXE.
5. Approve Windows consent if prompted. Even if Windows skips that prompt, Amon View asks separately. **Cancel** is the default. Click **Run as administrator for this session**, or Tab to it and press Space or Enter. Canceling a restart leaves the standard copy running. Canceling a manual launch closes it.
6. Use the tray icon for Settings while elevated. Choose **Quit**, then reopen **Amon View (Protected)** from Start to return to standard mode.

Use the same signed-in administrator account and desktop session, with UAC enabled and a standard desktop token. Amon View rejects other credentials, unverified installations and unknown consent policies. It never changes UAC or remembers approval. The per-user installation and extracted ZIP cannot elevate. If the regular copy is running, choose **Quit** from its tray icon before reopening **Amon View (Protected)** from Start.

The elevated session uses your saved window shortcuts, including `F13` on a fresh profile. Settings are read-only. Interactive desktop icons, Explorer file drags, the virtual desktop strip and its local labels, wallpaper file loading, external links and updates are unavailable until you return to standard mode. Administrator rights do not guarantee foreground focus or access to protected windows, exclusive full-screen apps, the lock screen or the secure desktop.

## Animated walkthroughs

### Overview and window switching

Browse previews with the keyboard, then switch to an open window.

https://github.com/user-attachments/assets/f5e6dfb9-f18e-4013-a5e5-19147b8f3fc2

<details>
<summary>Find and manage windows</summary>

#### Search and held preview

Filter the overview, then clear the search and hold `Space` to enlarge a preview.

https://github.com/user-attachments/assets/627da42d-1a03-423f-9ac1-ff43775065bd

#### App Exposé and window closure

View one app’s windows and request a normal close.

https://github.com/user-attachments/assets/7a3c89df-ee03-4988-be66-ea27a6db4b4a

</details>

<details>
<summary>Follow changes and move windows</summary>

#### Live window updates

Watch previews come and go as windows open and close.

https://github.com/user-attachments/assets/d25b3af0-6519-422d-b234-bcc726be80e6

#### Move a window between displays

Drag a preview to the other display to move the window.

https://github.com/user-attachments/assets/1295d4da-b01c-4ee6-80bc-692c0d8a4f05

</details>

<details>
<summary>Switch during a file drag or restore a window</summary>

#### File drag switching (experimental)

The clip uses a configured `Win+F12` overview shortcut to switch windows while holding a file.

https://github.com/user-attachments/assets/61afaa3a-7b5c-4150-ba7d-8c8e79cfa01c

#### Restore a minimized window

Select a window from the minimized shelf to restore it.

https://github.com/user-attachments/assets/4e6aa265-d1ed-409e-86bf-59e7bbbac960

</details>

## Working with windows

- **Search:** Type a title or app name after the overview settles. Titles are ready first. As app names arrive, matching windows appear without retyping. Some apps only expose a title. Hidden previews pause their refresh until they match again. Clear the search to use the held preview.
- **Live layout:** Eligible windows appear and disappear without taking focus. Updates respect the current filters and wait for drags or transitions to finish. Previews keep their positions when they fit; a lone maximized preview recenters. Layout positions stay in memory without saving window titles or screenshots.
- **App Exposé:** Point at an app and open App Exposé to see its windows. The bottom shelf shows minimized windows by title, without live previews. Icons load in the background. Select a window to restore it.
- **Move or close:** With **All displays** enabled, drag a preview to another display and release, or press `Escape` to cancel. To close a window, middle-click its preview, use its **X**, or choose **Close window** from its menu.

Closing sends a normal request once per window per overview session. The app decides whether to close; Amon View does not dismiss save prompts or force quit. A recognized owned prompt can take you out of the overview. If an app keeps its prompt inside the window, press `Escape` to check the last window you asked to close.

## Keyboard controls

| Key | Action |
| --- | --- |
| Overview shortcut (default `F13`) | Open the overview; press again to switch to the selection |
| App Exposé shortcut (default `Shift+F13`) | Show windows from the application under the pointer; press again to switch to the selection |
| Arrow keys | Select a matching window in that direction |
| `Tab` / `Shift+Tab` | Select the next / previous matching window in visual order |
| `Enter` | Switch to the selected window |
| Hold `Space` | Enlarge the selected live preview when the search is empty. Release to return it, even after moving keyboard focus. |
| `Shift+F10` / Menu key | Open the selected window's menu, including **Close window** |
| `Alt+S` | Show or restore the desktop from the overview |
| `Escape` | Clear the search, or cancel without switching if the search is empty |

Set shortcuts in **Settings → Shortcuts**. Both support `F1` through `F24` with `Win`, `Ctrl`, or `Alt`. App Exposé adds `Shift` to the Overview shortcut. If Overview already uses `Shift`, App Exposé has no automatic shortcut; you can record a custom one. Changing the Overview shortcut clears any custom App Exposé shortcut and restores automatic behavior.

**Use Alt+Tab** replaces the Windows switcher while Amon View runs. Use left Alt for both `Alt+Tab` and `Alt+Shift+Tab`. Releasing Alt leaves Overview open. If you choose `Win+W`, Amon View opens instead of Widgets. Windows retains security shortcuts such as `Win+L` and `Ctrl+Alt+Delete`.

**Use Win+Tab** assigns the Windows Task View shortcut to Overview. Either Windows key works. Choose **Use F13** to restore Task View.

On the regular Windows desktop, a registered F13 opens Overview through Windows' hotkey notification. A notification alone cannot select a window, confirm a file drop, restore Show desktop or identify the app under the pointer. Those actions need a fresh physical press and the original target. If the keyboard handler is unavailable, the registered primary shortcut can still open Overview; use the local controls to finish. The shortcut never requests administrator privileges or overrides a game's input policy.

**Diagnose one press.** In an authorized session, quit the existing tray instance first. With `dotnet-trace` already available, run the following in PowerShell, replacing the executable path if needed. Press the shortcut once, note whether the window appeared and accepted keyboard focus, then stop the trace with Ctrl+C.

```powershell
$env:MISSIONVIEW_SHORTCUT_TRACE = '1'
dotnet-trace collect --providers AmonView-Shortcuts:0xFFFFFFFFFFFFFFFF:4 --output shortcut.nettrace -- "$env:LOCALAPPDATA\Programs\MissionView\MissionView.exe"
Remove-Item Env:\MISSIONVIEW_SHORTCUT_TRACE
```

In PerfView, open `shortcut.nettrace` → **Events** and filter for `AmonView-Shortcuts/Stage`. `register` status 0 means Windows accepted the slot. Count `hook-physical` and `wm-received-origin-unknown` separately: seeing both does not mean two activations. `window-visible` and `focus-acquired` / `focus-not-acquired` describe different outcomes. A fallback uses `bound-hook`; App Exposé uses `bound-press-target`. The application emits at most 256 records per marked process. Its events contain no raw keys, window titles, executable paths, account names or screenshots. Missing events do not prove that a game blocked the shortcut.

### Interactive desktop icons (experimental)

Turn on **Settings → Experimental → Interactive desktop icons** to use exposed desktop icons in Overview. The option starts off. Click an icon or its name to select it. Open it with **Enter** or the same single or double click you use in Explorer. Clicking empty space closes Overview.

Drag an icon to empty space to change its position on the real desktop. Explorer controls grid alignment. Turn off **Auto arrange icons** in Windows to reposition icons. Dropping on a folder, the Recycle Bin, a window or a control cancels the drag. Amon View never transfers files this way. **Escape** cancels a drag, then clears the selection, then closes Overview.

Overview keeps the live Windows desktop when available, including animated wallpaper. When Windows already draws the icons, Amon View uses Explorer's verified positions for hover and selection without drawing a second copy. On a wallpaper-only background, icons can appear after the windows settle. If Windows hides the icons or Amon View can't verify them, the background stays visible without icon actions. App Exposé and Explorer file drags keep their usual behavior.

### Virtual desktop strip (experimental)

In **Settings → Experimental**, turn on **Show virtual desktops in Overview**. The thicker outline marks the desktop Windows has confirmed. Release your keys and select a neighboring picture to switch. The outline stays on the source until Windows replies. Scroll horizontally when the cards don't fit. Turn the option off to hide the selector.

The desktop strip and selected-window outline appear after the windows settle on all displays and hide before the windows return.

Windows can confirm that Overview is on the current desktop without assigning its tool windows a desktop ID. Amon View checks the desktop list before and after locating those windows. It verifies each application window and wallpaper assignment separately. After a switch, Overview reuses unassigned tool windows only if Windows confirms they are already on the destination.

Click a name or press **F2** on its card to edit its local alias. **Enter** saves, **Escape** discards, and selecting a neighboring picture saves the source name before switching. Moving keyboard focus alone does not save. Names must be unique in the current list and contain 1–40 text elements. If the name cannot be saved, the switch does not run. Aliases and landscape assignments live in `%LOCALAPPDATA%\MissionView\desktop-labels.sqlite` by desktop GUID; they do not rename desktops in Windows Task View. If Windows rejects a switch, a successfully saved alias stays saved. No action is retried automatically.

Overview does not wait for Explorer's live backdrop. If it is not ready, that opening keeps the cached wallpaper or dark backdrop. A later opening can use the live backdrop without covering the window previews during a swap.

On Windows 11 x64 build `26200.9711`, drag a desktop picture to change its position in Windows. The solid line marks where it will go. Hold near either edge of the cards to scroll. Release outside the row or press **Escape** to cancel. You can move the current desktop or a distant one without switching desktops. A short click still switches only to a neighbor.

To move one position, right-click the picture and choose **Move left** or **Move right**. With the keyboard, press **F6**, use the arrow keys to focus a picture, then press **Shift+F10** or the menu key. The first and last cards disable the direction beyond the end.

On the same build, drag a window preview onto another desktop's picture to move the window and follow it. You can also select the window, press **Alt+M** or **Shift+F10** outside the strip, then choose **Move to desktop and follow** and a destination. The destination can be several desktops away. **Escape** cancels a drag. Dropping on a name, **+**, **×** or a gap in the strip cancels it too. Hovering or switching desktops normally never moves the selection.

Wait for the destination to light up or the move menu to become available. If the check fails, Overview shows the reason without interrupting you. For a window running with higher permissions, use **Win+Tab** in Windows. Starting Amon View as administrator disables the desktop strip.

Overview reopens on the confirmed destination and keeps the window selected if it can still verify it. Minimized, pinned, elevated, protected or ambiguous windows cannot move this way. If Windows cannot confirm both steps, check [Task View](https://support.microsoft.com/en-us/windows/experience/configure-multiple-desktops-in-windows) before trying again. The window may already have moved. Amon View never repeats the move or switches through intermediate desktops.

To choose a desktop while holding a window, press and hold the primary mouse button on its preview in Overview. You don't need to move the pointer first. Hold **Win+Ctrl** and tap **Left** or **Right** once per desktop. Release the mouse over the window grid on the original display to move the window once, keeping its size and position. You can release the keys first. This requires the virtual desktop strip, an empty search and the same Windows build as the picture drop.

**Escape** cancels without switching back. Returning to the original desktop, trying to go past either end or releasing outside the grid cancels the move. Wait for the destination before releasing if you tap twice quickly. If two changes are still outstanding, Amon View cancels rather than dropping on the intermediate desktop.

A solid outline in your selection color marks the current desktop. A short line under the picture shows keyboard focus. The dragged preview shrinks around your grab point anywhere inside the desktop strip, including names, gaps and controls. Only another desktop's picture with a thick solid border and a bright bar below the name is a verified drop target. Move outside the strip without releasing to restore the preview's size. Reduced motion and high contrast skip the animation.

The right **+** requests a new desktop and lets Windows choose its position. On Windows 11 x64 build `26200.9711`, a second **+** can appear on the left after Amon View verifies the desktop list with Explorer. It creates a desktop, moves only that new desktop to the start of the full list and switches to it. Both buttons stay in place as you scroll.

Overview checks that Windows reports exactly one new desktop and keeps the existing desktops in order. It follows a confirmed change of active desktop. If a step fails, the new desktop may already exist. Check Task View before trying again. Amon View never retries creation or deletes a desktop to undo a failed step.

On the same verified build, use **×** in the upper-left corner of a card to close that desktop. It appears on the current card and when you hover over or focus another card. Press **F6** to enter the strip, **Tab** to focus a close button, then **Enter** or **Space**. The button is unavailable while you edit a name or when only one desktop remains.

Windows moves open windows to the desktop immediately to the left, or to the right if you close the first desktop. Closing a background desktop keeps you on the current one. Closing the current desktop takes you to that neighbor. If Windows doesn't confirm the result, check Task View before closing another desktop.

Each desktop keeps its bundled landscape across renames and reordering. High contrast uses system colors instead of artwork.

In **Settings → Experimental**, **Show current desktop windows** covers only the active card. Turn on **Show windows from other desktops** separately to see their windows too. This option is off by default, including after an update. It can reveal private content on each display without switching desktops.

Windows draws eligible windows in their actual positions and stacking order without switching desktops or saving screenshots. A window spanning two displays appears cropped on each display. Each card shows up to six windows per display. If Amon View cannot verify a window or Windows rejects its thumbnail, the card omits it instead of drawing an app icon.

A clipped card, missing desktop or capture permissions, or high contrast can prevent live previews. Window previews pause when Overview loses focus.

Turn on **Show desktop backgrounds** to use the local JPEG or PNG assigned to each desktop. Card backgrounds stay still, even when the main Overview background is animated. Missing or unsupported files, remote paths and offline placeholders retain the landscape. Amon View does not save or send wallpaper images.

For each desktop snapshot, Amon View can retry a busy wallpaper read twice. Confirming which desktop is active has its own timeout and retry budget, so a slow file read does not consume the last chance to confirm its result. If Windows temporarily cannot identify the desktops, Amon View hides the pictures. A matching observation can show previously confirmed pictures again without reopening the files. Changing the wallpaper or the desktop list starts a fresh attempt.

While Overview is open, selecting an adjacent card or switching via Windows can carry Overview to the destination. Amon View checks the active desktop, hides the old overview and rebuilds it from the destination's windows. A normal switch leaves keyboard focus with Windows. After **Move to desktop and follow**, Overview can resume keyboard input if Windows focused the same verified window. Amon View stops waiting after two seconds, but cannot cancel a move that Windows has already received. Until that call returns, it keeps the affected surfaces hidden and does not reuse them.

If the destination app keeps keyboard focus, click **Focus Overview** to use arrows, search, or Esc in Overview again. While the surfaces are hidden during the handoff, the existing keyboard listener can cancel the handoff on Esc without consuming the key.

A confirmed destination does not need any open windows. Overview can show the empty display and its desktop strip, so you can select a neighbor without opening an application. During the handoff it can recheck Windows' desktop membership and active ID; it does not repeat the desktop switch. A closed Overview stays closed.

The strip reads Explorer's desktop list, following the approach used by [PowerToys FancyZones](https://github.com/microsoft/PowerToys/blob/main/src/modules/fancyzones/FancyZonesLib/VirtualDesktop.cpp). Explorer's metadata is not a documented API. The [public Windows API](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nn-shobjidl_core-ivirtualdesktopmanager) verifies a window's desktop ID but does not list or switch desktops.

### Switch windows during a file drag (experimental)

While holding a left-button file drag in Explorer, press your configured overview shortcut. Once previews settle, hover a non-minimized window on the current virtual desktop and press the shortcut again without releasing. Drop the file in the destination app, not on the preview. Use **All displays** for a target on another display.

Press `Escape` to cancel. If you release too soon, press the shortcut again to exit without switching. This workflow excludes App Exposé and swapped mouse buttons. Windows must deliver the drag and shortcut events and allow the target to take focus; the destination app decides whether to accept the file.

## Make it yours

Click the **Amon View** icon in the Windows notification area or open **Amon View** from Start to open Settings. If you minimized Settings, either action restores the same window, as does clicking its taskbar button. Right-click the notification icon and select **Open overview**, or use your configured shortcut, to open Overview.

After you choose **Show desktop** in Overview, press the primary shortcut once to restore your windows, then again to open Overview. If you already returned to an application or used Windows' own `Win+D`, the next press opens Overview. **Open overview** in the tray opens Overview directly; **Show / restore desktop** asks Windows to toggle the desktop.

Windows sign-in and the installer restart keep Amon View in the background. If an old pin launches it in the background, unpin it and pin the updated Start shortcut. For a portable copy, launch `MissionView.exe --settings` to open Settings.

In Settings you can customize startup, shortcuts, hot corners, thumbnail size, dimming, the selection border, and display scope. Press `Enter` to apply a new hot-corner delay. **Show minimized windows in Overview** is on by default and independent of the App Exposé shelf.

Updates are manual. This build does not contact the old update feed, download an installer, or launch one, even if an earlier profile enabled automatic updates.

**Preferences on upgrade:** Amon View keeps `%LOCALAPPDATA%\MissionView\settings.json` if it exists. Only when it is missing does the app import validated settings from `RustPersonalPreview\settings.json` under that directory. Import never overwrites a competing file or deletes the old profile. Sign-in startup and automatic updates are not enabled by importing a preview profile. If the canonical profile cannot be read or validated, startup stops instead of overwriting it. If both files exist and you prefer particular preview choices, keep backups and change those choices in Settings; the app does not merge them silently.

## Contribute

Read the [contribution guide](CONTRIBUTING.md) to submit changes from a fork or [report a security issue](CONTRIBUTING.md#reporting-security-issues).

See the [desktop and Overview interaction contract](docs/desktop-ux-contingencies.md) for failure cases and acceptance criteria.

## License

[MIT](LICENSE). Based on [miguelo96/WindowScatter](https://github.com/miguelo96/WindowScatter), via [RuoChen5251/WindowScatter](https://github.com/RuoChen5251/WindowScatter). Original copyright notices remain in LICENSE.
