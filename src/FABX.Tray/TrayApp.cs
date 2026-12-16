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
using Fabx.Core.Engine;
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
        private static readonly TimeSpan SnoozeFor = TimeSpan.FromHours(24);

        private readonly Texts _t = Texts.Current;
        private readonly Theme _theme = Theme.Detect();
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
        private readonly Dictionary<string, NetworkToast> _noticeToasts = new();
        private readonly HashSet<string> _busy = new();
        private readonly ToolStripMenuItem _miAlerts;
        private readonly ToolStripMenuItem _miNotices;
        private readonly ToolStripMenuItem _miHistory;
        private readonly ToolStripMenuItem _miMore;
        private readonly ToolStripMenuItem _miEnable;
        private ToastForm? _learning;
        private HistoryWindow? _history;
        private MainWindow? _main;
        private readonly string _version;
        private DateTime _mainRefreshedUtc = DateTime.MinValue;
        private readonly ToolStripMenuItem _miOpen;
        private List<HistoryEntry> _historyEntries = new();
        private EngineStatus? _status;
        private bool _online;
        private TrayIconState? _shown;
        private DateTime _snoozedUntilUtc = DateTime.MinValue;
        private volatile bool _exiting;

        public TrayApp(bool openMain = false)
        {
            _version = ProductVersion();
            _folder = Path.GetDirectoryName(Path.GetFullPath(Application.ExecutablePath)) ?? AppDomain.CurrentDomain.BaseDirectory;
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
            _miNotices = new ToolStripMenuItem(_t.MenuWithoutInternet(0), null, (_, _) => ShowPendingNotices());
            _miHistory = new ToolStripMenuItem(_t.MenuHistory, null, (_, _) => OpenHistory());
            _miMore = new ToolStripMenuItem("", null) { Enabled = false, Visible = false };
            _miEnable = new ToolStripMenuItem(_t.MenuEnableFullProtection, null, (_, _) => EnableFreezing()) { Visible = false };
            var miExit = new ToolStripMenuItem(_t.MenuExit, null, (_, _) => ExitTray());
            menu.Items.AddRange(new ToolStripItem[] { _miOpen, _miAlerts, _miNotices, _miHistory, _miMore, _miEnable, new ToolStripSeparator(), miExit });
            menu.Opening += (_, _) => RefreshMenu();

            _icon = new NotifyIcon { ContextMenuStrip = menu, Visible = true };
            _icon.DoubleClick += (_, _) => OnDoubleClick();
            ShowState(TrayIconState.Offline, _t.NotRunning);   // _loop does not exist yet

            _timer.Tick += (_, _) => Guard(Tick);
            _timer.Start();

            _loop = new StatusLoop(request => _client.Send(request), status => Post(() => Apply(status)));
            _loop.Start();
            if (openMain) _ui.Post(_ => Guard(OpenMain), null);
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
                foreach (var toast in _noticeToasts.Values.ToList()) toast.Close();
                SetWaiting(true);
                _history?.SetOffline(OfflineText);
                RefreshMain();
                return;
            }
            var change = TrayLogic.Classify(_status, status, _online);
            // Older numbers of the same engine are stale (an action's answer after a newer long poll); the same number while online
            // is a long poll ending by its cap: nothing changed, so nothing is redrawn and no window loses its selection.
            if (change != StatusChange.Changed) return;
            var reloadHistory = TrayLogic.NeedsHistoryRefresh(_status, status);

            var update = TrayState.Next(_status, status, _session, Snoozed);
            _status = status;
            _online = true;
            ShowState(update.Icon, TooltipFor(status, update.Icon));
            // Before Reconcile: if it throws, the windows must not stay disabled.
            SetWaiting(false);
            _history?.SetOffline(null);
            Reconcile(status, update);
            if (_history != null && reloadHistory) RefreshHistory();
            RefreshMain();
        }

        /// <summary>While the service is away its alert windows wait: no button works and the caption says why.</summary>
        private void SetWaiting(bool waiting)
        {
            foreach (var window in _alertWindows.Values)
            {
                if (window.IsDisposed) continue;
                window.SetBusy(waiting);
                window.Text = waiting ? ThemedForm.Caption + " — " + OfflineText : ThemedForm.Caption;
            }
        }

        /// <summary>Why there is no service to talk to: not running, not recognizing this tray, or another program holding the channel.</summary>
        private string OfflineText => _loop.Reason switch
        {
            OfflineReason.NotRecognized => _t.NotRecognized,
            OfflineReason.ChannelTaken => _t.ChannelTaken,
            _ => _t.NotRunning,
        };

        private bool Snoozed => DateTime.UtcNow < _snoozedUntilUtc;

        private string TooltipFor(EngineStatus status, TrayIconState icon)
        {
            if (icon != TrayIconState.Attention) return _t.TrayProtected;
            var count = PendingCount(status);
            return count == 0 ? _t.TrayLearningOver : _t.TrayAttention(count);
        }

        private static int PendingCount(EngineStatus status) => status.Frozen.Count + status.WithoutInternet.Count(n => !n.Dismissed);

        private void ShowState(TrayIconState state, string tooltip)
        {
            if (_shown != state) { _icon.Icon = _icons[state]; _shown = state; }
            _icon.Text = tooltip.Length > 63 ? tooltip.Substring(0, 63) : tooltip;
        }

        private void Reconcile(EngineStatus status, TrayUpdate update)
        {
            // Windows and toasts of things that are gone (decided elsewhere, process ended) close by themselves.
            var groups = new HashSet<string>(status.Frozen.Select(g => g.Group));
            foreach (var id in _alertWindows.Keys.Where(id => !groups.Contains(id)).ToList()) _alertWindows[id].Close();
            var pending = new HashSet<string>(status.WithoutInternet.Where(n => !n.Dismissed).Select(n => n.Id));
            foreach (var id in _noticeToasts.Keys.Where(id => !pending.Contains(id)).ToList()) _noticeToasts[id].Close();

            // At most 3 windows at once: the rest wait in the menu ("Avisos pendientes").
            foreach (var group in update.NewGroups)
                if (TrayLogic.AlertRoom(OpenAlertWindows()) > 0) OpenAlert(group, activate: true);
            foreach (var notice in update.NewNotices) ShowNoticeToast(notice);
            foreach (var alert in update.NewAlerts) _batcher.Add(alert);
            PumpAlerts();

            if (!status.ProposeFreezing) _learning?.Close();
            else if (update.ProposeFreezing) ShowLearning();
        }

        // ---- timer ----

        private void Tick()
        {
            PumpAlerts();
            // The days left of the learning period change slowly: once a minute is enough.
            if (_main != null && DateTime.UtcNow - _mainRefreshedUtc >= TimeSpan.FromMinutes(1)) RefreshMain();
            if (_snoozedUntilUtc != DateTime.MinValue && DateTime.UtcNow >= _snoozedUntilUtc)
            {
                _snoozedUntilUtc = DateTime.MinValue;
                if (_online && _status != null && _status.ProposeFreezing)
                {
                    var icon = TrayState.Next(_status, _status, _session, false).Icon;
                    ShowState(icon, TooltipFor(_status, icon));
                    ShowLearning();
                }
            }
        }

        private void PumpAlerts()
        {
            var batch = _batcher.Poll(DateTime.UtcNow);
            if (batch == null) return;
            var program = batch.ProgramName;
            ShowInfo(program.Length > 0 ? program : ThemedForm.Caption, batch.Text(_t));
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
            var window = new AlertWindow(FreezeAlertView.From(group, _t), _t, _theme);
            _alertWindows[group.Group] = window;
            var id = group.Group;
            window.Chosen += action => Guard(() => OnAlertChosen(window, id, action));
            window.FormClosed += (_, _) =>
            {
                if (_alertWindows.TryGetValue(id, out var current) && ReferenceEquals(current, window)) _alertWindows.Remove(id);
                window.Dispose();
            };
            window.Show();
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
            else if (action == Actions.Allow) Approve("release", group, folder: false);
        }

        private void ShowNoticeToast(NetworkNoticeView notice)
        {
            if (_noticeToasts.TryGetValue(notice.Id, out var existing) && !existing.IsDisposed) return;
            var toast = new NetworkToast(NoticeView.From(notice, _t), _t, _theme) { ActivateOnShow = false };
            var id = notice.Id;
            _noticeToasts[id] = toast;
            toast.Chosen += action => Guard(() => OnNoticeChosen(toast, id, action));
            toast.FormClosed += (_, _) =>
            {
                if (_noticeToasts.TryGetValue(id, out var current) && ReferenceEquals(current, toast)) _noticeToasts.Remove(id);
                toast.Dispose();
            };
            AddToast(toast);
        }

        private void OnNoticeChosen(ToastForm toast, string id, string action)
        {
            switch (action)
            {
                case Actions.AllowInternet: Approve("allow-network", id, folder: false); break;
                case Actions.AllowFolder: Approve("allow-network", id, folder: true); break;
                case Actions.KeepBlocked: RunAction(new PipeRequest { Op = Ops.KeepBlocked, Id = id }, ok => { if (ok) toast.Close(); }); break;
                case Actions.Close: RunAction(new PipeRequest { Op = Ops.CloseProgram, Id = id }, ok => { if (ok) toast.Close(); }); break;
            }
        }

        private void ShowLearning()
        {
            if (_learning != null && !_learning.IsDisposed) return;
            var prompt = new LearningPrompt(_t, _theme) { ActivateOnShow = false, AutoHideAfter = TimeSpan.FromMinutes(2) };
            _learning = prompt;
            var chosen = false;
            prompt.Chosen += action => Guard(() =>
            {
                chosen = true;
                prompt.Close();
                if (action == Actions.Enable) EnableFreezing();
                else if (action == Actions.Later) Snooze();
            });
            prompt.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_learning, prompt)) _learning = null;
                prompt.Dispose();
                // It went away by itself (auto-hide, the cross): offer it again in 24 hours, like "Más tarde".
                if (!chosen && !_exiting && _online && _status != null && _status.ProposeFreezing && !Snoozed) Snooze();
            };
            AddToast(prompt);
        }

        /// <summary>"Más tarde": ask again after 24 hours (in memory: a restart of the tray asks again).</summary>
        private void Snooze()
        {
            _snoozedUntilUtc = DateTime.UtcNow + SnoozeFor;
            if (_status == null || !_online) return;
            var icon = TrayState.Next(_status, _status, _session, true).Icon;
            ShowState(icon, TooltipFor(_status, icon));
        }

        private void AddToast(ToastForm toast)
        {
            _allToasts.Add(toast);
            toast.FormClosed += (_, _) => _allToasts.Remove(toast);
            _toasts.Add(toast);
        }

        private void ShowInfo(string title, string text)
        {
            var toast = new InfoToast(title, text, _t, _t.Understood, Actions.Close, _theme) { ActivateOnShow = false };
            toast.Chosen += _ => Guard(toast.Close);
            toast.FormClosed += (_, _) => toast.Dispose();
            AddToast(toast);
        }

        private void ShowPendingAlerts()
        {
            if (_status == null || !_online) return;
            foreach (var group in _status.Frozen) OpenAlert(group, activate: true);
        }

        private void ShowPendingNotices()
        {
            if (_status == null || !_online) return;
            foreach (var notice in _status.WithoutInternet.Where(n => !n.Dismissed)) ShowNoticeToast(notice);
        }

        private void OnDoubleClick() => OpenMain();

        // ---- main window ----

        private static string ProductVersion()
        {
            try { return FileVersionInfo.GetVersionInfo(Application.ExecutablePath).ProductVersion ?? ""; }
            catch (Exception e) when (e is IOException || e is ArgumentException || e is UnauthorizedAccessException) { return ""; }
        }

        private DashboardView BuildDashboard() => DashboardView.From(_online ? _status : null, _online, OfflineText, _t, DateTime.UtcNow, _version);

        private void RefreshMain()
        {
            if (_main == null || _main.IsDisposed) return;
            _mainRefreshedUtc = DateTime.UtcNow;
            _main.SetData(BuildDashboard());
        }

        /// <summary>Opens the main window, or brings the one that is open to the front (restored when minimized).</summary>
        private void OpenMain()
        {
            if (_exiting) return;
            if (_main != null && !_main.IsDisposed)
            {
                if (_main.WindowState == FormWindowState.Minimized) _main.WindowState = FormWindowState.Normal;
                _main.Activate();
                RefreshMain();
                return;
            }
            var window = new MainWindow(_t, _theme);
            _main = window;
            window.Chosen += id => Guard(() => OnMainChosen(id));
            window.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_main, window)) _main = null;
                window.Dispose();
            };
            window.Show();
            RefreshMain();
        }

        private void OnMainChosen(string id)
        {
            switch (id)
            {
                case DashboardActions.Review: ShowPendingAlerts(); ShowPendingNotices(); break;
                case DashboardActions.EnableFreezing: EnableFreezing(); break;
                case DashboardActions.History: OpenHistory(); break;
                case DashboardActions.Notices:
                    OpenHistory();
                    _history?.ShowNotices();
                    break;
            }
        }

        /// <summary>Another start of the tray (the Start-menu shortcut) asked this one to show its main window.</summary>
        public void RequestOpenMain() => Post(OpenMain);

        private void RefreshMenu()
        {
            var frozen = _status?.Frozen.Count ?? 0;
            var notices = _status?.WithoutInternet.Count(n => !n.Dismissed) ?? 0;
            _miAlerts.Text = _t.MenuPendingAlerts(frozen);
            _miAlerts.Enabled = _online && frozen > 0;
            _miNotices.Text = _t.MenuWithoutInternet(notices);
            _miNotices.Enabled = _online && notices > 0;
            _miHistory.Enabled = _online;
            var omitted = _status == null ? 0 : _status.OmittedFrozen + _status.OmittedNotices + _status.OmittedApprovals;
            _miMore.Visible = _online && omitted > 0;
            _miMore.Text = _t.MoreInHistory(omitted);
            _miEnable.Visible = _online && _status != null && _status.ProposeFreezing;
        }

        // ---- history ----

        private void OpenHistory()
        {
            if (_history != null && !_history.IsDisposed)
            {
                if (_history.WindowState == FormWindowState.Minimized) _history.WindowState = FormWindowState.Normal;
                _history.Activate();
                RefreshHistory();
                return;
            }
            var window = new HistoryWindow(_t, _theme);
            _history = window;
            window.Chosen += action => Guard(() => OnHistoryChosen(action));
            window.FormClosed += (_, _) =>
            {
                if (ReferenceEquals(_history, window)) _history = null;
                window.Dispose();
            };
            window.Show();
            if (!_online) window.SetOffline(OfflineText);
            RefreshHistory();   // fills the window (once) when the history arrives
        }

        private void RefreshHistory()
        {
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
                    if (_history == null || _history.IsDisposed) return;
                    if (entries != null) _historyEntries = entries;
                    _history.SetData(_historyEntries, _status?.Approvals ?? new List<ApprovalView>(), _status?.WithoutInternet ?? new List<NetworkNoticeView>());
                });
            });
        }

        private void OnHistoryChosen(string chosen)
        {
            var colon = chosen.IndexOf(':');
            if (colon <= 0) return;
            var action = chosen.Substring(0, colon);
            var id = chosen.Substring(colon + 1);
            switch (action)
            {
                case Actions.RemoveApproval: RunAction(new PipeRequest { Op = Ops.RemoveApproval, Id = id }); break;
                case Actions.AllowInternet: Approve("allow-network", id, folder: false); break;
                case Actions.AllowFolder: Approve("allow-network", id, folder: true); break;
                case Actions.Close: RunAction(new PipeRequest { Op = Ops.CloseProgram, Id = id }); break;
            }
        }

        // ---- actions ----

        private void EnableFreezing() => RunAction(new PipeRequest { Op = Ops.EnableFreezing });

        /// <summary>A tray-level call to the service, off the UI thread. One at a time per operation and id (a double click is one request).</summary>
        private void RunAction(PipeRequest request, Action<bool>? done = null)
        {
            if (!_online)
            {
                ShowInfo(ThemedForm.Caption, OfflineText);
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
                    else if (!ok && response?.Error != NotFound) ShowInfo(ThemedForm.Caption, _t.ActionFailed);
                    done?.Invoke(ok);
                });
            });
        }

        /// <summary>
        /// What lets something pass is done by the helper, which asks Windows (UAC) and then asks the user. This only starts it;
        /// when it ends, the next status carries the change.
        /// </summary>
        private void Approve(string verb, string id, bool folder)
        {
            if (!_online) { ShowInfo(ThemedForm.Caption, OfflineText); return; }
            var arguments = TrayLogic.ApproveArguments(verb, id, folder);
            if (arguments == null)
            {
                ShowInfo(ThemedForm.Caption, _t.ApproveLaunchFailed);
                return;
            }
            // One helper at a time per request: a double click must not open two UAC prompts.
            var key = "approve|" + verb + "|" + id + "|" + folder;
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
                ShowInfo(ThemedForm.Caption, _t.ApproveLaunchFailed);
            }
        }

        // ---- exit ----

        private void ExitTray()
        {
            if (_exiting) return;
            _exiting = true;
            _loop.Stop();
            _timer.Stop();
            _icon.Visible = false;   // no ghost icon
            _icon.Dispose();
            foreach (var window in _alertWindows.Values.ToList()) window.Close();
            foreach (var toast in _noticeToasts.Values.ToList()) toast.Close();
            foreach (var toast in _allToasts.ToList()) toast.Close();
            _learning?.Close();
            _history?.Close();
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
                _endSession.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
