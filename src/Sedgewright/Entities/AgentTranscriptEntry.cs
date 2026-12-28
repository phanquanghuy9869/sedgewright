using System;

namespace Sedgewright.Entities;

/// <summary>
/// Identifies whether a persisted agent transcript entry contains a message or activity.
/// </summary>
public enum AgentTranscriptEntryKind
{
    Message,
    Activity,
}

/// <summary>
/// Stores one durable message or visible activity in an agent session transcript.
/// </summary>
public sealed class AgentTranscriptEntry
{
    public int Id { get; set; }

    public int AgentSessionRecordId { get; set; }

    public AgentSessionRecord AgentSessionRecord { get; set; } = null!;

    public Guid RunId { get; set; }

    public long SequenceNumber { get; set; }

    public AgentTranscriptEntryKind EntryKind { get; set; }

    public DateTime TimestampUtc { get; set; }

    public bool? IsUser { get; set; }

    public string? Content { get; set; }

    public string? AuthorLabel { get; set; }

    public bool IsError { get; set; }

    public string? ErrorDetails { get; set; }

    public string? ActivityJson { get; set; }
}
