using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Fabx.Ui
{
    /// <summary>
    /// Every text the user sees in the tray and the approval helper, in Spanish and English. One property per text; the two
    /// dictionaries below have the same keys (a test checks it by reflection). The engine's own reasons stay in Spanish.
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

        public static Texts Current => For(CultureInfo.CurrentUICulture);

        internal static IReadOnlyCollection<string> KeysOf(string language) => language == "es" ? EsMap.Keys : EnMap.Keys;

        private string Get([CallerMemberName] string key = "") => _map.TryGetValue(key, out var value) ? value : key;

        // Alert (5.6) and its buttons
        public string AlertTitle => Get();
        public string CloseAndQuarantine => Get();
        public string ItsMine => Get();
        public string ItsMineDeveloperTool => Get();
        public string ViewDetails => Get();
        public string HideDetails => Get();
        public string AllowInternet => Get();
        public string KeepBlocked => Get();
        public string CloseProgram => Get();
        public string AllowFolderAlways => Get();
        public string CloseIt => Get();
        public string Trust => Get();
        public string Close => Get();
        public string LetItRun => Get();
        public string Understood => Get();

        // Bodies
        public string AdminWarning => Get();
        public string NetworkNoticeFormat => Get();
        public string NetworkNotEnforcedFormat => Get();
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

        // Learning period
        public string LearningTitle => Get();
        public string LearningText => Get();
        public string EnableFreezing => Get();
        public string Later => Get();

        // History window
        public string HistoryTitle => Get();
        public string TabHistory => Get();
        public string TabApprovals => Get();
        public string TabWithoutInternet => Get();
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
        public string BlockedTag => Get();
        public string StillHasInternetTag => Get();
        public string FolderTag => Get();

        // Confirmation window (the elevated helper)
        public string ConfirmCancel => Get();
        public string LabelProgram => Get();
        public string LabelPath => Get();
        public string LabelSigner => Get();
        public string LabelHash => Get();
        public string ConfirmReleaseTitle => Get();
        public string ConfirmAdminTitle => Get();
        public string ConfirmNetworkTitle => Get();
        public string ConfirmFolderTitle => Get();
        public string YesRelease => Get();
        public string YesTrust => Get();
        public string YesAllowInternet => Get();
        public string YesAllowFolder => Get();
        public string ConsequenceDecoy => Get();
        public string ConsequenceGuardedFile => Get();
        public string ConsequenceAdmin => Get();
        public string ConsequenceAdminNoInternet => Get();
        public string ConsequenceAdminKeepsInternet => Get();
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
        public string ConsequenceNetwork => Get();
        public string ConsequenceFolderFormat => Get();
        public string TrayProtected => Get();
        public string TrayAttentionOne => Get();
        public string TrayAttentionFormat => Get();
        public string TrayLearningOver => Get();
        public string MenuPendingAlertsFormat => Get();
        public string MenuWithoutInternetFormat => Get();
        public string MenuHistory => Get();
        public string MenuEnableFullProtection => Get();
        public string MenuExit => Get();
        public string ActionFailed => Get();
        public string ApproveLaunchFailed => Get();

        // Approval helper messages
        public string ApproveNotPending => Get();
        public string ApproveBadArguments => Get();
        public string ApproveNotElevated => Get();
        public string ApproveNotApprovable => Get();
        public string ApproveFolderNotApprovable => Get();
        public string ApproveFailedFormat => Get();
        public string ApproveChanged => Get();
        public string ApproveMaybeDoneFormat => Get();
        public string ApproveAlreadyOpen => Get();
        public string InvalidSignature => Get();
        public string ValidSignatureNoName => Get();
        public string ApproveSubjectGone => Get();
        public string ApiFailedFormat => Get();
        public string ApproveRuleLater => Get();
        public string ApproveUnsafeEnvironmentFormat => Get();

        // Alerts for programs without internet, the tray's states
        public string CloseParentFormat => Get();
        public string AlertSubjectGone => Get();
        public string ParentLabel => Get();
        public string MoreInHistoryFormat => Get();
        public string NotRecognized => Get();
        public string ChannelTaken => Get();

        // Main window (dashboard)
        public string MenuOpen => Get();
        public string DashProtectedHeadline => Get();
        public string DashProtectedDetail => Get();
        public string DashLearningHeadline => Get();
        public string DashLearningDetailFormat => Get();
        public string DashLearningDetailOne => Get();
        public string DashAttentionHeadline => Get();
        public string DashFrozenOne => Get();
        public string DashFrozenFormat => Get();
        public string DashNoticesOne => Get();
        public string DashNoticesFormat => Get();
        public string DashAnd => Get();
        public string DashWaitsOne => Get();
        public string DashWaitsMany => Get();
        public string DashProposeHeadline => Get();
        public string DashProposeDetail => Get();
        public string DashOfflineHeadline => Get();
        public string DashOfflineDetail => Get();
        public string DashReview => Get();
        public string DashEnable => Get();
        public string CardSee => Get();
        public string CardDecoys => Get();
        public string CardDecoysValueFormat => Get();
        public string CardDecoysValueOne => Get();
        public string CardDecoysDetail => Get();
        public string CardFiles => Get();
        public string CardFilesValueFormat => Get();
        public string CardFilesValueOne => Get();
        public string CardFilesDetail => Get();
        public string CardInternet => Get();
        public string CardInternetValueFormat => Get();
        public string CardInternetDetail => Get();
        public string CardFreezing => Get();
        public string CardFreezingOn => Get();
        public string CardFreezingLearning => Get();
        public string CardFreezingOff => Get();
        public string CardFreezingDetailOn => Get();
        public string CardFreezingDetailLearningFormat => Get();
        public string CardFreezingDetailLearningOne => Get();
        public string CardFreezingDetailOff => Get();
        public string ChipOn => Get();
        public string ChipWarnsOnly => Get();
        public string ChipLearning => Get();
        public string ChipOff => Get();
        public string ChipNoData => Get();
        public string RecentTitle => Get();
        public string RecentEmpty => Get();
        public string DashFooterFormat => Get();

        // Formatting helpers
        private string F(string format, params object[] args) => string.Format(_culture, format, args);
        public string NetworkNotice(string program) => F(NetworkNoticeFormat, program);
        public string NetworkNotEnforced(string program) => F(NetworkNotEnforcedFormat, program);
        public string TriedToOpen(string label) => F(TriedToOpenFormat, label);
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
        public string ConsequenceFolder(string folder) => F(ConsequenceFolderFormat, folder);
        public string TrayAttention(int count) => count == 1 ? TrayAttentionOne : F(TrayAttentionFormat, count);
        public string MenuPendingAlerts(int count) => F(MenuPendingAlertsFormat, count);
        public string MenuWithoutInternet(int count) => F(MenuWithoutInternetFormat, count);
        public string ApproveFailed(string reason) => F(ApproveFailedFormat, Fmt.Visible(reason));
        public string ApiFailed(string api, int code) => F(ApiFailedFormat, api, code);
        public string ApproveMaybeDone(string reason) => F(ApproveMaybeDoneFormat, Fmt.Visible(reason));
        public string DashLearningDetail(int days) => days == 1 ? DashLearningDetailOne : F(DashLearningDetailFormat, days);
        public string DashFreezingLearningDetail(int days) => days == 1 ? CardFreezingDetailLearningOne : F(CardFreezingDetailLearningFormat, days);
        public string CardDecoysValue(int count) => count == 1 ? CardDecoysValueOne : F(CardDecoysValueFormat, count);
        public string CardFilesValue(int count) => count == 1 ? CardFilesValueOne : F(CardFilesValueFormat, count);
        public string CardInternetValue(int count) => F(CardInternetValueFormat, count);
        public string DashFooter(string version) => F(DashFooterFormat, version);

        /// <summary>"1 program frozen and 2 programs without internet wait for your decision." (only the parts that are not zero).</summary>
        public string DashAttentionDetail(int frozen, int notices)
        {
            var parts = new List<string>();
            if (frozen > 0) parts.Add(frozen == 1 ? DashFrozenOne : F(DashFrozenFormat, frozen));
            if (notices > 0) parts.Add(notices == 1 ? DashNoticesOne : F(DashNoticesFormat, notices));
            return string.Join(DashAnd, parts) + (frozen + notices == 1 ? DashWaitsOne : DashWaitsMany);
        }

        private static readonly Dictionary<string, string> EsMap = new()
        {
            ["AlertTitle"] = "He congelado un programa sospechoso",
            ["CloseAndQuarantine"] = "Cerrar y poner en cuarentena",
            ["ItsMine"] = "Es mío, dejarlo seguir",
            ["ItsMineDeveloperTool"] = "Es mío (herramienta de programador)",
            ["ViewDetails"] = "Ver detalles",
            ["HideDetails"] = "Ocultar detalles",
            ["AllowInternet"] = "Permitir internet",
            ["KeepBlocked"] = "Mantener bloqueado",
            ["CloseProgram"] = "Cerrar programa",
            ["AllowFolderAlways"] = "Permitir siempre esta carpeta",
            ["CloseIt"] = "Cerrarlo",
            ["Trust"] = "Confío",
            ["Close"] = "Cerrar",
            ["LetItRun"] = "Dejarlo seguir",
            ["Understood"] = "Entendido",
            ["AdminWarning"] = "Este programa sin firmar tiene permisos de administrador. Con ellos puede apagar cualquier protección, incluida esta. ¿Seguro que confías en él?",
            ["NetworkNoticeFormat"] = "{0} es nuevo y no está firmado. Lo he dejado sin internet.",
            ["NetworkNotEnforcedFormat"] = "{0} es nuevo y no está firmado, pero sigue con internet.",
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
            ["LearningTitle"] = "Ha terminado el aprendizaje",
            ["LearningText"] = "Hasta ahora FABX solo avisaba. ¿Quieres que congele los programas sospechosos?",
            ["EnableFreezing"] = "Activar el congelado",
            ["Later"] = "Más tarde",
            ["HistoryTitle"] = "Historial de FABX",
            ["TabHistory"] = "Historial",
            ["TabApprovals"] = "Aprobaciones",
            ["TabWithoutInternet"] = "Programas sin internet",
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
            ["BlockedTag"] = "(bloqueado)",
            ["StillHasInternetTag"] = "(sigue con internet)",
            ["FolderTag"] = "carpeta",
            ["ConfirmCancel"] = "Cancelar",
            ["LabelProgram"] = "Programa",
            ["LabelPath"] = "Ruta",
            ["LabelSigner"] = "Firma",
            ["LabelHash"] = "SHA-256",
            ["ConfirmReleaseTitle"] = "¿Dejar seguir este programa?",
            ["ConfirmAdminTitle"] = "¿Confiar en este programa con permisos de administrador?",
            ["ConfirmNetworkTitle"] = "¿Permitir internet a este programa?",
            ["ConfirmFolderTitle"] = "¿Permitir internet a los programas de esta carpeta?",
            ["YesRelease"] = "Sí, dejarlo seguir",
            ["YesTrust"] = "Sí, confío",
            ["YesAllowInternet"] = "Sí, permitir internet",
            ["YesAllowFolder"] = "Sí, permitir la carpeta",
            ["ConsequenceDecoy"] = "Se reanuda y FABX retira este cebo, porque lo toma por la aplicación real. No se recuerda nada más.",
            ["ConsequenceGuardedFile"] = "Se reanuda y se recuerda como permitido para este archivo: no volverá a avisarte de que lo lea. Si es un ladrón, podrá leer tus archivos protegidos.",
            ["ConsequenceAdmin"] = "Se recordará que puede ejecutarse como administrador.",
            ["ConsequenceAdminNoInternet"] = "Seguirá sin internet, salvo que también se lo permitas.",
            ["ConsequenceAdminKeepsInternet"] = "El firewall de Windows no aplica la regla de FABX para este programa: seguirá con internet.",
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
            ["ConsequenceNetwork"] = "Si es un ladrón, podrá enviar tus datos por internet.",
            ["ConsequenceFolderFormat"] = "Si es un ladrón, podrá enviar tus datos por internet. Valdrá para cada programa que haya en {0}, también los que se añadan después.",
            ["TrayProtected"] = "FABX — protegido",
            ["TrayAttentionOne"] = "FABX — 1 aviso",
            ["TrayAttentionFormat"] = "FABX — {0} avisos",
            ["TrayLearningOver"] = "FABX — ha terminado el aprendizaje",
            ["MenuPendingAlertsFormat"] = "Avisos pendientes ({0})",
            ["MenuWithoutInternetFormat"] = "Programas sin internet ({0})",
            ["MenuHistory"] = "Historial y aprobaciones",
            ["MenuEnableFullProtection"] = "Activar la protección completa",
            ["MenuExit"] = "Salir de la bandeja",
            ["ActionFailed"] = "No se pudo hacer. Mira el historial o inténtalo de nuevo.",
            ["ApproveLaunchFailed"] = "No se pudo abrir el ayudante de aprobación (FABX.Approve.exe). Reinstala FABX.",
            ["ApproveNotPending"] = "Ya no está pendiente.",
            ["ApproveBadArguments"] = "El ayudante de aprobación solo se abre desde la bandeja de FABX. No se ha hecho nada.",
            ["ApproveNotElevated"] = "El ayudante de aprobación necesita permisos de administrador. No se ha hecho nada.",
            ["ApproveNotApprovable"] = "FABX no puede recordar este programa (no tiene huella ni firma válida). Sigue sin internet.",
            ["ApproveFolderNotApprovable"] = "Esta carpeta es demasiado general para permitirla entera. Sigue sin internet.",
            ["ApproveFailedFormat"] = "No se pudo hacer: {0}",
            ["ApproveChanged"] = "El programa ha cambiado desde que se avisó. No se ha hecho nada: ábrelo otra vez desde la bandeja de FABX.",
            ["ApproveMaybeDoneFormat"] = "No se recibió respuesta de FABX ({0}). Puede que sí se haya hecho: mira el historial antes de repetirlo.",
            ["ApproveAlreadyOpen"] = "Ya hay una confirmación abierta. Termina con ella primero.",
            ["InvalidSignature"] = "firma no válida",
            ["ValidSignatureNoName"] = "firma válida (sin nombre)",
            ["ApproveSubjectGone"] = "El programa de este aviso ya no está. No se ha hecho nada: ciérralo desde la bandeja de FABX.",
            ["ApiFailedFormat"] = "{0} falló (código {1})",
            ["ApproveRuleLater"] = "Aprobado. La regla del firewall se quitará en la próxima comprobación.",
            ["ApproveUnsafeEnvironmentFormat"] = "El ayudante de aprobación no se ejecuta con variables de depuración de .NET en el entorno: {0}. No se ha hecho nada.",
            ["CloseParentFormat"] = "Cerrar {0}",
            ["AlertSubjectGone"] = "No se puede dejar seguir: el programa de este aviso ya no está. Solo se puede cerrar.",
            ["ParentLabel"] = "Programa sin internet",
            ["MoreInHistoryFormat"] = "y {0} más en el historial",
            ["NotRecognized"] = "FABX no reconoce esta bandeja (reinstala FABX)",
            ["ChannelTaken"] = "Otro programa ocupa el canal de FABX",
            ["MenuOpen"] = "Abrir FABX",
            ["DashProtectedHeadline"] = "Estás protegido",
            ["DashProtectedDetail"] = "Las tres capas de FABX están activas.",
            ["DashLearningHeadline"] = "Protegido, en modo aprendizaje",
            ["DashLearningDetailFormat"] = "Durante {0} días más, los cebos y tus archivos solo avisan. La cuarentena de internet ya funciona.",
            ["DashLearningDetailOne"] = "Durante 1 día más, los cebos y tus archivos solo avisan. La cuarentena de internet ya funciona.",
            ["DashAttentionHeadline"] = "Necesita tu atención",
            ["DashFrozenOne"] = "1 programa congelado",
            ["DashFrozenFormat"] = "{0} programas congelados",
            ["DashNoticesOne"] = "1 programa sin internet",
            ["DashNoticesFormat"] = "{0} programas sin internet",
            ["DashAnd"] = " y ",
            ["DashWaitsOne"] = " espera tu decisión.",
            ["DashWaitsMany"] = " esperan tu decisión.",
            ["DashProposeHeadline"] = "Activa la protección completa",
            ["DashProposeDetail"] = "El aprendizaje terminó: activa el congelado para frenar a los ladrones.",
            ["DashOfflineHeadline"] = "FABX no está en marcha",
            ["DashOfflineDetail"] = "Sin su servicio, FABX no protege este PC. Reinicia el PC; si sigue igual, vuelve a instalar FABX.",
            ["DashReview"] = "Revisar",
            ["DashEnable"] = "Activar",
            ["CardSee"] = "Ver",
            ["CardDecoys"] = "Cebos",
            ["CardDecoysValueFormat"] = "{0} activos",
            ["CardDecoysValueOne"] = "1 activo",
            ["CardDecoysDetail"] = "Archivos trampa donde buscan los ladrones.",
            ["CardFiles"] = "Tus archivos",
            ["CardFilesValueFormat"] = "{0} vigilados",
            ["CardFilesValueOne"] = "1 vigilado",
            ["CardFilesDetail"] = "Contraseñas, sesiones y carteras de tus programas.",
            ["CardInternet"] = "Internet",
            ["CardInternetValueFormat"] = "{0} sin internet",
            ["CardInternetDetail"] = "Los programas nuevos sin firma no se conectan hasta que los apruebes.",
            ["CardFreezing"] = "Congelado",
            ["CardFreezingOn"] = "Activado",
            ["CardFreezingLearning"] = "En aprendizaje",
            ["CardFreezingOff"] = "Desactivado",
            ["CardFreezingDetailOn"] = "Quien abre un cebo o un archivo que no es suyo se congela.",
            ["CardFreezingDetailLearningFormat"] = "Empieza dentro de {0} días.",
            ["CardFreezingDetailLearningOne"] = "Empieza dentro de 1 día.",
            ["CardFreezingDetailOff"] = "Actívalo para congelar a los ladrones.",
            ["ChipOn"] = "Activo",
            ["ChipWarnsOnly"] = "Solo avisa",
            ["ChipLearning"] = "Aprendiendo",
            ["ChipOff"] = "Desactivado",
            ["ChipNoData"] = "Sin datos",
            ["RecentTitle"] = "Actividad reciente",
            ["RecentEmpty"] = "Sin actividad reciente.",
            ["DashFooterFormat"] = "FABX {0} · Fake Antivirus Blocker by Xia",
        };

        private static readonly Dictionary<string, string> EnMap = new()
        {
            ["AlertTitle"] = "I froze a suspicious program",
            ["CloseAndQuarantine"] = "Close and quarantine",
            ["ItsMine"] = "It's mine, let it run",
            ["ItsMineDeveloperTool"] = "It's mine (developer tool)",
            ["ViewDetails"] = "View details",
            ["HideDetails"] = "Hide details",
            ["AllowInternet"] = "Allow internet",
            ["KeepBlocked"] = "Keep blocked",
            ["CloseProgram"] = "Close program",
            ["AllowFolderAlways"] = "Always allow this folder",
            ["CloseIt"] = "Close it",
            ["Trust"] = "I trust it",
            ["Close"] = "Close",
            ["LetItRun"] = "Let it run",
            ["Understood"] = "Got it",
            ["AdminWarning"] = "This unsigned program has administrator rights. With them it can switch off any protection, this one included. Are you sure you trust it?",
            ["NetworkNoticeFormat"] = "{0} is new and not signed. I left it without internet.",
            ["NetworkNotEnforcedFormat"] = "{0} is new and not signed, but it still has internet.",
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
            ["LearningTitle"] = "The learning period is over",
            ["LearningText"] = "Until now FABX only warned you. Do you want it to freeze suspicious programs?",
            ["EnableFreezing"] = "Turn on freezing",
            ["Later"] = "Later",
            ["HistoryTitle"] = "FABX history",
            ["TabHistory"] = "History",
            ["TabApprovals"] = "Approvals",
            ["TabWithoutInternet"] = "Programs without internet",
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
            ["BlockedTag"] = "(blocked)",
            ["StillHasInternetTag"] = "(still has internet)",
            ["FolderTag"] = "folder",
            ["ConfirmCancel"] = "Cancel",
            ["LabelProgram"] = "Program",
            ["LabelPath"] = "Path",
            ["LabelSigner"] = "Signature",
            ["LabelHash"] = "SHA-256",
            ["ConfirmReleaseTitle"] = "Let this program run?",
            ["ConfirmAdminTitle"] = "Trust this program with administrator rights?",
            ["ConfirmNetworkTitle"] = "Allow this program to use the internet?",
            ["ConfirmFolderTitle"] = "Allow the programs in this folder to use the internet?",
            ["YesRelease"] = "Yes, let it run",
            ["YesTrust"] = "Yes, I trust it",
            ["YesAllowInternet"] = "Yes, allow internet",
            ["YesAllowFolder"] = "Yes, allow the folder",
            ["ConsequenceDecoy"] = "It resumes and FABX removes this decoy, because it takes the program for the real application. Nothing else is remembered.",
            ["ConsequenceGuardedFile"] = "It resumes and is remembered as allowed for this file: FABX will not warn you when it reads it again. If it is a thief, it will be able to read your protected files.",
            ["ConsequenceAdmin"] = "It will be remembered as allowed to run as administrator.",
            ["ConsequenceAdminNoInternet"] = "It stays without internet unless you also allow that.",
            ["ConsequenceAdminKeepsInternet"] = "Windows Firewall does not apply FABX's rule for this program: it keeps its internet.",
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
            ["ConsequenceNetwork"] = "If it is a thief, it will be able to send your data over the internet.",
            ["ConsequenceFolderFormat"] = "If it is a thief, it will be able to send your data over the internet. It applies to every program in {0}, including ones added later.",
            ["TrayProtected"] = "FABX — protected",
            ["TrayAttentionOne"] = "FABX — 1 alert",
            ["TrayAttentionFormat"] = "FABX — {0} alerts",
            ["TrayLearningOver"] = "FABX — learning period is over",
            ["MenuPendingAlertsFormat"] = "Pending alerts ({0})",
            ["MenuWithoutInternetFormat"] = "Programs without internet ({0})",
            ["MenuHistory"] = "History and approvals",
            ["MenuEnableFullProtection"] = "Turn on full protection",
            ["MenuExit"] = "Exit the tray",
            ["ActionFailed"] = "That could not be done. Check the history or try again.",
            ["ApproveLaunchFailed"] = "The approval helper (FABX.Approve.exe) could not be opened. Reinstall FABX.",
            ["ApproveNotPending"] = "It is no longer pending.",
            ["ApproveBadArguments"] = "The approval helper only opens from the FABX tray. Nothing was done.",
            ["ApproveNotElevated"] = "The approval helper needs administrator rights. Nothing was done.",
            ["ApproveNotApprovable"] = "FABX cannot remember this program (it has no hash or valid signature). It stays without internet.",
            ["ApproveFolderNotApprovable"] = "This folder is too general to allow as a whole. It stays without internet.",
            ["ApproveFailedFormat"] = "That could not be done: {0}",
            ["ApproveChanged"] = "The program has changed since the alert. Nothing was done: open it again from the FABX tray.",
            ["ApproveMaybeDoneFormat"] = "FABX did not answer ({0}). It may have been done: check the history before trying again.",
            ["ApproveAlreadyOpen"] = "A confirmation is already open. Finish with it first.",
            ["InvalidSignature"] = "invalid signature",
            ["ValidSignatureNoName"] = "valid signature (no name)",
            ["ApproveSubjectGone"] = "The program of this alert is gone. Nothing was done: close it from the FABX tray.",
            ["ApiFailedFormat"] = "{0} failed (code {1})",
            ["ApproveRuleLater"] = "Approved. The firewall rule will be removed at the next check.",
            ["ApproveUnsafeEnvironmentFormat"] = "The approval helper does not run with .NET debugging variables in its environment: {0}. Nothing was done.",
            ["CloseParentFormat"] = "Close {0}",
            ["AlertSubjectGone"] = "It cannot be let go: the program of this alert is gone. It can only be closed.",
            ["ParentLabel"] = "Program without internet",
            ["MoreInHistoryFormat"] = "and {0} more in the history",
            ["NotRecognized"] = "FABX does not recognize this tray (reinstall FABX)",
            ["ChannelTaken"] = "Another program holds FABX's channel",
            ["MenuOpen"] = "Open FABX",
            ["DashProtectedHeadline"] = "You are protected",
            ["DashProtectedDetail"] = "All three FABX layers are on.",
            ["DashLearningHeadline"] = "Protected, learning",
            ["DashLearningDetailFormat"] = "For {0} more days, decoys and your files only warn. The internet quarantine already works.",
            ["DashLearningDetailOne"] = "For 1 more day, decoys and your files only warn. The internet quarantine already works.",
            ["DashAttentionHeadline"] = "Needs your attention",
            ["DashFrozenOne"] = "1 program frozen",
            ["DashFrozenFormat"] = "{0} programs frozen",
            ["DashNoticesOne"] = "1 program without internet",
            ["DashNoticesFormat"] = "{0} programs without internet",
            ["DashAnd"] = " and ",
            ["DashWaitsOne"] = " waits for your decision.",
            ["DashWaitsMany"] = " wait for your decision.",
            ["DashProposeHeadline"] = "Turn on full protection",
            ["DashProposeDetail"] = "Learning is over: turn freezing on to stop stealers.",
            ["DashOfflineHeadline"] = "FABX is not running",
            ["DashOfflineDetail"] = "Without its service, FABX does not protect this PC. Restart the PC; if it stays like this, install FABX again.",
            ["DashReview"] = "Review",
            ["DashEnable"] = "Turn on",
            ["CardSee"] = "See",
            ["CardDecoys"] = "Decoys",
            ["CardDecoysValueFormat"] = "{0} active",
            ["CardDecoysValueOne"] = "1 active",
            ["CardDecoysDetail"] = "Trap files where stealers look.",
            ["CardFiles"] = "Your files",
            ["CardFilesValueFormat"] = "{0} watched",
            ["CardFilesValueOne"] = "1 watched",
            ["CardFilesDetail"] = "Passwords, sessions and wallets of your programs.",
            ["CardInternet"] = "Internet",
            ["CardInternetValueFormat"] = "{0} without internet",
            ["CardInternetDetail"] = "New unsigned programs stay offline until you approve them.",
            ["CardFreezing"] = "Freezing",
            ["CardFreezingOn"] = "On",
            ["CardFreezingLearning"] = "Learning",
            ["CardFreezingOff"] = "Off",
            ["CardFreezingDetailOn"] = "Whoever opens a decoy or a file that is not theirs gets frozen.",
            ["CardFreezingDetailLearningFormat"] = "Starts in {0} days.",
            ["CardFreezingDetailLearningOne"] = "Starts in 1 day.",
            ["CardFreezingDetailOff"] = "Turn it on to freeze stealers.",
            ["ChipOn"] = "On",
            ["ChipWarnsOnly"] = "Warns only",
            ["ChipLearning"] = "Learning",
            ["ChipOff"] = "Off",
            ["ChipNoData"] = "No data",
            ["RecentTitle"] = "Recent activity",
            ["RecentEmpty"] = "No recent activity.",
            ["DashFooterFormat"] = "FABX {0} · Fake Antivirus Blocker by Xia",
        };

        // After the maps: static initializers run in textual order.
        private static readonly Texts Spanish = new(EsMap, new CultureInfo("es"));
        private static readonly Texts English = new(EnMap, CultureInfo.InvariantCulture);
    }
}
