using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using Fabx.Core.Localization;
using Fabx.Core.State;

namespace Fabx.Ui
{
    /// <summary>
    /// Every text the user sees in the tray and the approval helper, in Spanish and English. One property per text; the two
    /// dictionaries below have the same keys (a test checks it by reflection). The engine's own reasons come from <see cref="Reasons"/>.
    /// </summary>
    public sealed class Texts
    {
        /// <summary>Shown where a value is unknown (children of a frozen program have no hash or signer).</summary>
        public const string Dash = "—";

        private readonly IReadOnlyDictionary<string, string> _map;
        private readonly CultureInfo _culture;

        private Texts(IReadOnlyDictionary<string, string> map, CultureInfo culture) { _map = map; _culture = culture; }

        /// <summary>Spanish when the language is <c>es</c>, English for any other.</summary>
        public static Texts For(CultureInfo culture) => culture.TwoLetterISOLanguageName == "es" ? Spanish : English;

        /// <summary>Which of the two installers of a version speaks this language.</summary>
        public bool IsSpanish => this == Spanish;

        public static Texts Current => For(CultureInfo.CurrentUICulture);

        internal static IReadOnlyCollection<string> KeysOf(string language) => language == "es" ? EsMap.Keys : EnMap.Keys;

        private string Get([CallerMemberName] string key = "") => _map.TryGetValue(key, out var value) ? value : key;

        /// <summary>
        /// What the engine said, in this language. The stored text (Spanish) when it has no code (an old history line), or a code or
        /// number of arguments this version does not know.
        /// </summary>
        public string Reason(string? code, string[]? args, string stored) => Reasons.TryRender(code, args, this == Spanish, out var text) ? text : stored;

        /// <summary>An error of the service (it travels as its Spanish text) in this language; any other text stays.</summary>
        public string ServerError(string error) => Reasons.FromSpanish(error) is { } known ? Reason(known.Code, known.Args, error) : error;

        // Alert (5.6) and its buttons
        public string AlertTitle => Get();
        public string CloseAndQuarantine => Get();
        public string ItsMine => Get();
        public string ItsMineDeveloperTool => Get();
        public string ViewDetails => Get();
        public string HideDetails => Get();
        public string CloseIt => Get();
        public string Trust => Get();
        public string Close => Get();
        public string LetItRun => Get();
        public string Understood => Get();

        // Bodies
        public string AdminWarning => Get();
        public string NotRunning => Get();
        public string NotSigned => Get();
        public string TriedToOpenFormat => Get();
        public string TimeFormat => Get();
        public string BrowserDebugFormat => Get();
        public string QuarantinedChildFormat => Get();
        public string MoreAlertsOne => Get();
        public string MoreAlertsFormat => Get();
        public string ReasonLabel => Get();
        public string MembersLabel => Get();


        // History window
        public string HistoryTitle => Get();
        public string TabHistory => Get();
        public string TabApprovals => Get();
        public string ColDate => Get();
        public string ColWhat => Get();
        public string ColProgram => Get();
        public string ColResource => Get();
        public string ColKind => Get();
        public string ColDetail => Get();
        public string RemoveApproval => Get();
        public string Export => Get();
        public string ExportFilter => Get();
        public string ApprovalResource => Get();
        public string ApprovalNetwork => Get();
        public string ApprovalAdminRun => Get();
        public string FolderTag => Get();

        // Confirmation window (the elevated helper)
        public string ConfirmCancel => Get();
        public string LabelProgram => Get();
        public string LabelPath => Get();
        public string LabelSigner => Get();
        public string LabelHash => Get();
        public string ConfirmReleaseTitle => Get();
        public string ConfirmAdminTitle => Get();
        public string YesRelease => Get();
        public string YesTrust => Get();
        public string ConsequenceDecoy => Get();
        public string ConsequenceGuardedFile => Get();
        public string ConsequenceAdmin => Get();
        public string ConsequenceBrowserNoLauncherFormat => Get();
        public string ConsequenceAdminNotRemembered => Get();
        public string ConsequenceGuardedFileNotRemembered => Get();
        public string ConsequenceBrowserNotRememberedFormat => Get();
        public string ConsequenceShellsFormat => Get();
        public string AProgramWithoutInternet => Get();
        public string MoreMembersFormat => Get();
        public string ConsequenceOther => Get();
        public string ConsequenceQuarantinedChildFormat => Get();
        public string ConsequenceBrowserFormat => Get();
        public string TrayProtected => Get();
        public string TrayAttentionOne => Get();
        public string TrayAttentionFormat => Get();
        public string MenuPendingAlertsFormat => Get();
        public string MenuHistory => Get();
        public string MenuExit => Get();
        public string ActionFailed => Get();
        public string ApproveLaunchFailed => Get();

