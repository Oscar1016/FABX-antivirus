using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using Fabx.Core.State;

namespace Fabx.Core.Engine
{
    /// <summary>
    /// What the tray shows, in one piece: <see cref="FabxEngine.Status"/>. Everything is a copy, so it is safe to
    /// serialize while the engine keeps working.
    /// </summary>
    [DataContract]
    public sealed class EngineStatus
    {
        /// <summary>Grows with every change (pendings, notices, approvals, freezing, alerts); see <see cref="FabxEngine.WaitForChange"/>.</summary>
        [DataMember(Name = "version")] public long Version { get; set; }
        /// <summary>Different for every engine instance (every service start): alert numbers (<see cref="AlertView.Seq"/>) restart with it.</summary>
        [DataMember(Name = "engineId")] public string EngineId { get; set; } = "";
        // The next four fields are only kept for the wire (an older tray reads them): there is no learning period and freezing is always on, so
        // the engine reports Learning=false, ProposeFreezing=false, FreezingEnabled=true and LearningEndsUtc=UtcTime.Min.
        [DataMember(Name = "learning")] public bool Learning { get; set; }
        [DataMember(Name = "learningEndsUtc")] public DateTime LearningEndsUtc { get => _LearningEndsUtc; set => _LearningEndsUtc = UtcTime.Of(value); } private DateTime _LearningEndsUtc = UtcTime.Min;
        [DataMember(Name = "freezingEnabled")] public bool FreezingEnabled { get; set; }
        [DataMember(Name = "proposeFreezing")] public bool ProposeFreezing { get; set; }
        /// <summary>How many intact decoys FABX treats as decoys now (an older service leaves it 0).</summary>
        [DataMember(Name = "decoys")] public int Decoys { get; set; }
        /// <summary>How many real files FABX guards by exact path and that exist now (an older service leaves it 0).</summary>
        [DataMember(Name = "guardedFiles")] public int GuardedFiles { get; set; }
        [DataMember(Name = "frozen")] public List<FrozenGroupView> Frozen { get; set; } = new();
        [DataMember(Name = "withoutInternet")] public List<NetworkNoticeView> WithoutInternet { get; set; } = new();
        [DataMember(Name = "approvals")] public List<ApprovalView> Approvals { get; set; } = new();
        /// <summary>The last 50 alerts that did not freeze anything, oldest first.</summary>
        [DataMember(Name = "recentAlerts")] public List<AlertView> RecentAlerts { get; set; } = new();
        // A status has to fit in one pipe message: the lists keep the newest items, and these say how many older ones were left out
        // (they are in the history). 0 when nothing was left out.
        [DataMember(Name = "omittedFrozen")] public int OmittedFrozen { get; set; }
        [DataMember(Name = "omittedNotices")] public int OmittedNotices { get; set; }
        [DataMember(Name = "omittedApprovals")] public int OmittedApprovals { get; set; }
    }

    [DataContract]
    public sealed class MemberView
    {
        [DataMember(Name = "pid")] public int Pid { get; set; }
        [DataMember(Name = "startTimeUtc")] public DateTime StartTimeUtc { get => _StartTimeUtc; set => _StartTimeUtc = UtcTime.Of(value); } private DateTime _StartTimeUtc = UtcTime.Min;
        [DataMember(Name = "imagePath")] public string ImagePath { get; set; } = "";
        [DataMember(Name = "sha256")] public string Sha256 { get; set; } = "";
        [DataMember(Name = "signer")] public string? Signer { get; set; }
        [DataMember(Name = "signatureState")] public string SignatureState { get; set; } = "";
        [DataMember(Name = "role")] public MemberRole Role { get; set; }
        [DataMember(Name = "reason")] public string Reason { get; set; } = "";
    }

    /// <summary>A group of frozen programs waiting for "Es mío" or "Cerrar".</summary>
    [DataContract]
    public sealed class FrozenGroupView
    {
        [DataMember(Name = "group")] public string Group { get; set; } = "";
        [DataMember(Name = "kind")] public FreezeKind Kind { get; set; }
        [DataMember(Name = "culprit")] public MemberView Culprit { get; set; } = new();
        /// <summary>The program that launched the culprit (a browser driven through debugging); null when there is none.</summary>
        [DataMember(Name = "launcher", EmitDefaultValue = false)] public MemberView? Launcher { get; set; }
        /// <summary>For <see cref="FreezeKind.QuarantinedChild"/>: the program without internet that started the frozen shells; null for every other kind.</summary>
        [DataMember(Name = "parent", EmitDefaultValue = false)] public MemberView? Parent { get; set; }
        [DataMember(Name = "members")] public List<MemberView> Members { get; set; } = new();
        /// <summary>Members left out of <see cref="Members"/> (it lists the first 50): the details say so.</summary>
        [DataMember(Name = "omittedMembers")] public int OmittedMembers { get; set; }
        /// <summary>Whether "Es mío" is remembered for this program (it has a valid signer or a hash); false: it only goes on, and FABX asks again.</summary>
        [DataMember(Name = "canRemember")] public bool CanRemember { get; set; }
        /// <summary>An administrator-run program whose block really applies (its rule exists and the firewall enforces it): trusting it does not give it internet.</summary>
        [DataMember(Name = "staysWithoutInternet")] public bool StaysWithoutInternet { get; set; }
        /// <summary>An administrator-run program FABX meant to cut off whose block does not apply (no rule, or the firewall ignores it): it keeps its internet.</summary>
        [DataMember(Name = "keepsInternet")] public bool KeepsInternet { get; set; }
        [DataMember(Name = "reason")] public string Reason { get; set; } = "";
        [DataMember(Name = "resourceLabel", EmitDefaultValue = false)] public string? ResourceLabel { get; set; }
        [DataMember(Name = "frozenUtc")] public DateTime FrozenUtc { get => _FrozenUtc; set => _FrozenUtc = UtcTime.Of(value); } private DateTime _FrozenUtc = UtcTime.Min;
        [DataMember(Name = "sessionId")] public int SessionId { get; set; } = -1;
        /// <summary>Whether "Cerrar" will move a program file to the quarantine (the same rule <see cref="FabxEngine.Close"/> follows).</summary>
        [DataMember(Name = "quarantinesFile")] public bool QuarantinesFile { get; set; }
        /// <summary>True when the culprit's row is gone: there is no program to show, so the helper must not release the group.</summary>
        [DataMember(Name = "subjectMissing")] public bool SubjectMissing { get; set; }
    }

