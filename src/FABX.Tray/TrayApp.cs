using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Fabx.Core.Analysis;
using Fabx.Core.Engine;
using Fabx.Core.Identity;
using Fabx.Core.Ipc;
using Fabx.Ui;
using Timer = System.Windows.Forms.Timer;

namespace Fabx.Tray
{
    /// <summary>
    /// The tray: the icon, its menu and the windows of <see cref="Fabx.Ui"/>, wired to the service's pipe. Everything that touches
    /// the pipe runs off the UI thread and comes back through the UI synchronization context; what lets something pass (UAC) is
    /// done by <c>FABX.Approve.exe</c>, never here.
    /// </summary>
    internal sealed class TrayApp : ApplicationContext
    {
        private const string NotFound = "no encontrado";
        private const int UacCancelled = 1223;
        private const string ApproveExe = "FABX.Approve.exe";
        private static readonly TimeSpan ActionTimeout = TimeSpan.FromSeconds(60);

        private readonly Texts _t = Texts.Current;
        private readonly string _folder;
        private readonly FabxPipeClient _client;
        private readonly int _session;
        private readonly Control _marshal = new();
        private readonly EndSessionWindow _endSession;
        private readonly SynchronizationContext _ui;
        private readonly NotifyIcon _icon;
        private readonly Dictionary<TrayIconState, Icon> _icons = new();
        private readonly ToastStack _toasts = new();
        private readonly HashSet<ToastForm> _allToasts = new();
        private readonly AlertBatcher _batcher = new();
        private readonly Timer _timer = new() { Interval = 1000 };
        private readonly StatusLoop _loop;
        private readonly Dictionary<string, AlertWindow> _alertWindows = new();
        private readonly HashSet<string> _busy = new();
        private readonly ToolStripMenuItem _miAlerts;
        private readonly ToolStripMenuItem _miMore;
        private MainWindow? _main;
        private readonly string _version;
        private DateTime _mainRefreshedUtc = DateTime.MinValue;
        private readonly ToolStripMenuItem _miOpen;
        private List<HistoryEntry>? _history;   // null until the service gives it
        // Read once, and only if something is ever frozen.
        private readonly Lazy<ProgramReader> _reader;
        private readonly UpdateWatch _updates;
        private readonly UpdateSource _releases = new();
        private readonly CancellationTokenSource _leaving = new();
        private readonly ToolStripMenuItem _miUpdate;
        private EngineStatus? _status;
        private bool _online;
        private TrayIconState? _shown;
        private volatile bool _exiting;