        // Approval helper messages
        public string ApproveNotPending => Get();
        public string ApproveBadArguments => Get();
        public string ApproveNotElevated => Get();
        public string ApproveFailedFormat => Get();
        public string ApproveChanged => Get();
        public string ApproveMaybeDoneFormat => Get();
        public string ApproveAlreadyOpen => Get();
        public string InvalidSignature => Get();
        public string ValidSignatureNoName => Get();
        public string ApproveSubjectGone => Get();
        public string ApiFailedFormat => Get();
        public string ApproveUnsafeEnvironmentFormat => Get();

        // Alerts for shells of a program without internet (0.2.x), the tray's states
        public string CloseParentFormat => Get();
        public string AlertSubjectGone => Get();
        public string ParentLabel => Get();
        public string MoreInHistoryFormat => Get();
        public string NotRecognized => Get();
        public string ChannelTaken => Get();

        // Main window (dashboard)
        public string MenuOpen => Get();
        public string MessageTitle => Get();
        public string NeedsUacHint => Get();
        public string RoleCulprit => Get();
        public string RoleLauncher => Get();
        public string RoleChild => Get();
        /// <summary>What a frozen process is in its group.</summary>
        public string Role(MemberRole role) => role == MemberRole.Culprit ? RoleCulprit : role == MemberRole.Launcher ? RoleLauncher : RoleChild;
        public string DetailsName => Get();
        public string DashProtectedHeadline => Get();
        public string DashProtectedDetail => Get();
        public string DashAttentionHeadline => Get();
        public string DashFrozenOne => Get();
        public string DashFrozenFormat => Get();
        public string DashWaitsOne => Get();
        public string DashWaitsMany => Get();
        public string DashOfflineHeadline => Get();
        public string DashOfflineDetail => Get();
        public string DashReview => Get();
        public string CardDecoys => Get();
        public string CardDecoysValueFormat => Get();
        public string CardDecoysValueOne => Get();
        public string CardDecoysDetail => Get();
        public string CardFiles => Get();
        public string CardFilesValueFormat => Get();
        public string CardFilesValueOne => Get();
        public string CardFilesDetail => Get();
        public string CardBrowsers => Get();
        public string CardBrowsersValue => Get();
        public string CardBrowsersDetail => Get();
        public string CardFreezing => Get();
        public string CardFreezingOn => Get();
        public string CardFreezingDetailOn => Get();
        public string ChipOn => Get();
        public string ChipNoData => Get();
        public string RecentTitle => Get();
        public string RecentEmpty => Get();
        public string DashFooterFormat => Get();

        // New versions
        public string UpdateAvailableFormat => Get();
        public string UpdateNow => Get();
        public string UpdateDownloadingFormat => Get();
        public string UpdateInstallingFormat => Get();
        public string UpdateFailedDownload => Get();
        public string UpdateFailedMismatch => Get();
        public string UpdateFailedInstallFormat => Get();
        public string UpdateRetry => Get();
        public string UpdateNoticeFormat => Get();
        public string MenuUpdateFormat => Get();
        public string MenuUpdateNotices => Get();

