using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CSharpFunctionalExtensions;
using Sedgewright.Entities;
using Sedgewright.Models;

namespace Sedgewright.Apps.Abstractions;

/// <summary>
/// Runs agent chat turns and loads the active agent session transcript.
/// </summary>
public interface IAgentChatService
{
    /// <summary>
    /// Executes an agent turn and publishes typed transcript events.
    /// </summary>
    Task<UnitResult<IApplicationError>> SendAsync(
        AgentDefinition selectedTarget,
        string prompt,
        Func<AgentChatEvent, Task>? onEvent = null,
        Func<ToolApprovalRequestModel, Task<bool>>? onApprovalRequired = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the persisted transcript for the active session of the selected agent.
    /// </summary>
    Task<Result<List<AgentChatEvent>, IApplicationError>> GetSelectedAgentSessionTranscriptAsync(
        AgentDefinition selectedTarget,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads the current session transcript for the selected agent target.
    /// </summary>
    Task<Result<List<MessageModel>, IApplicationError>> GetSelectedAgentSessionMessagesAsync(
        AgentDefinition selectedTarget,
        CancellationToken cancellationToken = default);
}