        public TrayApp(bool openMain = false)
        {
            _version = ProductVersion();
            _updates = new UpdateWatch(_version, DateTime.UtcNow);
            _folder = Path.GetDirectoryName(Path.GetFullPath(Application.ExecutablePath)) ?? AppDomain.CurrentDomain.BaseDirectory;
            _reader = new Lazy<ProgramReader>(() => new ProgramReader(TraitList.Load(Path.Combine(_folder, "config", "rasgos.json"))));
            _client = new FabxPipeClient(PipeNames.Main, TrayLogic.ServerImageIn(_folder));
            _session = Process.GetCurrentProcess().SessionId;

            _ = _marshal.Handle;   // makes the WinForms synchronization context for this thread
            // The installer (Restart Manager) closes the tray through this window instead of asking for a reboot.
            _endSession = new EndSessionWindow(ExitTray);
            _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

            var iconSize = Math.Max(16, SystemInformation.SmallIconSize.Width);
            foreach (TrayIconState state in Enum.GetValues(typeof(TrayIconState))) _icons[state] = TrayIcons.Create(state, iconSize);

            var menu = new ContextMenuStrip();
            _miOpen = new ToolStripMenuItem(_t.MenuOpen, null, (_, _) => OpenMain());
            _miOpen.Font = new Font(_miOpen.Font, FontStyle.Bold);
            _miAlerts = new ToolStripMenuItem(_t.MenuPendingAlerts(0), null, (_, _) => ShowPendingAlerts());
            var miHistory = new ToolStripMenuItem(_t.MenuHistory, null, (_, _) => OpenMain(MainPage.History));
            var miSettings = new ToolStripMenuItem(_t.PageSettings, null, (_, _) => OpenMain(MainPage.Settings));
            _miMore = new ToolStripMenuItem("", null) { Enabled = false, Visible = false };
            _miUpdate = new ToolStripMenuItem("", null, (_, _) => Guard(StartUpdate)) { Visible = false };
            var miExit = new ToolStripMenuItem(_t.MenuExit, null, (_, _) => ExitTray());
            menu.Items.AddRange(new ToolStripItem[] { _miOpen, _miUpdate, _miAlerts, miHistory, _miMore, miSettings, new ToolStripSeparator(), miExit });
            menu.Opening += (_, _) => RefreshMenu();

            _icon = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
            _icon.DoubleClick += (_, _) => OnDoubleClick();
            ShowState(TrayIconState.Offline, _t.NotRunning);   // _loop does not exist yet

            _timer.Tick += (_, _) => Guard(Tick);
            _timer.Start();

            _loop = new StatusLoop(request => _client.Send(request), status => Post(() => Apply(status)));
            _loop.Start();
            Task.Run(UpdateSource.DeleteOldDownloads);
            if (openMain) _ui.Post(_ => Guard(() => OpenMain()), null);
        }

        // ---- threading helpers ----

        private void Post(Action action)
        {
            if (_exiting) return;
            try { _ui.Post(_ => { if (!_exiting) Guard(action); }, null); }
            catch (Exception e) when (e is ObjectDisposedException || e is InvalidOperationException) { }   // the context is gone: the tray is leaving
        }

        private static void Guard(Action action)
        {
            try { action(); }
            catch (Exception e) { Trace.WriteLine("FABX tray: " + e); }
        }

        // ---- status ----

        private void Apply(EngineStatus? status)
        {
            if (status == null)
            {
                _online = false;
                ShowState(TrayIconState.Offline, OfflineText);
                // Nothing is decided while the service is away: its ids may not exist when it comes back.
                SetWaiting(true);
                RefreshMain();
                return;
            }
            var change = TrayLogic.Classify(_status, status, _online);
            // Older numbers of the same engine are stale (an action's answer after a newer long poll); the same number while online
            // is a long poll ending by its cap: nothing changed, so nothing is redrawn and no window loses its selection.
            if (change != StatusChange.Changed) return;
            var reloadHistory = TrayLogic.NeedsHistoryRefresh(_status, status);

            var update = TrayState.Next(_status, status, _session);
            _status = status;
            _online = true;
            ShowState(update.Icon, TooltipFor(status, update.Icon));
            // Before Reconcile: if it throws, the windows must not stay disabled.
            SetWaiting(false);
            if (status.UpdateNoticesOff) _updates.Forget();   // turned off here or in another session
            Reconcile(status, update);
            RefreshMain();
            if (reloadHistory) RefreshHistory();
        }

        /// <summary>While the service is away its alert windows wait: no button works and the caption says why.</summary>
        private void SetWaiting(bool waiting)
        {
            foreach (var window in _alertWindows.Values)
            {
                if (window.IsDisposed) continue;
                window.SetBusy(waiting);
                window.SetOffline(waiting ? OfflineText : null);
            }
        }

        /// <summary>Why there is no service to talk to: not running, not recognizing this tray, or another program holding the channel.</summary>
        private string OfflineText => _loop.Reason switch
        {
            OfflineReason.NotRecognized => _t.NotRecognized,
            OfflineReason.ChannelTaken => _t.ChannelTaken,
            _ => _t.NotRunning,
        };

        private string TooltipFor(EngineStatus status, TrayIconState icon)
        {
            if (icon != TrayIconState.Attention) return _t.TrayProtected;
            return _t.TrayAttention(status.Frozen.Count);
        }

