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
        [DataMember(Name = "path")] public string Path { get; set; } = "";
        [DataMember(Name = "label")] public string Label { get; set; } = "";
        [DataMember(Name = "hidden")] public bool Hidden { get; set; }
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

        private List<DecoySpec>? _decoys;
        private List<GuardedFileSpec>? _guardedFiles;
        private List<ProcessMatch>? _neverFreeze;
        private List<ProcessMatch>? _logOnly;
        private List<string>? _scriptHosts;

        [DataMember(Name = "decoys")] public List<DecoySpec> Decoys { get => _decoys ??= new List<DecoySpec>(); set => _decoys = value; }
        [DataMember(Name = "guardedFiles")] public List<GuardedFileSpec> GuardedFiles { get => _guardedFiles ??= new List<GuardedFileSpec>(); set => _guardedFiles = value; }
        [DataMember(Name = "neverFreeze")] public List<ProcessMatch> NeverFreeze { get => _neverFreeze ??= new List<ProcessMatch>(); set => _neverFreeze = value; }
        [DataMember(Name = "logOnly")] public List<ProcessMatch> LogOnly { get => _logOnly ??= new List<ProcessMatch>(); set => _logOnly = value; }
        [DataMember(Name = "scriptHosts")] public List<string> ScriptHosts { get => _scriptHosts ??= new List<string>(); set => _scriptHosts = value; }
        [DataMember(Name = "learningDays")] public int LearningDays { get; set; } = DefaultLearningDays;
        [DataMember(Name = "holdTimeoutMs")] public int HoldTimeoutMs { get; set; } = DefaultHoldTimeoutMs;

        [OnDeserializing]
        private void SetDefaults(StreamingContext context)
        {
            LearningDays = DefaultLearningDays;
            HoldTimeoutMs = DefaultHoldTimeoutMs;
        }

        /// <summary>The configuration FABX falls back to: no decoys or guarded files, but the safety lists.</summary>
        public static FabxConfig SafeDefault()
        {
            var config = new FabxConfig();
            config.NeverFreeze.AddRange(DefaultNeverFreeze());
            config.ScriptHosts.AddRange(DefaultScriptHosts());
            return config;
        }

        internal static IEnumerable<ProcessMatch> DefaultNeverFreeze()
        {
            foreach (var exe in new[] { "csrss.exe", "lsass.exe", "winlogon.exe", "wininit.exe", "services.exe", "smss.exe", "svchost.exe", "explorer.exe", "dwm.exe", "fontdrvhost.exe" })
                yield return new ProcessMatch { ExeName = exe, Signer = "Microsoft Windows" };
        }

        internal static IEnumerable<string> DefaultScriptHosts() => new[]
        {
            "powershell.exe", "pwsh.exe", "cmd.exe", "curl.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe",
            "regsvr32.exe", "RegAsm.exe", "MSBuild.exe", "InstallUtil.exe", "AppLaunch.exe", "certutil.exe", "bitsadmin.exe",
        };
    }
}
