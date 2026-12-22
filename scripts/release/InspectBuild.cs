using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

// Metadata only: do not load either managed assembly or the native DLL.
bool productionOnly = args is ["--production", _];
if (!productionOnly && (args.Length is not (2 or 3) || (args.Length == 3 && args[2] != "--personal")))
    throw new ArgumentException("Pass --production and the official output, or reference and experimental outputs with optional --personal.");
var opcodes = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
    .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(op => (ushort)op.Value);
if (!productionOnly) Inspect(args[0], false);
Inspect(args[1], true);

void Inspect(string directory, bool rust)
{
    using var file = File.OpenRead(Path.Combine(directory, "MissionView.dll"));
    using var pe = new PEReader(file);
    var md = pe.GetMetadataReader();
    var methods = new Dictionary<int, string>();
    var calls = new Dictionary<string, HashSet<string>>();
    var startup = new List<string>();
    var shutdown = new List<string>();
    var closePath = new List<string>();
    var imports = new HashSet<string>();
    var wallpaperErrorImports = new HashSet<string>();
    var labels = new List<string>();
    bool production = rust && productionOnly;
    bool hybrid = rust && (args.Length == 3 || production);
    string engine = production ? "amon_engine.dll" : "amon_navigation.dll";
    var manifest = ReadAppManifest(Path.Combine(directory, "MissionView.exe"));
    if (production)
    {
        var level = manifest.Descendants().Single(e => e.Name.LocalName == "requestedExecutionLevel");
        if ((string?)level.Attribute("level") != "asInvoker" || (string?)level.Attribute("uiAccess") != "false")
            throw new InvalidDataException("Normal startup must be asInvoker without UIAccess.");
    }
    bool commonControlsV6 = manifest.Descendants().Any(n => n.Name.LocalName == "assemblyIdentity" &&
        (string?)n.Attribute("name") == "Microsoft.Windows.Common-Controls" && (string?)n.Attribute("version") == "6.0.0.0" &&
        (string?)n.Attribute("processorArchitecture") == "amd64" && (string?)n.Attribute("publicKeyToken") == "6595b64144ccf1df");
    if (commonControlsV6 != hybrid || !manifest.Descendants().Any(n => n.Name.LocalName == "dpiAwareness" && n.Value == "PerMonitorV2"))
        throw new InvalidDataException($"{directory}: unexpected apphost activation manifest.");
    var hasAdapter = false;
    foreach (var th in md.TypeDefinitions)
    {
        var type = md.GetTypeDefinition(th);
        string name = md.GetString(type.Name);
        if (name == "RustLayout") hasAdapter = true;
        foreach (var h in type.GetMethods())
        {
            var m = md.GetMethodDefinition(h);
            methods.Add(MetadataTokens.GetToken(h), name + "." + md.GetString(m.Name));
            if ((m.Attributes & MethodAttributes.PinvokeImpl) != 0)
            {
                var import = m.GetImport();
                string library = md.GetString(md.GetModuleReference(import.Module).Name);
                if (production && library == "amon_navigation.dll") throw new InvalidDataException("A production import targets the research engine.");
                if (library == engine)
                    imports.Add(md.GetString(import.Name));
                if (name == "DesktopWallpaperImages" && md.GetString(import.Name) is "CreateFileW" or "GetFileInformationByHandleEx" &&
                    (import.Attributes & MethodImportAttributes.SetLastError) != 0)
                    wallpaperErrorImports.Add(md.GetString(import.Name));
            }

        }
    }
    foreach (var h in md.MemberReferences)
    {
        var m = md.GetMemberReference(h);
        if (m.Parent.Kind != HandleKind.TypeReference) continue;
        var type = md.GetTypeReference((TypeReferenceHandle)m.Parent);
        methods.Add(MetadataTokens.GetToken(h), md.GetString(type.Name) + "." + md.GetString(m.Name));
    }
    string cardWorker = methods.Values.Single(n => n.StartsWith("<RefreshDesktopCardsAsync>d__", StringComparison.Ordinal) && n.EndsWith(".MoveNext", StringComparison.Ordinal));
    string iconWorker = methods.Values.Single(n => n.StartsWith("<ReadDesktopIconsAsync>d__", StringComparison.Ordinal) && n.EndsWith(".MoveNext", StringComparison.Ordinal));
    string desktopPoll = methods.Values.Single(n => n.StartsWith("<ObserveDesktopAsync>d__", StringComparison.Ordinal) && n.EndsWith(".MoveNext", StringComparison.Ordinal));
    string cardContent = methods.Values.Single(n => n.StartsWith("<RefreshCardContentAsync>d__", StringComparison.Ordinal) && n.EndsWith(".MoveNext", StringComparison.Ordinal));
    string desktopAction = methods.Values.Single(n => n.StartsWith("<ChangeVirtualDesktopAsync>d__", StringComparison.Ordinal) && n.EndsWith(".MoveNext", StringComparison.Ordinal));
    string aliasSave = methods.Values.Single(n => n.StartsWith("<SaveDesktopEditAsync>d__", StringComparison.Ordinal) && n.EndsWith(".MoveNext", StringComparison.Ordinal));
    string shortcutWorker = methods.Values.Single(n => n.StartsWith("<<QueueShortcut>", StringComparison.Ordinal) && n.EndsWith(".MoveNext", StringComparison.Ordinal));
    string nav = rust ? "RustNavigation." : "OverviewNavigation.";
    string layout = rust ? "RustLayout." : "WindowLayoutCalculator.";
    var expected = new (string Caller, string Callee)[]
    {
        ("HotCornerManager.Timer_Tick", "HotCornerManager.Sample"), ("HotCornerManager.Sample", "HotCornerManager.ResetDwell"),
        ("HotCornerManager.Sample", "MonitorBounds.get_Handle"), ("HotCornerManager.Sample", "MonitorBounds.get_Right"),
        ("HotCornerManager.Sample", "MonitorBounds.get_Bottom"),
        (hybrid ? "MainWindow.RoutePersonalKey" : "MainWindow.Window_KeyUp", "MainWindow.ReleaseHeldPreview"),
        (hybrid ? "MainWindow.RoutePersonalKey" : "MainWindow.Window_KeyUp", "KeyEventArgs.get_SystemKey"),
        ("MainWindow.ReleaseHeldPreview", "HeldPreviewState.Release"),
        ("MainWindow.StartScatter", "MonitorHelper.NearestHandle"), ("MainWindow.StartScatter", "MonitorHelper.SameTopology"),
        ("MainWindow.StartScatter", "AppSettings.get_InteractiveDesktopIcons"),
        ("MainWindow.StartScatter", "DesktopCaptureManager.CurrentDesktopSource"),
        ("MainWindow.PrepareView", "DesktopCaptureManager.TryCaptureDesktop"),
        (iconWorker, "DesktopCaptureManager.IconSurface"),
        ("ExplorerDesktopIcons.LoadIcon", "ExplorerDesktopIcons.DisplayName"),
        ("ExplorerDesktopIcons.Visit", "ExplorerDesktopIcons.ReadNativeBounds"),
        ("MainWindow.CompleteOverviewOpening", "MainWindow.RefreshDesktopIcons"),
        ("MainWindow.ScatterCanvas_MouseLeftButtonDown", "MainWindow.BeginDesktopIconPress"),
        ("MainWindow.DesktopIconMouseUp", "DesktopIconGesture.End"),
        ("MainWindow.DesktopIconMouseUp", "MainWindow.InvokeDesktopIcon"),
        (hybrid ? "MainWindow.RoutePersonalKey" : "MainWindow.Window_KeyDown", "MainWindow.RouteDesktopIconKey"),
        ("MainWindow.RouteDesktopIconKey", "MainWindow.InvokeDesktopIcon"),
        (iconWorker, "ExplorerDesktopIcons.RunAsync"), (iconWorker, "DesktopIconLayer.Render"),
        (iconWorker, "MainWindow.CancelSessionImmediately"),
        ("ExplorerDesktopIcons.Visit", "IShellWindows.FindWindowSW"),
        ("ExplorerDesktopIcons.Visit", "ExplorerDesktopIcons.Apply"),
        ("ExplorerDesktopIcons.Apply", "IFolderView2.SelectAndPositionItems"),
        ("ExplorerDesktopIcons.Apply", "IFolderView2.GetItemPosition"),
        ("ExplorerDesktopIcons.Apply", "Windows.ShellExecuteExW"),
        ("MainWindow.VirtualDesktopAt", "DesktopRailDrop.At"), ("MainWindow.UpdateDragPreview", "MainWindow.VirtualDesktopAt"),
        ("MainWindow.DesktopButton_Click", "OverviewDesktopButton.get_AvailableGeneration"),
        ("MainWindow.DesktopButton_Click", "MainWindow.ExitOverviewToDesktop"),
        ("MainWindow.ExitOverviewToDesktop", "DesktopToggle.CompleteOverviewExit"),
        ("MainWindow.GetDesktopButtonGeneration", "OverviewSession.DesktopButtonGeneration"),
        ("MainWindow.CanExitToDesktop", "OverviewSession.CanExitToDesktop"), ("MainWindow.CanExitToDesktop", "OverviewDesktopState.get_Pending"),
        ("MainWindow.CanExitToDesktop", "MainWindow.get_BlocksThumbnailInput"), ("MainWindow.CanCloseWindow", "MainWindow.get_BlocksThumbnailInput"),
        ("MainWindow.RequestWindowClose", "MainWindow.CanCloseWindow"), ("MainWindow.CreateMoveMenu", "MainWindow.CanCloseWindow"),
        ("DesktopActionPeer.IsEnabledCore", "OverviewDesktopButton.get_AvailableGeneration"),
        (hybrid ? "MainWindow.RoutePersonalKey" : "MainWindow.Window_KeyDown", "RailEnterStroke.Arm"),
        (hybrid ? "MainWindow.RoutePersonalKey" : "MainWindow.Window_KeyUp", "RailEnterStroke.Take"),
        ("MainWindow.HideDesktopChrome", "RailEnterStroke.Disarm"), ("MainWindow.ReconcileRailEnter", "RailEnterStroke.Reconcile"),
        (hybrid ? "MainWindow.RoutePersonalKey" : "MainWindow.Window_KeyDown", "RailEnterStroke.get_IsHeld"),
        ("MainWindow.CloseAllViews", "OverviewSession.TryBeginClose"),
        ("OverviewSession.TryBeginClose", "ScatterInteraction.TryBeginClose"), ("ScatterInteraction.TryBeginClose", "ScatterInteraction.InvalidateSession"),
        ("ScatterInteraction.InvalidateSession", "Action.Invoke"), ("ApplicationServices..ctor", "ScatterInteraction.add_SessionEnded"),
        ("ApplicationServices..ctor", "OverviewDesktopState.Close"),
        ("MainWindow.HookCallback", "MainWindow.RoutePendingDesktop"),
        ("MainWindow.WndProc", "ShortcutRegistrations.Match"), ("MainWindow.WndProc", "MainWindow.QueueShortcut"),
        ("MainWindow.HookCallback", "MainWindow.QueueShortcut"), (shortcutWorker, "MainWindow.RegisteredOpenAllowed"),
        ("MainWindow.CanUseSystemTab", "MainWindow.CanUseActivationContext"),
        ("MainWindow.CanUseActivationContext", "DesktopToggle.get_InFlight"), ("MainWindow.CanActivateScatter", "DesktopToggle.get_InFlight"),
        ("MainWindow.RoutePendingDesktop", "DesktopToggle.Route"), ("MainWindow.RestoreFromShortcut", "MainWindow.RequestDesktopToggle"),
        (shortcutWorker, "OverviewShortcutEvent.get_RestoreDesktop"), (shortcutWorker, "MainWindow.RestoreFromShortcut"),
        ("MainWindow.OpenOverviewFromTray", "MainWindow.StartScatter"), ("MainWindow.OpenOverviewFromTray", "DesktopToggle.get_InFlight"),
        ("MainWindow.HookCallback", "DesktopToggle.ObservePassedStroke"),
        (cardWorker, "DesktopCardGeometry.SelectSources"), (cardWorker, "DesktopCardReadback.ConfirmAsync"),
        (desktopPoll, "MainWindow.SuspendDesktopWallpapers"), (desktopPoll, "MainWindow.InvalidateDesktopWallpapers"),
        (desktopPoll, "MainWindow.RefreshCardContentAsync"), (cardContent, "MainWindow.RefreshDesktopCardsAsync"),
        (cardContent, "MainWindow.RefreshDesktopWallpapersAsync"), ("MainWindow.SuspendDesktopWallpapers", "MainWindow.ClearDesktopWallpaperImages"),
        ("MainWindow.AnnounceRailFailure", "AutomationPeer.RaiseNotificationEvent"), (desktopPoll, "OverviewDesktopState.SuspendObservation"),
        (desktopAction, "MainWindow.AnnounceRailFailure"), (desktopAction, "OverviewDesktopState.InvalidateRailAction"),
        (desktopAction, "MainWindow.SaveDesktopEditAsync"), (desktopAction, "VirtualDesktopStrip.AnnouncePending"),
        ("MainWindow.RenderVirtualDesktopStrip", "OverviewDesktopState.RailCapabilities"),
        ("MainWindow.RenderVirtualDesktopStrip", "VirtualDesktopStrip.RenderForOverview"),
        (desktopAction, "OverviewDesktopState.get_ConfirmedArrival"),
        (aliasSave, "DesktopLabel.MatchesEdit"), (aliasSave, "Task.Run"),
        (aliasSave, "DesktopLabel.ConfirmsExternalRead"),
        (cardWorker, "WindowEnumerator.get_LastScanComplete"), ("MainWindow.LayoutVirtualDesktopStrip", "MainWindow.PlannedDesktopBand"),
        ("MainWindow.RefreshOverviewWindows", "MainWindow.RenderVirtualDesktopStrip"),
        (hybrid ? "MainWindow.RoutePersonalKey" : "MainWindow.Window_KeyDown", "MainWindow.RouteAliasKey"),
        ("OverviewSession.SelectDirection", hybrid ? "RustOverviewModel.Navigate" : nav + "Select"),
        ("OverviewSession.SelectTab", hybrid ? "RustOverviewModel.Navigate" : nav + "SelectTab"),
        ("OverviewDisplaySnapshot.get_Visible", nav + "VisualOrder"),
        ("MainWindow.LayoutCalculatorForDisplay", layout + ".ctor"),
        ("MainWindow.RebuildThumbnails", layout + "CalculateLayouts"),
        ("MainWindow.RebuildThumbnails", layout + "CalculateLayoutsWithOptionalToolbar"),
        ("MainWindow.RebuildThumbnails", layout + "KeepRegisteredIdentities"),
        ("MinimizedWindowStrip..ctor", (rust ? "RustShelf." : "MinimizedShelfGeometry.") + "Calculate"),
        ("MainWindow.StartDragPreview", (rust ? "RustDragGeometry." : "DragPreviewGeometry.") + ".ctor"),
        ("MainWindow.UpdateDragPreview", (rust ? "RustDragGeometry.Frame" : "DragPreviewGeometry.At")),
        ("MainWindow.UpdateDragPreview", (rust ? "DwmDragPreview.ApplyFragment" : "DwmDragPreview.Update")),
        ("MainWindow.InitializeOverviewViews", "MainWindow.ClearLayoutCalculators"),
        ("MainWindow.CancelForTopologyChange", "MainWindow.ClearLayoutCalculators"),
        ("MainWindow.AbortOverview", "MainWindow.ClearLayoutCalculators"), ("MainWindow.OnClosed", "MainWindow.ClearLayoutCalculators")
    };
    if (rust) expected = [.. expected, ("MainWindow.ClearLayoutCalculators", "RustLayout.Dispose"),
        ("App.OnStartup", "App.TryLoadEngine"), ("App.TryLoadEngine", "RustOverviewLibrary.EnsureLoaded"),
        ("MainWindow.UpdateDragPreview", "DwmDragPreview.ValidatedSourceSize"),
        ("RustDragGeometry.Frame", "RustDragGeometry.amon_drag_frame"), ("RustDragGeometry..ctor", "RustDragGeometry.amon_drag_begin")];
    expected = [.. expected, ("MainWindow.SetupTrayIcon", hybrid ? "PersonalTrayIcon..ctor" : "MainWindow.BindTraySettings")];
    expected = [.. expected, ("MainWindow.RequestWindowClose", "WindowClose.Request"),
        (hybrid ? "MainWindow.RoutePersonalKey" : "MainWindow.Window_KeyDown", "MainWindow.CancelDrag"),
        ("MainWindow.ConfigureSearchInput", "UIElement.AddHandler")];
    if (hybrid) expected = [.. expected,
        ("App.OnExit", "RustOverviewModel.Dispose"), ("MainWindow.Window_KeyDown", "MainWindow.RoutePersonalKey"),
        ("MainWindow.Window_KeyUp", "MainWindow.RoutePersonalKey"), ("MainWindow.RoutePersonalKey", "RustOverviewModel.Key"),
        ("RustOverviewModel.Key", "RustOverviewModel.amon_overview_key"), ("RustOverviewModel.Navigate", "RustOverviewModel.amon_overview_navigate"),
        ("MainWindow.SelectNextWindow", "RustOverviewModel.CachedTab"),
        ("OverviewSession.Select", "RustOverviewModel.Select"), ("MainWindow.ConfirmPersonalSelection", "WindowActivation.Capture"),
        ("MainWindow.UpdateSearch", "RustOverviewModel.CommitText"), ("MainWindow.RefreshSearchResults", "RustOverviewModel.Match"),
        ("MainWindow.RefreshSearchPresentation", "RustOverviewModel.Editor"), ("MainWindow.set_searchInputView", "RustOverviewModel.set_EditorOwner"),
        ("OverviewSession.Navigate", "RustOverviewModel.BeginNavigation"), ("OverviewSession.CancelNavigation", "RustOverviewModel.CancelNavigation"),
        ("MinimizedWindowStrip.SetSelected", "RustOverviewModel.Reveal"), ("RustOverviewModel.Pan", "RustOverviewModel.amon_overview_pan"),
        ("HeldPreviewState.Press", "RustOverviewModel.Preview"), ("MainWindow.CancelDrag", "RustDragGesture.Cancel"),
        ("MainWindow.FinishDrag", "RustDragGesture.Release"), ("RustDragGesture.Move", "RustDragGesture.amon_overview_drag")];
    expected = [.. expected,
        ("WindowEnumerator.EnumerateByMonitor", hybrid ? "WindowEnumerator.ReadPersonalWindows" : "Win32Interop.EnumWindows"),
        ("MonitorHelper.GetMonitors", hybrid ? "RustDiscovery.Monitors" : "MonitorHelper.EnumDisplayMonitors"),
        ("MonitorHelper.GetMonitorBounds", hybrid ? "RustDiscovery.Bounds" : "MonitorHelper.GetMonitorInfo"),
        ("MonitorHelper.GetDpiScaleAtPoint", hybrid ? "RustDiscovery.DpiScaleAt" : "Win32Interop.GetDpiForMonitor"),
        ("WindowStacking.Capture", hybrid ? "RustDiscovery.Stacking" : "Win32Interop.GetTopWindow")];
    if (hybrid) expected = [.. expected,
        ("RustOverviewLibrary.EnsureLoaded", "RustOverviewLibrary.amon_discovery_prepare"),
        ("WindowEnumerator.ReadPersonalWindows", "RustDiscovery.Windows"),
        ("WindowEnumerator.ReadPersonalWindows", "WindowEnumerator.ReadOverviewTitle"),
        ("WindowEnumerator.ReadPersonalWindows", "RustDiscovery.ReadGeometry"),
        ("WindowEnumerator.ReadPersonalWindows", "WindowEnumerator.AddDiscoveredWindow"),
        ("RustDiscovery.Windows", "RustDiscovery.Read"), ("RustDiscovery.Monitors", "RustDiscovery.Read"),
        ("RustDiscovery.Stacking", "RustDiscovery.Read"),
        ("RustDiscovery.Read", "RustDiscovery.amon_discovery_list"),
        ("RustDiscovery.ReadGeometry", "RustDiscovery.amon_discovery_geometry"),
        ("RustDiscovery.Bounds", "RustDiscovery.amon_discovery_monitor"),
        ("RustDiscovery.DpiScaleAt", "RustDiscovery.amon_discovery_dpi_at")];
    if (hybrid) expected = [.. expected, ("RustOverviewPaint.Draw", "RustOverviewPaint.amon_overview_paint"),
        ("MinimizedWindowStrip.OnRender", "RustOverviewPaint.Draw"), ("MinimizedWindowButton.OnRender", "RustOverviewPaint.Draw"),
        ("ShelfPeer.GetNameCore", "MinimizedWindowStrip.get_ShelfName"), ("MinimizedWindowStrip.OnRender", "MinimizedWindowStrip.get_ShelfName"),
        ("OverviewCloseButton.OnRender", "RustOverviewPaint.Draw"), ("RustSelectionFrame.OnRender", "RustOverviewPaint.Draw"),
        ("ThumbnailManager.RegisterThumbnails", "RustSelectionFrame..ctor"), ("RustSearchFrame.OnRender", "RustOverviewPaint.Draw"),
        ("MainWindow.ConfigureSearchInput", "RustSearchFrame.Install")];
    if (hybrid) expected = [.. expected, ("PersonalTrayIcon.OnNativeEvent", "PersonalTrayIcon.ShowPopup"),
        ("PersonalTrayIcon.ShowPopup", "PersonalTrayIcon.amon_tray_popup"), ("PersonalTrayIcon.ShowPopup", "ToolStripItem.PerformClick"),
        ("MainWindow.SetupTrayIcon", "MainWindow.OpenSettings"), ("PersonalTrayIcon.OnNativeEvent", "PersonalTrayIcon.Dispatch"),
        ("PersonalTrayIcon.ShowPopup", "PersonalTrayIcon.SnapshotRow"), ("PersonalTrayIcon.SnapshotRow", "ToolStripItem.get_Enabled"),
        ("PersonalTrayIcon.SnapshotRow", "ToolStripMenuItem.get_ShortcutKeyDisplayString"), ("PersonalTrayIcon.SnapshotRow", "ToolStripMenuItem.get_Checked"),
        ("PersonalTrayIcon..ctor", "PersonalTrayIcon.amon_tray_create"), ("PersonalTrayIcon.Dispose", "PersonalTrayIcon.amon_tray_close"),
        ("PersonalTrayIcon..ctor", "PersonalTrayIcon.OnNativeEvent"), ("MainWindow.OnClosed", "PersonalTrayIcon.Dispose"),
        ("MainWindow.CancelForTopologyChange", "PersonalTrayIcon.ShowBalloonTip"),
        ("PersonalTrayIcon.ShowBalloonTip", "PersonalTrayIcon.amon_tray_balloon")];
    expected = [.. expected, ("MainWindow.ConfigureVirtualDesktopStrip", hybrid ? "RustSpacesStrip..ctor" : "VirtualDesktopStrip..ctor")];
    expected = [.. expected, ("DesktopRailButton.OnRender", "DesktopRailButton.DrawFace"),
        ("MainWindow.PlanDesktopStrip", "VirtualDesktopStrip.Layout"), ("VirtualDesktopStrip.Position", "DesktopTile.Place"),
        ("DesktopTile.Place", "DesktopRailButton.Place"), ("DesktopAliasStore.Save", "DesktopAliasStore.Transaction")];
    if (hybrid) expected = [.. expected, ("RustSpacesStrip.Layout", "RustSpaces.Place"),
        ("RustSpacesStrip.Choose", "RustSpaces.Action"),
        ("RustSpaces.Place", "RustSpaces.amon_spaces_strip_layout"), ("RustSpaces.Action", "RustSpaces.amon_spaces_action")];
    if (hybrid)
    {
        string Local(string name) => methods.Values.Single(m => m.Contains(name, StringComparison.Ordinal));
        expected = [.. expected, ("MainWindow.CanHandleExactSystemTab", "TaskViewHandoff.Take")];
        expected = [.. expected, ("WindowActivation.IdentifyWindow","RustWindowActions.amon_window_identity"),
            ("WindowActivation..ctor","RustWindowActions.Restore"), ("WindowActivation..ctor","RustWindowActions.Activate"),
            ("RustWindowActions.Restore","RustWindowActions.amon_window_restore"), ("RustWindowActions.Activate","RustWindowActions.amon_window_activate"),
            ("WindowClose..ctor","RustWindowActions.QueueClose"), ("RustWindowActions.QueueClose","RustWindowActions.amon_window_close"),
            ("WindowClose..ctor","RustWindowActions.ReadCloseSurface"), ("WindowTransfer..ctor","RustWindowActions.ReadMove"),
            ("WindowTransfer..ctor","RustWindowActions.Position"), ("WindowTransfer..ctor","RustWindowActions.Place"),
            ("WindowTransfer.Map","RustWindowActions.Map"), ("RustWindowActions.Position","RustWindowActions.amon_move_position"),
            ("RustWindowActions.Place","RustWindowActions.amon_move_placement"), ("HotCornerManager.Sample","RustWindowActions.Tick"),
            ("RustWindowActions.Tick","RustWindowActions.amon_corner_tick"), ("RustWindowActions.Register","OverviewHotkey.get_NativeModifiers"),
            ("MainWindow.RegisterOverviewChord","RustWindowActions.Register"), ("MainWindow.UnregisterOverviewChord","RustWindowActions.Unregister"),
            ("RustWindowActions.Register","RustWindowActions.amon_hotkey"), ("RustWindowActions.Unregister","RustWindowActions.amon_hotkey"),
            ("MainWindow.CanHandleExactSystemTab","RustWindowActions.ExactSystemTab"), ("RustWindowActions.ExactSystemTab","OverviewHotkey.get_Modifiers"),
            ("RustWindowActions.ExactSystemTab","RustWindowActions.amon_exact_system_tab"),
            ("ExplorerDesktopMetadata.Read","RustWindowActions.ReadDesktops"), ("RustWindowActions.ReadDesktops","RustWindowActions.amon_desktop_read"),
            (Local("<<DispatchAsync>b__0>d.MoveNext"),"RustWindowActions.DispatchDesktop"), ("RustWindowActions.DispatchDesktop","RustWindowActions.amon_desktop_chord"),
            ("CurrentVirtualDesktop.ReadId","RustWindowActions.DesktopId"), ("CurrentVirtualDesktop.Contains","CurrentVirtualDesktop.ReadMembership"),
            ("CurrentVirtualDesktop.ReadMembership","RustWindowActions.OnCurrentDesktop"), ("WindowEnumerator.ReadOverviewTitle","CurrentVirtualDesktop.ReadMembership"),
            ("CurrentVirtualDesktop.VerifyCardSources","RustWindowActions.CardMembers"), ("CurrentVirtualDesktop.PlaceOwnedSurfaces","RustWindowActions.PlaceOwned"),
            ("RustWindowActions.DesktopId","RustWindowActions.amon_window_desktop_id"), ("RustWindowActions.OnCurrentDesktop","RustWindowActions.amon_window_on_desktop"),
            ("RustWindowActions.PlaceOwned","RustWindowActions.amon_desktop_place_owned"), ("RustWindowActions.CardMembers","RustWindowActions.amon_desktop_card_members")];
        string identityCheck = Local(".<ApplyNavigationSelection>b__");
        expected = [.. expected, ("MainWindow.ApplyNavigationSelection", identityCheck), (identityCheck, "OverviewSelection.get_Identity")];
        expected = [.. expected, ("SettingsWindow..ctor", "SettingsWindow.BindPersonalChoice"),
            ("SettingsWindow..ctor", "SettingsWindow.ConfirmPersonalReset"),
            ("SettingsWindow.ConfirmPersonalReset", "SettingsWindow.WithNativeSettingsPopup"),
            ("SettingsWindow.WithNativeSettingsPopup", "ComponentDispatcher.PushModal"),
            ("SettingsWindow.WithNativeSettingsPopup", "ComponentDispatcher.PopModal"),
            ("MainWindow.CanActivateScatter", "SettingsWindow.get_IsNativeSettingsPopupActive"),
            (Local(".<BindPersonalChoice>g__OpenChoice|"), "SettingsWindow.amon_settings_choose"),
            (Local(".<ConfirmPersonalReset>b__"), "SettingsWindow.amon_settings_confirm_reset"),
            ("SettingsWindow..ctor", "SettingsWindow.InstallPersonalEditors"), ("SettingsWindow..ctor", "RustSettingsModel.PlaceWindow"),
            ("SettingsWindow.FilterSettings", "RustSettingsModel.Filter"), ("RustSettingsModel.Filter", "RustSettingsModel.amon_settings_filter"),
            ("PersonalSettingsTabs.MeasureOverride", "PersonalSettingsTabs.Place"), ("PersonalSettingsTabs.ArrangeOverride", "PersonalSettingsTabs.Place"),
            ("PersonalSettingsTabs.Place", "RustSettingsModel.PlaceTabs"), ("RustSettingsModel.PlaceTabs", "RustSettingsModel.amon_settings_tabs"),
            ("SettingsWindow.ReflowPreferences", "RustSettingsModel.Layout"), ("RustSettingsModel.Layout", "RustSettingsModel.amon_settings_fields"),
            ("RustSettingsModel.PlaceWindow", "RustSettingsModel.amon_settings_chrome"), ("PersonalSettingsFrame.OnRender", "PersonalSettingsFrame.amon_settings_face"),
            ("SettingsWindow.PersonalWindowKey", "RustSettingsModel.WindowKey"), ("RustSettingsModel.WindowKey", "RustSettingsModel.amon_settings_window_key"),
            ("SettingsWindow.RecordVirtualKey", "SettingsWindow.PersonalRecordKey"), ("SettingsWindow.PersonalRecordKey", "RustSettingsModel.RecorderKey"),
            ("RustSettingsModel.RecorderKey", "RustSettingsModel.amon_settings_record_key"), ("SettingsWindow.BindCompletedChanges", "SettingsWindow.BindPersonalEditors"),
            ("SettingsWindow.CommitDelay", "SettingsWindow.PersonalEdit"), ("SettingsWindow.PersonalEdit", "RustSettingsModel.Edit"),
            ("RustSettingsModel.Edit", "RustSettingsModel.amon_settings_edit")];
    }
    if (hybrid) expected = [.. expected,
        ("App.ClaimInstance", "App.TryAcquire"), ("App.TryAcquire", "RustSettingsActivation.TryAcquire"),
        ("RustSettingsActivation.TryAcquire", "RustSettingsActivation.amon_instance_claim"),
        ("RustSettingsActivation.Request", "RustSettingsActivation.amon_activation_request"),
        ("RustSettingsActivation.Receive", "RustSettingsActivation.amon_activation_receive"),
        ("RustSettingsActivation.Acknowledge", "RustSettingsActivation.amon_activation_ack"),
        ("JsonSettingsStore.Load", "JsonSettingsStore.amon_preferences_open"), ("JsonSettingsStore.Load", "JsonSettingsStore.Write"),
        ("JsonSettingsStore.Write", "JsonSettingsStore.amon_preferences_write"), ("JsonSettingsStore.Write", "AppSettings.Validate"),
        ("JsonSettingsStore.Parse", "AppSettings.Validate")];
    if (production) expected = [.. expected, ("RustOverviewLibrary.EnsureLoaded", "RustOverviewLibrary.amon_engine_contract"),
        ("App.OnStartup", "AdministratorSession.Initialize"), ("App.OnStartup", "AdministratorSession.ClaimManual"),
        ("App.OnStartup", "AdministratorConsent.Confirm"), ("App.OnStartup", "AdministratorSession.TakeOver"),
        ("AdministratorConsent.Confirm", "Window.ShowDialog"),
        ("AdministratorConsent..ctor", "Window.add_SourceInitialized"),
        ("AdministratorConsent.HardwareInput", "AdministratorConsent.GetCurrentInputMessageSource"),
        ("AdministratorSession.Initialize", "ProtectedInstallation.VerifiedExecutable"),
        ("AdministratorSession.Initialize", "AdministratorSession.SameInteractiveUser"),
        ("AdministratorSession.Initialize", "AdministratorSession.ClassifyLaunch"),
        ("AdministratorSession.Initialize", "AdministratorSession.VerifyParent"),
        ("AdministratorSession.RequestConsent", "AdministratorSession.SameInteractiveUser"),
        ("SettingsWindow..ctor", "SettingsWindow.AddSessionAccess"), ("MainWindow.OpenSettings", "AdministratorSession.RestartAsync"),
        ("AdministratorSession.RequestConsent", "ProtectedInstallation.VerifiedExecutable"),
        ("AdministratorSession.RequestConsent", "Process.Start"),
        ("AdministratorSession.TakeOver", "AdministratorSession.ConfirmAsync"),
        ("AdministratorSession.TakeOver", "AdministratorSession.VerifyParent"),
        ("AdministratorSession.VerifyParent", "AdministratorSession.SameStandardAccount"),
        ("AdministratorSession.VerifyParent", "AdministratorSession.QueryFullProcessImageNameW"),
        ("MainWindow.OpenSettings", "StartupRegistration.OfferTransfer"),
        ("UpdateInstaller.IsInstalled", "ProtectedInstallation.IsRegistered"),
        ("StartupRegistration.Apply", "ProtectedInstallation.VerifiedExecutable"),
        ("StartupRegistration.OfferTransfer", "StartupRegistration.ReadRepair"),
        ("JsonSettingsStore.ForCurrentUser", "AdministratorSession.get_Elevated"),
        ("StartupRegistration.Apply", "UpdateInstaller.IsInstalled")];
    string[] activationWorkers = hybrid ? methods.Values.Where(m => m.Contains(".<RequestAsync>b__") ||
        m.Contains(".<ListenAsync>b__")).ToArray() : [];
    foreach (string worker in activationWorkers) calls.TryAdd(worker, []);
    foreach (var (caller, _) in expected) calls.TryAdd(caller, []);
    foreach (var h in md.MethodDefinitions)
    {
        if (!calls.TryGetValue(methods[MetadataTokens.GetToken(h)], out var found)) continue;
        var body = pe.GetMethodBody(md.GetMethodDefinition(h).RelativeVirtualAddress).GetILBytes()!;
        for (int i = 0; i < body.Length;)
        {
            int code = body[i++];
            if (code == 0xfe) code = 0xfe00 | body[i++];
            var op = opcodes[(ushort)code];
            if (op == OpCodes.Ldstr && methods[MetadataTokens.GetToken(h)] == "MainWindow.SetupTrayIcon")
                labels.Add(md.GetUserString(MetadataTokens.UserStringHandle(BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(i)) & 0xFFFFFF)));
            if (op == OpCodes.Call || op == OpCodes.Callvirt || op == OpCodes.Newobj || op == OpCodes.Ldftn || op == OpCodes.Ldvirtftn)
            {
                var target = MetadataTokens.EntityHandle(BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(i)));
                if (target.Kind == HandleKind.MethodSpecification)
                    target = md.GetMethodSpecification((MethodSpecificationHandle)target).Method;
                if (methods.TryGetValue(MetadataTokens.GetToken(target), out var name))
                {
                    found.Add(name);
                    if (hybrid && methods[MetadataTokens.GetToken(h)] == "App.OnStartup") startup.Add(name);
                    if (hybrid && methods[MetadataTokens.GetToken(h)] == "App.OnExit") shutdown.Add(name);
                    if (methods[MetadataTokens.GetToken(h)] == "MainWindow.CloseAllViews") closePath.Add(name);
                }
            }
            i += op.OperandType switch
            {
                OperandType.InlineNone => 0,
                OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
                OperandType.InlineVar => 2,
                OperandType.InlineI8 or OperandType.InlineR => 8,
                OperandType.InlineSwitch => checked(4 + 4 * BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(i))),
                _ => 4
            };
        }
    }
    foreach (var (caller, callee) in expected)
        if (!calls[caller].Contains(callee)) throw new InvalidDataException($"{directory}: missing {caller} -> {callee}.");
    if (calls[aliasSave].Contains("DesktopAliasStore.Save"))
        throw new InvalidDataException("A desktop catalog write runs directly on the input dispatcher.");
    int accept = closePath.IndexOf("OverviewSession.TryBeginClose");
    if (accept < 0 || closePath.IndexOf("MainWindow.HideSearchForTransition") <= accept || closePath.IndexOf("Dispatcher.BeginInvoke") <= accept)
        throw new InvalidDataException($"{directory}: the return must revoke desktop work before hiding chrome or posting the compositor callback.");
    if (wallpaperErrorImports.Count != 2)
        throw new InvalidDataException($"{directory}: wallpaper file error classification requires both last-error imports.");
    if (calls["MainWindow.CanUseSystemTab"].Contains("DesktopToggle.get_RestorePending") ||
        calls["MainWindow.CanUseActivationContext"].Contains("DesktopToggle.get_RestorePending") ||
        calls["MainWindow.OpenOverviewFromTray"].Contains("MainWindow.RequestDesktopToggle"))
        throw new InvalidDataException("A pending desktop restore blocks the shortcut or consumes the explicit Open overview action.");
    if (calls["MainWindow.StartScatter"].Contains("MonitorHelper.GetMonitorFromPoint") ||
        calls[cardWorker].Contains("WindowStacking.Capture"))
        throw new InvalidDataException("Overview eagerly reads duplicate monitor geometry or global stacking.");
    if (hybrid)
    {
        static bool InOrder(List<string> actual, params string[] required)
        {
            int previous = -1;
            foreach (var name in required)
            {
                previous = actual.IndexOf(name, previous + 1);
                if (previous < 0) return false;
            }
            return true;
        }
        if (production && !InOrder(startup, "AdministratorSession.Initialize", "AdministratorSession.ClaimManual",
                "AdministratorConsent.Confirm", "App.TryLoadEngine", "JsonSettingsStore.ForCurrentUser",
                "AdministratorSession.TakeOver", "MainWindow..ctor") ||
            !InOrder(startup, "App.TryLoadEngine", "App.ClaimInstance", "JsonSettingsStore.ForCurrentUser") ||
            !InOrder(shutdown, "CancellationTokenSource.Cancel", "TaskAwaiter.GetResult", "RustOverviewModel.Dispose", "Mutex.ReleaseMutex") ||
            shutdown.Count(name => name == "RustOverviewModel.Dispose") != 1)
            throw new InvalidDataException("Unexpected personal engine startup or listener/model/mutex shutdown order.");
    }
    if (imports.Contains("amon_overview_create") != hybrid || methods.ContainsValue("RustOverviewModel.Navigate") != hybrid ||
        calls["MainWindow.OnClosed"].Contains("RustOverviewModel.Dispose"))
        throw new InvalidDataException($"{directory}: unexpected overview state ownership; monitor windows share the application model.");
    if (hybrid && new[] { "Request", "Receive", "Acknowledge" }.Any(action =>
        !activationWorkers.Any(worker => calls[worker].Contains("RustSettingsActivation." + action))))
        throw new InvalidDataException("A personal activation worker is missing its native route.");
    foreach (string binding in new[] { "amon_instance_claim", "amon_activation_request", "amon_activation_receive",
        "amon_activation_ack", "amon_preferences_open", "amon_preferences_write" })
        if (imports.Contains(binding) != hybrid)
            throw new InvalidDataException($"Unexpected personal lifecycle binding: {binding}.");
    if (methods.ContainsValue("UpdateService..ctor") == hybrid || methods.ContainsValue("UpdateInstaller.Start") == hybrid)
        throw new InvalidDataException("Unexpected update network or installation service for this variant.");
    if (imports.Contains("amon_tray_popup") != hybrid)
        throw new InvalidDataException($"{directory}: unexpected tray implementation for this variant.");
    if (imports.Contains("amon_window_activate") != hybrid || methods.ContainsValue("RustWindowActions.Activate") != hybrid)
        throw new InvalidDataException($"{directory}: unexpected Windows action adapter for this variant.");
    if (imports.Contains("amon_discovery_list") != hybrid)
        throw new InvalidDataException($"{directory}: unexpected discovery implementation for this variant.");
    if (imports.Any(i => i.StartsWith("amon_settings_", StringComparison.Ordinal)) != hybrid ||
        methods.ContainsValue("SettingsWindow.InstallPersonalEditors") != hybrid)
        throw new InvalidDataException($"{directory}: unexpected Settings implementation for this variant.");
    var wpf = md.ManifestResources.Select(md.GetManifestResource).Single(r => md.GetString(r.Name) == "MissionView.g.resources");
    var baml = pe.GetSectionData(pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress + checked((int)wpf.Offset)).GetReader();
    using (var stream = new MemoryStream(baml.ReadBytes(baml.ReadInt32())))
    using (var dictionary = new System.Resources.ResourceReader(stream))
    {
        var resources = dictionary.GetEnumerator();
        bool hasEditors = false;
        while (resources.MoveNext())
            hasEditors |= Equals(resources.Key, "presentation/wpf/settings/personaleditors.baml");
        if (hasEditors != hybrid) throw new InvalidDataException($"{directory}: unexpected personal Settings control templates.");
    }
    if (imports.Contains("amon_overview_paint") != hybrid || methods.ContainsValue("RustOverviewPaint.Draw") != hybrid)
        throw new InvalidDataException($"{directory}: unexpected overview painter for this variant.");
    foreach (string text in new[] { "Amon View v", "Open overview", "Show / restore desktop", "Settings...", "Quit",
        production ? "Updates: manual installation" : hybrid ? "Personal Rust preview (updates off)" : "Check for updates..." })
        if (!labels.Contains(text)) throw new InvalidDataException($"{directory}: missing tray command text: {text}");
    if (hybrid && (methods.ContainsValue("ApplicationServices.CreateUpdates") ||
        methods.ContainsValue("MainWindow.StageAutomaticUpdate") || methods.ContainsValue("MainWindow.RunUpdateAction") ||
        methods.ContainsValue("StartupRegistration.Apply") != production))
        throw new InvalidDataException("Unexpected update or startup policy.");

    string dll = Path.Combine(directory, engine);
    string fingerprint = production ? "AmonView.ProductionEngine.Sha256" : "RustOverview.Sha256";
    if (File.Exists(Path.Combine(directory, production ? "amon_navigation.dll" : "amon_engine.dll")) ||
        md.ManifestResources.Select(md.GetManifestResource).Any(r => md.GetString(r.Name) ==
            (production ? "RustOverview.Sha256" : "AmonView.ProductionEngine.Sha256")))
        throw new InvalidDataException("Research and production engine artifacts cannot be mixed.");
    var fingerprints = md.ManifestResources.Select(md.GetManifestResource)
        .Where(r => md.GetString(r.Name) == fingerprint).ToArray();
    if (rust != hasAdapter || File.Exists(dll) != rust || fingerprints.Length != (rust ? 1 : 0) || (imports.Count != 0) != rust)
        throw new InvalidDataException($"Mismatched engine artifacts in {directory}.");
    if (rust)
    {
        int rva = pe.PEHeaders.CorHeader!.ResourcesDirectory.RelativeVirtualAddress + checked((int)fingerprints[0].Offset);
        var resource = pe.GetSectionData(rva).GetReader();
        string hash = resource.ReadUTF8(resource.ReadInt32()).Trim().TrimStart('\uFEFF');
        using var native = File.OpenRead(dll);
        if (!Convert.ToHexString(SHA256.HashData(native)).Equals(hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"The embedded hash does not match {dll}.");
        native.Position = 0;
        using var image = new PEReader(native);
        if (image.PEHeaders.CoffHeader.Machine != Machine.Amd64) throw new BadImageFormatException("Expected an AMD64 DLL.");
        var exportTable = image.GetSectionData(image.PEHeaders.PEHeader!.ExportTableDirectory.RelativeVirtualAddress).GetReader();
        exportTable.Offset = 24;
        int names = exportTable.ReadInt32();
        exportTable.Offset = 32;
        var namePointers = image.GetSectionData(exportTable.ReadInt32()).GetReader();
        var exports = new HashSet<string>();
        for (int i = 0; i < names; i++)
        {
            var name = image.GetSectionData(namePointers.ReadInt32()).GetReader();
            var bytes = new List<byte>();
            while (name.ReadByte() is byte b and not 0) bytes.Add(b);
            exports.Add(Encoding.ASCII.GetString(bytes.ToArray()));
        }
        if (!imports.SetEquals(exports)) throw new InvalidDataException("The WPF P/Invoke entry points differ from the DLL exports.");
    }
    Console.WriteLine($"{(rust ? "Rust" : "C#")}: {expected.Length} call edges, {imports.Count} native bindings, adapter, DLL and fingerprint verified.");
}

static XDocument ReadAppManifest(string path)
{
    using var file = File.OpenRead(path);
    using var image = new PEReader(file);
    var section = image.GetSectionData(image.PEHeaders.PEHeader!.ResourceTableDirectory.RelativeVirtualAddress);
    int Entry(int offset, int? id)
    {
        var r = section.GetReader();
        r.Offset = offset + 12;
        int count = r.ReadUInt16() + r.ReadUInt16();
        for (int i = 0; i < count; i++)
        {
            int key = r.ReadInt32(), next = r.ReadInt32();
            if (id is null || key == id) return next & int.MaxValue;
        }
        throw new InvalidDataException($"{path}: missing executable manifest resource.");
    }
    // RT_MANIFEST, CREATEPROCESS_MANIFEST_RESOURCE_ID, language.
    var entry = section.GetReader();
    entry.Offset = Entry(Entry(Entry(0, 24), 1), null);
    var data = image.GetSectionData(entry.ReadInt32()).GetReader();
    using var stream = new MemoryStream(data.ReadBytes(entry.ReadInt32()));
    return XDocument.Load(stream);
}