    /// <summary>A program without internet that the user has not decided about.</summary>
    [DataContract]
    public sealed class NetworkNoticeView
    {
        [DataMember(Name = "id")] public string Id { get; set; } = "";
        [DataMember(Name = "imagePath")] public string ImagePath { get; set; } = "";
        [DataMember(Name = "signer", EmitDefaultValue = false)] public string? Signer { get; set; }
        /// <summary>"Valid", "Invalid" or "Unsigned": the signer is real only when Valid.</summary>
        [DataMember(Name = "signatureState")] public string SignatureState { get; set; } = "";
        [DataMember(Name = "sha256")] public string Sha256 { get; set; } = "";
        /// <summary>False: the rule exists but the firewall does not apply it, so the program still has internet.</summary>
        [DataMember(Name = "enforced")] public bool Enforced { get; set; }
        [DataMember(Name = "reason")] public string Reason { get; set; } = "";
        [DataMember(Name = "timeUtc")] public DateTime TimeUtc { get => _TimeUtc; set => _TimeUtc = UtcTime.Of(value); } private DateTime _TimeUtc = UtcTime.Min;
        [DataMember(Name = "sessionId")] public int SessionId { get; set; } = -1;
        /// <summary>Whether "Permitir siempre esta carpeta" is offered (the folder is not too general).</summary>
        [DataMember(Name = "folderApprovable")] public bool FolderApprovable { get; set; }
        /// <summary>Whether "Permitir internet" can be remembered for this program (it has a hash or a valid signer).</summary>
        [DataMember(Name = "programApprovable")] public bool ProgramApprovable { get; set; }
        /// <summary>The user kept it blocked: listed, but no new warning.</summary>
        [DataMember(Name = "dismissed")] public bool Dismissed { get; set; }
    }

    [DataContract]
    public sealed class ApprovalView
    {
        [DataMember(Name = "id")] public string Id { get; set; } = "";
        [DataMember(Name = "kind")] public ApprovalKind Kind { get; set; }
        [DataMember(Name = "signer", EmitDefaultValue = false)] public string? Signer { get; set; }
        [DataMember(Name = "exeName", EmitDefaultValue = false)] public string? ExeName { get; set; }
        [DataMember(Name = "sha256", EmitDefaultValue = false)] public string? Sha256 { get; set; }
        [DataMember(Name = "folder", EmitDefaultValue = false)] public string? Folder { get; set; }
        [DataMember(Name = "resource", EmitDefaultValue = false)] public string? Resource { get; set; }
        [DataMember(Name = "createdUtc")] public DateTime CreatedUtc { get => _CreatedUtc; set => _CreatedUtc = UtcTime.Of(value); } private DateTime _CreatedUtc = UtcTime.Min;
    }

    /// <summary>An alert that only warned (nothing frozen). <see cref="Seq"/> grows by one per alert, so the tray tells which ones are new.</summary>
    [DataContract]
    public sealed class AlertView
    {
        [DataMember(Name = "seq")] public long Seq { get; set; }
        [DataMember(Name = "timeUtc")] public DateTime TimeUtc { get => _TimeUtc; set => _TimeUtc = UtcTime.Of(value); } private DateTime _TimeUtc = UtcTime.Min;
        [DataMember(Name = "reason")] public string Reason { get; set; } = "";
        /// <summary>Who did it; null for FABX's own problems.</summary>
        [DataMember(Name = "imagePath", EmitDefaultValue = false)] public string? ImagePath { get; set; }
        [DataMember(Name = "resource", EmitDefaultValue = false)] public string? Resource { get; set; }
        /// <summary>Windows session of the process that did it; -1 for FABX's own problems or when unknown.</summary>
        [DataMember(Name = "sessionId")] public int SessionId { get; set; } = -1;
    }
}