        private void ShowState(TrayIconState state, string tooltip)
        {
            if (_shown != state) { _icon.Icon = _icons[state]; _shown = state; }
            _icon.Text = tooltip.Length > 63 ? tooltip.Substring(0, 63) : tooltip;
        }

        private void Reconcile(EngineStatus status, TrayUpdate update)
        {
            // Windows of things that are gone (decided elsewhere, process ended) close by themselves.
            var groups = new HashSet<string>(status.Frozen.Select(g => g.Group));
            foreach (var id in _alertWindows.Keys.Where(id => !groups.Contains(id)).ToList()) _alertWindows[id].Close();

            // At most 3 windows at once: the rest wait in the menu ("Avisos pendientes").
            foreach (var group in update.NewGroups)
                if (TrayLogic.AlertRoom(OpenAlertWindows()) > 0) OpenAlert(group, activate: true);
            foreach (var alert in update.NewAlerts) _batcher.Add(alert);
            PumpAlerts();
        }

        // ---- timer ----

        private void Tick()
        {
            PumpAlerts();
            LookForUpdate();
            // The main window shows the time of the last alerts: once a minute is enough.
            if (_main != null && DateTime.UtcNow - _mainRefreshedUtc >= TimeSpan.FromMinutes(1)) RefreshMain();
        }

        private void PumpAlerts()
        {
            var batch = _batcher.Poll(DateTime.UtcNow);
            if (batch == null) return;
            var program = batch.ProgramName;
            ShowInfo(program.Length > 0 ? program : ThemedForm.Caption, batch.Text(_t));
        }

        // ---- new versions ----

        /// <summary>Once a day, off the UI thread. Only while the service says that the user wants to know: nothing connects otherwise.</summary>
        private void LookForUpdate()
        {
            if (!_updates.ShouldLook(DateTime.UtcNow, allowed: _online && _status is { UpdateNoticesOff: false })) return;
            Task.Run(() =>
            {
                var latest = _releases.Latest();
                Post(() =>
                {
                    if (_status is not { UpdateNoticesOff: false }) return;   // turned off meanwhile
                    if (_updates.Answered(latest, DateTime.UtcNow)) ShowUpdateNotice();
                    RefreshMain();
                });
            });
        }

        private void ShowUpdateNotice()
        {
            if (_updates.Newer is not { } newer) return;
            var toast = new InfoToast(_t.UpdateAvailable(newer.ToString(3)), _t.UpdateNotice(_version), _t, _t.UpdateNow, Actions.Update) { ActivateOnShow = false };
            toast.Chosen += _ => Guard(() => { toast.Close(); StartUpdate(); });
            toast.FormClosed += (_, _) => toast.Dispose();
            AddToast(toast);
        }

        /// <summary>
        /// "Actualizar": downloads and checks the installer, and hands it to Windows Installer, which asks for the administrator's permission
        /// itself. It closes this tray half way and opens the new one at the end (FABX_OPEN); if it does not get that far, the main
        /// window says what happened.
        /// </summary>
        private void StartUpdate()
        {
            if (_updates.Begin() is not { } version) return;
            OpenMain(MainPage.Status);
            var language = _t.IsSpanish ? "es" : "en";
            var cancel = _leaving.Token;
            Task.Run(() =>
            {
                try
                {
                    using var package = _releases.Download(version, language, percent => Post(() => { _updates.Downloaded(percent); RefreshMain(); }), cancel);
                    Post(() => { _updates.Installing(); RefreshMain(); });
                    var code = Install(package.Path);
                    Post(() =>
                    {
                        if (code == TrayLogic.InstallCancelled) _updates.Cancelled();
                        else _updates.Failed(UpdateFailure.Install, code);   // also 0: a new version that went in closes this tray before it gets here
                        RefreshMain();
                    });
                }
                catch (OperationCanceledException) { }
                catch (Exception e)
                {
                    Trace.WriteLine("FABX tray: update: " + e);
                    var failure = e is UpdateException known ? known.Failure : UpdateFailure.Install;
                    Post(() => { _updates.Failed(failure); RefreshMain(); });
                }
            });
        }