        // Formatting helpers
        private string F(string format, params object[] args) => string.Format(_culture, format, args);
        public string TriedToOpen(string label) => F(TriedToOpenFormat, this == Spanish ? label : Labels.InEnglish(label));
        public string Time(string time) => F(TimeFormat, time);
        public string BrowserDebug(string launcher, string browser) => F(BrowserDebugFormat, launcher, browser);
        public string QuarantinedChild(string parent, string program) => F(QuarantinedChildFormat, parent, program);
        public string MoreAlerts(int count) => count == 1 ? MoreAlertsOne : F(MoreAlertsFormat, count);
        public string ConsequenceBrowser(string launcher, string browser) => F(ConsequenceBrowserFormat, launcher, browser);
        /// <param name="program">The shell or browser that goes on.</param>
        /// <param name="parent">The program without internet that controls it.</param>
        public string ConsequenceQuarantinedChild(string program, string parent) => F(ConsequenceQuarantinedChildFormat, program, parent);
        public string ConsequenceBrowserNotRemembered(string launcher, string browser) => F(ConsequenceBrowserNotRememberedFormat, launcher, browser);
        public string ConsequenceBrowserNoLauncher(string browser) => F(ConsequenceBrowserNoLauncherFormat, browser);
        public string ConsequenceShells(int count) => F(ConsequenceShellsFormat, count);
        public string MoreMembers(int count) => F(MoreMembersFormat, count);
        /// <summary>The variables found in the helper's environment, named.</summary>
        public string ApproveUnsafeEnvironment(IEnumerable<string> names) => F(ApproveUnsafeEnvironmentFormat, NamesShown(names));

        /// <summary>The first five names, each made safe to show, then "y N más".</summary>
        private string NamesShown(IEnumerable<string> names)
        {
            var all = names.ToList();
            var shown = string.Join(", ", all.Take(5).Select(Fmt.Visible));
            return all.Count > 5 ? shown + ", " + MoreMembers(all.Count - 5) : shown;
        }
        public string CloseParent(string parent) => F(CloseParentFormat, parent);
        public string MoreInHistory(int count) => F(MoreInHistoryFormat, count);
        public string TrayAttention(int count) => count == 1 ? TrayAttentionOne : F(TrayAttentionFormat, count);
        public string MenuPendingAlerts(int count) => F(MenuPendingAlertsFormat, count);
        public string ApproveFailed(string reason) => F(ApproveFailedFormat, Fmt.Visible(reason));
        public string ApiFailed(string api, int code) => F(ApiFailedFormat, api, code);
        public string ApproveMaybeDone(string reason) => F(ApproveMaybeDoneFormat, Fmt.Visible(reason));
        public string CardDecoysValue(int count) => count == 1 ? CardDecoysValueOne : F(CardDecoysValueFormat, count);
        public string CardFilesValue(int count) => count == 1 ? CardFilesValueOne : F(CardFilesValueFormat, count);
        public string DashFooter(string version) => F(DashFooterFormat, version);
        public string UpdateAvailable(string version) => F(UpdateAvailableFormat, version);
        public string UpdateDownloading(string version, int percent) => F(UpdateDownloadingFormat, version, percent);
        public string UpdateInstalling(string version) => F(UpdateInstallingFormat, version);
        public string UpdateFailedInstall(int code) => F(UpdateFailedInstallFormat, code);
        public string UpdateNotice(string installed) => F(UpdateNoticeFormat, installed);
        public string MenuUpdate(string version) => F(MenuUpdateFormat, version);

        /// <summary>"2 programs frozen wait for your decision."</summary>
        public string DashAttentionDetail(int frozen) => frozen == 1 ? DashFrozenOne + DashWaitsOne : F(DashFrozenFormat, frozen) + DashWaitsMany;

