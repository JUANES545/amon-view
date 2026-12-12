namespace WindowScatter
{
    // Prepare both routes before publishing a new dispatch configuration.
    internal sealed class OverviewHotkeys
    {
        private readonly Func<int, OverviewHotkey, bool> register;
        private readonly Func<int, bool> unregister;
        private readonly Func<bool> canIntercept;
        private readonly Dictionary<int, OverviewHotkey> registered = new();
        private Dictionary<int, OverviewHotkey> intercepted = new();
        private bool primaryParked;
        internal bool NormalRegistered => !IsFaulted && Normal != null && registered.ContainsKey(NormalId);
        public OverviewHotkey? Normal { get; private set; }
        public OverviewHotkey? AppExpose { get; private set; }
        public bool IsFaulted { get; private set; }
        public int Revision { get; private set; }
        public const int NormalId = 0x4D10, AppExposeId = 0x4D11;

        public OverviewHotkeys(Func<int, OverviewHotkey, bool> register, Func<int, bool> unregister,
            Func<bool>? canIntercept = null)
        {
            this.register = register;
            this.unregister = unregister;
            this.canIntercept = canIntercept ?? (() => false);
        }

        public bool TryInitialize(string text, out string error) => TryInitialize(text, null, out error);

        public bool TryInitialize(string text, string? appExposeText, out string error)
            => TryApply(text, appExposeText, out error);

        public bool MatchesNormal(int key, int modifiers) => Normal is { } normal && normal.Key == key && normal.Modifiers == modifiers;
        public bool MatchesAppExpose(int key, int modifiers) => AppExpose is { } app && app.Key == key && app.Modifiers == modifiers;

        public bool TryApply(string text, out string error) => TryApply(text, null, out error);

        public bool TryApply(string text, string? appExposeText, out string error)
            => TryApply(text, appExposeText, false, false, out error);

        internal bool TryApply(string text, string? appExposeText, bool parkPrimary, bool withoutHook, out string error)
        {
            if (!OverviewShortcutPair.TryParse(text, appExposeText, out var pair, out error)) return false;
            var normal = pair.Normal;
            var desired = new Dictionary<int, OverviewHotkey>();
            var nextIntercepted = new Dictionary<int, OverviewHotkey>();
            if (!(parkPrimary && withoutHook))
                (normal.IsSystemTab || parkPrimary ? nextIntercepted : desired).Add(NormalId, normal);
            if (!withoutHook && pair.AppExpose is { } app)
                (app.IsSystemTab ? nextIntercepted : desired).Add(AppExposeId, app);
            if ((nextIntercepted.Count != 0 || !withoutHook && intercepted.Count != 0) && !canIntercept())
            {
                error = "The overview keyboard handler is unavailable. The previous shortcuts are unchanged.";
                return false;
            }
            var previous = new Dictionary<int, OverviewHotkey>(registered);
            var removed = new List<KeyValuePair<int, OverviewHotkey>>();
            var added = new List<int>();
            foreach (var old in previous.Where(p => !desired.TryGetValue(p.Key, out var value) || value != p.Value))
            {
                if (!unregister(old.Key))
                    return Rollback(removed, added, "Windows could not release the previous shortcut.", out error);
                registered.Remove(old.Key);
                removed.Add(old);
            }
            foreach (var item in desired.Where(p => !registered.ContainsKey(p.Key)))
            {
                if (!(item.Key == NormalId && primaryParked) && !withoutHook &&
                    intercepted.TryGetValue(item.Key, out var current) && current == item.Value)
                {
                    nextIntercepted.Add(item.Key, item.Value);
                    continue;
                }
                if (!register(item.Key, item.Value))
                {
                    if (!canIntercept())
                        return Rollback(removed, added,
                            "Windows could not reserve a shortcut and the overview keyboard handler is unavailable.", out error);
                    nextIntercepted.Add(item.Key, item.Value);
                    continue;
                }
                registered.Add(item.Key, item.Value);
                added.Add(item.Key);
            }
            Normal = normal;
            AppExpose = withoutHook ? null : pair.AppExpose;
            primaryParked = parkPrimary && (primaryParked || previous.ContainsKey(NormalId) || !intercepted.ContainsKey(NormalId));
            intercepted = nextIntercepted;
            Revision++;
            IsFaulted = false;
            return true;
        }

        private bool Rollback(List<KeyValuePair<int, OverviewHotkey>> removed, List<int> added, string reason, out string error)
        {
            bool restored = true;
            foreach (int id in added)
            {
                if (unregister(id)) registered.Remove(id);
                else restored = false;
            }
            foreach (var old in removed)
            {
                if (registered.ContainsKey(old.Key)) { restored = false; continue; }
                if (register(old.Key, old.Value)) registered[old.Key] = old.Value;
                else restored = false;
            }
            if (!restored)
            {
                IsFaulted = true;
                Normal = AppExpose = null;
                intercepted.Clear();
                primaryParked = false;
            }
            Revision++;
            error = restored ? reason + " The previous shortcuts are unchanged." :
                reason + " Windows also rejected rollback. Shortcuts are disabled; use the tray and retry Settings.";
            return false;
        }

        internal bool Pause()
        {
            var priorFallbacks = new Dictionary<int, OverviewHotkey>(intercepted);
            if (!Release()) return false;
            intercepted = priorFallbacks;
            return true;
        }

        public bool Release()
        {
            bool success = true;
            foreach (int id in registered.Keys.ToArray())
            {
                if (unregister(id)) registered.Remove(id);
                else success = false;
            }
            Normal = AppExpose = null;
            intercepted.Clear();
            Revision++;
            return success;
        }
    }
}