        private static int Install(string msi)
        {
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), TrayLogic.InstallArguments(msi)) { UseShellExecute = false };
            using var installer = Process.Start(info) ?? throw new InvalidOperationException("msiexec did not start");
            installer.WaitForExit();
            return installer.ExitCode;
        }

        private void ToggleUpdateNotices()
        {
            if (_status == null) return;
            var turnOn = _status.UpdateNoticesOff;
            RunAction(new PipeRequest { Op = Ops.UpdateNotices, Id = turnOn ? Ops.On : Ops.Off }, _ => RefreshMain());
        }

        // ---- windows and toasts ----

        private int OpenAlertWindows() => _alertWindows.Values.Count(w => !w.IsDisposed);

        private void OpenAlert(FrozenGroupView group, bool activate)
        {
            if (_alertWindows.TryGetValue(group.Group, out var existing) && !existing.IsDisposed)
            {
                if (activate) { if (existing.WindowState == FormWindowState.Minimized) existing.WindowState = FormWindowState.Normal; existing.Activate(); }
                return;
            }
            if (TrayLogic.AlertRoom(OpenAlertWindows()) == 0) return;
            var window = new AlertWindow(FreezeAlertView.From(group, _t), _t);
            _alertWindows[group.Group] = window;
            var id = group.Group;
            window.Chosen += action => Guard(() => OnAlertChosen(window, id, action));
            window.FormClosed += (_, _) =>
            {
                if (_alertWindows.TryGetValue(id, out var current) && ReferenceEquals(current, window)) _alertWindows.Remove(id);
                window.Dispose();
            };
            window.Show();
            Explain(window, group);
        }

        /// <summary>Reads the program's file, off the UI thread and without running it, and tells the window what it is made for.</summary>
        private void Explain(AlertWindow window, FrozenGroupView group)
        {
            var subject = FreezeAlertView.SubjectOf(group);
            var cancel = _leaving.Token;
            Task.Run(() =>
            {
                var commandLine = ProcessIdentity.StartTimeOf(subject.Pid) is { } start && (start - subject.StartTimeUtc).Duration() < TimeSpan.FromSeconds(1)
                    ? ProcessIdentity.CommandLineOf(subject.Pid) : null;
                var report = _reader.Value.Read(subject.ImagePath, subject.Sha256, commandLine, cancel);
                Post(() => { if (!window.IsDisposed) window.SetReport(report); });
            }, cancel);
        }

        private void OnAlertChosen(AlertWindow window, string group, string action)
        {
            if (action == Actions.Close)
            {
                window.SetBusy(true);
                RunAction(new PipeRequest { Op = Ops.CloseGroup, Id = group }, ok =>
                {
                    if (window.IsDisposed) return;
                    if (ok) window.Close(); else window.SetBusy(!_online);
                });
            }
            else if (action == Actions.Allow) Approve(group);
        }

        private void AddToast(ToastForm toast)
        {
            toast.FormClosed += (_, _) => _allToasts.Remove(toast);
            if (_toasts.Add(toast)) _allToasts.Add(toast);
        }

        /// <summary>A notice that says something did not work: it stays until it is closed.</summary>
        private void ShowError(string text) => ShowInfo(ThemedForm.Caption, text, isError: true);

        private void ShowInfo(string title, string text, bool isError = false)
        {
            var toast = new InfoToast(title, text, _t, _t.Understood, Actions.Close, isError: isError) { ActivateOnShow = false };
            toast.Chosen += _ => Guard(toast.Close);
            toast.FormClosed += (_, _) => toast.Dispose();
            AddToast(toast);
        }

        private void ShowPendingAlerts()
        {
            if (_status == null || !_online) return;
            foreach (var group in _status.Frozen) OpenAlert(group, activate: true);
        }

        private void OnDoubleClick() => OpenMain();

        // ---- main window ----

        private static string ProductVersion()
        {
            try { return FileVersionInfo.GetVersionInfo(Application.ExecutablePath).ProductVersion ?? ""; }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is UnauthorizedAccessException) { return ""; }
        }

        private DashboardView BuildDashboard() => DashboardView.From(_online ? _status : null, _online, OfflineText, _history, _t, DateTime.UtcNow, _version, UpdateView.From(_updates, _t));

        private void RefreshMain()
        {
            if (_main == null || _main.IsDisposed) return;
            _mainRefreshedUtc = DateTime.UtcNow;
            _main.SetData(BuildDashboard());
        }

        /// <summary>Opens the main window, or brings the one that is open to the front (restored when minimized), at this page.</summary>
        /// <param name="page">Null: the page it shows already.</param>
        private void OpenMain(MainPage? page = null)
        {
            if (_exiting) return;
            if (_main != null && !_main.IsDisposed)
            {
                if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
                _main.Activate();
                if (page != null) _main.ShowPage(page.Value);
                RefreshMain();
                return;
            }
            var window = new MainWindow(_t);
            _main = window;
            window.Chosen += id => Guard(() => OnMainChosen(id));
            window.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_main, window)) _main = null;
                window.Dispose();
            };
            if (page != null) window.ShowPage(page.Value);
            RefreshMain();
            ShowRecords();
            window.Show();
            RefreshHistory();
        }

        private void OnMainChosen(string id)
        {
            switch (id)
            {
                case DashboardActions.Review: ShowPendingAlerts(); break;
                case DashboardActions.Update: StartUpdate(); break;
                case DashboardActions.Notices: ToggleUpdateNotices(); break;
                default:
                    if (id.StartsWith(Actions.RemoveApproval + ":", StringComparison.Ordinal))
                        RunAction(new PipeRequest { Op = Ops.RemoveApproval, Id = id.Substring(Actions.RemoveApproval.Length + 1) });
                    else if (id.StartsWith(Actions.ReturnNetwork + ":", StringComparison.Ordinal))
                        Approve(id.Substring(Actions.ReturnNetwork.Length + 1), TrayLogic.NetworkVerb);
                    break;
            }
        }

        /// <summary>Another start of the tray (the Start-menu shortcut) asked this one to show its main window.</summary>
        public void RequestOpenMain() => Post(() => OpenMain());

        private void RefreshMenu()
        {
            var frozen = _status?.Frozen.Count ?? 0;
            _miAlerts.Text = _t.MenuPendingAlerts(frozen);
            _miAlerts.Enabled = _online && frozen > 0;
            _miUpdate.Visible = _updates.Newer != null;
            _miUpdate.Enabled = _updates.Stage is UpdateStage.Available or UpdateStage.Failed;
            _miUpdate.Text = _updates.Newer is { } newer ? _t.MenuUpdate(newer.ToString(3)) : "";
            var omitted = _status == null ? 0 : _status.OmittedFrozen + _status.OmittedApprovals;
            _miMore.Visible = _online && omitted > 0;
            _miMore.Text = _t.MoreInHistory(omitted);
        }

        // ---- history ----

        /// <summary>The lists of the main window, with what is known now.</summary>
        private void ShowRecords()
        {
            if (_main == null || _main.IsDisposed) return;
            _main.SetRecords(_history ?? new List<HistoryEntry>(), _status?.Approvals ?? new List<ApprovalView>(), _status?.Blocked ?? new List<BlockedProgramView>());
        }

        /// <summary>Asks for the history while the main window is open (it shows the latest alerts and the whole list).</summary>
        private void RefreshHistory()
        {
            if (_main == null || _main.IsDisposed || !_online) return;
            Task.Run(() =>
            {
                List<HistoryEntry>? entries = null;
                try
                {
                    var response = _client.Send(new PipeRequest { Op = Ops.History, Count = 500 }, TimeSpan.FromSeconds(15));
                    if (response.Ok) entries = response.History;
                }
                catch (Exception e) { Trace.WriteLine("FABX tray: history: " + e.Message); }
                Post(() =>
                {
                    if (entries != null) _history = entries;
                    ShowRecords();
                    RefreshMain();
                });
            });
        }

        // ---- actions ----

        /// <summary>A tray-level call to the service, off the UI thread. One at a time per operation and id (a double click is one request).</summary>
        private void RunAction(PipeRequest request, Action<bool>? done = null)
        {
            if (!_online)
            {
                ShowError(OfflineText);
                done?.Invoke(false);
                return;
            }
            var key = request.Op + "|" + request.Id;
            if (!_busy.Add(key)) return;
            Task.Run(() =>
            {
                PipeResponse? response = null;
                try { response = TrayLogic.SendWithRetry(() => _client.Send(request, ActionTimeout)); }
                catch (Exception e) { Trace.WriteLine("FABX tray: " + request.Op + ": " + e.Message); }
                Post(() =>
                {
                    _busy.Remove(key);
                    var ok = response != null && response.Ok;
                    if (ok && response!.Status != null) Apply(response.Status);
                    // "no encontrado": it is already gone, the next status says so.
                    else if (!ok && response?.Error != NotFound) ShowError(_t.ActionFailed);
                    done?.Invoke(ok);
                });
            });
        }

        /// <summary>
        /// What lets something pass is done by the helper, which asks Windows (UAC) and then asks the user. This only starts it;
        /// when it ends, the next status carries the change.
        /// </summary>
        private void Approve(string id, string verb = TrayLogic.ReleaseVerb)
        {
            if (!_online) { ShowError(OfflineText); return; }
            var arguments = TrayLogic.ApproveArguments(id, verb);
            if (arguments == null)
            {
                ShowError(_t.ApproveLaunchFailed);
                return;
            }
            // One helper at a time per request: a double click must not open two UAC prompts.
            var key = verb + "|" + id;
            if (!_busy.Add(key)) return;
            var released = false;
            void Release() { if (released) return; released = true; Post(() => _busy.Remove(key)); }
            try
            {
                var info = new ProcessStartInfo(Path.Combine(_folder, ApproveExe), arguments)
                {
                    UseShellExecute = true,
                    WorkingDirectory = _folder,
                };
                var process = Process.Start(info);
                if (process == null) { Release(); return; }
                try
                {
                    process.EnableRaisingEvents = true;
                    process.Exited += (_, _) => { Release(); process.Dispose(); };
                    if (process.HasExited) { Release(); process.Dispose(); }
                }
                catch (Exception) { Release(); }
            }
            catch (Win32Exception e) when (e.NativeErrorCode == UacCancelled)
            {
                Release();
            }
            catch (Exception e)
            {
                Trace.WriteLine("FABX tray: " + e.Message);
                Release();
                ShowError(_t.ApproveLaunchFailed);
            }
        }

        // ---- exit ----

        private void ExitTray()
        {
            if (_exiting) return;
            _exiting = true;
            _leaving.Cancel();
            _loop.Stop();
            _timer.Stop();
            _icon.Visible = false;   // no ghost icon
            _icon.Dispose();
            foreach (var window in _alertWindows.Values.ToList()) window.Close();
            foreach (var toast in _allToasts.ToList()) toast.Close();
            _main?.Close();
            ExitThread();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _exiting = true;
                _loop.Stop();
                _timer.Dispose();
                _icon.Visible = false;
                _icon.Dispose();
                foreach (var icon in _icons.Values) icon.Dispose();
                _marshal.Dispose();
                _leaving.Dispose();
                _endSession.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
