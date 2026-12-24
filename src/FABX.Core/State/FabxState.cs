using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using Fabx.Core.Identity;

namespace Fabx.Core.State
{
    [DataContract]
    public enum ApprovalKind
    {
        /// <summary>May read this decoy or guarded file.</summary>
        [EnumMember] Resource,
        /// <summary>Kept so approvals made by 0.2.x load and can be removed: nothing asks for it any more.</summary>
        [EnumMember] Network,
        /// <summary>Kept so approvals made by 0.2.x load and can be removed: nothing asks for it any more.</summary>
        [EnumMember] AdminRun,
    }

    /// <summary>Something the user approved: signed programs by signer + exe name, unsigned ones by hash.</summary>
    [DataContract]
    public sealed class Approval
    {
        /// <summary>GUID ("N" format) the tray uses to remove it. Older state files lack it: the engine gives one when it loads them.</summary>
        [DataMember(Name = "id")] public string? Id { get; set; }
        [DataMember(Name = "kind")] public ApprovalKind Kind { get; set; }
        [DataMember(Name = "resource")] public string? Resource { get; set; }
        [DataMember(Name = "sha256")] public string? Sha256 { get; set; }
        [DataMember(Name = "signer")] public string? Signer { get; set; }
        [DataMember(Name = "exeName")] public string? ExeName { get; set; }
        /// <summary>Network approvals of 0.2.x only: every program inside this folder.</summary>
        [DataMember(Name = "folder")] public string? Folder { get; set; }
        [DataMember(Name = "createdUtc")] public DateTime CreatedUtc { get; set; }
    }

    /// <summary>Why a group of processes was frozen.</summary>
    [DataContract]
    public enum FreezeKind
    {
        [EnumMember] Other,
        /// <summary>Opened a decoy.</summary>
        [EnumMember] Decoy,
        /// <summary>Read a guarded real file.</summary>
        [EnumMember] GuardedFile,
        /// <summary>Launched a browser to drive it (remote debugging, hidden).</summary>
        [EnumMember] BrowserDebug,
        /// <summary>An unsigned program run as administrator.</summary>
        [EnumMember] AdminRun,
        /// <summary>A program without internet launched a script host or a browser.</summary>
        [EnumMember] QuarantinedChild,
    }

    /// <summary>What a process is in its group.</summary>
    [DataContract]
    public enum MemberRole
    {
        [EnumMember] Culprit,
        /// <summary>The program that launched the culprit (a browser's launcher).</summary>
        [EnumMember] Launcher,
        [EnumMember] Child,
    }

    /// <summary>A process FABX froze and that waits for the user's decision.</summary>
    [DataContract]
    public sealed class PendingFreeze
    {
        [DataMember(Name = "pid")] public int Pid { get; set; }
        [DataMember(Name = "startTimeUtc")] public DateTime StartTimeUtc { get; set; }
        [DataMember(Name = "imagePath")] public string ImagePath { get; set; } = "";
        [DataMember(Name = "reason")] public string Reason { get; set; } = "";
        /// <summary><see cref="Reason"/> in the message catalog; null in state files written before there was one.</summary>
        [DataMember(Name = "code", EmitDefaultValue = false)] public string? Code { get; set; }
        [DataMember(Name = "args", EmitDefaultValue = false)] public string[]? Args { get; set; }
        [DataMember(Name = "frozenUtc")] public DateTime FrozenUtc { get; set; }
        /// <summary>"pid-start ticks (UTC)" of the culprit. Empty in Plan 3 state files: each member is its own group.</summary>
        [DataMember(Name = "group")] public string Group { get; set; } = "";
        [DataMember(Name = "kind")] public FreezeKind Kind { get; set; }
        [DataMember(Name = "role")] public MemberRole Role { get; set; }
        /// <summary>The decoy or guarded file that caused the freeze.</summary>
        [DataMember(Name = "resource")] public string? Resource { get; set; }
        [DataMember(Name = "resourceLabel")] public string? ResourceLabel { get; set; }
        [DataMember(Name = "sha256")] public string Sha256 { get; set; } = "";
        [DataMember(Name = "signer")] public string? Signer { get; set; }
        [DataMember(Name = "signatureState")] private string? _signatureState;
        public SignatureState? SignatureState { get => SignatureStates.Parse(_signatureState); set => _signatureState = SignatureStates.TextOf(value); }
        /// <summary>-1 when it could not be read.</summary>
        [DataMember(Name = "sessionId")] public int SessionId { get; set; } = -1;