        private static readonly Dictionary<string, string> EsMap = new()
        {
            ["AlertTitle"] = "He congelado un programa sospechoso",
            ["CloseAndQuarantine"] = "Cerrar y poner en cuarentena",
            ["ItsMine"] = "Es mío, dejarlo seguir",
            ["ItsMineDeveloperTool"] = "Es mío (herramienta de programador)",
            ["ViewDetails"] = "Ver detalles",
            ["HideDetails"] = "Ocultar detalles",
            ["CloseIt"] = "Cerrarlo",
            ["Trust"] = "Confío",
            ["Close"] = "Cerrar",
            ["LetItRun"] = "Dejarlo seguir",
            ["Understood"] = "Entendido",
            ["AdminWarning"] = "Este programa sin firmar tiene permisos de administrador. Con ellos puede apagar cualquier protección, incluida esta. ¿Seguro que confías en él?",
            ["NotRunning"] = "FABX no está en marcha",
            ["NotSigned"] = "sin firmar",
            ["TriedToOpenFormat"] = "Intentó abrir: {0}",
            ["TimeFormat"] = "Hora: {0}",
            ["BrowserDebugFormat"] = "{0} abrió {1} oculto para leer tus cookies",
            ["QuarantinedChildFormat"] = "{0} (sin internet) intentó usar {1}",
            ["MoreAlertsOne"] = "y 1 aviso más",
            ["MoreAlertsFormat"] = "y {0} avisos más",
            ["ReasonLabel"] = "Motivo",
            ["MembersLabel"] = "Programas congelados",
            ["HistoryTitle"] = "Historial de FABX",
            ["TabHistory"] = "Historial",
            ["TabApprovals"] = "Aprobaciones",
            ["ColDate"] = "Fecha",
            ["ColWhat"] = "Qué pasó",
            ["ColProgram"] = "Programa",
            ["ColResource"] = "Recurso",
            ["ColKind"] = "Tipo",
            ["ColDetail"] = "Detalle",
            ["RemoveApproval"] = "Quitar aprobación",
            ["Export"] = "Exportar…",
            ["ExportFilter"] = "Archivo CSV (*.csv)|*.csv",
            ["ApprovalResource"] = "Leer un cebo o archivo vigilado",
            ["ApprovalNetwork"] = "Internet",
            ["ApprovalAdminRun"] = "Administrador sin firma",
            ["FolderTag"] = "carpeta",
            ["ConfirmCancel"] = "Cancelar",
            ["LabelProgram"] = "Programa",
            ["LabelPath"] = "Ruta",
            ["LabelSigner"] = "Firma",
            ["LabelHash"] = "SHA-256",
            ["ConfirmReleaseTitle"] = "¿Dejar seguir este programa?",
            ["ConfirmAdminTitle"] = "¿Confiar en este programa con permisos de administrador?",
            ["YesRelease"] = "Sí, dejarlo seguir",
            ["YesTrust"] = "Sí, confío",
            ["ConsequenceDecoy"] = "Se reanuda y FABX retira este cebo, porque lo toma por la aplicación real. No se recuerda nada más.",
            ["ConsequenceGuardedFile"] = "Se reanuda y se recuerda como permitido para este archivo: no volverá a avisarte de que lo lea. Si es un ladrón, podrá leer tus archivos protegidos.",
            ["ConsequenceAdmin"] = "Se recordará que puede ejecutarse como administrador.",
            ["ConsequenceBrowserNoLauncherFormat"] = "Se reanuda {0}. No había ningún programa que lo lanzara, así que no se recuerda nada: FABX volverá a avisarte.",
            ["ConsequenceAdminNotRemembered"] = "FABX no puede recordarlo (no tiene huella ni firma válida): se reanuda sin más y volverá a avisarte.",
            ["ConsequenceGuardedFileNotRemembered"] = "Se reanuda, pero FABX no puede recordarlo (no tiene huella ni firma válida): volverá a avisarte si lo lee otra vez. Si es un ladrón, podrá leer tus archivos protegidos.",
            ["ConsequenceBrowserNotRememberedFormat"] = "Se reanuda, pero FABX no puede recordarlo (el lanzador {0} no tiene huella ni firma válida). {0} podrá seguir controlando {1}: si no es tuyo, puede leer tus cookies y contraseñas.",
            ["ConsequenceShellsFormat"] = "Se reanudan {0} procesos de este grupo.",
            ["AProgramWithoutInternet"] = "un programa sin internet",
            ["MoreMembersFormat"] = "y {0} más",
            ["ConsequenceOther"] = "Se reanuda. No se recuerda nada: FABX volverá a avisarte si lo repite.",
            ["ConsequenceQuarantinedChildFormat"] = "{0} seguirá CON internet mientras {1}, que no tiene internet, lo controla: {1} podría enviar tus datos a través de él. No se recuerda nada.",
            ["ConsequenceBrowserFormat"] = "Se reanuda y se recuerda {0} como permitido para abrir navegadores en modo depuración. {0} podrá seguir controlando {1}: si no es tuyo, puede leer tus cookies y contraseñas.",
            ["TrayProtected"] = "FABX — protegido",
            ["TrayAttentionOne"] = "FABX — 1 aviso",
            ["TrayAttentionFormat"] = "FABX — {0} avisos",
            ["MenuPendingAlertsFormat"] = "Avisos pendientes ({0})",
            ["MenuHistory"] = "Historial y aprobaciones",
            ["MenuExit"] = "Salir de la bandeja",
            ["ActionFailed"] = "No se pudo hacer. Mira el historial o inténtalo de nuevo.",
            ["ApproveLaunchFailed"] = "No se pudo abrir el ayudante de aprobación (FABX.Approve.exe). Reinstala FABX.",
            ["ApproveNotPending"] = "Ya no está pendiente.",
            ["ApproveBadArguments"] = "El ayudante de aprobación solo se abre desde la bandeja de FABX. No se ha hecho nada.",
            ["ApproveNotElevated"] = "El ayudante de aprobación necesita permisos de administrador. No se ha hecho nada.",
            ["ApproveFailedFormat"] = "No se pudo hacer: {0}",
            ["ApproveChanged"] = "El programa ha cambiado desde que se avisó. No se ha hecho nada: ábrelo otra vez desde la bandeja de FABX.",
            ["ApproveMaybeDoneFormat"] = "No se recibió respuesta de FABX ({0}). Puede que sí se haya hecho: mira el historial antes de repetirlo.",
            ["ApproveAlreadyOpen"] = "Ya hay una confirmación abierta. Termina con ella primero.",
            ["InvalidSignature"] = "firma no válida",
            ["ValidSignatureNoName"] = "firma válida (sin nombre)",
            ["ApproveSubjectGone"] = "El programa de este aviso ya no está. No se ha hecho nada: ciérralo desde la bandeja de FABX.",
            ["ApiFailedFormat"] = "{0} falló (código {1})",
            ["ApproveUnsafeEnvironmentFormat"] = "El ayudante de aprobación no se ejecuta con variables de depuración de .NET en el entorno: {0}. No se ha hecho nada.",
            ["CloseParentFormat"] = "Cerrar {0}",
            ["AlertSubjectGone"] = "No se puede dejar seguir: el programa de este aviso ya no está. Solo se puede cerrar.",
            ["ParentLabel"] = "Programa sin internet",
            ["MoreInHistoryFormat"] = "y {0} más en el historial",
            ["NotRecognized"] = "FABX no reconoce esta bandeja (reinstala FABX)",
            ["ChannelTaken"] = "Otro programa ocupa el canal de FABX",
            ["MenuOpen"] = "Abrir FABX",
            ["MessageTitle"] = "Aviso",
            ["NeedsUacHint"] = "Windows pedirá confirmación.",
            ["RoleCulprit"] = "culpable",
            ["RoleLauncher"] = "quien lo lanzó",
            ["RoleChild"] = "lanzado por él",
            ["DetailsName"] = "Detalles",
            ["DashProtectedHeadline"] = "Estás protegido",
            ["DashProtectedDetail"] = "FABX congela al instante a quien intente robar tus contraseñas, cookies y sesiones.",
            ["DashAttentionHeadline"] = "Necesita tu atención",
            ["DashFrozenOne"] = "1 programa congelado",
            ["DashFrozenFormat"] = "{0} programas congelados",
            ["DashWaitsOne"] = " espera tu decisión.",
            ["DashWaitsMany"] = " esperan tu decisión.",
            ["DashOfflineHeadline"] = "FABX no está en marcha",
            ["DashOfflineDetail"] = "Sin su servicio, FABX no protege este PC. Reinicia el PC; si sigue igual, vuelve a instalar FABX.",
            ["DashReview"] = "Revisar",
            ["CardDecoys"] = "Cebos",
            ["CardDecoysValueFormat"] = "{0} activos",
            ["CardDecoysValueOne"] = "1 activo",
            ["CardDecoysDetail"] = "Archivos trampa donde buscan los ladrones.",
            ["CardFiles"] = "Tus archivos",
            ["CardFilesValueFormat"] = "{0} vigilados",
            ["CardFilesValueOne"] = "1 vigilado",
            ["CardFilesDetail"] = "Contraseñas, sesiones y carteras de tus programas.",
            ["CardBrowsers"] = "Navegadores",
            ["CardBrowsersValue"] = "Vigilados",
            ["CardBrowsersDetail"] = "Si un programa sin firma maneja tu navegador para robar cookies, se congela.",
            ["CardFreezing"] = "Congelado",
            ["CardFreezingOn"] = "Al instante",
            ["CardFreezingDetailOn"] = "Los programas sin firma que tocan tus secretos se congelan; los firmados solo avisan.",
            ["ChipOn"] = "Activo",
            ["ChipNoData"] = "Sin datos",
            ["RecentTitle"] = "Actividad reciente",
            ["RecentEmpty"] = "Sin actividad reciente.",
            ["DashFooterFormat"] = "FABX {0} · Fake Antivirus Blocker by Xia",
            ["UpdateAvailableFormat"] = "Hay una versión nueva: FABX {0}",
            ["UpdateNow"] = "Actualizar",
            ["UpdateDownloadingFormat"] = "Descargando FABX {0}… {1} %",
            ["UpdateInstallingFormat"] = "Instalando FABX {0}. Acepta el aviso de Windows: FABX se cierra y se vuelve a abrir solo.",
            ["UpdateFailedDownload"] = "No se pudo descargar la versión nueva. Comprueba tu conexión.",
            ["UpdateFailedMismatch"] = "Lo descargado no coincide con lo publicado: no lo he instalado.",
            ["UpdateFailedInstallFormat"] = "La versión nueva no se instaló (código {0}). Sigues con la que tenías.",
            ["UpdateRetry"] = "Reintentar",
            ["UpdateNoticeFormat"] = "Tienes la {0}. Pulsa Actualizar: FABX la descarga y la instala.",
            ["MenuUpdateFormat"] = "Actualizar a FABX {0}",
            ["MenuUpdateNotices"] = "Avisar de versiones nuevas",
        };

