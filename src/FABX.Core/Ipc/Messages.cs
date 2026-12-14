using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Fabx.Core.Engine;

namespace Fabx.Core.Ipc
{
    /// <summary>One request on the pipe: one request and one response per connection.</summary>
    [DataContract]
    public sealed class PipeRequest
    {
        [DataMember(Name = "op")] public string Op { get; set; } = "";
        [DataMember(Name = "id", EmitDefaultValue = false)] public string? Id { get; set; }
        [DataMember(Name = "wholeFolder")] public bool WholeFolder { get; set; }
        /// <summary>For <c>allow-network</c>: the program path the confirmation showed; the engine refuses if the notice changed since.</summary>
        [DataMember(Name = "expectedPath", EmitDefaultValue = false)] public string? ExpectedPath { get; set; }
        /// <summary>-1 (the default): answer now. Otherwise <c>status</c> waits (up to 25 s) for a version newer than this.</summary>
        [DataMember(Name = "afterVersion")] public long AfterVersion { get; set; } = -1;
        [DataMember(Name = "count")] public int Count { get; set; }

        [OnDeserializing]
        private void Defaults(StreamingContext _) => AfterVersion = -1;
    }

    [DataContract]
    public sealed class PipeResponse
    {
        [DataMember(Name = "ok")] public bool Ok { get; set; }
        [DataMember(Name = "error", EmitDefaultValue = false)] public string? Error { get; set; }
        [DataMember(Name = "status", EmitDefaultValue = false)] public EngineStatus? Status { get; set; }
        [DataMember(Name = "history", EmitDefaultValue = false)] public List<HistoryEntry>? History { get; set; }

        public static PipeResponse Fail(string error) => new PipeResponse { Ok = false, Error = error };
    }

    /// <summary>The operations of the pipe, each with the lowest level that may ask for it.</summary>
    public static class Ops
    {
        public const string Status = "status";
        public const string History = "history";
        public const string CloseGroup = "close-group";
        public const string KeepBlocked = "keep-blocked";
        public const string CloseProgram = "close-program";
        public const string EnableFreezing = "enable-freezing";
        public const string RemoveApproval = "remove-approval";
        public const string ReleaseGroup = "release-group";
        public const string AllowNetwork = "allow-network";

        /// <summary>The service's answer to a client it does not accept (not run from FABX's own protected folder): the tray words it apart from "not running".</summary>
        public const string NotRecognizedError = "cliente no reconocido";

        /// <summary>The error of <c>allow-network</c> when the notice is no longer the path the confirmation showed; the helper compares it.</summary>
        public const string ChangedError = "ha cambiado";

        /// <summary>The error of <c>allow-network</c> when the approval is saved but a firewall rule could not be removed now (the self-check removes it later); the helper words it.</summary>
        public const string RuleLeftError = "aprobado; regla pendiente";

        /// <summary>The lowest level that may do <paramref name="op"/>; null when the operation does not exist.</summary>
        public static PeerLevel? MinLevel(string? op)
        {
            switch (op)
            {
                case Status:
                case History:
                case CloseGroup:
                case KeepBlocked:
                case CloseProgram:
                case EnableFreezing:
                case RemoveApproval:
                    return PeerLevel.Tray;
                case ReleaseGroup:
                case AllowNetwork:
                    return PeerLevel.Elevated;
                default:
                    return null;
            }
        }

        /// <summary>Whether the operation names a group, a notice or an approval.</summary>
        public static bool NeedsId(string op) =>
            op == CloseGroup || op == KeepBlocked || op == CloseProgram || op == RemoveApproval || op == ReleaseGroup || op == AllowNetwork;
    }

    public enum PeerLevel { Refused = 0, Tray = 1, Elevated = 2 }

    /// <summary>Who is on the other end of a connection, read by the service and never taken from the message.</summary>
    public sealed record PeerInfo(int Pid, string ImagePath, int SessionId, bool Elevated);

    /// <summary>JSON (DataContractJsonSerializer) for the pipe messages.</summary>
    public static class Messages
    {
        private static readonly DataContractJsonSerializer RequestSerializer = new(typeof(PipeRequest));
        private static readonly DataContractJsonSerializer ResponseSerializer = new(typeof(PipeResponse));

        public static byte[] Serialize(PipeRequest request) => Write(RequestSerializer, request);
        public static byte[] Serialize(PipeResponse response) => Write(ResponseSerializer, response);

        /// <summary>The request, or null when the bytes are not a well-formed request.</summary>
        public static PipeRequest? ParseRequest(byte[] bytes) => Read(RequestSerializer, bytes) as PipeRequest;

        public static PipeResponse? ParseResponse(byte[] bytes) => Read(ResponseSerializer, bytes) as PipeResponse;

        private static byte[] Write(DataContractJsonSerializer serializer, object value)
        {
            using var stream = new MemoryStream();
            serializer.WriteObject(stream, value);
            return stream.ToArray();
        }

        private static object? Read(DataContractJsonSerializer serializer, byte[] bytes)
        {
            try
            {
                using var stream = new MemoryStream(bytes);
                return serializer.ReadObject(stream);
            }
            catch (Exception e) when (e is SerializationException || e is FormatException || e is ArgumentException || e is InvalidCastException || e is OverflowException)
            {
                return null;
            }
        }
    }
}
