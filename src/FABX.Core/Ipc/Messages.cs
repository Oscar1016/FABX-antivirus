using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using Fabx.Core.Engine;
using Fabx.Core.Localization;

namespace Fabx.Core.Ipc
{
    /// <summary>One request on the pipe: one request and one response per connection.</summary>
    [DataContract]
    public sealed class PipeRequest
    {
        [DataMember(Name = "op")] public string Op { get; set; } = "";
        [DataMember(Name = "id", EmitDefaultValue = false)] public string? Id { get; set; }
        /// <summary>For <c>release-group</c>: the program path the confirmation showed; the engine refuses if the group's subject changed since.</summary>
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
        public const string RemoveApproval = "remove-approval";
        public const string ReleaseGroup = "release-group";
        /// <summary>Gives a closed program its internet back; the id is its path (<see cref="BlockedProgramView.ImagePath"/>).</summary>
        public const string ReturnNetwork = "return-network";
        /// <summary>Whether the tray looks for new versions; the id is <see cref="On"/> or <see cref="Off"/>.</summary>
        public const string UpdateNotices = "update-notices";
        public const string On = "on";
        public const string Off = "off";

        /// <summary>The service's answer to a client it does not accept (not run from FABX's own protected folder): the tray words it apart from "not running".</summary>
        public const string NotRecognizedError = Reasons.NotRecognizedEs;

        /// <summary>The error of <c>release-group</c> when the group's subject is no longer the path the confirmation showed; the helper compares it.</summary>
        public const string ChangedError = Reasons.ChangedEs;

        /// <summary>The lowest level that may do <paramref name="op"/>; null when the operation does not exist.</summary>
        public static PeerLevel? MinLevel(string? op)
        {
            switch (op)
            {
                case Status:
                case History:
                case CloseGroup:
                case RemoveApproval:
                case UpdateNotices:
                    return PeerLevel.Tray;
                case ReleaseGroup:
                case ReturnNetwork:
                    return PeerLevel.Elevated;
                default:
                    return null;
            }
        }

        /// <summary>Whether the operation names something: a group, an approval, a program, or on/off.</summary>
        public static bool NeedsId(string op) =>
            op == CloseGroup || op == RemoveApproval || op == ReleaseGroup || op == ReturnNetwork || op == UpdateNotices;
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
            // On damaged bytes the serializer also throws XmlException, IndexOutOfRangeException and others.
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                return null;
            }
        }
    }
}