        private static readonly Dictionary<string, string> EnMap = new()
        {
            ["AlertTitle"] = "I froze a suspicious program",
            ["CloseAndQuarantine"] = "Close and quarantine",
            ["ItsMine"] = "It's mine, let it run",
            ["ItsMineDeveloperTool"] = "It's mine (developer tool)",
            ["ViewDetails"] = "View details",
            ["HideDetails"] = "Hide details",
            ["CloseIt"] = "Close it",
            ["Trust"] = "I trust it",
            ["Close"] = "Close",
            ["LetItRun"] = "Let it run",
            ["Understood"] = "Got it",
            ["AdminWarning"] = "This unsigned program has administrator rights. With them it can switch off any protection, this one included. Are you sure you trust it?",
            ["NotRunning"] = "FABX is not running",
            ["NotSigned"] = "not signed",
            ["TriedToOpenFormat"] = "Tried to open: {0}",
            ["TimeFormat"] = "Time: {0}",
            ["BrowserDebugFormat"] = "{0} opened {1} hidden to read your cookies",
            ["QuarantinedChildFormat"] = "{0} (without internet) tried to use {1}",
            ["MoreAlertsOne"] = "and 1 more alert",
            ["MoreAlertsFormat"] = "and {0} more alerts",
            ["ReasonLabel"] = "Reason",
            ["MembersLabel"] = "Frozen programs",
            ["HistoryTitle"] = "FABX history",
            ["TabHistory"] = "History",
            ["TabApprovals"] = "Approvals",
            ["ColDate"] = "Date",
            ["ColWhat"] = "What happened",
            ["ColProgram"] = "Program",
            ["ColResource"] = "Resource",
            ["ColKind"] = "Type",
            ["ColDetail"] = "Detail",
            ["RemoveApproval"] = "Remove approval",
            ["Export"] = "Export…",
            ["ExportFilter"] = "CSV file (*.csv)|*.csv",
            ["ApprovalResource"] = "Read a decoy or guarded file",
            ["ApprovalNetwork"] = "Internet",
            ["ApprovalAdminRun"] = "Administrator without signature",
            ["FolderTag"] = "folder",
            ["ConfirmCancel"] = "Cancel",
            ["LabelProgram"] = "Program",
            ["LabelPath"] = "Path",
            ["LabelSigner"] = "Signature",
            ["LabelHash"] = "SHA-256",
            ["ConfirmReleaseTitle"] = "Let this program run?",
            ["ConfirmAdminTitle"] = "Trust this program with administrator rights?",
            ["YesRelease"] = "Yes, let it run",
            ["YesTrust"] = "Yes, I trust it",
            ["ConsequenceDecoy"] = "It resumes and FABX removes this decoy, because it takes the program for the real application. Nothing else is remembered.",
            ["ConsequenceGuardedFile"] = "It resumes and is remembered as allowed for this file: FABX will not warn you when it reads it again. If it is a thief, it will be able to read your protected files.",
            ["ConsequenceAdmin"] = "It will be remembered as allowed to run as administrator.",
            ["ConsequenceBrowserNoLauncherFormat"] = "{0} resumes. No program that launched it is known, so nothing is remembered: FABX will warn you again.",
            ["ConsequenceAdminNotRemembered"] = "FABX cannot remember it (it has no hash or valid signature): it just resumes and FABX will warn you again.",
            ["ConsequenceGuardedFileNotRemembered"] = "It resumes, but FABX cannot remember it (it has no hash or valid signature): it will warn you if it reads the file again. If it is a thief, it will be able to read your protected files.",
            ["ConsequenceBrowserNotRememberedFormat"] = "It resumes, but FABX cannot remember it (the launcher {0} has no hash or valid signature). {0} will keep controlling {1}: if it is not yours, it can read your cookies and passwords.",
            ["ConsequenceShellsFormat"] = "{0} processes of this group resume.",
            ["AProgramWithoutInternet"] = "a program without internet",
            ["MoreMembersFormat"] = "and {0} more",
            ["ConsequenceOther"] = "It resumes. Nothing is remembered: FABX will warn you again if it does it again.",
            ["ConsequenceQuarantinedChildFormat"] = "{0} goes on WITH internet while {1}, which has no internet, controls it: {1} could send your data through it. Nothing is remembered.",
            ["ConsequenceBrowserFormat"] = "It resumes and {0} is remembered as allowed to open browsers in debugging mode. {0} will keep controlling {1}: if it is not yours, it can read your cookies and passwords.",
            ["TrayProtected"] = "FABX — protected",
            ["TrayAttentionOne"] = "FABX — 1 alert",
            ["TrayAttentionFormat"] = "FABX — {0} alerts",
            ["MenuPendingAlertsFormat"] = "Pending alerts ({0})",
            ["MenuHistory"] = "History and approvals",
            ["MenuExit"] = "Exit the tray",
            ["ActionFailed"] = "That could not be done. Check the history or try again.",
            ["ApproveLaunchFailed"] = "The approval helper (FABX.Approve.exe) could not be opened. Reinstall FABX.",
            ["ApproveNotPending"] = "It is no longer pending.",
            ["ApproveBadArguments"] = "The approval helper only opens from the FABX tray. Nothing was done.",
            ["ApproveNotElevated"] = "The approval helper needs administrator rights. Nothing was done.",
            ["ApproveFailedFormat"] = "That could not be done: {0}",
            ["ApproveChanged"] = "The program has changed since the alert. Nothing was done: open it again from the FABX tray.",
            ["ApproveMaybeDoneFormat"] = "FABX did not answer ({0}). It may have been done: check the history before trying again.",
            ["ApproveAlreadyOpen"] = "A confirmation is already open. Finish with it first.",
            ["InvalidSignature"] = "invalid signature",
            ["ValidSignatureNoName"] = "valid signature (no name)",
            ["ApproveSubjectGone"] = "The program of this alert is gone. Nothing was done: close it from the FABX tray.",
            ["ApiFailedFormat"] = "{0} failed (code {1})",
            ["ApproveUnsafeEnvironmentFormat"] = "The approval helper does not run with .NET debugging variables in its environment: {0}. Nothing was done.",
            ["CloseParentFormat"] = "Close {0}",
            ["AlertSubjectGone"] = "It cannot be let go: the program of this alert is gone. It can only be closed.",
            ["ParentLabel"] = "Program without internet",
            ["MoreInHistoryFormat"] = "and {0} more in the history",
            ["NotRecognized"] = "FABX does not recognize this tray (reinstall FABX)",
            ["ChannelTaken"] = "Another program holds FABX's channel",
            ["MenuOpen"] = "Open FABX",
            ["MessageTitle"] = "Notice",
            ["NeedsUacHint"] = "Windows will ask for confirmation.",
            ["RoleCulprit"] = "culprit",
            ["RoleLauncher"] = "what started it",
            ["RoleChild"] = "started by it",
            ["DetailsName"] = "Details",
            ["DashProtectedHeadline"] = "You are protected",
            ["DashProtectedDetail"] = "FABX instantly freezes anything that tries to steal your passwords, cookies and sessions.",
            ["DashAttentionHeadline"] = "Needs your attention",
            ["DashFrozenOne"] = "1 program frozen",
            ["DashFrozenFormat"] = "{0} programs frozen",
            ["DashWaitsOne"] = " waits for your decision.",
            ["DashWaitsMany"] = " wait for your decision.",
            ["DashOfflineHeadline"] = "FABX is not running",
            ["DashOfflineDetail"] = "Without its service, FABX does not protect this PC. Restart the PC; if it stays like this, install FABX again.",
            ["DashReview"] = "Review",
            ["CardDecoys"] = "Decoys",
            ["CardDecoysValueFormat"] = "{0} active",
            ["CardDecoysValueOne"] = "1 active",
            ["CardDecoysDetail"] = "Trap files where stealers look.",
            ["CardFiles"] = "Your files",
            ["CardFilesValueFormat"] = "{0} watched",
            ["CardFilesValueOne"] = "1 watched",
            ["CardFilesDetail"] = "Passwords, sessions and wallets of your programs.",
            ["CardBrowsers"] = "Browsers",
            ["CardBrowsersValue"] = "Watched",
            ["CardBrowsersDetail"] = "If an unsigned program drives your browser to steal cookies, it is frozen.",
            ["CardFreezing"] = "Freezing",
            ["CardFreezingOn"] = "Instant",
            ["CardFreezingDetailOn"] = "Unsigned programs that touch your secrets are frozen; signed ones only warn.",
            ["ChipOn"] = "On",
            ["ChipNoData"] = "No data",
            ["RecentTitle"] = "Recent activity",
            ["RecentEmpty"] = "No recent activity.",
            ["DashFooterFormat"] = "FABX {0} · Fake Antivirus Blocker by Xia",
            ["UpdateAvailableFormat"] = "There is a new version: FABX {0}",
            ["UpdateNow"] = "Update",
            ["UpdateDownloadingFormat"] = "Downloading FABX {0}… {1}%",
            ["UpdateInstallingFormat"] = "Installing FABX {0}. Accept the Windows prompt: FABX closes and opens again by itself.",
            ["UpdateFailedDownload"] = "The new version could not be downloaded. Check your connection.",
            ["UpdateFailedMismatch"] = "The download does not match what was published: I did not install it.",
            ["UpdateFailedInstallFormat"] = "The new version was not installed (code {0}). You still have the one you had.",
            ["UpdateRetry"] = "Try again",
            ["UpdateNoticeFormat"] = "You have {0}. Press Update: FABX downloads and installs it.",
            ["MenuUpdateFormat"] = "Update to FABX {0}",
            ["MenuUpdateNotices"] = "Tell me about new versions",
        };

        // After the maps: static initializers run in textual order.
        private static readonly Texts Spanish = new(EsMap, new CultureInfo("es"));
        private static readonly Texts English = new(EnMap, CultureInfo.InvariantCulture);
    }
}
