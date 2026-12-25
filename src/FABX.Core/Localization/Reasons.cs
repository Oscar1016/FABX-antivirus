using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Fabx.Core.Localization
{
    /// <summary>
    /// Every message the engine, the service, the uninstall commands and the fake stealer say, in Spanish and English.
    /// The codes are saved in the history and sent on the pipe: never reuse or rename one; a message that takes other
    /// arguments needs a new code.
    /// </summary>
    public static class Reasons
    {
        // Before the templates: static initializers run in textual order.
        private static readonly Dictionary<string, Template> ByCode = new(StringComparer.Ordinal);

        public static IReadOnlyCollection<Template> Catalog => ByCode.Values;

        private static Template T(string code, string es, string en)
        {
            var template = new Template(code, es, en);
            ByCode.Add(code, template);
            return template;
        }

        private const int MaxDepth = 32;

        public static bool IsSpanish(CultureInfo culture) => culture.TwoLetterISOLanguageName == "es";

        /// <summary>
        /// The text of a code and its arguments in one language. False, never an exception, for what this version does not
        /// know: no code, an unknown one, another number of arguments, or a broken argument.
        /// </summary>
        public static bool TryRender(string? code, IReadOnlyList<string?>? args, bool spanish, out string text) => TryRender(code, args, spanish, 0, out text);

        private static bool TryRender(string? code, IReadOnlyList<string?>? args, bool spanish, int depth, out string text)
        {
            text = "";
            if (code is null || depth > MaxDepth || !ByCode.TryGetValue(code, out var template) || (args?.Count ?? 0) != template.Count) return false;
            var values = new object[template.Count];
            for (var i = 0; i < values.Length; i++)
            {
                var arg = args![i] ?? "";
                if (arg.Length > 0 && arg[0] == ReasonText.Nested)
                {
                    if (!ReasonText.TryParse(arg, out var innerCode, out var innerArgs) || !TryRender(innerCode, innerArgs, spanish, depth + 1, out var inner)) return false;
                    values[i] = inner;
                }
                else values[i] = spanish ? arg : Labels.InEnglish(arg);
            }
            var pattern = spanish ? template.Es : template.En;
            text = values.Length == 0 ? pattern : string.Format(CultureInfo.InvariantCulture, pattern, values);
            return true;
        }

        /// <summary>The message without arguments whose Spanish text this is (what the pipe's errors travel as); null for any other text.</summary>
        public static ReasonText? FromSpanish(string? text) =>
            ByCode.Values.FirstOrDefault(t => t.Count == 0 && t.Es == text) is { } found ? found.With() : null;

        /// <summary>The messages one after another, separated by "; "; nulls are left out.</summary>
        public static ReasonText Join(ReasonText first, params ReasonText?[] rest) =>
            rest.Where(r => r is not null).Aggregate(first, (all, next) => Then.With(all, next));

        private const string ExceptionKey = "fabx.reason";

        /// <summary>An exception that says a catalog message: <see cref="ArgOf"/> gives it back to whoever reports it.</summary>
        public static TException Attach<TException>(TException exception, ReasonText reason) where TException : Exception
        {
            exception.Data[ExceptionKey] = reason.ToArg();
            return exception;
        }

        /// <summary>What an exception says, as an argument of a message: its catalog message if it has one, else its own text.</summary>
        public static string ArgOf(Exception e) => e.Data[ExceptionKey] as string ?? e.Message;

        public static readonly Template Then = T("then", "{0}; {1}", "{0}; {1}");

        // ---- what a program did (DecisionEngine) ----
        public const string OwnProcessEs = "FABX";
        public static readonly Template OwnProcess = T("own.process", OwnProcessEs, "FABX");
        public static readonly Template SystemProcessOpened = T("system.opened",
            "un proceso del sistema o sin ruta legible (PID {0}) abrió: {1}; no se puede congelar", "a system process, or one without a readable path (PID {0}), opened: {1}; it cannot be frozen");
        public static readonly Template WindowsProcess = T("windows.process", "proceso de Windows", "Windows process");
        public static readonly Template WindowsOpened = T("windows.opened", "un proceso de Windows que nunca se congela abrió: {0}", "a Windows process that is never frozen opened: {0}");
        public static readonly Template TrustedProgram = T("trusted.program", "programa de confianza", "trusted program");
        public static readonly Template TrustedOpened = T("trusted.opened", "un programa de confianza abrió: {0}", "a trusted program opened: {0}");
        public static readonly Template ADecoy = T("what.decoy", "un cebo ({0})", "a decoy ({0})");
        public static readonly Template DecoyOwnerUses = T("decoy.owner", "la aplicación real usa este cebo: se retira", "the real application uses this decoy: it is removed");
        public static readonly Template DecoyApproved = T("decoy.approved", "abrió un cebo (aprobado): {0}", "opened a decoy (approved): {0}");
        public static readonly Template DecoyOpened = T("decoy.opened", "abrió un cebo: {0}", "opened a decoy: {0}");
        public static readonly Template SignedDecoy = T("signed.decoy", "un programa firmado ({0}) abrió un cebo: {1}; no se congela", "a signed program ({0}) opened a decoy: {1}; it is not frozen");
        public static readonly Template GuardedOwner = T("guarded.owner", "programa dueño del archivo", "the program that owns the file");
        public static readonly Template GuardedApproved = T("guarded.approved", "leyó un archivo protegido (aprobado): {0}", "read a protected file (approved): {0}");
        public static readonly Template GuardedRead = T("guarded.read", "leyó un archivo protegido: {0}", "read a protected file: {0}");
        public static readonly Template SignedGuarded = T("signed.guarded", "un programa firmado ({0}) leyó {1}; no se congela", "a signed program ({0}) read {1}; it is not frozen");
        public static readonly Template UnknownEvent = T("event.unknown", "evento desconocido", "unknown event");
        public static readonly Template NoImagePath = T("start.no-path", "proceso sin ruta legible", "process without a readable path");
        public static readonly Template OwnProgram = T("start.own", "programa de FABX", "a FABX program");
        public static readonly Template BrowserDebug = T("browser.debug",
            "navegador lanzado con depuración remota u oculto (técnica para robar cookies)", "browser started with remote debugging or hidden (a cookie-stealing technique)");
        public static readonly Template Approved = T("approved", "{0} (aprobado)", "{0} (approved)");
        public static readonly Template LaunchedBySigned = T("browser.signed-parent", "{0} (lo lanzó un programa firmado: no se congela)", "{0} (a signed program started it: it is not frozen)");
        public static readonly Template SignedStart = T("start.signed", "programa firmado", "signed program");
        public static readonly Template UnsignedAsAdmin = T("start.unsigned-admin",
            "programa sin firma como administrador (lo permitiste en el aviso de Windows)", "unsigned program as administrator (you allowed it in the Windows prompt)");
        public static readonly Template UnsignedStart = T("start.unsigned", "programa sin firma", "unsigned program");

        // ---- freezing ----
        public static readonly Template ChildOfFrozen = T("child.of-frozen", "hijo de un proceso congelado", "child of a frozen process");
        public static readonly Template ChildOfProcess = T("child.of-process", "hijo del proceso {0}: {1}", "child of process {0}: {1}");
        public static readonly Template LaunchedProcess = T("launched.process", "lanzó el proceso {0}: {1}", "started process {0}: {1}");
        public static readonly Template NotFrozen = T("freeze.failed", "{0} (no se pudo congelar)", "{0} (it could not be frozen)");
        public static readonly Template AlreadyExited = T("freeze.exited", "{0} (el proceso ya había terminado; no se pudo congelar)", "{0} (the process had already ended; it could not be frozen)");
        public static readonly Template GoneDecoy = T("gone.decoy", "un proceso ya terminado (PID {0}) abrió un cebo: {1}", "a process that already ended (PID {0}) opened a decoy: {1}");
        public static readonly Template GoneGuarded = T("gone.guarded", "un proceso ya terminado (PID {0}) abrió: {1}", "a process that already ended (PID {0}) opened: {1}");

        // ---- a caught thief's internet ----
        public static readonly Template ConnectionsCut = T("network.connections-cut", "cortadas {0} conexiones de {1}", "cut {0} connections of {1}");
        public static readonly Template NetworkCut = T("network.cut", "{0}: sin internet mientras siga congelado", "{0}: no internet while it stays frozen");
        public static readonly Template NetworkCutNotEnforced = T("network.not-enforced",
            "{0}: sin internet mientras siga congelado, pero el firewall de Windows está apagado o lo controla otro programa: la regla no se aplica",
            "{0}: no internet while it stays frozen, but Windows Firewall is off or another program controls it: the rule does not apply");
        public static readonly Template NetworkCutFailed = T("network.failed", "no se pudo dejar sin internet a {0}", "could not cut off the internet of {0}");
        public static readonly Template NetworkRuleLeft = T("network.rule-left",
            "{0}: no se pudo quitar su regla del firewall; se reintentará en la próxima comprobación", "{0}: its firewall rule could not be removed; the next check will try again");
        public static readonly Template NetworkReturned = T("network.returned", "el usuario devolvió internet a {0}", "the user gave {0} its internet back");
        public static readonly Template NetworkBack = T("network.back", "{0}: vuelve a tener internet", "{0}: it has internet again");

        // ---- decisions on a frozen group ----
        public static readonly Template ProcessNumber = T("process.number", "proceso {0}", "process {0}");
        public static readonly Template MineDecoyRetired = T("release.decoy-retired", "el usuario dice que es suyo ({0}): cebo retirado", "the user says it is theirs ({0}): decoy removed");
        public static readonly Template NoLauncherToApprove = T("release.no-launcher",
            "no había programa que lanzó el navegador: no se aprobó nada", "there was no program that started the browser: nothing was approved");
        public static readonly Template ApprovalNotRemembered = T("release.not-remembered",
            "no se pudo recordar la aprobación de {0} (sin firma válida ni huella)", "the approval of {0} could not be remembered (no valid signature or hash)");
        public static readonly Template Released = T("release.done", "el usuario dice que es suyo: {0} reanudado ({1} de {2} procesos)", "the user says it is theirs: {0} resumed ({1} of {2} processes)");
        public static readonly Template ReleaseLeftFrozen = T("release.left-frozen", "{0} no se pudieron reanudar y siguen congelados", "{0} could not be resumed and stay frozen");
        public static readonly Template Closed = T("close.done", "el usuario cerró {0} y su grupo ({1} de {2} procesos): {3}", "the user closed {0} and its group ({1} of {2} processes): {3}");
        public static readonly Template CloseLeftFrozen = T("close.left-frozen", "{0} no se pudieron cerrar y siguen congelados", "{0} could not be closed and stay frozen");
        public static readonly Template ParentEnded = T("close.parent-ended", "{0} ya había terminado", "{0} had already ended");
        public static readonly Template ParentClosed = T("close.parent-closed", "{0} cerrado", "{0} closed");
        public static readonly Template ParentNotClosed = T("close.parent-not-closed", "no se pudo cerrar {0}", "could not close {0}");

        public static readonly Template NotMoved = T("file.not-moved", "el archivo no se movió: {0}", "the file was not moved: {0}");
        public static readonly Template FileMoved = T("file.moved", "movido a la cuarentena", "moved to quarantine");
        public static readonly Template FileMovedAfterExit = T("file.moved-after-exit", "movido a la cuarentena (el programa ya había terminado)", "moved to quarantine (the program had already ended)");
        public static readonly Template MoveNotClosed = T("file.not-closed", "no se pudo cerrar el programa", "the program could not be closed");
        public static readonly Template MoveNotUserFolder = T("file.not-user-folder", "no está en una carpeta del usuario", "it is not in a user folder");
        public static readonly Template MoveChanged = T("file.changed", "ya no es el que se vio (cambió)", "it is no longer the one that was seen (it changed)");
        public static readonly Template MoveNotRegular = T("file.not-regular", "no es un archivo normal (enlace o carpeta)", "it is not a regular file (a link or a folder)");
        public static readonly Template MoveProtected = T("file.protected", "protegido por los administradores", "protected by the administrators");
        public static readonly Template MoveMissing = T("file.missing", "ya no existe", "it no longer exists");
        public static readonly Template MoveFailed = T("file.failed", "no se pudo (sin acceso, en uso o cuarentena no disponible)", "it could not be done (no access, in use or quarantine not available)");
        public static readonly Template EmptyGroup = T("choose.empty", "el grupo está vacío", "the group is empty");
        public static readonly Template NoFileForKind = T("choose.kind", "FABX no mueve archivos de este tipo de aviso", "FABX does not move files for this kind of alert");
        public static readonly Template NoLauncherFound = T("choose.no-launcher", "no se encontró el programa que lanzó el navegador", "the program that started the browser was not found");
        public static readonly Template NoCulpritFound = T("choose.no-culprit", "no se encontró el programa que causó el aviso", "the program that caused the alert was not found");
        public static readonly Template NoProgramPath = T("choose.no-path", "se desconoce la ruta del programa", "the program's path is unknown");
        public static readonly Template ProgramNotUserFolder = T("choose.not-user-folder", "el programa no está en una carpeta del usuario", "the program is not in a user folder");
        public static readonly Template FileProtected = T("choose.protected", "el archivo está protegido por los administradores", "the file is protected by the administrators");
        public static readonly Template SignedInterpreter = T("choose.interpreter",
            "es un intérprete de scripts firmado: el peligro es el script, no el intérprete", "it is a signed script interpreter: the danger is the script, not the interpreter");
        public static readonly Template NoHash = T("choose.no-hash", "no se conoce la huella (SHA-256) del programa", "the program's hash (SHA-256) is unknown");

        // ---- somebody woke a frozen thief ----
        public static readonly Template ThiefWoken = T("thief.woken", "Otro programa intentó descongelar a {0}: lo he cerrado", "Another program tried to unfreeze {0}: I closed it");
        public static readonly Template ThiefWokenQuarantined = T("thief.woken-quarantined",
            "Otro programa intentó descongelar a {0}: lo he cerrado y he puesto su archivo en cuarentena", "Another program tried to unfreeze {0}: I closed it and quarantined its file");
        public static readonly Template WokenGroupClosed = T("thief.woken-group",
            "{0} fue descongelado por otro programa: grupo de {1} cerrado ({2} de {3} procesos): {4}", "{0} was unfrozen by another program: group of {1} closed ({2} of {3} processes): {4}");
        public static readonly Template WokenRuleKept = T("thief.woken-rule-kept", "su programa sigue sin internet hasta que se borre su archivo", "its program stays without internet until its file is deleted");
        public static readonly Template WokenLeft = T("thief.woken-left", "{0} no se pudieron cerrar", "{0} could not be closed");

        // ---- decoys ----
        public static readonly Template DecoyCreated = T("decoy.created", "cebo creado: {0}", "decoy created: {0}");
        public static readonly Template DecoysRenewed = T("decoys.renewed", "cebos renovados: {0}", "decoys renewed: {0}");
        public static readonly Template DecoyOnRealFile = T("decoy.real-file",
            "hay un archivo real donde iría un cebo; no se vigila como cebo: {0}", "there is a real file where a decoy would go; it is not watched as a decoy: {0}");
        public static readonly Template DecoyRetiredRealApp = T("decoy.retired", "apareció la aplicación real de {0}: cebo retirado", "the real application of {0} appeared: decoy removed");
        public static readonly Template PlantSummary = T("decoys.planted", "cebos: {0} creados, {1} omitidos", "decoys: {0} created, {1} skipped");
        public static readonly Template PlantSummarySkipped = T("decoys.planted-skipped", "cebos: {0} creados, {1} omitidos ({2})", "decoys: {0} created, {1} skipped ({2})");
        public static readonly Template Counted = T("counted", "{0}: {1}", "{0}: {1}");
        public static readonly Template SkipPattern = T("skip.pattern", "patrón no válido para un cebo", "the pattern is not valid for a decoy");
        public static readonly Template SkipNotFabxFile = T("skip.not-fabx-file", "ya hay un archivo que no es de FABX", "there is already a file that is not FABX's");
        public static readonly Template SkipRealApp = T("skip.real-app", "la aplicación real está instalada", "the real application is installed");
        public static readonly Template SkipRootExists = T("skip.root-exists", "la carpeta ya existe (aplicación real)", "the folder already exists (real application)");
        public static readonly Template SkipForeignFiles = T("skip.foreign-files", "hay archivos que no son de FABX", "there are files that are not FABX's");
        public static readonly Template SkipNoFolder = T("skip.no-folder", "no existe la carpeta", "the folder does not exist");
        public static readonly Template SkipLink = T("skip.link", "hay un enlace en la ruta; no se crea nada", "there is a link in the path; nothing is created");
        public static readonly Template SkipPathChanged = T("skip.path-changed", "la ruta cambió mientras se creaba", "the path changed while it was being created");
        public static readonly Template SkipNoPermission = T("skip.no-permission", "sin permiso para escribir en la carpeta", "no permission to write in the folder");
        public static readonly Template SkipCannotCreate = T("skip.cannot-create", "no se pudo crear ({0})", "it could not be created ({0})");
        public static readonly Template SkipCannotOpen = T("skip.cannot-open", "no se pudo abrir la carpeta ({0})", "the folder could not be opened ({0})");

        // ---- the service itself ----
        public static readonly Template SelfCheckError = T("selfcheck.error", "error en la autocomprobación: {0}: {1}", "self-check error: {0}: {1}");
        public static readonly Template SelfCheckRuleStays = T("selfcheck.rule-stays",
            "autocomprobación: la regla de {0} se queda; ya no corresponde a un programa aprobado", "self-check: the rule of {0} stays; it no longer belongs to an approved program");
        public static readonly Template SelfCheckRuleRemoved = T("selfcheck.rule-removed", "autocomprobación: quitada la regla pendiente de {0}", "self-check: removed the pending rule of {0}");
        public static readonly Template ProcessWatcher = T("watcher.process", "el vigilante de procesos (capa 3)", "the process watcher (layer 3)");
        public static readonly Template FileWatcher = T("watcher.file", "el vigilante de archivos (capas 1 y 2)", "the file watcher (layers 1 and 2)");
        public static readonly Template WatcherRestarted = T("watcher.restarted", "reiniciado {0}", "restarted {0}");
        public static readonly Template WatcherNotStarted = T("watcher.not-started", "no arrancó {0}: {1}", "{0} did not start: {1}");
        public static readonly Template WatcherError = T("watcher.error", "error en un vigilante: {0}: {1}", "error in a watcher: {0}: {1}");
        public static readonly Template FileEventsLost = T("watcher.events-lost",
            "Windows no entregó a FABX {0} avisos de archivos abiertos, seguramente porque el PC iba muy cargado: puede que se le escapara algún acceso",
            "Windows did not hand FABX {0} notices of opened files, probably because the PC was very busy: it may have missed one");
        public static readonly Template EtwStopped = T("watcher.session-stopped", "La sesión ETW {0} se detuvo.", "The ETW session {0} stopped.");
        public static readonly Template ConfigProblem = T("config.problem",
            "Problema con la configuración; se usa la mínima segura (sin cebos): {0}", "Problem with the configuration; the safe minimum is used (no decoys): {0}");
        public static readonly Template ConfigMissing = T("config.missing", "No existe el archivo de configuración: {0}", "The configuration file does not exist: {0}");
        public static readonly Template ConfigInvalid = T("config.invalid", "Configuración no válida ({0}: {1}): {2}", "Invalid configuration ({0}: {1}): {2}");
        public static readonly Template ConfigCutShort = T("config.cut", "Configuración no válida (el archivo está cortado): {0}", "Invalid configuration (the file is cut short): {0}");
        public static readonly Template ConfigEmpty = T("config.empty", "Configuración vacía: {0}", "Empty configuration: {0}");
        public static readonly Template StateUnreadable = T("state.unreadable",
            "No se pudo leer el estado ({0}); se trabaja con uno nuevo sin guardarlo encima.", "The state could not be read ({0}); a new one is used and is not saved over it.");
        public static readonly Template StateWasEmpty = T("state.was-empty", "El estado estaba vacío; se empieza con uno nuevo.", "The state was empty; a new one is started.");
        public static readonly Template StateWasDamaged = T("state.was-damaged",
            "El estado estaba dañado ({0}); se guardó una copia y se empieza con uno nuevo.", "The state was damaged ({0}); a copy was kept and a new one is started.");
        public static readonly Template StateNotOverwritten = T("state.not-overwritten",
            "El estado guardado no se pudo leer al arrancar; no se sobrescribe.", "The saved state could not be read at start; it is not overwritten.");
        public static readonly Template StateNotSaved = T("state.not-saved", "no se pudo guardar el estado: {0}", "the state could not be saved: {0}");
        public static readonly Template StateReadFailed = T("state.read-failed", "No se pudo leer el estado ({0})", "The state could not be read ({0})");
        public static readonly Template StateEmpty = T("state.empty", "El estado está vacío", "The state is empty");
        public static readonly Template FileCutShort = T("file.cut", "el archivo está cortado", "the file is cut short");
        public static readonly Template StateDamaged = T("state.damaged", "El estado está dañado ({0})", "The state is damaged ({0})");
        public static readonly Template ApprovalRemoved = T("approval.removed", "el usuario quitó una aprobación ({0}): {1}", "the user removed an approval ({0}): {1}");

        public static readonly Template UpdateNoticesOn = T("updates.on", "el usuario activó los avisos de versiones nuevas", "the user turned on the notices of new versions");
        public static readonly Template UpdateNoticesOff = T("updates.off", "el usuario desactivó los avisos de versiones nuevas", "the user turned off the notices of new versions");

        // ---- the move from 0.2.x ----
        public static readonly Template MigrationInternetBack = T("migration.internet-back",
            "FABX ya no deja sin internet a los programas por precaución: vuelve a tener internet: {0}", "FABX no longer takes programs off the internet as a precaution: it has internet again: {0}");
        public static readonly Template MigrationResumed = T("migration.resumed",
            "ya no se congelan los programas sin firma que se ejecutan como administrador: reanudado {0}", "unsigned programs run as administrator are no longer frozen: resumed {0}");
        public static readonly Template MigrationStrayRules = T("migration.stray-rules",
            "quitadas {0} reglas del firewall de FABX que ya no corresponden a ningún aviso", "removed {0} FABX firewall rules that no alert explains any more");

        // ---- firewall ----
        public static readonly Template OrphanRules = T("firewall.orphans", "quitadas {0} reglas del firewall de programas que ya no existen", "removed {0} firewall rules of programs that no longer exist");
        public static readonly Template FirewallOff = T("firewall.off",
            "el firewall de Windows está apagado o lo controla otro programa: los {0} programas en cuarentena tienen internet",
            "Windows Firewall is off or another program controls it: the {0} programs in quarantine have internet");
        public static readonly Template FirewallBack = T("firewall.back", "el firewall de Windows vuelve a aplicar las reglas de FABX", "Windows Firewall applies FABX's rules again");

        // ---- the pipe (its errors travel as the Spanish text; the helper translates them) ----
        public const string NotRecognizedEs = "cliente no reconocido";
        public const string ChangedEs = "ha cambiado";
        public const string ForeignCodeEs = "el ayudante tiene cargado código de fuera de Windows y de FABX";
        public const string TooManyConnectionsEs = "demasiadas conexiones";
        public const string BadMessageEs = "mensaje no válido";
        public const string NeedsConfirmationEs = "necesita confirmación de Windows";
        public const string InternalErrorEs = "error interno";
        public const string AnswerTooBigEs = "respuesta demasiado grande";
        public const string NotFoundEs = "no encontrado";
        public const string FailedEs = "no se pudo";
        public const string BadRequestEs = "petición no válida";
        public const string UnknownOperationEs = "operación desconocida";

        public static readonly Template PipeNotRecognized = T("pipe.not-recognized", NotRecognizedEs, "client not recognized");
        public static readonly Template PipeChanged = T("pipe.changed", ChangedEs, "it has changed");
        public static readonly Template ForeignCode = T("pipe.foreign-code", ForeignCodeEs, "the helper has code loaded from outside Windows and FABX");
        public static readonly Template ForeignCodeFound = T("pipe.foreign-code-found", "{0}: {1}", "{0}: {1}");
        public static readonly Template ModulesUnreadable = T("pipe.modules-unreadable", "(no se pueden leer los módulos del proceso)", "(the modules of the process cannot be read)");
        public static readonly Template PipeTooMany = T("pipe.too-many", TooManyConnectionsEs, "too many connections");
        public static readonly Template PipeBadMessage = T("pipe.bad-message", BadMessageEs, "invalid message");
        public static readonly Template PipeNeedsConfirmation = T("pipe.needs-confirmation", NeedsConfirmationEs, "it needs confirmation from Windows");
        public static readonly Template PipeInternalError = T("pipe.internal", InternalErrorEs, "internal error");
        public static readonly Template PipeAnswerTooBig = T("pipe.answer-too-big", AnswerTooBigEs, "the answer is too big");
        public static readonly Template PipeNotFound = T("pipe.not-found", NotFoundEs, "not found");
        public static readonly Template PipeFailed = T("pipe.failed", FailedEs, "it could not be done");
        public static readonly Template PipeBadRequest = T("pipe.bad-request", BadRequestEs, "invalid request");
        public static readonly Template PipeUnknownOperation = T("pipe.unknown-op", UnknownOperationEs, "unknown operation");

        public static readonly Template PipeCannotServe = T("pipe.cannot-serve", "no se puede atender una conexión del canal de FABX: {0}: {1}", "a connection on FABX's channel cannot be served: {0}: {1}");
        public static readonly Template PipeError = T("pipe.error", "error en el canal de FABX: {0}: {1}", "error on FABX's channel: {0}: {1}");
        public static readonly Template PipeNameTaken = T("pipe.name-taken",
            "otro programa ocupa el canal de FABX (\\\\.\\pipe\\{0}): FABX no puede hablar con la bandeja; se reintenta cada minuto",
            "another program holds FABX's channel (\\\\.\\pipe\\{0}): FABX cannot talk to the tray; it tries again every minute");
        public static readonly Template PipeCannotCreate = T("pipe.cannot-create", "no se puede crear el canal de FABX: {0}: {1}", "FABX's channel cannot be created: {0}: {1}");
        public static readonly Template PipeRequestFailed = T("pipe.request-failed", "error al atender «{0}»: {1}: {2}", "error handling \"{0}\": {1}: {2}");
        public static readonly Template PipeCannotAnswer = T("pipe.cannot-answer", "no se puede escribir la respuesta: {0}", "the answer cannot be written: {0}");
        public static readonly Template OnlyProgramFiles = T("trusted.program-files",
            "la bandeja solo se conecta a un FABX instalado en Program Files", "the tray only connects to a FABX installed in Program Files");

        // What the tray and the helper find when they connect: said on the client, in its own language.
        public static readonly Template ServedByOther = T("client.served-by-other", "el canal de FABX lo sirve otro programa: {0}", "another program serves FABX's channel: {0}");
        public static readonly Template ChannelOfOtherUser = T("client.other-owner", "el canal de FABX es de otro usuario: {0}", "FABX's channel belongs to another user: {0}");
        public static readonly Template UnknownName = T("client.unknown", "desconocido", "unknown");
        public static readonly Template BadAnswer = T("client.bad-answer", "respuesta no válida", "invalid answer");

        // ---- --pending and --uninstall-cleanup (the installer reads the state and "left behind" lines in both languages) ----
        public static readonly Template NeedsValue = T("uninstall.needs-value", "{0} necesita un valor", "{0} needs a value");
        public static readonly Template PendingNeedsAdmin = T("uninstall.pending-admin",
            "No se puede saber qué programas esperan sin ser administrador: ejecuta esta orden como administrador",
            "Which programs are waiting cannot be known without being an administrator: run this command as administrator");
        public static readonly Template PendingUnknown = T("uninstall.pending-unknown", "No se puede saber qué programas esperan: {0}", "Which programs are waiting cannot be known: {0}");
        public static readonly Template PendingFolderUnreadable = T("uninstall.pending-folder",
            "No se puede saber qué programas esperan: la carpeta de estado no se puede leer ({0})", "Which programs are waiting cannot be known: the state folder cannot be read ({0})");
        public static readonly Template OnlyDamagedCopy = T("uninstall.only-damaged-copy",
            "no hay estado válido, solo una copia dañada ({0}): no se sabe qué creó o congeló FABX", "there is no valid state, only a damaged copy ({0}): what FABX created or froze is unknown");
        public static readonly Template AlsoDamagedCopy = T("uninstall.also-damaged-copy", "{0}; además hay una copia dañada ({1})", "{0}; there is also a damaged copy ({1})");
        public static readonly Template ResumeOrClose = T("uninstall.resume-or-close",
            "Elige una sola cosa: --resume (dejar seguir los programas congelados) o --close (cerrarlos)", "Choose only one: --resume (let the frozen programs run) or --close (close them)");
        public static readonly Template OnlyOwnGroups = T("uninstall.own-groups",
            "--firewall-group solo admite {0} o un nombre que empiece por {1} (para pruebas)", "--firewall-group only takes {0} or a name starting with {1} (for tests)");
        public static readonly Template StopServiceFirst = T("uninstall.stop-service",
            "Para el servicio FABX antes de limpiar: sigue vigilando y volvería a congelar programas", "Stop the FABX service before cleaning up: it is still watching and would freeze programs again");
        public static readonly Template ConsoleFabxRunning = T("uninstall.console-running",
            "Hay otro FABX en modo consola en marcha: ciérralo antes de limpiar, para no quitarle sus sesiones de vigilancia",
            "Another FABX is running in console mode: close it before cleaning up, so its watching sessions are not taken away");
        public static readonly Template ConsoleLockTaken = T("uninstall.lock-taken",
            "El candado del modo consola lo tenía otro programa (no hay ningún FABX en marcha): se sigue sin él", "Another program held the console mode lock (no FABX is running): going on without it");
        public static readonly Template CleanupNeedsAdmin = T("uninstall.admin", "Ejecuta la limpieza como administrador", "Run the cleanup as administrator");
        public static readonly Template NotAStateFolder = T("uninstall.not-state-folder", "{0} no es una carpeta de estado de FABX", "{0} is not a FABX state folder");
        public static readonly Template ForeignStateFolder = T("uninstall.foreign-files", "La carpeta {0} contiene archivos que no son de FABX ({1}): no se toca", "The folder {0} holds files that are not FABX's ({1}): it is not touched");
        public static readonly Template UntrustedStateFolder = T("uninstall.untrusted",
            "La carpeta {0} no es de confianza (no es de SYSTEM o Administradores): no se lee ni se borra", "The folder {0} is not trusted (not owned by SYSTEM or Administrators): it is not read or deleted");
        public static readonly Template StateFolderUnreadable = T("uninstall.state-unreadable",
            "El estado de {0} no se puede leer ({1}); la carpeta se conserva tal cual, es el único registro de lo que FABX creó y congeló",
            "The state of {0} cannot be read ({1}); the folder stays as it is, it is the only record of what FABX created and froze");
        public static readonly Template DamagedCopyKept = T("uninstall.damaged-copy-kept",
            "Hay una copia dañada del estado en {0}: puede nombrar cebos que siguen en su sitio; la carpeta se conserva", "There is a damaged copy of the state in {0}: it may name decoys that are still there; the folder is kept");
        public static readonly Template CannotCheckFolder = T("uninstall.cannot-check", "No se puede comprobar la carpeta {0}: {1}", "The folder {0} cannot be checked: {1}");
        public static readonly Template FrozenWaiting = T("uninstall.frozen-waiting",
            "Hay {0} programa(s) congelado(s) esperando. Elige --resume (dejarlos seguir) o --close (cerrarlos); no se ha hecho nada",
            "{0} frozen program(s) are waiting. Choose --resume (let them run) or --close (close them); nothing was done");
        public static readonly Template StateFolderIsLink = T("uninstall.link", "La carpeta de estado {0} es un enlace: solo se quita el enlace, nunca lo que hay detrás", "The state folder {0} is a link: only the link is removed, never what is behind it");
        public static readonly Template CouldNotCloseResumed = T("uninstall.resumed-instead", "No se pudo cerrar {0}: se ha dejado seguir para que no quede congelado", "Could not close {0}: it was let run so that it does not stay frozen");
        public static readonly Template StillRunning = T("uninstall.still-running", "{0}: no se pudo cerrar; sigue en marcha", "{0}: it could not be closed; it is still running");
        public static readonly Template CouldNotResume = T("uninstall.not-resumed", "No se pudo reanudar {0}: sigue congelado", "Could not resume {0}: it stays frozen");
        public static readonly Template CouldNotCloseNorResume = T("uninstall.not-closed", "No se pudo cerrar ni reanudar {0}: sigue congelado", "Could not close or resume {0}: it stays frozen");
        public static readonly Template ResumedCount = T("uninstall.resumed", "Reanudados: {0}", "Resumed: {0}");
        public static readonly Template ClosedCount = T("uninstall.closed", "Cerrados: {0}", "Closed: {0}");
        public static readonly Template ResumedInsteadCount = T("uninstall.resumed-count", "Reanudados en lugar de cerrados: {0}", "Resumed instead of closed: {0}");
        public static readonly Template DecoysRemovedCount = T("uninstall.decoys-removed", "Cebos retirados: {0}", "Decoys removed: {0}");
        public static readonly Template DecoyInUse = T("uninstall.decoy-in-use", "En uso, se reintentará: {0}", "In use, it will be tried again: {0}");
        public static readonly Template DecoyInUseLeft = T("uninstall.decoy-in-use-left", "Cebo en uso, se reintentará al volver a ejecutar la limpieza: {0}", "Decoy in use, running the cleanup again will retry it: {0}");
        public static readonly Template DecoyLeft = T("uninstall.decoy-left", "Se deja (cambió o no es de FABX): {0}", "Left (it changed or is not FABX's): {0}");
        public static readonly Template DecoyLeftBehind = T("uninstall.decoy-left-behind", "Cebo que cambió o no es de FABX, se deja: {0}", "Decoy that changed or is not FABX's, left: {0}");
        public static readonly Template DecoysFailed = T("uninstall.decoys-failed", "No se pudieron retirar los cebos: {0}", "The decoys could not be removed: {0}");
        public static readonly Template ReducedStateNotSaved = T("uninstall.state-not-saved", "No se pudo guardar el estado reducido: {0}", "The reduced state could not be saved: {0}");
        public static readonly Template StateFolderStays = T("uninstall.folder-stays", "Se conserva la carpeta de estado {0}: aún apunta a lo que no se pudo retirar", "The state folder {0} is kept: it still lists what could not be removed");
        public static readonly Template StateFolderStaysLeft = T("uninstall.folder-stays-left", "Carpeta de estado conservada ({0}): vuelve a ejecutar la limpieza cuando se pueda", "State folder kept ({0}): run the cleanup again when possible");
        public static readonly Template RulesRemovedCount = T("uninstall.rules-removed", "Reglas del firewall quitadas: {0}", "Firewall rules removed: {0}");
        public static readonly Template RulesFailed = T("uninstall.rules-failed", "Reglas del firewall (grupo {0}): {1}", "Firewall rules (group {0}): {1}");
        public static readonly Template RulesMayBeLeft = T("uninstall.rules-may-be-left",
            "quedan reglas del grupo o no se pudo leer el firewall (¿sin administrador?)", "rules of the group are left or the firewall could not be read (not an administrator?)");
        public static readonly Template SessionNotStopped = T("uninstall.session-not-stopped", "Sesión de vigilancia que no se pudo parar: {0}", "Watching session that could not be stopped: {0}");
        public static readonly Template SessionError = T("uninstall.session-error", "Sesión de vigilancia {0}: {1}", "Watching session {0}: {1}");
        public static readonly Template SessionsStopped = T("uninstall.sessions-stopped", "Sesiones de vigilancia paradas: {0}", "Watching sessions stopped: {0}");
        public static readonly Template SessionsNotListed = T("uninstall.sessions-not-listed", "No se pudieron listar las sesiones de vigilancia: {0}", "The watching sessions could not be listed: {0}");
        public static readonly Template FolderDeleted = T("uninstall.folder-deleted", "Carpeta de estado borrada", "State folder deleted");
        public static readonly Template FolderNotDeleted = T("uninstall.folder-not-deleted", "Carpeta de estado, no se pudo borrar: {0}", "State folder, could not delete: {0}");
        public static readonly Template OutcomeDeleted = T("uninstall.outcome-deleted", "Carpeta de estado: borrada", "State folder: deleted");
        public static readonly Template OutcomeKept = T("uninstall.outcome-kept", "Carpeta de estado: conservada", "State folder: kept");
        public static readonly Template OutcomeDamaged = T("uninstall.outcome-damaged", "Carpeta de estado: conservada (estado dañado)", "State folder: kept (damaged state)");
        public static readonly Template NothingLeft = T("uninstall.nothing-left", "Listo: no queda nada de FABX", "Done: nothing of FABX is left");
        public static readonly Template LeftBehind = T("uninstall.left", "Se ha dejado:", "Left behind:");

        // ---- the fake stealer ----
        public static readonly Template FakeHarmless = T("fake.harmless", "Ladrón falso de FABX: inofensivo. No lee ni envía datos reales.", "FABX fake stealer: harmless. It neither reads nor sends real data.");
        public static readonly Template FakeGathering = T("fake.gathering", "Reuniendo datos…", "Gathering data…");
        public static readonly Template FakeConnected = T("fake.connected",
            "Internet: la conexión de prueba se abrió (no envío nada). FABX no corta el internet a los programas nuevos por precaución.",
            "Internet: the test connection opened (I send nothing). FABX does not cut new programs off the internet as a precaution.");
        public static readonly Template FakeRefused = T("fake.refused",
            "Internet: el firewall de Windows rechazó la conexión de prueba (ninguna regla de FABX: ya no corta el internet por precaución).",
            "Internet: Windows Firewall refused the test connection (no FABX rule: it no longer cuts the internet as a precaution).");
        public static readonly Template FakeNowhere = T("fake.nowhere",
            "Internet: la conexión de prueba no llegó a ningún sitio ({0}), como era de esperar. FABX no corta el internet a los programas nuevos por precaución.",
            "Internet: the test connection went nowhere ({0}), as expected. FABX does not cut new programs off the internet as a precaution.");
        public static readonly Template FakeWhatStops = T("fake.what-stops",
            "Lo que me para es tocar tus secretos: un archivo protegido o un cebo. FABX me congela desde el primer día, sin periodo de aprendizaje.",
            "What stops me is touching your secrets: a protected file or a decoy. FABX freezes me from the first day, with no learning period.");
        public static readonly Template FakeReadFile = T("fake.read-file",
            "Capa 2: he leído el archivo vigilado de prueba; FABX debería congelarme ahora (soy un programa sin firma).",
            "Layer 2: I read the watched test file; FABX should freeze me now (I am an unsigned program).");
        public static readonly Template FakeStillRunning = T("fake.still-running", "Capa 2: sigo funcionando: FABX no me congeló.", "Layer 2: I am still running: FABX did not freeze me.");
        public static readonly Template FakeNoTestFile = T("fake.no-test-file", "Capa 2: no pude usar el archivo de prueba ({0}).", "Layer 2: I could not use the test file ({0}).");
        public static readonly Template FakeOpeningDecoy = T("fake.opening-decoy", "Capa 1: abriendo el cebo {0}…", "Layer 1: opening the decoy {0}…");
        public static readonly Template FakeOpenedDecoy = T("fake.opened-decoy", "Capa 1: he podido abrir el cebo (FABX no me congeló).", "Layer 1: I could open the decoy (FABX did not freeze me).");
        public static readonly Template FakeCannotOpenDecoy = T("fake.cannot-open-decoy", "Capa 1: no pude abrir el cebo ({0}).", "Layer 1: I could not open the decoy ({0}).");
        public static readonly Template FakeNoDecoy = T("fake.no-decoy", "Capa 1: no encontré ningún cebo (¿está FABX instalado?)", "Layer 1: I found no decoy (is FABX installed?)");
    }
}
