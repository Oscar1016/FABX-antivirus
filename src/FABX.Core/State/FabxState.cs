using System;
using System.Collections.Generic;
using System.Runtime.Serialization;

namespace Fabx.Core.State
{
    [DataContract]
    public enum ApprovalKind
    {
        /// <summary>May read this decoy or guarded file.</summary>
        [EnumMember] Resource,
        /// <summary>May use the internet (layer 3).</summary>
        [EnumMember] Network,
        /// <summary>May run elevated without a valid signature.</summary>
        [EnumMember] AdminRun,
    }

    /// <summary>Something the user approved: signed programs by signer + exe name, unsigned ones by hash.</summary>
    [DataContract]
    public sealed class Approval
    {
        [DataMember(Name = "kind")] public ApprovalKind Kind { get; set; }
        [DataMember(Name = "resource")] public string? Resource { get; set; }
        [DataMember(Name = "sha256")] public string? Sha256 { get; set; }
        [DataMember(Name = "signer")] public string? Signer { get; set; }
        [DataMember(Name = "exeName")] public string? ExeName { get; set; }
        /// <summary>Network approvals only: every program inside this folder.</summary>
        [DataMember(Name = "folder")] public string? Folder { get; set; }
        [DataMember(Name = "createdUtc")] public DateTime CreatedUtc { get; set; }
    }

    /// <summary>A process FABX froze and that waits for the user's decision.</summary>
    [DataContract]
    public sealed class PendingFreeze
    {
        [DataMember(Name = "pid")] public int Pid { get; set; }
        [DataMember(Name = "startTimeUtc")] public DateTime StartTimeUtc { get; set; }
        [DataMember(Name = "imagePath")] public string ImagePath { get; set; } = "";
        [DataMember(Name = "reason")] public string Reason { get; set; } = "";
        [DataMember(Name = "frozenUtc")] public DateTime FrozenUtc { get; set; }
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

    // Lists are created on first read: the serializer does not run constructors or initializers.
    [DataContract]
    public sealed class FabxState
    {
        private List<Approval>? _approvals;
        private List<PendingFreeze>? _pending;
        private List<CreatedItem>? _inventory;
        private List<string>? _quarantinedNetwork;

        [DataMember(Name = "installedUtc")] public DateTime InstalledUtc { get; set; }
        /// <summary>
        /// Layers 1 and 2 freeze only once the user turns this on: when learning ends FABX proposes it
        /// (docs/diseno.md §5.5). Off until then, they only alert. Layer 3 does not depend on it.
        /// </summary>
        [DataMember(Name = "freezingEnabled")] public bool FreezingEnabled { get; set; }
        [DataMember(Name = "approvals")] public List<Approval> Approvals { get => _approvals ??= new List<Approval>(); set => _approvals = value; }
        [DataMember(Name = "pending")] public List<PendingFreeze> Pending { get => _pending ??= new List<PendingFreeze>(); set => _pending = value; }
        [DataMember(Name = "inventory")] public List<CreatedItem> Inventory { get => _inventory ??= new List<CreatedItem>(); set => _inventory = value; }
        /// <summary>SHA-256 of programs in network quarantine (their script-host children get frozen).</summary>
        [DataMember(Name = "quarantinedNetwork")] public List<string> QuarantinedNetwork { get => _quarantinedNetwork ??= new List<string>(); set => _quarantinedNetwork = value; }
    }
}
