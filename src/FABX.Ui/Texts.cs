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
        public string AlertTitleFormat => Get();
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
        public string StoryWhy => Get();
        public string StoryWanted => Get();
        public string StoryInside => Get();
        public string WhyDecoyFormat => Get();
        public string WhyGuardedFileFormat => Get();
        public string WantedNote => Get();
        public string WantedPasswords => Get();
        public string WantedKey => Get();
        public string WantedCookies => Get();
        public string WantedCards => Get();
        public string WantedWallet => Get();
        public string WantedSession => Get();
        public string WantedAccounts => Get();
        public string WantedServers => Get();
        public string InsideReading => Get();
        public string InsideNothing => Get();
        public string InsideHidden => Get();
        public string InsidePaddedFormat => Get();
        public string InsideFromFormat => Get();
        public string InsideMissing => Get();
        public string InsideNotReadable => Get();
        public string InsideChanged => Get();
        public string InsideUnknownScript => Get();
        public string InsideMoreOne => Get();
        public string InsideMoreFormat => Get();
        public string InsideNoteText => Get();
        public string BrowserDebugFormat => Get();
        public string QuarantinedChildFormat => Get();
        public string MoreAlertsOne => Get();
        public string MoreAlertsFormat => Get();
        public string ReasonLabel => Get();
        public string MembersLabel => Get();


        // History window
        public string TabHistory => Get();
        public string TabApprovals => Get();
        public string ColDate => Get();
        public string ColWhat => Get();
        public string ColProgram => Get();
        public string ColResource => Get();
        public string ColResult => Get();
        public string ResultFrozen => Get();
        public string ResultNotFrozen => Get();
        public string ResultClosed => Get();
        public string ResultOnlyWarned => Get();
        public string HistoryEmpty => Get();
        public string ApprovalsIntro => Get();
        public string ApprovalsEmpty => Get();
        public string PageBlockedFormat => Get();
        public string BlockedTitle => Get();
        public string BlockedIntro => Get();
        public string BlockedEmpty => Get();
        public string ColPath => Get();
        public string ColSince => Get();
        public string ReturnNetwork => Get();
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
        public string LabelTime => Get();
        public string LabelHash => Get();
        public string ConfirmReleaseTitle => Get();
        public string ConfirmAdminTitle => Get();
        public string YesRelease => Get();
        public string YesTrust => Get();
        public string ConfirmNetworkTitle => Get();
        public string YesReturnNetwork => Get();
        public string ConsequenceNetwork => Get();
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
        public string DashFrozenOne => Get();
        public string DashFrozenFormat => Get();
        public string DashOfflineHeadline => Get();
        public string DashOfflineDetail => Get();
        public string DashReview => Get();
        public string DashWaits => Get();
        public string DashWaitMany => Get();
        public string WatchTitle => Get();
        public string WatchFiles => Get();
        public string WatchFilesDetail => Get();
        public string WatchFilesOne => Get();
        public string WatchFilesFormat => Get();
        public string WatchDecoys => Get();
        public string WatchDecoysDetail => Get();
        public string WatchDecoysOne => Get();
        public string WatchDecoysFormat => Get();
        public string WatchBrowsers => Get();
        public string WatchBrowsersDetail => Get();
        public string WatchBrowsersValue => Get();
        public string NoData => Get();
        public string RecentTitle => Get();
        public string RecentEmpty => Get();
        public string RecentAll => Get();
        public string PageStatus => Get();
        public string PageSettings => Get();
        public string MenuName => Get();
        public string VersionFormat => Get();

        // New versions
        public string UpdateAvailableFormat => Get();
        public string UpdateNow => Get();
        public string UpdateDownloadingFormat => Get();
        public string UpdateInstallingFormat => Get();
        public string UpdateFailedDownload => Get();
        public string UpdateFailedMismatch => Get();
        public string UpdateFailedUnsigned => Get();
        public string UpdateFailedInstallFormat => Get();
        public string UpdateRetry => Get();
        public string UpdateNoticeFormat => Get();
        public string MenuUpdateFormat => Get();
        public string SettingsUpdates => Get();
        public string SettingsNotices => Get();
        public string SettingsNoticesDetail => Get();
        public string SettingsAbout => Get();
        public string AboutVersion => Get();
        public string AboutName => Get();
        public string AboutCode => Get();
        public string AboutLicense => Get();

        // Formatting helpers
        private string F(string format, params object[] args) => string.Format(_culture, format, args);
        public string AlertTitleOf(string program) => F(AlertTitleFormat, program);
        private string InLanguage(string label) => this == Spanish ? label : Labels.InEnglish(label);
        public string WhyDecoy(string label) => F(WhyDecoyFormat, InLanguage(label));
        public string WhyGuardedFile(string label) => F(WhyGuardedFileFormat, InLanguage(label));
        public string InsidePadded(long megabytes) => F(InsidePaddedFormat, megabytes);
        public string InsideFrom(string site) => F(InsideFromFormat, site);
        public string InsideMore(int count) => count == 1 ? InsideMoreOne : F(InsideMoreFormat, count);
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
        public string WatchDecoysCount(int count) => count == 1 ? WatchDecoysOne : F(WatchDecoysFormat, count);
        public string WatchFilesCount(int count) => count == 1 ? WatchFilesOne : F(WatchFilesFormat, count);
        public string Version(string version) => F(VersionFormat, version);
        public string UpdateAvailable(string version) => F(UpdateAvailableFormat, version);
        public string UpdateDownloading(string version, int percent) => F(UpdateDownloadingFormat, version, percent);
        public string UpdateInstalling(string version) => F(UpdateInstallingFormat, version);
        public string UpdateFailedInstall(int code) => F(UpdateFailedInstallFormat, code);
        public string UpdateNotice(string installed) => F(UpdateNoticeFormat, installed);
        public string MenuUpdate(string version) => F(MenuUpdateFormat, version);
        public string PageBlocked(int count) => F(PageBlockedFormat, count);
        public string DashFrozen(int count) => count == 1 ? DashFrozenOne : F(DashFrozenFormat, count);
        public string DashWaiting(int count) => count == 1 ? DashWaits : DashWaitMany;

        private static readonly Dictionary<string, string> EsMap = new()
        {
            ["AlertTitle"] = "He congelado un programa sospechoso",
            ["AlertTitleFormat"] = "He congelado {0}",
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
            ["NotSigned"] = "Sin firmar",
            ["StoryWhy"] = "Por qué lo he congelado",
            ["StoryWanted"] = "Qué buscaba",
            ["StoryInside"] = "Qué más sabe hacer",
            ["WhyDecoyFormat"] = "Abrió un cebo: {0}. Es un archivo trampa de FABX que los programas normales no buscan. No había datos tuyos.",
            ["WhyGuardedFileFormat"] = "Abrió un archivo tuyo: {0}. Solo debería abrirlo la aplicación a la que pertenece.",
            ["WantedNote"] = "Contraseñas apuntadas en un archivo de texto. Es de lo primero que mira un ladrón.",
            ["WantedPasswords"] = "Contraseñas guardadas. Con ellas se entra en tus cuentas.",
            ["WantedKey"] = "La clave que protege las contraseñas y las cookies guardadas. Sin ella, un ladrón no puede leerlas.",
            ["WantedCookies"] = "Cookies del navegador. Con ellas se entra en tus cuentas sin la contraseña, aunque tengas verificación en dos pasos.",
            ["WantedCards"] = "Tarjetas y datos que el navegador rellena solo. Con ellos se puede comprar a tu nombre.",
            ["WantedWallet"] = "Una cartera de criptomonedas. Con ese archivo se pueden llevar el dinero, y no se recupera.",
            ["WantedSession"] = "Una sesión iniciada. Con ella se entra en tu cuenta sin la contraseña.",
            ["WantedAccounts"] = "Los datos de tus cuentas de juegos. Con ellos intentan entrar en ellas.",
            ["WantedServers"] = "Contraseñas de servidores. Con ellas se entra en tus páginas web y tus archivos.",
            ["InsideReading"] = "Leyendo el archivo…",
            ["InsideNothing"] = "Nada más que FABX reconozca.",
            ["InsideHidden"] = "Va comprimido u oculto: no se puede ver todo lo que hace.",
            ["InsidePaddedFormat"] = "Lleva {0} MB de relleno, un truco para que los antivirus no lo miren.",
            ["InsideFromFormat"] = "Se descargó de {0}.",
            ["InsideMissing"] = "El archivo ya no está: no puedo mirarlo.",
            ["InsideNotReadable"] = "No puedo leer el archivo.",
            ["InsideChanged"] = "El archivo ya no es el que se ejecutó: no puedo saber qué hacía.",
            ["InsideUnknownScript"] = "Es un intérprete: el peligro está en el script que ejecuta, y no lo he encontrado.",
            ["InsideMoreOne"] = "Y 1 cosa más, en los detalles.",
            ["InsideMoreFormat"] = "Y {0} cosas más, en los detalles.",
            ["InsideNoteText"] = "Lo sé por lo que lleva escrito dentro; no lo he ejecutado ni enviado a ningún sitio.",
            ["BrowserDebugFormat"] = "{0} abrió {1} a escondidas, de la forma que usan los ladrones para pedirle tus cookies.",
            ["QuarantinedChildFormat"] = "{0} (sin internet) intentó usar {1}.",
            ["MoreAlertsOne"] = "y 1 aviso más",
            ["MoreAlertsFormat"] = "y {0} avisos más",
            ["ReasonLabel"] = "Motivo",
            ["MembersLabel"] = "Programas congelados",
            ["TabHistory"] = "Historial",
            ["TabApprovals"] = "Aprobaciones",
            ["ColDate"] = "Fecha",
            ["ColWhat"] = "Qué pasó",
            ["ColProgram"] = "Programa",
            ["ColResource"] = "Recurso",
            ["ColResult"] = "Resultado",
            ["ResultFrozen"] = "Congelado",
            ["ResultNotFrozen"] = "Sin congelar",
            ["ResultClosed"] = "Cerrado",
            ["ResultOnlyWarned"] = "Solo aviso",
            ["HistoryEmpty"] = "Aquí saldrá lo que haga FABX.",
            ["ApprovalsIntro"] = "Programas que has dejado seguir. Si quitas uno, FABX volverá a avisarte cuando haga lo mismo.",
            ["ApprovalsEmpty"] = "No hay ninguno.",
            ["PageBlockedFormat"] = "Sin internet ({0})",
            ["BlockedTitle"] = "Sin internet",
            ["BlockedIntro"] = "Otro programa intentó despertar a estos mientras estaban congelados, como haría un ladrón. FABX los cerró, pero no pudo mover su archivo. Siguen sin internet hasta que borres el archivo o se lo devuelvas.",
            ["BlockedEmpty"] = "Ninguno.",
            ["ColPath"] = "Ruta",
            ["ColSince"] = "Desde",
            ["ReturnNetwork"] = "Devolver internet",
            ["ColKind"] = "Permiso",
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
            ["LabelTime"] = "Hora",
            ["LabelHash"] = "SHA-256",
            ["ConfirmReleaseTitle"] = "¿Dejar seguir este programa?",
            ["ConfirmAdminTitle"] = "¿Confiar en este programa con permisos de administrador?",
            ["YesRelease"] = "Sí, dejarlo seguir",
            ["YesTrust"] = "Sí, confío",
            ["ConfirmNetworkTitle"] = "¿Devolver internet a este programa?",
            ["YesReturnNetwork"] = "Sí, devolver internet",
            ["ConsequenceNetwork"] = "Podrá conectarse otra vez si se abre. Alguien intentó despertarlo mientras estaba congelado, que es lo que haría un ladrón: hazlo solo si estás seguro de que es tuyo.",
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
            ["MenuHistory"] = "Historial",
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
            ["InvalidSignature"] = "Firma no válida",
            ["ValidSignatureNoName"] = "Firma válida (sin nombre)",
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
            ["DashProtectedHeadline"] = "Protegido",
            ["DashProtectedDetail"] = "Ningún programa congelado.",
            ["DashFrozenOne"] = "1 programa congelado",
            ["DashFrozenFormat"] = "{0} programas congelados",
            ["DashOfflineHeadline"] = "FABX no está en marcha",
            ["DashOfflineDetail"] = "Sin su servicio, FABX no protege este PC. Reinicia el PC; si sigue igual, vuelve a instalar FABX.",
            ["DashReview"] = "Revisar",
            ["DashWaits"] = "Seguirá congelado hasta que decidas.",
            ["DashWaitMany"] = "Seguirán congelados hasta que decidas.",
            ["WatchTitle"] = "Qué vigila",
            ["WatchFiles"] = "Contraseñas y sesiones",
            ["WatchFilesDetail"] = "De tus navegadores, programas y carteras",
            ["WatchFilesOne"] = "1 archivo",
            ["WatchFilesFormat"] = "{0} archivos",
            ["WatchDecoys"] = "Archivos trampa",
            ["WatchDecoysDetail"] = "Cebos donde buscan los ladrones",
            ["WatchDecoysOne"] = "1 colocado",
            ["WatchDecoysFormat"] = "{0} colocados",
            ["WatchBrowsers"] = "Navegadores",
            ["WatchBrowsersDetail"] = "Que nadie los maneje a escondidas",
            ["WatchBrowsersValue"] = "Vigilados",
            ["NoData"] = "Sin datos",
            ["RecentTitle"] = "Últimos avisos",
            ["RecentEmpty"] = "Ningún aviso todavía.",
            ["RecentAll"] = "Ver todo",
            ["PageStatus"] = "Estado",
            ["PageSettings"] = "Ajustes",
            ["MenuName"] = "Menú",
            ["VersionFormat"] = "Versión {0}",
            ["UpdateAvailableFormat"] = "Hay una versión nueva: FABX {0}",
            ["UpdateNow"] = "Actualizar",
            ["UpdateDownloadingFormat"] = "Descargando FABX {0}… {1} %",
            ["UpdateInstallingFormat"] = "Instalando FABX {0}. Acepta el aviso de Windows: FABX se cierra y se vuelve a abrir solo.",
            ["UpdateFailedDownload"] = "No se pudo descargar la versión nueva. Comprueba tu conexión.",
            ["UpdateFailedMismatch"] = "Lo descargado no coincide con lo publicado: no lo he instalado.",
            ["UpdateFailedUnsigned"] = "La versión nueva no lleva la firma de FABX: no la he instalado.",
            ["UpdateFailedInstallFormat"] = "La versión nueva no se instaló (código {0}). Sigues con la que tenías.",
            ["UpdateRetry"] = "Reintentar",
            ["UpdateNoticeFormat"] = "Tienes la {0}. Pulsa Actualizar: FABX la descarga y la instala.",
            ["MenuUpdateFormat"] = "Actualizar a FABX {0}",
            ["SettingsUpdates"] = "Versiones nuevas",
            ["SettingsNotices"] = "Avisar cuando haya una versión nueva",
            ["SettingsNoticesDetail"] = "FABX pregunta a GitHub una vez al día cuál es la última. No envía ningún dato tuyo. El cambio vale para todos los usuarios de este PC.",
            ["SettingsAbout"] = "Acerca de FABX",
            ["AboutVersion"] = "Versión",
            ["AboutName"] = "Nombre completo",
            ["AboutCode"] = "Código",
            ["AboutLicense"] = "Licencia",
        };

        private static readonly Dictionary<string, string> EnMap = new()
        {
            ["AlertTitle"] = "I froze a suspicious program",
            ["AlertTitleFormat"] = "I froze {0}",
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
            ["NotSigned"] = "Not signed",
            ["StoryWhy"] = "Why I froze it",
            ["StoryWanted"] = "What it was after",
            ["StoryInside"] = "What else it can do",
            ["WhyDecoyFormat"] = "It opened a decoy: {0}. It is a trap file of FABX that ordinary programs do not look for. There was no data of yours in it.",
            ["WhyGuardedFileFormat"] = "It opened a file of yours: {0}. Only the application it belongs to should open it.",
            ["WantedNote"] = "Passwords written down in a text file. It is one of the first things a thief looks at.",
            ["WantedPasswords"] = "Saved passwords. With them, others get into your accounts.",
            ["WantedKey"] = "The key that protects saved passwords and cookies. Without it, a thief cannot read them.",
            ["WantedCookies"] = "Browser cookies. With them, others get into your accounts without the password, even with two-step verification.",
            ["WantedCards"] = "Cards and data the browser fills in by itself. With them, others can buy in your name.",
            ["WantedWallet"] = "A crypto wallet. With that file they can take the money, and it cannot be recovered.",
            ["WantedSession"] = "A session you are signed in to. With it, others get into your account without the password.",
            ["WantedAccounts"] = "The data of your game accounts. With it they try to get into them.",
            ["WantedServers"] = "Server passwords. With them, others get into your websites and files.",
            ["InsideReading"] = "Reading the file…",
            ["InsideNothing"] = "Nothing else that FABX recognizes.",
            ["InsideHidden"] = "It is packed or hidden: not everything it does can be seen.",
            ["InsidePaddedFormat"] = "It carries {0} MB of filling, a trick to keep antivirus programs from looking at it.",
            ["InsideFromFormat"] = "It was downloaded from {0}.",
            ["InsideMissing"] = "The file is gone: I cannot look at it.",
            ["InsideNotReadable"] = "I cannot read the file.",
            ["InsideChanged"] = "The file is no longer the one that ran: I cannot tell what it did.",
            ["InsideUnknownScript"] = "It is an interpreter: the danger is in the script it runs, and I have not found it.",
            ["InsideMoreOne"] = "And 1 more thing, in the details.",
            ["InsideMoreFormat"] = "And {0} more things, in the details.",
            ["InsideNoteText"] = "I know it from what is written inside it; I have not run it or sent it anywhere.",
            ["BrowserDebugFormat"] = "{0} opened {1} in secret, the way thieves do to ask it for your cookies.",
            ["QuarantinedChildFormat"] = "{0} (without internet) tried to use {1}.",
            ["MoreAlertsOne"] = "and 1 more alert",
            ["MoreAlertsFormat"] = "and {0} more alerts",
            ["ReasonLabel"] = "Reason",
            ["MembersLabel"] = "Frozen programs",
            ["TabHistory"] = "History",
            ["TabApprovals"] = "Approvals",
            ["ColDate"] = "Date",
            ["ColWhat"] = "What happened",
            ["ColProgram"] = "Program",
            ["ColResource"] = "Resource",
            ["ColResult"] = "Result",
            ["ResultFrozen"] = "Frozen",
            ["ResultNotFrozen"] = "Not frozen",
            ["ResultClosed"] = "Closed",
            ["ResultOnlyWarned"] = "Alert only",
            ["HistoryEmpty"] = "What FABX does will show here.",
            ["ApprovalsIntro"] = "Programs you have let run. If you remove one, FABX will warn you when it does the same again.",
            ["ApprovalsEmpty"] = "There are none.",
            ["PageBlockedFormat"] = "No internet ({0})",
            ["BlockedTitle"] = "No internet",
            ["BlockedIntro"] = "Another program tried to wake these while they were frozen, as a thief would. FABX closed them but could not move their file. They stay without internet until you delete the file or give it back.",
            ["BlockedEmpty"] = "None.",
            ["ColPath"] = "Path",
            ["ColSince"] = "Since",
            ["ReturnNetwork"] = "Give internet back",
            ["ColKind"] = "Permission",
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
            ["LabelTime"] = "Time",
            ["LabelHash"] = "SHA-256",
            ["ConfirmReleaseTitle"] = "Let this program run?",
            ["ConfirmAdminTitle"] = "Trust this program with administrator rights?",
            ["YesRelease"] = "Yes, let it run",
            ["YesTrust"] = "Yes, I trust it",
            ["ConfirmNetworkTitle"] = "Give this program its internet back?",
            ["YesReturnNetwork"] = "Yes, give it back",
            ["ConsequenceNetwork"] = "It will be able to connect again if it is opened. Somebody tried to wake it while it was frozen, which is what a thief would do: do it only if you are sure that it is yours.",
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
            ["MenuHistory"] = "History",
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
            ["InvalidSignature"] = "Invalid signature",
            ["ValidSignatureNoName"] = "Valid signature (no name)",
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
            ["DashProtectedHeadline"] = "Protected",
            ["DashProtectedDetail"] = "No programs frozen.",
            ["DashFrozenOne"] = "1 program frozen",
            ["DashFrozenFormat"] = "{0} programs frozen",
            ["DashOfflineHeadline"] = "FABX is not running",
            ["DashOfflineDetail"] = "Without its service, FABX does not protect this PC. Restart the PC; if it stays like this, install FABX again.",
            ["DashReview"] = "Review",
            ["DashWaits"] = "It stays frozen until you decide.",
            ["DashWaitMany"] = "They stay frozen until you decide.",
            ["WatchTitle"] = "What it watches",
            ["WatchFiles"] = "Passwords and sessions",
            ["WatchFilesDetail"] = "From your browsers, programs and wallets",
            ["WatchFilesOne"] = "1 file",
            ["WatchFilesFormat"] = "{0} files",
            ["WatchDecoys"] = "Trap files",
            ["WatchDecoysDetail"] = "Decoys where stealers look",
            ["WatchDecoysOne"] = "1 placed",
            ["WatchDecoysFormat"] = "{0} placed",
            ["WatchBrowsers"] = "Browsers",
            ["WatchBrowsersDetail"] = "That nobody drives them in secret",
            ["WatchBrowsersValue"] = "Watched",
            ["NoData"] = "No data",
            ["RecentTitle"] = "Latest alerts",
            ["RecentEmpty"] = "No alerts yet.",
            ["RecentAll"] = "See all",
            ["PageStatus"] = "Status",
            ["PageSettings"] = "Settings",
            ["MenuName"] = "Menu",
            ["VersionFormat"] = "Version {0}",
            ["UpdateAvailableFormat"] = "There is a new version: FABX {0}",
            ["UpdateNow"] = "Update",
            ["UpdateDownloadingFormat"] = "Downloading FABX {0}… {1}%",
            ["UpdateInstallingFormat"] = "Installing FABX {0}. Accept the Windows prompt: FABX closes and opens again by itself.",
            ["UpdateFailedDownload"] = "The new version could not be downloaded. Check your connection.",
            ["UpdateFailedMismatch"] = "The download does not match what was published: I did not install it.",
            ["UpdateFailedUnsigned"] = "The new version does not carry FABX's signature: I did not install it.",
            ["UpdateFailedInstallFormat"] = "The new version was not installed (code {0}). You still have the one you had.",
            ["UpdateRetry"] = "Try again",
            ["UpdateNoticeFormat"] = "You have {0}. Press Update: FABX downloads and installs it.",
            ["MenuUpdateFormat"] = "Update to FABX {0}",
            ["SettingsUpdates"] = "New versions",
            ["SettingsNotices"] = "Tell me when there is a new version",
            ["SettingsNoticesDetail"] = "FABX asks GitHub once a day which is the latest. It sends nothing about you. The change applies to every user of this PC.",
            ["SettingsAbout"] = "About FABX",
            ["AboutVersion"] = "Version",
            ["AboutName"] = "Full name",
            ["AboutCode"] = "Source code",
            ["AboutLicense"] = "License",
        };

        // After the maps: static initializers run in textual order.
        private static readonly Texts Spanish = new(EsMap, new CultureInfo("es"));
        private static readonly Texts English = new(EnMap, CultureInfo.InvariantCulture);
    }
}
