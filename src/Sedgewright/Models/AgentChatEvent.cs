using System;

namespace Sedgewright.Models;

/// <summary>
/// Base type for an ordered event in an agent chat run.
/// </summary>
/// <param name="AgentSessionId">The persisted agent session that owns this event.</param>
/// <param name="RunId">The individual chat turn that produced this event.</param>
/// <param name="SequenceNumber">The event's order within the run.</param>
/// <param name="TimestampUtc">The event timestamp in UTC.</param>
public abstract record AgentChatEvent(
    int AgentSessionId,
    Guid RunId,
    long SequenceNumber,
    DateTime TimestampUtc);

/// <summary>
/// Represents a user message or completed assistant response.
/// </summary>
/// <param name="AgentSessionId">The persisted agent session that owns this event.</param>
/// <param name="RunId">The individual chat turn that produced this event.</param>
/// <param name="SequenceNumber">The event's order within the run.</param>
/// <param name="TimestampUtc">The event timestamp in UTC.</param>
/// <param name="IsUser">Whether the message was authored by the user.</param>
/// <param name="Content">The complete message text or streamed text delta.</param>
/// <param name="AuthorLabel">The assistant or agent label, when available.</param>
/// <param name="IsError">Whether the message represents a failed run.</param>
/// <param name="ErrorDetails">Optional diagnostic details for a failed run.</param>
public sealed record AgentChatMessageEvent(
    int AgentSessionId,
    Guid RunId,
    long SequenceNumber,
    DateTime TimestampUtc,
    bool IsUser,
    string Content,
    string? AuthorLabel,
    bool IsError = false,
    string? ErrorDetails = null)
    : AgentChatEvent(AgentSessionId, RunId, SequenceNumber, TimestampUtc);

/// <summary>
/// Represents a visible activity emitted during an agent chat run.
/// </summary>
/// <param name="AgentSessionId">The persisted agent session that owns this event.</param>
/// <param name="RunId">The individual chat turn that produced this event.</param>
/// <param name="SequenceNumber">The event's order within the run.</param>
/// <param name="TimestampUtc">The event timestamp in UTC.</param>
/// <param name="Activity">The typed activity payload.</param>
public sealed record AgentChatActivityEvent(
    int AgentSessionId,
    Guid RunId,
    long SequenceNumber,
    DateTime TimestampUtc,
    IntermediateUpdate Activity)
    : AgentChatEvent(AgentSessionId, RunId, SequenceNumber, TimestampUtc);
