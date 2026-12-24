# Amon View guide

[Amon View trailer](../README.md) · [Window controls](#working-with-windows) · [Keyboard shortcuts](#keyboard-controls) · [Settings](#settings-and-preferences) · [Demos](#video-demos)

[Administrator sessions](#run-as-administrator-for-one-session) · [Shortcut diagnostics](#shortcut-diagnostics) · [Desktop settings](#desktop-settings) · [Virtual desktops](#virtual-desktop-strip) · [File drags](#switch-windows-during-a-file-drag)

## Install or update

Use Windows 11 x64, version 24H2 (build 26100) or later. Download `MissionView-1.2.19-Setup.exe` and `SHA256SUMS.txt` from the [1.2.19 release](https://github.com/JUANES545/amon-view/releases/tag/v1.2.19). The unsigned installer includes the .NET desktop runtime and installs Amon View for all users. Use the same installer for standard and administrator sessions.

Before running Setup, open PowerShell in your download folder:

```powershell
Get-FileHash .\MissionView-1.2.19-Setup.exe -Algorithm SHA256
```

Compare the hash with the **Setup.exe** entry in `SHA256SUMS.txt`. If they differ, do not run the installer. For a first installation, run Setup, then open **Amon View** from Start. Setup does not launch the app.

### Upgrade instructions

Updates are manual. This build does not contact the old update feed, download an installer, or launch one, even if an earlier profile enabled automatic updates.

1. Right-click the tray icon and choose **Quit** in all Windows sessions. Closing Settings isn't enough.
2. **Keep the Program Files installation**, including 1.2.18. If you have an older per-user installation (including 1.2.0 or 1.2.15), remove only that copy in **Windows Settings → Apps → Installed apps**. This removes its files and Start shortcut, not `%LOCALAPPDATA%\MissionView\settings.json`. Setup stops if the old per-user registration remains. Each Windows user manages their own old copy.
3. Run Setup. It accepts a clean destination or a verified machine installation of 1.2.18, 1.2.17, 1.2.14 or 1.2.2. It preserves the verified 1.2.18 shortcut and replaces older shared shortcuts with **Amon View**. If verification fails, don't delete files or change permissions.
4. Open **Amon View** from Start. Check **Updates & About → v1.2.19**. If you previously enabled **Start with Windows**, choose **General → Restore sign-in startup** if offered. Confirm to replace the exact old default sign-in command or restore a missing entry. Windows will open Amon View in standard mode. Other commands stay untouched.

Updating keeps your saved shortcuts, including `F13`. To change them, see [Keyboard controls](#keyboard-controls).

## Run as administrator for one session

Choose **Settings → General → Restart as administrator…**. For a manual launch, first quit the app from the tray, then right-click **Amon View** in Start and choose **Run as administrator**. The installed EXE also accepts a manual administrator launch without arguments.

Approve Windows consent if prompted. Even if Windows skips that prompt, Amon View asks separately. **Cancel** is the default. Click **Run as administrator for this session**, or Tab to it and press Space or Enter. Canceling a restart leaves the standard copy running. Canceling a manual launch closes it. Choose **Quit** and reopen **Amon View** from Start to return to standard mode.

Use the same signed-in administrator account and desktop session, with UAC enabled and a standard desktop token. Amon View rejects other credentials, unverified installations and unknown consent policies. It never changes UAC or remembers approval. The old per-user installation and extracted ZIP cannot elevate.

The elevated session uses your saved window shortcuts or the defaults if you have no profile. Settings are read-only. Interactive desktop icons, Explorer file drags, the virtual desktop strip and its local labels, wallpaper file loading, external links and updates are unavailable until you return to standard mode. Administrator rights do not guarantee foreground focus or access to protected windows, exclusive full-screen apps, the lock screen or the secure desktop.

## Working with windows

Press your [Overview shortcut](#keyboard-controls) and click a preview to switch windows. To try it without a shortcut, right-click the Amon View icon in the Windows notification area and choose **Open overview**.

- **Search:** Type a title or app name after the overview settles. Titles are ready first. As app names arrive, matching windows appear without retyping. Some apps only expose a title. Hidden previews pause their refresh until they match again. Clear the search to use the held preview.
- **Live layout:** Eligible windows appear and disappear without taking focus. Updates respect the current filters and wait for drags or transitions to finish. Previews keep their positions when they fit; a lone maximized preview recenters. Layout positions stay in memory without saving window titles or screenshots.
- **App Exposé:** Point at an app and open App Exposé to see its windows. The bottom shelf shows minimized windows by title, without live previews. Icons load in the background. Select a window to restore it.
- **Move or close:** With **All displays** enabled, drag a preview to another display and release, or press `Escape` to cancel. To close a window, middle-click its preview, use its **X**, or choose **Close window** from its menu.

Closing sends a normal request once per window per overview session. The app decides whether to close; Amon View does not dismiss save prompts or force quit. A recognized owned prompt can take you out of the overview. If an app keeps its prompt inside the window, press `Escape` to check the last window you asked to close.

## Keyboard controls

New profiles and **Reset settings** on `main` use `Win+W` for Overview and `Win+Shift+W` for App Exposé. Choose **Settings → Shortcuts → Use Win+W** to restore the default shortcut without resetting other preferences. While Amon View runs, `Win+W` opens Overview instead of Widgets.

**Version 1.2.19** defaults to `F13` and `Shift+F13`. To use the shortcuts in the trailer, open **Settings → Shortcuts**, click the current key next to **Overview shortcut** and press `Win+W`.

| Key | Action |
| --- | --- |
| Overview shortcut | Open the overview; press again to switch to the selection |
| App Exposé shortcut | Show windows from the application under the pointer; press again to switch to the selection |
| Arrow keys | Select a matching window in that direction |
| `Tab` / `Shift+Tab` | Select the next / previous matching window in visual order |
| `Enter` | Switch to the selected window |
| Hold `Space` | Enlarge the selected live preview when the search is empty. Release to return it, even after moving keyboard focus. |
| `Shift+F10` / Menu key | Open the selected window's menu, including **Close window** |
| `Alt+S` | Show or restore the desktop from the overview |
| `Escape` | Clear the search, or cancel without switching if the search is empty |

To record a custom shortcut, click its current value and press a combination such as `Ctrl+Alt+F9`. Press `Escape` to cancel. Both shortcuts support `F1` through `F24` with `Win`, `Ctrl`, or `Alt`. For Overview, you can also record `F13` on its own.

App Exposé adds `Shift` to the Overview shortcut. If Overview already uses `Shift`, App Exposé has no automatic shortcut; you can record a custom one. Changing the Overview shortcut clears any custom App Exposé shortcut and restores automatic behavior.

**Use Alt+Tab** replaces the Windows switcher while Amon View runs. Use left Alt for both `Alt+Tab` and `Alt+Shift+Tab`. Releasing Alt leaves Overview open. Windows retains security shortcuts such as `Win+L` and `Ctrl+Alt+Delete`.

**Use Win+Tab** assigns the Windows Task View shortcut to Overview. Either Windows key works. Choose another Overview shortcut to restore Task View.

When Windows registers the Overview shortcut, its hotkey notification can open Overview on the regular desktop. A notification alone cannot select a window, confirm a file drop, restore Show desktop or identify the app under the pointer. Those actions need a fresh physical press and the original target. If the keyboard handler is unavailable, the registered primary shortcut can still open Overview; use the local controls to finish. The shortcut never requests administrator privileges or overrides a game's input policy.

### Shortcut diagnostics

In an authorized session, quit the existing tray instance first. With `dotnet-trace` already available, run the following in 64-bit PowerShell, replacing the executable path if needed. Press the shortcut once, note whether the window appeared and accepted keyboard focus, then stop the trace with Ctrl+C.

```powershell
$env:MISSIONVIEW_SHORTCUT_TRACE = '1'
dotnet-trace collect --providers AmonView-Shortcuts:0xFFFFFFFFFFFFFFFF:4 --output shortcut.nettrace -- "$env:ProgramFiles\Amon View Protected\MissionView.exe"
Remove-Item Env:\MISSIONVIEW_SHORTCUT_TRACE
```

In PerfView, open `shortcut.nettrace` → **Events** and filter for `AmonView-Shortcuts/Stage`. `register` status 0 means Windows accepted the slot. Count `hook-physical` and `wm-received-origin-unknown` separately: seeing both does not mean two activations. `window-visible` and `focus-acquired` / `focus-not-acquired` describe different outcomes. A fallback uses `bound-hook`; App Exposé uses `bound-press-target`. The application emits at most 256 records per marked process. Its events contain no raw keys, window titles, executable paths, account names or screenshots. Missing events do not prove that a game blocked the shortcut.

## Desktop settings

In the current source build, open **Settings → Desktop** to turn each feature on or off. New standard profiles and **Reset settings** start with all six options on. Updates preserve saved choices. Older profiles keep missing desktop options off, except file drag switching, which was already on. Importing a preview profile leaves interactive icons and other desktops' window previews off.

**Before sharing your screen**, turn off **Show windows from other desktops** if you want to keep those windows private. Dragging an interactive icon changes its position on your Windows desktop.

**Version 1.2.19** predates the Desktop tab. Its strip, previews, card backgrounds and interactive icons start off. File drag switching has no separate switch in that release.

### Interactive desktop icons

With **Interactive desktop icons** on, click an exposed icon or its name in Overview to select it. Open it with **Enter** or the same single or double click you use in Explorer. Clicking empty space closes Overview.

Drag an icon to empty space to change its position on the real desktop. Explorer controls grid alignment. Turn off **Auto arrange icons** in Windows to reposition icons. Dropping on a folder, the Recycle Bin, a window or a control cancels the drag. Amon View never transfers files this way. **Escape** cancels a drag, then clears the selection, then closes Overview.

Overview keeps the live Windows desktop when available, including animated wallpaper. When Windows already draws the icons, Amon View uses Explorer's verified positions for hover and selection without drawing a second copy. On a wallpaper-only background, icons can appear after the windows settle. If Windows hides the icons or Amon View can't verify them, the background stays visible without icon actions. App Exposé and Explorer file drags keep their usual behavior.

### Virtual desktop strip

Turn off **Show virtual desktops in Overview** to hide the strip. This pauses both window preview options, card backgrounds and desktop actions, including keyboard moves. Your choices return when you show the strip again. Desktop icons and file drag switching work independently.

The thicker outline marks the desktop Windows has confirmed. Release your keys and select a neighboring picture to switch. The outline stays on the source until Windows replies. Scroll horizontally when the cards don't fit.

The desktop strip and selected-window outline appear after the windows settle on all displays and hide before the windows return.

Windows can confirm that Overview is on the current desktop without assigning its tool windows a desktop ID. Amon View checks the desktop list before and after locating those windows. It verifies each application window and wallpaper assignment separately. After a switch, Overview reuses unassigned tool windows only if Windows confirms they are already on the destination.

#### Name a desktop

Click a name or press **F2** on its card to edit its local alias. **Enter** saves, **Escape** discards, and selecting a neighboring picture saves the source name before switching. Moving keyboard focus alone does not save. Names must be unique in the current list and contain 1–40 text elements. If the name cannot be saved, the switch does not run. Aliases and landscape assignments live in `%LOCALAPPDATA%\MissionView\desktop-labels.sqlite` by desktop GUID; they do not rename desktops in Windows Task View. If Windows rejects a switch, a successfully saved alias stays saved. No action is retried automatically.

#### Reorder desktops

On Windows 11 x64 build `26200.9711`, drag a desktop picture to change its position in Windows. The solid line marks where it will go. Hold near either edge of the cards to scroll. Release outside the row or press **Escape** to cancel. You can move the current desktop or a distant one without switching desktops. A short click still switches only to a neighbor.

To move one position, right-click the picture and choose **Move left** or **Move right**. With the keyboard, press **F6**, use the arrow keys to focus a picture, then press **Shift+F10** or the menu key. The first and last cards disable the direction beyond the end.

#### Move a window to another desktop

On Windows 11 x64 build `26200.9711`, drag a window preview onto another desktop's picture to move the window and follow it. You can also select the window, press **Alt+M** or **Shift+F10** outside the strip, then choose **Move to desktop and follow** and a destination. The destination can be several desktops away. **Escape** cancels a drag. Dropping on a name, **+**, **×** or a gap in the strip cancels it too. Hovering or switching desktops normally never moves the selection.

Wait for the destination to light up or the move menu to become available. If the check fails, Overview shows the reason without interrupting you. For a window running with higher permissions, use **Win+Tab** in Windows. Starting Amon View as administrator disables the desktop strip.

Overview reopens on the confirmed destination and keeps the window selected if it can still verify it. Minimized, pinned, elevated, protected or ambiguous windows cannot move this way. If Windows cannot confirm both steps, check [Task View](https://support.microsoft.com/en-us/windows/experience/configure-multiple-desktops-in-windows) before trying again. The window may already have moved. Amon View never repeats the move or switches through intermediate desktops.

To choose a desktop while holding a window, press and hold the primary mouse button on its preview in Overview. You don't need to move the pointer first. Hold **Win+Ctrl** and tap **Left** or **Right** once per desktop. Release the mouse over the window grid on the original display to move the window once, keeping its size and position. You can release the keys first. This requires the virtual desktop strip, an empty search and the same Windows build as the picture drop.

**Escape** cancels without switching back. Returning to the original desktop, trying to go past either end or releasing outside the grid cancels the move. Wait for the destination before releasing if you tap twice quickly. If two changes are still outstanding, Amon View cancels rather than dropping on the intermediate desktop.

A solid outline in your selection color marks the current desktop. A short line under the picture shows keyboard focus. The dragged preview shrinks around your grab point anywhere inside the desktop strip, including names, gaps and controls. Only another desktop's picture with a thick solid border and a bright bar below the name is a verified drop target. Move outside the strip without releasing to restore the preview's size. Reduced motion and high contrast skip the animation.

#### Create or close a desktop

The right **+** requests a new desktop and lets Windows choose its position. On Windows 11 x64 build `26200.9711`, a second **+** can appear on the left after Amon View verifies the desktop list with Explorer. It creates a desktop, moves only that new desktop to the start of the full list and switches to it. Both buttons stay in place as you scroll.

Overview checks that Windows reports exactly one new desktop and keeps the existing desktops in order. It follows a confirmed change of active desktop. If a step fails, the new desktop may already exist. Check Task View before trying again. Amon View never retries creation or deletes a desktop to undo a failed step.

On the same verified build, use **×** in the upper-left corner of a card to close that desktop. It appears on the current card and when you hover over or focus another card. Press **F6** to enter the strip, **Tab** to focus a close button, then **Enter** or **Space**. The button is unavailable while you edit a name or when only one desktop remains.

Windows moves open windows to the desktop immediately to the left, or to the right if you close the first desktop. Closing a background desktop keeps you on the current one. Closing the current desktop takes you to that neighbor. If Windows doesn't confirm the result, check Task View before closing another desktop.

#### Previews and backgrounds

Each desktop keeps its bundled landscape across renames and reordering. High contrast uses system colors instead of artwork.

Overview does not wait for Explorer's live backdrop. If it is not ready, that opening keeps the cached wallpaper or dark backdrop. A later opening can use the live backdrop without covering the window previews during a swap.

**Show current desktop windows** controls the active card. **Show windows from other desktops** controls the other cards independently, without switching desktops.

Windows draws eligible windows in their actual positions and stacking order without switching desktops or saving screenshots. A window spanning two displays appears cropped on each display. Each card shows up to six windows per display. If Amon View cannot verify a window or Windows rejects its thumbnail, the card omits it instead of drawing an app icon.

A clipped card, missing desktop or capture permissions, or high contrast can prevent live previews. Window previews pause when Overview loses focus.

**Show desktop backgrounds** uses the local JPEG or PNG assigned to each desktop. Card backgrounds stay still, even when the main Overview background is animated. Missing or unsupported files, remote paths and offline placeholders retain the landscape. Amon View does not save or send wallpaper images.

For each desktop snapshot, Amon View can retry a busy wallpaper read twice. Confirming which desktop is active has its own timeout and retry budget, so a slow file read does not consume the last chance to confirm its result. If Windows temporarily cannot identify the desktops, Amon View hides the pictures. A matching observation can show previously confirmed pictures again without reopening the files. Changing the wallpaper or the desktop list starts a fresh attempt.

#### Focus after switching desktops

While Overview is open, selecting an adjacent card or switching via Windows can carry Overview to the destination. Amon View checks the active desktop, hides the old overview and rebuilds it from the destination's windows. A normal switch leaves keyboard focus with Windows. After **Move to desktop and follow**, Overview can resume keyboard input if Windows focused the same verified window. Amon View stops waiting after two seconds, but cannot cancel a move that Windows has already received. Until that call returns, it keeps the affected surfaces hidden and does not reuse them.

If the destination app keeps keyboard focus, click **Focus Overview** to use arrows, search, or Esc in Overview again. While the surfaces are hidden during the handoff, the existing keyboard listener can cancel the handoff on Esc without consuming the key.

A confirmed destination does not need any open windows. Overview can show the empty display and its desktop strip, so you can select a neighbor without opening an application. During the handoff it can recheck Windows' desktop membership and active ID; it does not repeat the desktop switch. A closed Overview stays closed.

The strip reads Explorer's desktop list, following the approach used by [PowerToys FancyZones](https://github.com/microsoft/PowerToys/blob/main/src/modules/fancyzones/FancyZonesLib/VirtualDesktop.cpp). Explorer's metadata is not a documented API. The [public Windows API](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nn-shobjidl_core-ivirtualdesktopmanager) verifies a window's desktop ID but does not list or switch desktops.

See the [desktop selector's release approval and verification limits](desktop-selector-v4.md#release-approval-and-verification-limits) and [desktop and Overview interaction contract](desktop-ux-contingencies.md) for failure cases and acceptance criteria.

### Switch windows during a file drag

Turn off **Switch windows during a file drag** to leave Explorer drags alone. This does not disable ordinary window switching or dragging window previews between displays.

While holding a left-button file drag in Explorer, press your configured overview shortcut. Once previews settle, hover a non-minimized window on the current virtual desktop and press the shortcut again without releasing. Drop the file in the destination app, not on the preview. Use **All displays** for a target on another display.

Press `Escape` to cancel. If you release too soon, press the shortcut again to exit without switching. This workflow excludes App Exposé and swapped mouse buttons. Windows must deliver the drag and shortcut events and allow the target to take focus; the destination app decides whether to accept the file.

## Settings and preferences

Click the **Amon View** icon in the Windows notification area or open **Amon View** from Start to open Settings. If you minimized Settings, either action restores the same window, as does clicking its taskbar button. Right-click the notification icon and select **Open overview**, or use your configured shortcut, to open Overview.

After you choose **Show desktop** in Overview, press the primary shortcut once to restore your windows, then again to open Overview. If you already returned to an application or used Windows' own `Win+D`, the next press opens Overview. **Open overview** in the tray opens Overview directly; **Show / restore desktop** asks Windows to toggle the desktop.

If you enable **Start with Windows**, Amon View starts in the background at sign-in. If an old pin points to a removed copy, unpin it and pin the updated Start shortcut. For a portable copy, launch `MissionView.exe --settings` to open Settings.

In Settings you can customize startup, shortcuts, hot corners, thumbnail size, dimming, the selection border, and display scope. Press `Enter` to apply a new hot-corner delay. **Show minimized windows in Overview** is on by default and independent of the App Exposé shelf.

**Preferences on upgrade:** Amon View keeps `%LOCALAPPDATA%\MissionView\settings.json` if it exists. Only when it is missing does the app import validated settings from `RustPersonalPreview\settings.json` under that directory. Import never overwrites a competing file or deletes the old profile. Sign-in startup and automatic updates are not enabled by importing a preview profile. If the canonical profile cannot be read or validated, startup stops instead of overwriting it. If both files exist and you prefer particular preview choices, keep backups and change those choices in Settings; the app does not merge them silently.

## Video demos

### Switch windows with the keyboard

Open Overview, use the arrow keys to select a preview, then press `Enter` to switch to that window.

https://github.com/user-attachments/assets/f5e6dfb9-f18e-4013-a5e5-19147b8f3fc2

### Search and preview a window

Filter Overview, then clear the search and hold `Space` to enlarge a preview.

https://github.com/user-attachments/assets/627da42d-1a03-423f-9ac1-ff43775065bd

### Close a window in App Exposé

View one app's windows and request a normal close.

https://github.com/user-attachments/assets/7a3c89df-ee03-4988-be66-ea27a6db4b4a

### Live window updates

Watch previews come and go as windows open and close.

https://github.com/user-attachments/assets/d25b3af0-6519-422d-b234-bcc726be80e6

### Move a window between displays

Drag a preview to the other display to move the window.

https://github.com/user-attachments/assets/1295d4da-b01c-4ee6-80bc-692c0d8a4f05

### Switch windows while dragging a file

This demo uses `Win+F12` as a custom Overview shortcut for [file drag switching](#switch-windows-during-a-file-drag).

https://github.com/user-attachments/assets/61afaa3a-7b5c-4150-ba7d-8c8e79cfa01c

### Restore a minimized window

Select a window from the minimized shelf to restore it.

https://github.com/user-attachments/assets/4e6aa265-d1ed-409e-86bf-59e7bbbac960

[Back to Amon View](../README.md) · [Contribute or report a problem](../CONTRIBUTING.md) · [Report a security issue](../CONTRIBUTING.md#reporting-security-issues)
