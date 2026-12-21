using System.Collections.Generic;
using System.Runtime.Serialization;

namespace Fabx.Core.Config
{
    // DataContractJsonSerializer creates these objects without running constructors or field
    // initializers, so every list is created on first read and the numbers get their defaults
    // in [OnDeserializing]: a missing or null list in the JSON is simply an empty list.

    /// <summary>A fake file FABX plants: anything opening it (except the rules' exceptions) is a stealer.</summary>
    [DataContract]
    public sealed class DecoySpec
    {
        public const string DefaultContent = "binary";
        public const int DefaultSize = 2048;

        private List<string>? _realAppMarkers;
        private List<OwnerSpec>? _owners;
        private List<string>? _texts;

        [DataMember(Name = "path")] public string Path { get; set; } = "";
        [DataMember(Name = "label")] public string Label { get; set; } = "";
        [DataMember(Name = "hidden")] public bool Hidden { get; set; }
        /// <summary>Highest folder FABX creates for this decoy. Empty: the decoy's folder must already exist and FABX only creates the file.</summary>
        [DataMember(Name = "root")] public string Root { get; set; } = "";
        /// <summary>Paths whose existence means the real application is installed: then no decoy, and a planted one is retired.</summary>
        [DataMember(Name = "realAppMarkers")] public List<string> RealAppMarkers { get => _realAppMarkers ??= new List<string>(); set => _realAppMarkers = value; }
        /// <summary>The real application, if any: opening the decoy retires it instead of freezing.</summary>
        [DataMember(Name = "owners")] public List<OwnerSpec> Owners { get => _owners ??= new List<OwnerSpec>(); set => _owners = value; }
        /// <summary>"sqlite", "text" or "binary".</summary>
        [DataMember(Name = "content")] public string Content { get; set; } = DefaultContent;
        /// <summary>
        /// Template for "text". Placeholders: every {rand} becomes 12 random letters or digits, {unix} a random Unix time from the last two years,
        /// {date} a random date (yyyy-MM-dd) from the last two years, {n} a random digit 1-9.
        /// </summary>
        [DataMember(Name = "text")] public string Text { get; set; } = "";
        /// <summary>Alternatives to <see cref="Text"/> (instead of it or besides it): each decoy planted uses one of them, chosen at random, so no fixed string betrays the decoys.</summary>
        [DataMember(Name = "texts")] public List<string> Texts { get => _texts ??= new List<string>(); set => _texts = value; }
        /// <summary>Bytes of a "binary" decoy.</summary>
        [DataMember(Name = "size")] public int Size { get; set; } = DefaultSize;

        [OnDeserializing]
        private void SetDefaults(StreamingContext context)
        {
            Root = "";
            Content = DefaultContent;
            Text = "";
            Size = DefaultSize;
        }
    }

    /// <summary>A program allowed to read a guarded file: valid signature from this signer, and this exe name.</summary>
    [DataContract]
    public sealed class OwnerSpec
    {
        [DataMember(Name = "signer")] public string Signer { get; set; } = "";
        [DataMember(Name = "exeName")] public string ExeName { get; set; } = "";
    }

    /// <summary>A real file with secrets (browser passwords, Discord tokens...) and the programs that own it.</summary>
    [DataContract]
    public sealed class GuardedFileSpec
    {
        private List<OwnerSpec>? _owners;

        [DataMember(Name = "path")] public string Path { get; set; } = "";
        [DataMember(Name = "label")] public string Label { get; set; } = "";
        [DataMember(Name = "owners")] public List<OwnerSpec> Owners { get => _owners ??= new List<OwnerSpec>(); set => _owners = value; }
    }

    /// <summary>A process identified by exe name and a valid signature from this signer.</summary>
    [DataContract]
    public sealed class ProcessMatch
    {
        [DataMember(Name = "exeName")] public string ExeName { get; set; } = "";
        [DataMember(Name = "signer")] public string Signer { get; set; } = "";
    }

    [DataContract]
    public sealed class FabxConfig
    {
        public const int DefaultLearningDays = 3;
        public const int DefaultHoldTimeoutMs = 1500;
        public const int DefaultSelfCheckMinutes = 5;

        private List<DecoySpec>? _decoys;
        private List<GuardedFileSpec>? _guardedFiles;
        private List<ProcessMatch>? _neverFreeze;
        private List<ProcessMatch>? _logOnly;
        private List<string>? _scriptHosts;
        private List<string>? _browsers;
        private List<string>? _browserDebugFlags;

