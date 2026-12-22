using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace WindowScatter
{
    public partial class App : Application
    {
        internal ApplicationServices Services { get; private set; } = null!;
        private Mutex? instanceMutex;
#if AMON_PRODUCTION
        private Mutex? administratorReservation;
#endif
        private CancellationTokenSource? activationStop;
        private Task? activationListener;

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
#if AMON_PRODUCTION
            SessionLaunch launch;
            try
            {
                launch = AdministratorSession.Initialize(e.Args);
                if (launch == SessionLaunch.Manual)
                    (instanceMutex, administratorReservation) = AdministratorSession.ClaimManual(SettingsActivation.EndpointName());
                if (launch != SessionLaunch.Standard && !AdministratorConsent.Confirm(this))
                {
                    Shutdown(1223);
                    return;
                }
            }
            catch (Exception error) when (AdministratorSession.IsFailure(error))
            {
                MessageBox.Show(error.Message, "Amon View", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1);
                return;
            }
#endif
#if RUST_HYBRID_UI
            if (!TryLoadEngine()) return;
#endif
            bool openSettings = SettingsActivation.IsRequested(e.Args);
            string endpoint;
            try
            {
                endpoint = SettingsActivation.EndpointName();
#if AMON_PRODUCTION
                if (launch != SessionLaunch.Standard)
                    openSettings = true;
                else if (AdministratorSession.IsReserved(endpoint))
                {
                    if (openSettings)
                        MessageBox.Show("An administrator session is starting or running. Open Settings from the Amon View tray icon.",
                            "Amon View", MessageBoxButton.OK, MessageBoxImage.Information);
                    Shutdown();
                    return;
                }
                else
#endif
                if (!ClaimInstance(endpoint, openSettings))
                {
                    Shutdown();
                    return;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException or WaitHandleCannotBeOpenedException)
            {
                Trace.TraceError($"Could not start or activate Amon View: {SettingsActivation.Diagnostic(error)}");
                if (openSettings)
                    MessageBox.Show(
#if AMON_PRODUCTION
                        AdministratorSession.Access != SessionAccess.UserInstall ? AdministratorSession.AlreadyRunning :
#endif
                        "Amon View could not open Settings. Use the tray icon, or quit the running copy before opening a different installation.",
                        "Amon View", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

#if RUST_OVERVIEW_ENGINE && !RUST_HYBRID_UI
            if (!TryLoadEngine()) return;
#endif
            try { Services = new ApplicationServices(JsonSettingsStore.ForCurrentUser()); }
            catch (Exception ex) when (JsonSettingsStore.IsPersistenceError(ex))
            {
                Trace.TraceError($"Could not load or migrate settings: {SettingsActivation.Diagnostic(ex)}");
                MessageBox.Show($"Amon View could not load or migrate your settings. No existing settings were replaced.\n\n{ex.Message}",
                    "Amon View", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return;
            }
#if AMON_PRODUCTION
            if (launch == SessionLaunch.Restart)
            {
                try { (instanceMutex, administratorReservation) = AdministratorSession.TakeOver(e.Args, endpoint); }
                catch (Exception error) when (AdministratorSession.IsFailure(error))
                {
                    Trace.TraceError($"Administrator restart failed: {SettingsActivation.Diagnostic(error)}");
                    MessageBox.Show("Amon View could not complete the restart with the same account and session. Open it normally from Start.",
                        "Amon View", MessageBoxButton.OK, MessageBoxImage.Warning);
                    Shutdown(1);
                    return;
                }
            }
#endif
            var window = new MainWindow();
            MainWindow = window;
            window.Show();
#if AMON_PRODUCTION
            if (!AdministratorSession.Elevated)
#endif
            {
                activationStop = new CancellationTokenSource();
                activationListener = SettingsActivation.ListenAsync(endpoint,
                    token => Dispatcher.InvokeAsync(window.OpenSettings, DispatcherPriority.Background, token).Task,
                    activationStop.Token);
            }
            if (openSettings)
                Dispatcher.InvokeAsync(window.OpenSettings, DispatcherPriority.Background);
        }

        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                activationStop?.Cancel();
                activationListener?.GetAwaiter().GetResult();
            }
            finally
            {
                activationStop?.Dispose();
#if RUST_HYBRID_UI
                Services?.Overview.Model.Dispose();
#endif
                instanceMutex?.ReleaseMutex();
                instanceMutex?.Dispose();
#if AMON_PRODUCTION
                administratorReservation?.Dispose();
#endif
                base.OnExit(e);
            }
        }

        private bool ClaimInstance(string endpoint, bool openSettings)
        {
            var mutex = new Mutex(false, endpoint, new NamedWaitHandleOptions());
            bool acquired = false;
            try
            {
                acquired = TryAcquire(mutex);
                if (!acquired)
                {
                    if (!openSettings)
                    {
#if AMON_PRODUCTION
                        if (AdministratorSession.Access != SessionAccess.UserInstall)
                            MessageBox.Show(AdministratorSession.AlreadyRunning, "Amon View (Protected)",
                                MessageBoxButton.OK, MessageBoxImage.Information);
#endif
                        return false;
                    }
                    try
                    {
                        SettingsActivation.RequestAsync(endpoint).GetAwaiter().GetResult();
                        return false;
                    }
                    catch (Exception error) when (error is IOException or OperationCanceledException)
                    {
                        acquired = TryAcquire(mutex);
                        if (!acquired) throw;
                        Trace.TraceInformation($"Taking over Amon View startup after the previous instance exited: {SettingsActivation.Diagnostic(error, messageOnly: true)}");
                    }
                }
#if AMON_PRODUCTION
                // A launcher may already have been waiting on the old Settings pipe when the restart began.
                if (AdministratorSession.IsReserved(endpoint)) return false;
#endif
                instanceMutex = mutex;
                return true;
            }
            finally
            {
                if (instanceMutex != mutex)
                {
                    if (acquired) mutex.ReleaseMutex();
                    mutex.Dispose();
                }
            }
        }

        private static bool TryAcquire(Mutex mutex)
        {
#if RUST_HYBRID_UI
            return RustSettingsActivation.TryAcquire(mutex);
#else
            try { return mutex.WaitOne(0); }
            catch (AbandonedMutexException) { return true; }
#endif
        }

#if RUST_OVERVIEW_ENGINE
        private bool TryLoadEngine()
        {
            try { RustOverviewLibrary.EnsureLoaded(); return true; }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
            {
                Trace.TraceError($"Could not load the Rust overview engine: {SettingsActivation.Diagnostic(ex)}");
                MessageBox.Show($"Could not load the Rust overview engine.\n\n{ex.Message}",
                    "Amon View", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
                return false;
            }
        }
#endif
    }
}