        /// <summary>A QuarantinedChild member only: the program without internet that started it (pid, start, image, hash, signer, signature state). Empty (0 / "") for every other kind and in Plan 3 and 4 state files.</summary>
        [DataMember(Name = "parentPid")] public int ParentPid { get; set; }
        [DataMember(Name = "parentStartUtc")] public DateTime ParentStartUtc { get; set; }
        [DataMember(Name = "parentImagePath")] public string ParentImagePath { get; set; } = "";
        [DataMember(Name = "parentSha256")] public string ParentSha256 { get; set; } = "";
        [DataMember(Name = "parentSigner")] public string? ParentSigner { get; set; }
        [DataMember(Name = "parentSignatureState")] private string? _parentSignatureState;
        public SignatureState? ParentSignatureState { get => SignatureStates.Parse(_parentSignatureState); set => _parentSignatureState = SignatureStates.TextOf(value); }

        /// <summary>FABX cut this member's program off the internet (a firewall rule for <see cref="ImagePath"/>) when it froze it: the rule goes when the group ends.</summary>
        [DataMember(Name = "networkBlocked")] public bool NetworkBlocked { get; set; }

        /// <summary>Whether this member records the program without internet that started it.</summary>
        public bool HasParent => ParentPid > 0 && ParentImagePath.Length > 0;

        /// <summary>The group this member belongs to; a member without one is a group of its own.</summary>
        public string GroupKey => string.IsNullOrEmpty(Group) ? $"{Pid}-{StartTimeUtc.Ticks}" : Group;

        // The serializer runs no initializers: what a Plan 3 file lacks gets its default here, and a null never comes out.
        [OnDeserializing]
        private void SetDefaults(StreamingContext _)
        {
            ImagePath = Reason = Group = Sha256 = "";
            ParentImagePath = ParentSha256 = "";
            SessionId = -1;
        }
    }

    [DataContract]
    public enum CreatedKind
    {
        [EnumMember] File,
        [EnumMember] Folder,
    }

    /// <summary>A file or folder FABX created (a decoy), so uninstalling removes exactly what FABX put there.</summary>
    [DataContract]
    public sealed class CreatedItem
    {
        [DataMember(Name = "path")] public string Path { get; set; } = "";
        /// <summary>Empty for folders.</summary>
        [DataMember(Name = "sha256")] public string Sha256 { get; set; } = "";
        [DataMember(Name = "createdUtc")] public DateTime CreatedUtc { get; set; }
        /// <summary>Missing in Plan 2 state files: those entries are files.</summary>
        [DataMember(Name = "kind")] public CreatedKind Kind { get; set; }
    }

    /// <summary>A program file FABX moved to its quarantine folder.</summary>
    [DataContract]
    public sealed class QuarantinedFile
    {
        [DataMember(Name = "originalPath")] public string OriginalPath { get; set; } = "";
        [DataMember(Name = "sha256")] public string Sha256 { get; set; } = "";
        /// <summary>The file's name inside the quarantine folder.</summary>
        [DataMember(Name = "storedAs")] public string StoredAs { get; set; } = "";
        [DataMember(Name = "timeUtc")] public DateTime TimeUtc { get; set; }

        [OnDeserializing]
        private void SetDefaults(StreamingContext _) => OriginalPath = Sha256 = StoredAs = "";
    }

    /// <summary>A program FABX left without internet (one per program, not per start). It stays until the user allows or closes it; one kept blocked stays too, marked dismissed.</summary>
    [DataContract]
    public sealed class NetworkNotice
    {
        /// <summary>The SHA-256, or the image path in capitals when there is no hash.</summary>
        [DataMember(Name = "id")] public string Id { get; set; } = "";
        /// <summary>The latest path the program was seen at.</summary>
        [DataMember(Name = "imagePath")] public string ImagePath { get; set; } = "";
        /// <summary>Every path the same program (hash) was seen at, the latest included. Older files lack it: then it is just <see cref="ImagePath"/>.</summary>
        [DataMember(Name = "paths")] public List<string> Paths { get => _paths ??= new List<string>(); set => _paths = value; }
        private List<string>? _paths;
        [DataMember(Name = "sha256")] public string Sha256 { get; set; } = "";
        [DataMember(Name = "signer")] public string? Signer { get; set; }
        [DataMember(Name = "signatureState")] private string? _signatureState;
        public SignatureState? SignatureState { get => SignatureStates.Parse(_signatureState); set => _signatureState = SignatureStates.TextOf(value); }
        /// <summary>The user chose "Mantener bloqueado": still listed, no new warning.</summary>
        [DataMember(Name = "dismissed")] public bool Dismissed { get; set; }
        /// <summary>False when the rule exists but does not apply (the firewall is off): the program still has internet.</summary>
        [DataMember(Name = "enforced")] public bool Enforced { get; set; }
        [DataMember(Name = "reason")] public string Reason { get; set; } = "";
        [DataMember(Name = "timeUtc")] public DateTime TimeUtc { get; set; }
        /// <summary>-1 when it could not be read.</summary>
        [DataMember(Name = "sessionId")] public int SessionId { get; set; } = -1;

        [OnDeserializing]
        private void SetDefaults(StreamingContext _)
        {
            Id = ImagePath = Sha256 = Reason = "";
            SessionId = -1;
        }
    }