        [DataMember(Name = "decoys")] public List<DecoySpec> Decoys { get => _decoys ??= new List<DecoySpec>(); set => _decoys = value; }
        [DataMember(Name = "guardedFiles")] public List<GuardedFileSpec> GuardedFiles { get => _guardedFiles ??= new List<GuardedFileSpec>(); set => _guardedFiles = value; }
        [DataMember(Name = "neverFreeze")] public List<ProcessMatch> NeverFreeze { get => _neverFreeze ??= new List<ProcessMatch>(); set => _neverFreeze = value; }
        [DataMember(Name = "logOnly")] public List<ProcessMatch> LogOnly { get => _logOnly ??= new List<ProcessMatch>(); set => _logOnly = value; }
        [DataMember(Name = "scriptHosts")] public List<string> ScriptHosts { get => _scriptHosts ??= new List<string>(); set => _scriptHosts = value; }
        /// <summary>Data only, kept so older configuration files load: there is no learning period any more.</summary>
        [DataMember(Name = "learningDays")] public int LearningDays { get; set; } = DefaultLearningDays;
        [DataMember(Name = "holdTimeoutMs")] public int HoldTimeoutMs { get; set; } = DefaultHoldTimeoutMs;
        /// <summary>Browser exe names: launched for remote debugging, or by a quarantined program, they get frozen.</summary>
        [DataMember(Name = "browsers")] public List<string> Browsers { get => _browsers ??= new List<string>(); set => _browsers = value; }
        /// <summary>Command-line flags that open a browser to another program (stealing cookies).</summary>
        [DataMember(Name = "browserDebugFlags")] public List<string> BrowserDebugFlags { get => _browserDebugFlags ??= new List<string>(); set => _browserDebugFlags = value; }
        [DataMember(Name = "selfCheckMinutes")] public int SelfCheckMinutes { get; set; } = DefaultSelfCheckMinutes;
        /// <summary>Hold the real guarded files with an oplock while their owner application is closed.</summary>
        [DataMember(Name = "holdRealFiles")] public bool HoldRealFiles { get; set; } = true;

        [OnDeserializing]
        private void SetDefaults(StreamingContext context)
        {
            LearningDays = DefaultLearningDays;
            HoldTimeoutMs = DefaultHoldTimeoutMs;
            SelfCheckMinutes = DefaultSelfCheckMinutes;
            HoldRealFiles = true;
        }

        /// <summary>The configuration FABX falls back to: no decoys or guarded files, but the safety lists.</summary>
        public static FabxConfig SafeDefault()
        {
            var config = new FabxConfig();
            config.NeverFreeze.AddRange(DefaultNeverFreeze());
            config.ScriptHosts.AddRange(DefaultScriptHosts());
            config.Browsers.AddRange(DefaultBrowsers());
            config.BrowserDebugFlags.AddRange(DefaultBrowserDebugFlags());
            return config;
        }

        internal static IEnumerable<string> DefaultBrowsers() => new[]
        {
            "chrome.exe", "msedge.exe", "brave.exe", "opera.exe", "vivaldi.exe", "firefox.exe",
        };

        internal static IEnumerable<string> DefaultBrowserDebugFlags() => new[]
        {
            "--remote-debugging-port", "--remote-debugging-pipe", "--headless", "-headless", "--marionette", "-marionette",
        };

        internal static IEnumerable<ProcessMatch> DefaultNeverFreeze()
        {
            foreach (var exe in new[] { "csrss.exe", "lsass.exe", "winlogon.exe", "wininit.exe", "services.exe", "smss.exe", "svchost.exe", "explorer.exe", "dwm.exe", "fontdrvhost.exe" })
                yield return new ProcessMatch { ExeName = exe, Signer = "Microsoft Windows" };
        }

        internal static IEnumerable<string> DefaultScriptHosts() => new[]
        {
            "powershell.exe", "pwsh.exe", "cmd.exe", "curl.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe",
            "regsvr32.exe", "RegAsm.exe", "MSBuild.exe", "InstallUtil.exe", "AppLaunch.exe", "certutil.exe", "bitsadmin.exe",
            "python.exe", "pythonw.exe", "py.exe", "node.exe", "esentutl.exe", "xcopy.exe", "robocopy.exe", "tar.exe",
            "AutoIt3.exe", "AutoIt3_x64.exe", "wmic.exe",
        };
    }
}