    /// <summary>A firewall rule that FABX meant to remove but could not: the self-check retries exactly this path.</summary>
    [DataContract]
    public sealed class PendingUnblock
    {
        /// <summary>The approval that asked for it (if it is gone, the rule stays).</summary>
        [DataMember(Name = "approvalId")] public string ApprovalId { get; set; } = "";
        [DataMember(Name = "path")] public string Path { get; set; } = "";

        [OnDeserializing]
        private void SetDefaults(StreamingContext _) => ApprovalId = Path = "";
    }

    /// <summary>
    /// A program that somebody woke while it was frozen, which is proof of malice, and whose file could not be moved: FABX closed it and
    /// its firewall rule stays until the file is gone or is another one, or the user says it is theirs.
    /// </summary>
    [DataContract]
    public sealed class KeptBlock
    {
        [DataMember(Name = "path")] public string Path { get; set; } = "";
        /// <summary>Of the program that was closed; empty when it could not be read (then only the file going away ends the rule).</summary>
        [DataMember(Name = "sha256")] public string Sha256 { get; set; } = "";
        [DataMember(Name = "timeUtc")] public DateTime TimeUtc { get; set; }

        [OnDeserializing]
        private void SetDefaults(StreamingContext _) => Path = Sha256 = "";
    }

    // Lists are created on first read: the serializer does not run constructors or initializers.
    [DataContract]
    public sealed class FabxState
    {
        private List<Approval>? _approvals;
        private List<PendingFreeze>? _pending;
        private List<CreatedItem>? _inventory;
        private List<string>? _quarantinedNetwork;
        private List<QuarantinedFile>? _quarantinedFiles;
        private List<NetworkNotice>? _networkNotices;
        private List<PendingUnblock>? _pendingUnblocks;
        private List<KeptBlock>? _keptBlocks;

        /// <summary>The decoy templates this state's decoys were made from are generation <see cref="CurrentDecoyGeneration"/> (a state without the field is generation 1: the first fixed templates, dated on installation day).</summary>
        public const int CurrentDecoyGeneration = 2;
        private int _decoyGeneration;

        [DataMember(Name = "installedUtc")] public DateTime InstalledUtc { get; set; }
        /// <summary>Which generation of decoys FABX planted; missing in older state files, which means 1.</summary>
        [DataMember(Name = "decoyGeneration")] public int DecoyGeneration { get => _decoyGeneration < 1 ? 1 : _decoyGeneration; set => _decoyGeneration = value; }
        /// <summary>Data only, kept so older state files load: nothing reads it (there is no learning period and freezing is always on).</summary>
        [DataMember(Name = "freezingEnabled")] public bool FreezingEnabled { get; set; }
        [DataMember(Name = "approvals")] public List<Approval> Approvals { get => _approvals ??= new List<Approval>(); set => _approvals = value; }
        [DataMember(Name = "pending")] public List<PendingFreeze> Pending { get => _pending ??= new List<PendingFreeze>(); set => _pending = value; }
        [DataMember(Name = "inventory")] public List<CreatedItem> Inventory { get => _inventory ??= new List<CreatedItem>(); set => _inventory = value; }
        /// <summary>SHA-256 of programs in network quarantine (their script-host children get frozen).</summary>
        [DataMember(Name = "quarantinedNetwork")] public List<string> QuarantinedNetwork { get => _quarantinedNetwork ??= new List<string>(); set => _quarantinedNetwork = value; }
        /// <summary>Program files moved to the file quarantine.</summary>
        [DataMember(Name = "quarantinedFiles")] public List<QuarantinedFile> QuarantinedFiles { get => _quarantinedFiles ??= new List<QuarantinedFile>(); set => _quarantinedFiles = value; }
        /// <summary>Rules to remove later (see <see cref="PendingUnblock"/>).</summary>
        [DataMember(Name = "pendingUnblocks")] public List<PendingUnblock> PendingUnblocks { get => _pendingUnblocks ??= new List<PendingUnblock>(); set => _pendingUnblocks = value; }
        /// <summary>Rules that stay although their group is closed (see <see cref="KeptBlock"/>).</summary>
        [DataMember(Name = "keptBlocks")] public List<KeptBlock> KeptBlocks { get => _keptBlocks ??= new List<KeptBlock>(); set => _keptBlocks = value; }
        /// <summary>The user does not want to hear about new versions: the tray then never connects to look for one. Missing in older files: it is on.</summary>
        [DataMember(Name = "updateNoticesOff", EmitDefaultValue = false)] public bool UpdateNoticesOff { get; set; }
        /// <summary>Programs without internet waiting for the user's decision.</summary>
        [DataMember(Name = "networkNotices")] public List<NetworkNotice> NetworkNotices { get => _networkNotices ??= new List<NetworkNotice>(); set => _networkNotices = value; }
    }
}
